using System.Net.Http.Headers;
using System.Text.Json;
using Cv.Server.Configuration;

namespace Cv.Server.Updates;

/// <summary>The saved update channel; null while nothing has been chosen.</summary>
public interface IUpdateChannelSetting
{
    Task<string?> GetUpdateChannelAsync(CancellationToken ct);
}

public sealed record UpdateReleaseDto(
    string Tag,
    string Display,
    string Channel,
    string? HtmlUrl,
    DateTimeOffset? PublishedAt,
    long? DownloadSize);

public sealed record UpdateInstallDto(
    string State,
    int? Progress,
    string? TargetTag,
    string? TargetDisplay,
    string? ErrorCode,
    string? Error,
    string? ErrorDetails,
    string? BackupFile)
{
    public static readonly UpdateInstallDto Idle = new(UpdateInstallState.Idle, null, null, null, null, null, null, null);
}

public static class UpdateInstallState
{
    public const string Idle = "idle";
    public const string Downloading = "downloading";

    /// <summary>Downloaded and verified; waits for the person: "Jetzt neu starten" or "Beim Beenden installieren".</summary>
    public const string Ready = "ready";

    /// <summary>Downloaded, verified and booked: the update is installed when the program closes.</summary>
    public const string OnExit = "onExit";
    public const string BackingUp = "backingUp";
    public const string Restarting = "restarting";
    public const string Failed = "failed";
}

/// <summary>
/// What the UI needs: <see cref="CurrentChannel"/> is the channel of the running build (release / beta / nightly / dev), <see cref="Channel"/>
/// the chosen update channel (none / beta / nightly). <see cref="State"/>: devBuild, unknownVersion, error, available or upToDate.
/// </summary>
public sealed record UpdateStatusDto(
    string CurrentVersion,
    string CurrentTag,
    string CurrentChannel,
    string Host,
    string State,
    bool HasUpdate,
    UpdateReleaseDto? Available,
    UpdateReleaseDto? LatestRelease,
    UpdateReleaseDto? LatestBeta,
    UpdateReleaseDto? LatestNightly,
    DateTimeOffset? CheckedAt,
    DateTimeOffset? NextManualCheckAt,
    bool Throttled,
    string? Error,
    string DockerImage,
    string Channel,
    bool ChannelSaved,
    string DockerTag,
    string AutoCheck,
    bool CheckFailedManually,
    bool CanInstall,
    UpdateInstallDto Install);

/// <summary>What the new version brings, read from the text of its GitHub release: its own entry and, as far as the release carries them, the newest entries of its channel.</summary>
public sealed record UpdateChangesDto(string Tag, string Display, string Language, IReadOnlyList<ChangelogEntry> Entries);

/// <summary>
/// Looks at the published GitHub releases and decides whether the running version has an update on the chosen channel. Checked at every start of
/// the program (<see cref="UpdateCheckWorker"/>), on the button, and when a status is asked for after the cache has run out. A development build
/// has nothing to update to: it never contacts GitHub and never offers anything.
/// </summary>
public sealed class UpdateService(
    IHttpClientFactory httpFactory,
    AppVersion appVersion,
    ServerSettings settings,
    IUpdateChannelSetting channelSetting,
    TimeProvider time,
    ILogger<UpdateService> logger,
    IUpdateScheduleSetting? schedule = null)
{
    public static string GitHubRepo => Branding.Repository;

    public static string DockerImage => "ghcr.io/" + Branding.Repository.ToLowerInvariant();

    public static readonly TimeSpan CacheDuration = TimeSpan.FromHours(4);
    public static readonly TimeSpan ManualThrottle = TimeSpan.FromSeconds(30);

    /// <summary>After a failed check GitHub is left alone for this long: no retry storm while it, or the network, is down.</summary>
    public static readonly TimeSpan FailureCooldown = TimeSpan.FromMinutes(15);

    private const int PageSize = 100;

    /// <summary>Daily nightlies push older releases off the first pages: up to 500 releases are read until each kind has been seen once.</summary>
    private const int MaxPages = 5;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private List<PublishedRelease>? _cachedReleases;
    private DateTimeOffset? _lastCheckedAt;
    private DateTimeOffset _nextAutomaticFetch = DateTimeOffset.MinValue;
    private string? _lastError;
    private bool _lastErrorManual;
    private string? _modeSeen;

    public bool IsDevelopmentBuild => string.Equals(appVersion.Current.Channel, "dev", StringComparison.OrdinalIgnoreCase);

    public async Task<UpdateStatusDto> GetStatusAsync(bool forceManualCheck = false, CancellationToken ct = default)
    {
        // Docker / Unraid: the channel is the one of the running image (APP_CHANNEL); a choice stored earlier (e.g. restored from a Windows backup) is ignored
        var channelSaved = settings.IsDesktop ? await channelSetting.GetUpdateChannelAsync(ct) : null;

        // A development build has nothing to update to and must not contact GitHub at all, not even on the button
        if (IsDevelopmentBuild) return BuildStatus(channelSaved, schedule is null ? UpdateCheckModes.Startup : await schedule.GetModeAsync(ct), throttled: false, nextManualCheckAt: null);

        await _gate.WaitAsync(ct);
        try
        {
            var now = time.GetUtcNow();
            var throttled = false;
            var mode = schedule is null ? UpdateCheckModes.Startup : await schedule.GetModeAsync(ct);
            if (mode != _modeSeen)
            {
                // The first look since the start, or the person changed the schedule: when the next automatic check is due
                _nextAutomaticFetch = await NextAutomaticFetchAsync(mode, _lastCheckedAt, ct);
                _modeSeen = mode;
            }
            var needsFetch = now >= _nextAutomaticFetch;
            if (forceManualCheck)
            {
                if (_lastCheckedAt is { } last && (now - last) < ManualThrottle)
                {
                    throttled = true;
                    needsFetch = false;
                }
                else
                {
                    needsFetch = true;
                }
            }

            if (needsFetch)
            {
                try
                {
                    _cachedReleases = await FetchReleasesFromGitHubAsync(ct);
                    _lastCheckedAt = now;
                    _nextAutomaticFetch = await NextAutomaticFetchAsync(mode, now, ct);
                    _lastError = null;
                    _lastErrorManual = false;
                    await RememberCheckAsync(now, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Update-Prüfung bei GitHub fehlgeschlagen.");
                    _lastError = ex.Message;
                    _lastErrorManual = forceManualCheck;
                    _lastCheckedAt = now;
                    _nextAutomaticFetch = mode == UpdateCheckModes.Manual ? DateTimeOffset.MaxValue : now + FailureCooldown;
                }
            }

            var nextManualCheckAt = _lastCheckedAt is { } checkedAt ? checkedAt + ManualThrottle : (DateTimeOffset?)null;
            return BuildStatus(channelSaved, mode, throttled, nextManualCheckAt);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// When the next automatic check is due: never for "manual only", at the start (no check yet) for "at every start", and for a daily or weekly
    /// schedule one interval after the last successful check, also across a restart of the program.
    /// </summary>
    private async Task<DateTimeOffset> NextAutomaticFetchAsync(string mode, DateTimeOffset? lastCheck, CancellationToken ct)
    {
        if (UpdateCheckModes.Interval(mode) is not { } interval) return DateTimeOffset.MaxValue;
        if (mode == UpdateCheckModes.Startup) return lastCheck is { } last ? last + interval : DateTimeOffset.MinValue;
        if (lastCheck is null && schedule is not null)
        {
            try
            {
                lastCheck = await schedule.GetLastCheckAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Der Zeitpunkt der letzten Update-Prüfung kann nicht gelesen werden.");
            }
        }
        return lastCheck is { } at ? at + interval : DateTimeOffset.MinValue;
    }

    private async Task RememberCheckAsync(DateTimeOffset at, CancellationToken ct)
    {
        if (schedule is null) return;
        try
        {
            await schedule.SetLastCheckAsync(at, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Only the daily and weekly schedule need the time; a failed save must not turn a good check into an error
            logger.LogWarning(ex, "Der Zeitpunkt der Update-Prüfung kann nicht gespeichert werden.");
        }
    }

    /// <summary>The changes of the update on offer in the language, from the text of its release; null when nothing is on offer.</summary>
    public Task<UpdateChangesDto?> GetAvailableChangesAsync(string language, CancellationToken ct) => GetChangesAsync(language, null, null, ct);

    /// <summary>
    /// The changes of the release called <paramref name="tag"/>: the one on offer (also when <paramref name="tag"/> is null) or the prepared
    /// target of an install (<paramref name="preparedTag"/>), which can differ from the offer while a newer release is being fetched. Any other tag,
    /// and an unknown release, give null - the endpoint does not serve the notes of arbitrary releases.
    /// </summary>
    public async Task<UpdateChangesDto?> GetChangesAsync(string language, string? tag, string? preparedTag, CancellationToken ct)
    {
        var status = await GetStatusAsync(forceManualCheck: false, ct);
        var wanted = string.IsNullOrEmpty(tag) ? status.Available?.Tag : tag;
        if (wanted is null) return null;
        if (wanted != status.Available?.Tag && (preparedTag is null || wanted != preparedTag)) return null;
        PublishedRelease? release;
        await _gate.WaitAsync(ct);
        try
        {
            release = _cachedReleases?.FirstOrDefault(r => r.Tag == wanted);
        }
        finally
        {
            _gate.Release();
        }
        if (release is null) return null;
        var display = Dto(release).Display;
        var entries = ChangelogParser.ReadReleaseNotes(release.Body, language, display);
        return new UpdateChangesDto(release.Tag, display, language, entries);
    }

    private async Task<List<PublishedRelease>> FetchReleasesFromGitHubAsync(CancellationToken ct)
    {
        var client = httpFactory.CreateClient("updates");
        client.DefaultRequestHeaders.UserAgent.Clear();
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(Branding.ProductName, "1.0"));
        client.DefaultRequestHeaders.Accept.Clear();
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        var list = new List<PublishedRelease>();
        for (var page = 1; page <= MaxPages; page++)
        {
            var url = $"https://api.github.com/repos/{GitHubRepo}/releases?per_page={PageSize}&page={page}";
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"GitHub API returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase})");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var count = 0;
            foreach (var element in doc.RootElement.EnumerateArray())
            {
                count++;
                if (ReadRelease(element) is { } release) list.Add(release);
            }

            if (count < PageSize) break;
            if (list.Any(r => r.Version.IsRelease) && list.Any(r => r.Version.IsBeta) && list.Any(r => r.Version.IsNightly)) break;
        }

        list.Sort((a, b) => b.Version.CompareTo(a.Version));
        return list;
    }

    private static PublishedRelease? ReadRelease(JsonElement element)
    {
        if (element.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) return null;
        var tag = element.TryGetProperty("tag_name", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        if (string.IsNullOrWhiteSpace(tag) || ReleaseVersion.Parse(tag) is not { } version) return null;

        var htmlUrl = element.TryGetProperty("html_url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
        var body = element.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() : null;
        DateTimeOffset? publishedAt = element.TryGetProperty("published_at", out var p) && p.ValueKind == JsonValueKind.String && p.TryGetDateTimeOffset(out var at) ? at : null;

        var assets = new HashSet<string>(StringComparer.Ordinal);
        long? packageSize = null;
        if (element.TryGetProperty("assets", out var files) && files.ValueKind == JsonValueKind.Array)
        {
            foreach (var file in files.EnumerateArray())
            {
                if (file.ValueKind != JsonValueKind.Object || !file.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String) continue;
                var fileName = name.GetString()!;
                assets.Add(fileName);
                // The full package of the Windows program is what an update downloads
                if (fileName.EndsWith("-full.nupkg", StringComparison.OrdinalIgnoreCase) && file.TryGetProperty("size", out var size) && size.TryGetInt64(out var bytes)) packageSize = bytes;
            }
        }
        return new PublishedRelease(version, tag, htmlUrl, body, publishedAt, assets, packageSize);
    }

    private UpdateStatusDto BuildStatus(string? channelSaved, string autoCheck, bool throttled, DateTimeOffset? nextManualCheckAt)
    {
        var current = appVersion.Current;
        var host = settings.IsDesktop ? "desktop" : "server";
        var channel = channelSaved ?? UpdateChannels.FromBuild(current.Channel);
        var isDev = string.Equals(current.Channel, "dev", StringComparison.OrdinalIgnoreCase);
        var currentTag = VersionFormat.Tag(current.Short, current.BuildId, current.Channel);
        var currentParsed = isDev ? null : ReleaseVersion.Parse(currentTag);

        UpdateReleaseDto? latestRelease = null;
        UpdateReleaseDto? latestBeta = null;
        UpdateReleaseDto? latestNightly = null;
        if (!isDev && _cachedReleases is not null)
        {
            foreach (var release in _cachedReleases)
            {
                if (release.Version.IsRelease) latestRelease ??= Dto(release);
                else if (release.Version.IsBeta) latestBeta ??= Dto(release);
                else latestNightly ??= Dto(release);
            }
        }

        IEnumerable<PublishedRelease> candidates = isDev || _cachedReleases is null
            ? []
            // The Windows program can only install a release that has a package for it: a tag built only for Docker is not an update there
            : _cachedReleases.Where(r => !settings.IsDesktop || r.Assets.Contains(UpdateChannels.PackageFeedName(r.Version)));
        var update = UpdateChannels.NewestUpdate(channel, currentParsed, candidates, r => r.Version);
        var available = update is null ? null : Dto(update);

        var state = isDev ? "devBuild"
            : currentParsed is null ? "unknownVersion"
            : _lastError is not null && _cachedReleases is null ? "error"
            : available is not null ? "available"
            : "upToDate";

        return new UpdateStatusDto(
            CurrentVersion: current.Version,
            CurrentTag: currentTag,
            CurrentChannel: current.Channel,
            Host: host,
            State: state,
            HasUpdate: available is not null,
            Available: available,
            LatestRelease: latestRelease,
            LatestBeta: latestBeta,
            LatestNightly: latestNightly,
            CheckedAt: _lastCheckedAt,
            NextManualCheckAt: nextManualCheckAt,
            Throttled: throttled,
            Error: _lastError,
            DockerImage: DockerImage,
            Channel: channel,
            ChannelSaved: channelSaved is not null,
            DockerTag: UpdateChannels.DockerTag(channel),
            AutoCheck: autoCheck,
            CheckFailedManually: _lastError is not null && _lastErrorManual,
            CanInstall: false,
            Install: UpdateInstallDto.Idle);
    }

    private static UpdateReleaseDto Dto(PublishedRelease release) => new(
        release.Tag,
        FormatDisplay(release.Version),
        release.Version.Channel,
        release.HtmlUrl,
        release.PublishedAt,
        release.PackageSize);

    private static string FormatDisplay(ReleaseVersion v)
    {
        var shortVersion = $"v{v.Year}.{v.Month}.{v.Commit}";
        var buildId = v.Prompts == 0 && v.Lines == 0 ? null : $"{shortVersion}.{v.Prompts}.{v.Lines}";
        return VersionFormat.Display(shortVersion, buildId, v.Channel);
    }

    private sealed record PublishedRelease(
        ReleaseVersion Version,
        string Tag,
        string? HtmlUrl,
        string? Body,
        DateTimeOffset? PublishedAt,
        IReadOnlySet<string> Assets,
        long? PackageSize);
}
