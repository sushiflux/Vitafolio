using System.Globalization;
using System.Text.RegularExpressions;
using Cv.Server.Configuration;

namespace Cv.Server.Updates;

/// <summary>Who a changelog line is for: everybody, or only the people who administer the installation.</summary>
public static class ChangelogAudience
{
    public const string All = "all";
    public const string Admin = "admin";
}

/// <summary>
/// One line of a release entry. <see cref="Area"/> is the product area it was written under (null for a line without one: the general
/// maintenance lines and the lines of the older entries that are only grouped by category). <see cref="Category"/> is new, changed,
/// fixed, security, removed, deprecated or other. <see cref="Maintenance"/> marks the general maintenance lines ("Several small bugs
/// fixed."): they never open "What's new" on their own. <see cref="Text"/> may contain inline Markdown (**bold**).
/// </summary>
public sealed record ChangelogLine(string? Area, string Category, string Text, string Audience, bool Maintenance);

/// <summary>
/// One entry of a changelog: <see cref="Version"/> is the heading as written without the platform and date (<c>v2026.11.12.13.557 (β)</c>),
/// <see cref="Date"/> the ISO date the commit hook stamped (null for an entry without one), <see cref="Summary"/> the optional intro paragraph.
/// </summary>
public sealed record ChangelogEntry(string Heading, string Version, string? Date, string? Summary, IReadOnlyList<ChangelogLine> Lines)
{
    /// <summary>Administrators see every line, everybody else only the lines for all. The admin lines never leave the server for a non-admin.</summary>
    public ChangelogEntry ForAudience(bool admin) =>
        admin ? this : this with { Lines = Lines.Where(l => l.Audience == ChangelogAudience.All).ToList() };

    /// <summary>At least one line besides the general maintenance lines: only then a "What's new" window opens by itself.</summary>
    public bool HasUserContent => Lines.Any(l => !l.Maintenance);
}

/// <summary>
/// Reads the customer changelog. The file has one block per language (<c>&lt;a name="english"&gt;</c> first, then <c>&lt;a name="deutsch"&gt;</c>) with one
/// <c>## v...</c> entry per version. An entry is an optional intro paragraph, then its lines grouped by product area: <c>### Sketch</c> followed by
/// <c>- ✨ **New:** ...</c>; the general maintenance lines under <c>### General</c> / <c>### Allgemein</c>; the lines for administrators in their own
/// block <c>### 🛠️ For admins</c> / <c>### 🛠️ Für Admins</c> whose areas are bold labels. The older entries are grouped by category instead
/// (<c>### ✨ New</c> with plain bullets) and stay readable. Every heading the commit hook has written so far is understood, so stamped entries stay found:
/// <c>v2026.11.7 (0.11 α)</c>, <c>v2026.11.1 (19.31258 β)</c>, <c>v2026.11.12 (13.557)</c>, <c>v2026.11.12.13.557</c> and <c>v2026.11.12.13.557 (β)</c>,
/// each with an optional date and platform behind a <c> · </c>.
/// </summary>
public static partial class ChangelogParser
{
    public const string Other = "other";

    // Everything after the version: optional five-segment counters, optional parentheses, optional " · date · Platform"
    [GeneratedRegex(@"^##\s+v(\d{4}\.\d{1,2}\.\d+)(?:\.(\d+)\.(\d+))?(?:\s*\(([^)]*)\))?(?:\s*·.*)?\s*\z", RegexOptions.CultureInvariant)]
    private static partial Regex VersionHeading();

    [GeneratedRegex(@"^\s*(\d+)\.(\d+)")]
    private static partial Regex ParenCounters();

    [GeneratedRegex(@"^<a\s+(?:name|id)=""(\w+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Anchor();

    [GeneratedRegex(@"^###\s+(.+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex SectionHeading();

    [GeneratedRegex(@"^[^\p{L}\p{N}]+")]
    private static partial Regex LeadingSymbols();

    [GeneratedRegex(@"^(?<emoji>✨|🔄|🔧|🔒|🗑|⚠)️?\s*", RegexOptions.CultureInvariant)]
    private static partial Regex LineEmoji();

    [GeneratedRegex(@"^\*\*(?<label>[^*]{1,40}?)\*\*\s*:?\s*", RegexOptions.CultureInvariant)]
    private static partial Regex LineLabel();

    [GeneratedRegex(@"^\*\*(?<label>[^*]+?)\*\*\s*:?\s*\z", RegexOptions.CultureInvariant)]
    private static partial Regex BoldOnlyLine();

    [GeneratedRegex(@"^##\s+(English|Deutsch)\s*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NotesLanguageHeading();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}")]
    private static partial Regex IsoDate();

    /// <summary>The entry of this version in the given language ("de" / "en"), or null. Without a matching language block the whole file is searched.</summary>
    public static ChangelogEntry? FindEntry(string markdown, string language, string shortVersion, string? buildId, string? channel)
    {
        var lines = markdown.ReplaceLineEndings("\n").Split('\n');
        var (start, end) = LanguageBlock(lines, language == "en" ? "english" : "deutsch");

        var counters = VersionFormat.Counters(shortVersion, buildId);
        var kind = VersionFormat.Kind(channel);
        var version = shortVersion.TrimStart('v');
        for (var i = start; i < end; i++)
        {
            var heading = lines[i].TrimEnd();
            if (!heading.StartsWith("## v", StringComparison.Ordinal)) continue;
            var match = VersionHeading().Match(heading);
            if (!match.Success) continue;
            if (!string.Equals(match.Groups[1].Value, version, StringComparison.Ordinal)) continue;
            if (HeadingChannel(match) != kind) continue;
            var headingCounters = HeadingCounters(match);
            if (headingCounters is not null && counters is not null && headingCounters != counters) continue;
            return ReadEntry(lines, i, end);
        }
        return null;
    }

    /// <summary>Every entry of the language's block in file order (newest first): the whole history of the channel. Headings that are not stamped (<c>vNEXT</c>) are skipped.</summary>
    public static IReadOnlyList<ChangelogEntry> ReadAll(string markdown, string language)
    {
        var lines = markdown.ReplaceLineEndings("\n").Split('\n');
        var (start, end) = LanguageBlock(lines, language == "en" ? "english" : "deutsch");
        return ReadEntries(lines, start, end);
    }

    /// <summary>
    /// The entries a GitHub release carries in its text: an English and a German part (<c>## English</c>, <c>## Deutsch</c>), each holding the entry of
    /// that version and, as far as they fit, the newest entries of its channel behind their own <c>## v...</c> headings. A part without such headings is
    /// the entry of <paramref name="version"/> itself. A text without the two parts is read as one.
    /// </summary>
    public static IReadOnlyList<ChangelogEntry> ReadReleaseNotes(string? notes, string language, string version)
    {
        if (string.IsNullOrWhiteSpace(notes)) return [];
        var lines = notes.ReplaceLineEndings("\n").Split('\n');
        var wanted = language == "en" ? "english" : "deutsch";
        var start = -1;
        var end = lines.Length;
        var sawParts = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var match = NotesLanguageHeading().Match(lines[i].TrimEnd());
            if (!match.Success) continue;
            sawParts = true;
            if (match.Groups[1].Value.Equals(wanted, StringComparison.OrdinalIgnoreCase)) start = i + 1;
            else if (start >= 0)
            {
                end = i;
                break;
            }
        }
        if (sawParts && start < 0) return [];
        if (!sawParts) start = 0;

        var entries = ReadEntries(lines, start, end);
        if (entries.Count > 0) return entries;
        var (summary, body) = ReadBody(lines, start, end);
        return body.Count == 0 && summary is null ? [] : [new ChangelogEntry($"## {version}", version, null, summary, body)];
    }

    private static List<ChangelogEntry> ReadEntries(string[] lines, int start, int end)
    {
        var entries = new List<ChangelogEntry>();
        for (var i = start; i < end; i++)
        {
            var heading = lines[i].TrimEnd();
            if (!heading.StartsWith("## v", StringComparison.Ordinal) || !VersionHeading().IsMatch(heading)) continue;
            entries.Add(ReadEntry(lines, i, end));
        }
        return entries;
    }

    private static (int Start, int End) LanguageBlock(string[] lines, string anchorName)
    {
        var start = -1;
        var end = lines.Length;
        for (var i = 0; i < lines.Length; i++)
        {
            var match = Anchor().Match(lines[i]);
            if (!match.Success) continue;
            if (string.Equals(match.Groups[1].Value, anchorName, StringComparison.OrdinalIgnoreCase)) start = i + 1;
            else if (start >= 0)
            {
                end = i;
                break;
            }
        }
        return start >= 0 ? (start, end) : (0, lines.Length);
    }

    private static string? HeadingCounters(Match match)
    {
        if (match.Groups[2].Success) return $"{match.Groups[2].Value}.{match.Groups[3].Value}";
        var inParentheses = ParenCounters().Match(match.Groups[4].Value);
        return inParentheses.Success ? $"{inParentheses.Groups[1].Value}.{inParentheses.Groups[2].Value}" : null;
    }

    private static string HeadingChannel(Match match)
    {
        var marks = match.Groups[4].Value;
        if (marks.Contains(VersionFormat.BetaMark, StringComparison.Ordinal)) return "beta";
        if (marks.Contains(VersionFormat.NightlyMark, StringComparison.Ordinal)) return "nightly";
        if (marks.Contains(VersionFormat.DevMark, StringComparison.Ordinal) || marks.Contains("-dev", StringComparison.Ordinal)) return "dev";
        return "release";
    }

    private static ChangelogEntry ReadEntry(string[] lines, int headingLine, int end)
    {
        var heading = lines[headingLine].TrimEnd();
        // "## v2026.11.12.13.557 (β) · 2026-11-27 · Unraid": the version, then the date and the platforms behind the dots
        var parts = heading[3..].Split('·', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var version = parts.Length > 0 ? parts[0] : heading[3..].Trim();
        var date = parts.Skip(1).Where(p => IsoDate().IsMatch(p)).Select(p => p[..10]).FirstOrDefault();
        var (summary, body) = ReadBody(lines, headingLine + 1, end);
        return new ChangelogEntry(heading, version, date, summary, body);
    }

    /// <summary>The text of one entry between its heading and the next heading of the same or a higher level.</summary>
    private static (string? Summary, List<ChangelogLine> Lines) ReadBody(string[] lines, int from, int end)
    {
        var summary = new List<string>();
        var result = new List<ChangelogLine>();
        var paragraph = new List<string>();
        string? area = null;
        string? sectionCategory = null;
        var audience = ChangelogAudience.All;
        var adminBlock = false;
        var general = false;

        void Add(string category, string text) =>
            result.Add(new ChangelogLine(general ? null : area, category, text, audience, general));

        void FlushParagraph()
        {
            if (paragraph.Count == 0) return;
            var text = string.Join(' ', paragraph);
            paragraph.Clear();
            if (result.Count == 0 && area is null && sectionCategory is null && !general && !adminBlock) summary.Add(text);
            else Add(sectionCategory ?? Other, text);
        }

        for (var i = from; i < end; i++)
        {
            var line = lines[i].Trim();
            if (line.StartsWith("## ", StringComparison.Ordinal) || line == "---" || Anchor().IsMatch(line)) break;

            var heading = SectionHeading().Match(line);
            if (heading.Success)
            {
                FlushParagraph();
                var raw = heading.Groups[1].Value.Trim();
                var text = LeadingSymbols().Replace(raw, "").Trim();
                var lower = text.ToLowerInvariant();
                area = null;
                sectionCategory = null;
                general = false;
                adminBlock = IsAdminHeading(raw, lower);
                audience = adminBlock ? ChangelogAudience.Admin : ChangelogAudience.All;
                if (adminBlock) continue;
                if (lower is "general" or "allgemein") general = true;
                else if (HeadingCategory(raw) is { } category) sectionCategory = category;
                else area = text;
                continue;
            }
            if (line.Length == 0)
            {
                FlushParagraph();
                continue;
            }
            if (adminBlock && BoldOnlyLine().Match(line) is { Success: true } label)
            {
                // Inside the administrators' block the areas are bold labels
                FlushParagraph();
                area = label.Groups["label"].Value.Trim().TrimEnd(':').Trim();
                continue;
            }
            if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
            {
                FlushParagraph();
                // A bullet may run over several lines; the following indented lines belong to it
                var text = line[2..].Trim();
                while (i + 1 < end && lines[i + 1].Length > 0 && char.IsWhiteSpace(lines[i + 1][0]) && lines[i + 1].Trim().Length > 0)
                {
                    text += " " + lines[++i].Trim();
                }
                var (category, rest) = SplitLine(text, sectionCategory);
                Add(category, rest);
                continue;
            }
            paragraph.Add(line);
        }
        FlushParagraph();
        return (summary.Count == 0 ? null : string.Join("\n\n", summary), result);
    }

    /// <summary>The category of a line and its text without the category: <c>✨ **New:** text</c>, <c>🔧 text</c>, <c>**Fix:** text</c> or just text (the category of its heading, else other).</summary>
    private static (string Category, string Text) SplitLine(string text, string? fallback)
    {
        string? category = null;
        var rest = text;
        var emoji = LineEmoji().Match(rest);
        if (emoji.Success)
        {
            category = EmojiCategory(emoji.Groups["emoji"].Value);
            rest = rest[emoji.Length..];
        }
        var label = LineLabel().Match(rest);
        if (label.Success && WordCategory(label.Groups["label"].Value.Trim().TrimEnd(':').Trim().ToLowerInvariant()) is { } byWord)
        {
            category ??= byWord;
            rest = rest[label.Length..];
        }
        return (category ?? fallback ?? Other, rest.Trim());
    }

    private static bool IsAdminHeading(string raw, string lower) =>
        raw.Contains("🛠", StringComparison.Ordinal)
        || lower.StartsWith("for admin", StringComparison.Ordinal)
        || lower.StartsWith("für admin", StringComparison.Ordinal);

    /// <summary>
    /// A heading names a category (<c>### ✨ New</c>) only with its emoji. The plain words are deliberately not enough: a product area can be
    /// called "Security" or "Sicherheit" and must stay an area. Every category heading written so far carries its emoji.
    /// </summary>
    private static string? HeadingCategory(string raw)
    {
        var emoji = LineEmoji().Match(raw);
        return emoji.Success ? EmojiCategory(emoji.Groups["emoji"].Value) : null;
    }

    private static string EmojiCategory(string emoji) => emoji switch
    {
        "✨" => "new",
        "🔄" => "changed",
        "🔧" => "fixed",
        "🔒" => "security",
        "🗑" => "removed",
        "⚠" => "deprecated",
        _ => Other,
    };

    private static string? WordCategory(string word) => word switch
    {
        "new" or "neu" => "new",
        "change" or "changed" or "geändert" or "änderung" or "änderungen" => "changed",
        "fix" or "fixed" or "behoben" or "fehlerbehebung" => "fixed",
        "security" or "sicherheit" => "security",
        "removed" or "entfernt" => "removed",
        "deprecated" or "veraltet" => "deprecated",
        _ => null,
    };

    /// <summary>"de" or "en" from what the caller sent; anything else is rejected by the endpoint.</summary>
    public static string NormalizeLanguage(string? language) =>
        (language ?? "de").ToLower(CultureInfo.InvariantCulture) switch { "en" => "en", "de" => "de", _ => "" };
}
