using Cv.Server.Backups;
using Cv.Server.Configuration;
using Cv.Server.Documents;
using Cv.Server.Storage;

namespace Cv.Server.Tests;

/// <summary>
/// Strict input patterns end with <c>\z</c>, not <c>$</c>: in .NET "$" also matches in front of a final line feed, so "value\n" would pass
/// as "value". Each pattern accepts its value and refuses the same value with a line feed behind it.
/// </summary>
public sealed class AnchorTests
{
    [Fact]
    public void The_hash_of_a_backup_manifest_entry_has_no_room_for_a_trailing_line_feed()
    {
        var hash = new string('a', 64);

        Assert.Matches(BackupArchive.Sha256Pattern(), hash);
        Assert.DoesNotMatch(BackupArchive.Sha256Pattern(), hash + "\n");
        Assert.DoesNotMatch(BackupArchive.Sha256Pattern(), hash + "\r\n");
    }

    [Fact]
    public void A_backup_file_name_with_a_trailing_line_feed_is_not_one_of_ours()
    {
        const string name = "app-20261104-020000-manual.zip";

        Assert.Equal("manual", BackupService.Parse("/backups/recent/" + name)?.Kind);
        Assert.Null(BackupService.Parse("/backups/recent/" + name + "\n"));
        Assert.Null(BackupService.Parse("/backups/recent/app-20261104-020000-manual.db\n"));
    }

    [Fact]
    public void An_iso_date_with_a_trailing_line_feed_is_not_an_iso_date()
    {
        foreach (var date in new[] { "2018", "2018-01", "1985-09-20" })
        {
            Assert.Matches(DocumentDates.IsoPattern(), date);
            Assert.DoesNotMatch(DocumentDates.IsoPattern(), date + "\n");
        }
    }

    [Fact]
    public void The_counters_of_a_build_id_with_a_trailing_line_feed_are_refused()
    {
        Assert.Matches(VersionFormat.CountersPattern(), "12.34");
        Assert.DoesNotMatch(VersionFormat.CountersPattern(), "12.34\n");
        Assert.Equal("12.34", VersionFormat.Counters("2026.11.7", "2026.11.7.12.34"));
        Assert.Null(VersionFormat.Counters("2026.11.7", "2026.11.7.12.34\n"));
    }

    [Fact]
    public void A_json_resume_day_with_a_trailing_line_feed_is_not_cut_to_its_month()
    {
        Assert.Equal("2020-01", JsonResumeConverter.IsoDayPattern().Match("2020-01-15").Groups[1].Value);
        Assert.Equal("2020-01", JsonResumeConverter.IsoDayPattern().Match("2020-01-15T10:00:00Z").Groups[1].Value);
        Assert.DoesNotMatch(JsonResumeConverter.IsoDayPattern(), "2020-01-15\n");
        Assert.DoesNotMatch(JsonResumeConverter.IsoDayPattern(), "2020-01-15T10:00\n");
    }

    /// <summary>
    /// The reserved-name pattern is a deny pattern: "\z" would let "con\n" past it where "$" caught it. It stays as strict because
    /// <see cref="PathRules.IsSafeRelative"/> rejects every control character before the pattern is asked.
    /// </summary>
    [Theory]
    [InlineData("photos/con")]
    [InlineData("photos/con\n")]
    [InlineData("photos/CON.txt")]
    [InlineData("photos/nul\n")]
    [InlineData("photos/lpt1\r\n")]
    [InlineData("photos/a.png\n")]
    public void A_path_segment_with_a_reserved_name_or_a_line_feed_is_never_safe(string path)
    {
        Assert.False(PathRules.IsSafeRelative(path));
    }

    [Theory]
    [InlineData("photos/cone.png")]
    [InlineData("photos/console")]
    [InlineData("photos/a.png")]
    public void An_ordinary_path_stays_safe(string path)
    {
        Assert.True(PathRules.IsSafeRelative(path));
    }
}
