using System.Net;
using System.Text.Json;
using Cv.Server.Configuration;
using Cv.Server.Updates;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cv.Server.Tests;

/// <summary>"Automatisch nach Updates suchen": when the program asks GitHub by itself, what a failed check says, and what the status knows about a release.</summary>
public sealed class UpdateScheduleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class MemorySchedule(string mode, DateTimeOffset? last = null) : IUpdateScheduleSetting
    {
        public string Mode { get; set; } = mode;

        public DateTimeOffset? Last { get; set; } = last;

        public Task<string> GetModeAsync(CancellationToken ct) => Task.FromResult(Mode);

        public Task<DateTimeOffset?> GetLastCheckAsync(CancellationToken ct) => Task.FromResult(Last);

        public Task SetLastCheckAsync(DateTimeOffset at, CancellationToken ct)
        {
            Last = at;
            return Task.CompletedTask;
        }
    }

    private static readonly DateTimeOffset Start = new(2026, 11, 8, 12, 0, 0, TimeSpan.Zero);

    private static string Release(string tag, string? body = null, params (string Name, long Size)[] assets) =>
        JsonSerializer.Serialize(new { tag_name = tag, draft = false, html_url = $"https://example.invalid/{tag}", body, assets = assets.Select(a => new { name = a.Name, size = a.Size }).ToArray() });

    private static (UpdateService Service, TestDoubles.StubHandler Handler, TestDoubles.FixedTime Clock) Create(IUpdateScheduleSetting? schedule, string json = "[]", HttpStatusCode status = HttpStatusCode.OK,
        HostMode mode = HostMode.Server)
    {
        var file = Path.Combine(Path.GetTempPath(), "cv-schedule-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(file, "v2026.11.10\nv2026.11.10.3.50\n");
        var settings = new ServerSettings { Mode = mode, DataDirectory = Path.GetTempPath(), BackupDirectory = Path.GetTempPath(), Channel = "release", VersionFilePath = file };
        var handler = new TestDoubles.StubHandler(_ => new HttpResponseMessage(status) { Content = new StringContent(json) });
        var clock = new TestDoubles.FixedTime(Start);
        var service = new UpdateService(new TestDoubles.StubFactory(handler), new AppVersion(settings), settings, new TestDoubles.NoChannelSaved(), clock, NullLogger<UpdateService>.Instance, schedule);
        return (service, handler, clock);
    }

    [Fact]
    public void The_four_choices_are_known_and_everything_else_is_not()
    {
        Assert.Equal(["startup", "daily", "weekly", "manual"], UpdateCheckModes.All);
        Assert.All(UpdateCheckModes.All, mode => Assert.True(UpdateCheckModes.IsValid(mode)));
        Assert.False(UpdateCheckModes.IsValid("hourly"));
        Assert.False(UpdateCheckModes.IsValid(null));
        Assert.Null(UpdateCheckModes.Interval(UpdateCheckModes.Manual));
        Assert.Equal(TimeSpan.FromDays(1), UpdateCheckModes.Interval(UpdateCheckModes.Daily));
        Assert.Equal(TimeSpan.FromDays(7), UpdateCheckModes.Interval(UpdateCheckModes.Weekly));
    }

    [Fact]
    public async Task At_every_start_the_first_status_asks_and_a_running_program_asks_again_after_the_cache()
    {
        var (service, handler, clock) = Create(new MemorySchedule(UpdateCheckModes.Startup));
        var status = await service.GetStatusAsync(ct: Ct);
        Assert.Equal(1, handler.Calls);
        Assert.Equal("startup", status.AutoCheck);

        clock.Now += TimeSpan.FromHours(1);
        await service.GetStatusAsync(ct: Ct);
        Assert.Equal(1, handler.Calls);

        clock.Now += UpdateService.CacheDuration;
        await service.GetStatusAsync(ct: Ct);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task Manual_only_never_asks_by_itself_but_the_button_always_does()
    {
        var (service, handler, clock) = Create(new MemorySchedule(UpdateCheckModes.Manual));
        var status = await service.GetStatusAsync(ct: Ct);
        clock.Now += TimeSpan.FromDays(30);
        await service.GetStatusAsync(ct: Ct);
        Assert.Equal(0, handler.Calls);
        Assert.Equal("manual", status.AutoCheck);
        Assert.Null(status.CheckedAt);

        await service.GetStatusAsync(forceManualCheck: true, Ct);
        Assert.Equal(1, handler.Calls);
        clock.Now += TimeSpan.FromDays(30);
        await service.GetStatusAsync(ct: Ct);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(UpdateCheckModes.Daily, 1)]
    [InlineData(UpdateCheckModes.Weekly, 7)]
    public async Task A_daily_or_weekly_schedule_counts_from_the_last_check_also_across_a_restart(string mode, int days)
    {
        var schedule = new MemorySchedule(mode, Start - TimeSpan.FromHours(days * 24 - 2));
        var (service, handler, clock) = Create(schedule);

        // Two hours short of the interval: the restart does not ask
        await service.GetStatusAsync(ct: Ct);
        Assert.Equal(0, handler.Calls);

        clock.Now += TimeSpan.FromHours(3);
        await service.GetStatusAsync(ct: Ct);
        Assert.Equal(1, handler.Calls);
        // The time of the successful check is remembered for the next start
        Assert.Equal(clock.Now, schedule.Last);

        clock.Now += TimeSpan.FromHours(days * 24 - 1);
        await service.GetStatusAsync(ct: Ct);
        Assert.Equal(1, handler.Calls);
        clock.Now += TimeSpan.FromHours(2);
        await service.GetStatusAsync(ct: Ct);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task A_daily_schedule_without_a_remembered_check_asks_at_once()
    {
        var (service, handler, _) = Create(new MemorySchedule(UpdateCheckModes.Daily));
        await service.GetStatusAsync(ct: Ct);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Changing_the_schedule_applies_at_the_next_look()
    {
        var schedule = new MemorySchedule(UpdateCheckModes.Manual);
        var (service, handler, clock) = Create(schedule);
        await service.GetStatusAsync(ct: Ct);
        Assert.Equal(0, handler.Calls);

        schedule.Mode = UpdateCheckModes.Startup;
        await service.GetStatusAsync(ct: Ct);
        Assert.Equal(1, handler.Calls);

        schedule.Mode = UpdateCheckModes.Manual;
        clock.Now += TimeSpan.FromDays(2);
        await service.GetStatusAsync(ct: Ct);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Only_a_failed_manual_check_is_reported_as_a_failure_to_show()
    {
        var (service, _, clock) = Create(new MemorySchedule(UpdateCheckModes.Startup), status: HttpStatusCode.InternalServerError);

        var automatic = await service.GetStatusAsync(ct: Ct);
        Assert.Equal("error", automatic.State);
        Assert.NotNull(automatic.Error);
        Assert.False(automatic.CheckFailedManually);

        clock.Now += UpdateService.ManualThrottle + TimeSpan.FromSeconds(1);
        var manual = await service.GetStatusAsync(forceManualCheck: true, Ct);
        Assert.True(manual.CheckFailedManually);
    }

    [Fact]
    public async Task A_good_check_after_a_failed_one_clears_the_failure()
    {
        var healthy = false;
        var file = Path.Combine(Path.GetTempPath(), "cv-schedule-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(file, "v2026.11.10\nv2026.11.10.3.50\n");
        var settings = new ServerSettings { Mode = HostMode.Server, DataDirectory = Path.GetTempPath(), BackupDirectory = Path.GetTempPath(), Channel = "release", VersionFilePath = file };
        var handler = new TestDoubles.StubHandler(_ => new HttpResponseMessage(healthy ? HttpStatusCode.OK : HttpStatusCode.BadGateway) { Content = new StringContent("[]") });
        var clock = new TestDoubles.FixedTime(Start);
        var service = new UpdateService(new TestDoubles.StubFactory(handler), new AppVersion(settings), settings, new TestDoubles.NoChannelSaved(), clock, NullLogger<UpdateService>.Instance);

        Assert.True((await service.GetStatusAsync(forceManualCheck: true, Ct)).CheckFailedManually);
        healthy = true;
        clock.Now += UpdateService.ManualThrottle + TimeSpan.FromSeconds(1);
        var status = await service.GetStatusAsync(forceManualCheck: true, Ct);
        Assert.False(status.CheckFailedManually);
        Assert.Null(status.Error);
    }

    [Fact]
    public async Task The_size_of_the_windows_package_is_part_of_the_release_and_the_notes_are_read_by_the_changelog_rules()
    {
        var notes = "## English\n\n### Sketch\n- ✨ **New:** Draw a rectangle.\n\n### 🛠️ For admins\n\n**Settings**\n- 🔧 **Fix:** Kept.\n\n## Deutsch\n\n### Skizze\n- ✨ **Neu:** Rechteck zeichnen.\n";
        var json = "[" + Release("v2026.11.15", notes, ("Vitafolio-2026.11.15-full.nupkg", 123_456_789), ("releases.win.json", 2_000)) + "]";
        var (service, _, _) = Create(new MemorySchedule(UpdateCheckModes.Startup), json, mode: HostMode.Desktop);

        var status = await service.GetStatusAsync(ct: Ct);
        Assert.Equal(123_456_789, status.Available!.DownloadSize);

        var english = await service.GetAvailableChangesAsync("en", Ct);
        Assert.Equal("v2026.11.15", english!.Tag);
        var entry = Assert.Single(english.Entries);
        Assert.Equal([("Sketch", "all"), ("Settings", "admin")], entry.Lines.Select(l => (l.Area, l.Audience)));
        var german = await service.GetAvailableChangesAsync("de", Ct);
        Assert.Equal("Rechteck zeichnen.", Assert.Single(Assert.Single(german!.Entries).Lines).Text);
    }

    [Fact]
    public async Task The_changes_of_the_prepared_target_are_served_next_to_the_offer_and_no_other_release()
    {
        static string Notes(string line) => "## English\n\n### Sketch\n- ✨ **New:** " + line + "\n";
        var json = "[" + Release("v2026.11.15", Notes("Newer thing."), ("Vitafolio-2026.11.15-full.nupkg", 1_000), ("releases.win.json", 10)) + ","
            + Release("v2026.11.14", Notes("Prepared thing."), ("Vitafolio-2026.11.14-full.nupkg", 1_000), ("releases.win.json", 10)) + ","
            + Release("v2026.11.13", Notes("Other."), ("releases.win.json", 10)) + "]";
        var (service, _, _) = Create(new MemorySchedule(UpdateCheckModes.Startup), json, mode: HostMode.Desktop);

        // No tag, or the offered one: as before
        Assert.Equal("v2026.11.15", (await service.GetChangesAsync("en", null, "v2026.11.14", Ct))!.Tag);
        Assert.Equal("v2026.11.15", (await service.GetChangesAsync("en", "v2026.11.15", null, Ct))!.Tag);

        // The prepared target (what a restart installs) answers with its own notes and says which tag it is for
        var target = await service.GetChangesAsync("en", "v2026.11.14", "v2026.11.14", Ct);
        Assert.Equal("v2026.11.14", target!.Tag);
        Assert.Equal("Prepared thing.", Assert.Single(Assert.Single(target.Entries).Lines).Text);

        // Any other release, an unknown one, and the prepared tag when nothing is prepared: nothing to read
        Assert.Null(await service.GetChangesAsync("en", "v2026.11.13", "v2026.11.14", Ct));
        Assert.Null(await service.GetChangesAsync("en", "v2026.11.14", null, Ct));
        Assert.Null(await service.GetChangesAsync("en", "v2030.1.1", "v2030.1.1", Ct));
    }

    [Fact]
    public async Task Without_an_update_there_are_no_changes_to_read()
    {
        var (service, _, _) = Create(new MemorySchedule(UpdateCheckModes.Startup));
        Assert.Null(await service.GetAvailableChangesAsync("en", Ct));
    }
}

/// <summary>The changelog the program reads is the one of its own channel; a package that does not have it yet falls back to the release file.</summary>
public sealed class ChangelogFileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cv-changelog-" + Guid.NewGuid().ToString("N"));

    public ChangelogFileTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("nightly", "CHANGELOG.nightly.md")]
    [InlineData("alpha", "CHANGELOG.nightly.md")]
    [InlineData("beta", "CHANGELOG.beta.md")]
    [InlineData("release", "CHANGELOG.md")]
    [InlineData("dev", "CHANGELOG.md")]
    public void Each_channel_has_its_own_file(string channel, string file) => Assert.Equal(file, ServerSettings.ChangelogFileName(channel));

    [Fact]
    public void The_file_of_the_channel_wins_and_a_missing_one_falls_back_to_the_release_file()
    {
        File.WriteAllText(Path.Combine(_root, "CHANGELOG.md"), "release");
        Assert.Equal(Path.Combine(_root, "CHANGELOG.md"), ServerSettings.ResolveChangelog(_root, "beta"));

        File.WriteAllText(Path.Combine(_root, "CHANGELOG.beta.md"), "beta");
        Assert.Equal(Path.Combine(_root, "CHANGELOG.beta.md"), ServerSettings.ResolveChangelog(_root, "beta"));
        Assert.Equal(Path.Combine(_root, "CHANGELOG.md"), ServerSettings.ResolveChangelog(_root, "release"));
        Assert.Equal(Path.Combine(_root, "CHANGELOG.md"), ServerSettings.ResolveChangelog(_root, "dev"));
    }

    [Fact]
    public void Without_any_file_the_path_of_the_channel_file_is_returned_for_the_reader_to_find_empty()
    {
        var path = ServerSettings.ResolveChangelog(_root, "nightly");
        Assert.EndsWith("CHANGELOG.nightly.md", path, StringComparison.Ordinal);
        Assert.False(File.Exists(path));
    }
}
