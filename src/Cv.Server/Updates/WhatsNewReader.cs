using Cv.Server.Configuration;

namespace Cv.Server.Updates;

/// <summary>
/// The notes of the running version. <see cref="Lines"/> are already reduced to what the asking person may see: a non-admin session never receives a line
/// for administrators.
/// </summary>
public sealed record WhatsNewDto(
    bool Show,
    string? Version,
    string? Tag,
    string Language,
    string? Summary,
    IReadOnlyList<ChangelogLine> Lines);

/// <summary>The complete history of the channel from the file shipped with the program, newest entry first, for the "Alle Änderungen anzeigen" dialog.</summary>
public sealed record ChangelogHistoryDto(string Language, string Channel, IReadOnlyList<ChangelogEntry> Entries);

/// <summary>
/// The entry of the running version from the customer changelog of the program's channel (<c>CHANGELOG.nightly.md</c>, <c>CHANGELOG.beta.md</c> or
/// <c>CHANGELOG.md</c>) that ships with it. A development build, a version without an entry and a missing file all give "nothing to show"; the
/// shipped file is small, so it is simply read when asked.
/// </summary>
public sealed class WhatsNewReader(AppVersion appVersion, ServerSettings settings, ILogger<WhatsNewReader> logger)
{
    /// <summary>Generous for a changelog; a corrupt or replaced file must not be read into memory without a limit.</summary>
    private const long MaxFileBytes = 4L * 1024 * 1024;

    public VersionInfo Current => appVersion.Current;

    public string CurrentTag => VersionFormat.Tag(Current.Short, Current.BuildId, Current.Channel);

    public bool IsDevelopmentBuild => string.Equals(Current.Channel, "dev", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The notes of the running version for this audience. With <paramref name="show"/> (the window that opens by itself) an entry that has no line
    /// besides the general maintenance lines gives null: nothing opens for it.
    /// </summary>
    public WhatsNewDto? Read(string language, bool show, bool admin)
    {
        if (IsDevelopmentBuild) return null;
        var markdown = ReadFile();
        if (markdown is null) return null;
        var current = Current;
        var entry = ChangelogParser.FindEntry(markdown, language, current.Short, current.BuildId, current.Channel)?.ForAudience(admin);
        if (entry is null) return null;
        if (show && !entry.HasUserContent) return null;
        return new WhatsNewDto(show, current.Version, CurrentTag, language, entry.Summary, entry.Lines);
    }

    /// <summary>The whole history of the channel in the language, reduced to this audience; null when the program has no changelog file.</summary>
    public ChangelogHistoryDto? ReadHistory(string language, bool admin)
    {
        var markdown = ReadFile();
        if (markdown is null) return null;
        // An entry that has nothing left for this audience is left out, as in "What's new"
        var entries = ChangelogParser.ReadAll(markdown, language).Select(e => e.ForAudience(admin)).Where(e => e.Lines.Count > 0 || e.Summary is not null).ToList();
        return new ChangelogHistoryDto(language, settings.Channel, entries);
    }

    private string? ReadFile()
    {
        var path = settings.ChangelogPath;
        if (path is null) return null;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxFileBytes) return null;
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Der Änderungsverlauf {File} kann nicht gelesen werden.", path);
            return null;
        }
    }
}
