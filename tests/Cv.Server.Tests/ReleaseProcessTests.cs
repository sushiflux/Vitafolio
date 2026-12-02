// Copyright (c) 2026 SushiFlux
using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Cv.Server.Configuration;
using Cv.Server.Updates;

namespace Cv.Server.Tests;

/// <summary>The shell scripts and files of the release process, run for real with stand-in values (nothing is built or published).</summary>
internal static class ReleaseFiles
{
    public static string Root => RepoRoot.Find()!;

    public static string Read(params string[] path) => File.ReadAllText(Path.Combine([Root, .. path])).ReplaceLineEndings("\n");

    public static string? Shell() =>
        new[] { @"C:\Program Files\Git\bin\sh.exe", @"C:\Program Files\Git\usr\bin\sh.exe" }.FirstOrDefault(File.Exists)
        ?? (OperatingSystem.IsWindows() ? null : "/bin/sh");

    public static string Slashes(string path) => path.Replace('\\', '/');

    public sealed record Result(int ExitCode, string Output, string Error)
    {
        public IReadOnlyDictionary<string, string> Values =>
            Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).Where(line => line.Contains('=')).ToDictionary(line => line[..line.IndexOf('=')], line => line[(line.IndexOf('=') + 1)..]);
    }

    public static Result Run(string shell, string workingDirectory, string script, params string[] arguments)
    {
        var info = new ProcessStartInfo(shell)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
        };
        info.ArgumentList.Add(Slashes(Path.Combine(Root, "scripts", script)));
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return Start(info);
    }

    /// <summary>Starts the process and waits for it; standard output and error must be redirected.</summary>
    public static Result Start(ProcessStartInfo info)
    {
        using var process = Process.Start(info)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return new Result(process.ExitCode, output, error.GetAwaiter().GetResult().ReplaceLineEndings("\n"));
    }
}

public sealed class ReleaseMetaTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "cv-release-meta", Guid.NewGuid().ToString("N"));

    private ReleaseFiles.Result Meta(string tag, string versionTxt)
    {
        var shell = ReleaseFiles.Shell();
        Assert.SkipUnless(shell is not null, "no POSIX shell on this machine");
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "version.txt"), versionTxt);
        File.Copy(Path.Combine(ReleaseFiles.Root, "branding.json"), Path.Combine(_folder, "branding.json"), overwrite: true);
        return ReleaseFiles.Run(shell!, _folder, "release-meta.sh", tag, ReleaseFiles.Slashes(_folder));
    }

    private const string Commit = "v2026.11.12\nv2026.11.12.13.557\n";

    private static string Image => "ghcr.io/" + Branding.Repository.ToLowerInvariant();

    [Fact]
    public void A_release_tag_sets_all_three_moving_tags_and_a_public_release()
    {
        var result = Meta("v2026.11.12", Commit);
        Assert.Equal(0, result.ExitCode);
        var values = result.Values;
        Assert.Equal("release", values["channel"]);
        Assert.Equal("false", values["is_prerelease"]);
        Assert.Equal("2026.11.12", values["image_tag"]);
        Assert.Equal("v2026.11.12.13.557", values["display"]);
        Assert.Equal("latest", values["template_tag"]);
        Assert.Equal("CHANGELOG.md", values["changelog"]);
        Assert.Equal($"{Image}:2026.11.12,{Image}:latest,{Image}:beta,{Image}:nightly", values["docker_tags"]);
    }

    [Fact]
    public void A_beta_tag_moves_only_beta()
    {
        var result = Meta("v2026.11.12.13.557-beta", Commit);
        Assert.Equal(0, result.ExitCode);
        var values = result.Values;
        Assert.Equal("beta", values["channel"]);
        Assert.Equal("true", values["is_prerelease"]);
        Assert.Equal("2026.11.12.13.557-beta", values["image_tag"]);
        Assert.Equal("v2026.11.12.13.557 (β)", values["display"]);
        Assert.Equal("beta", values["template_tag"]);
        Assert.Equal("CHANGELOG.beta.md", values["changelog"]);
        Assert.Equal($"{Image}:2026.11.12.13.557-beta,{Image}:beta", values["docker_tags"]);
    }

    [Fact]
    public void A_nightly_tag_moves_only_nightly()
    {
        var result = Meta("v2026.11.12.13.557-nightly", Commit);
        Assert.Equal(0, result.ExitCode);
        var values = result.Values;
        Assert.Equal("nightly", values["channel"]);
        Assert.Equal("true", values["is_prerelease"]);
        Assert.Equal("v2026.11.12.13.557 (α)", values["display"]);
        Assert.Equal("nightly", values["template_tag"]);
        Assert.Equal("CHANGELOG.nightly.md", values["changelog"]);
        Assert.Equal($"{Image}:2026.11.12.13.557-nightly,{Image}:nightly", values["docker_tags"]);
        Assert.DoesNotContain(":latest", values["docker_tags"]);
        Assert.DoesNotContain(":beta", values["docker_tags"]);
    }

    [Fact]
    public void The_title_never_carries_the_platform()
    {
        var shell = ReleaseFiles.Shell();
        Assert.SkipUnless(shell is not null, "no POSIX shell on this machine");
        var workflow = ReleaseFiles.Read(".github", "workflows", "release.yml");
        Assert.Contains("name: ${{ needs.inspect.outputs.display }}", workflow);
        Assert.DoesNotContain("platform_label }}", workflow[workflow.IndexOf("Create the release as a draft", StringComparison.Ordinal)..]);
    }

    [Theory]
    [InlineData("v2026.11.13", Commit)]                      // release tag of another commit
    [InlineData("v2026.11.12.13.558-beta", Commit)]          // right commit, other counters
    [InlineData("v2026.11.12.13.557-beta", "v2026.11.12\n")] // version.txt without the build id: a beta needs the five segments
    [InlineData("v2026.11.11.13.557-nightly", Commit)]
    public void A_tag_that_does_not_belong_to_the_commit_stops_the_run(string tag, string versionTxt)
    {
        var result = Meta(tag, versionTxt);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("does not match the commit", result.Error);
        Assert.Equal(string.Empty, result.Output);
    }

    [Theory]
    [InlineData("v2026.11.12.13.557-dev", "development builds are never tagged")]
    [InlineData("v2026.11.12-rc1", "replaced by betas")]
    [InlineData("v2026.11.12.13.557-alpha", "-nightly")]
    [InlineData("v2026.11.12.13.557", "no valid form")]
    [InlineData("v2026.11.12-beta", "no valid form")]
    [InlineData("release-1", "no valid form")]
    public void A_tag_with_no_channel_of_ours_is_refused(string tag, string reason)
    {
        var result = Meta(tag, Commit);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains(reason, result.Error);
    }

    [Fact]
    public void The_image_name_follows_branding_json()
    {
        var result = Meta("v2026.11.12", Commit);
        Assert.Equal(Branding.Repository, result.Values["repository"]);
        Assert.Equal(Image, result.Values["image"]);
        Assert.Equal(Branding.ProductName, result.Values["product"]);
        Assert.Equal(Branding.Company, result.Values["company"]);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }
}

public sealed class ReleaseNotesTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "cv-release-notes", Guid.NewGuid().ToString("N"));

    private const string Changelog = """
        # Changelog

        **[English](#english) · [Deutsch](#deutsch)**

        ---

        <a name="english"></a>
        ## English

        ## v2026.11.20.5.100 (β) · Unraid

        Beta intro EN.

        ### ✨ New

        - Beta feature EN

        ## v2026.11.19.4.50 (α)

        ### 🔧 Fix

        - Nightly fix EN

        ## v2026.11.18.3.20

        Release intro EN.

        ### ✨ New

        - Release feature EN

        ## v2026.11.12 (13.557)

        Older release form EN.

        ## v2026.11.7 (0.11 α)

        Old nightly form EN.

        ## v2026.11.1 (19.31258 β)

        Old beta form EN.

        ---

        <a name="deutsch"></a>
        ## Deutsch

        ## v2026.11.20.5.100 (β) · Unraid

        Beta Einleitung DE.

        ### ✨ Neu

        - Beta Funktion DE

        ## v2026.11.19.4.50 (α)

        - Nightly Fehler DE

        ## v2026.11.18.3.20

        Release Einleitung DE.

        ## v2026.11.12 (13.557)

        Aeltere Release-Form DE.

        ## v2026.11.7 (0.11 α)

        Alte Nightly-Form DE.

        ## v2026.11.1 (19.31258 β)

        Alte Beta-Form DE.
        """;

    private ReleaseFiles.Result Notes(string tag, string text = Changelog)
    {
        var shell = ReleaseFiles.Shell();
        Assert.SkipUnless(shell is not null, "no POSIX shell on this machine");
        Directory.CreateDirectory(_folder);
        var file = Path.Combine(_folder, "CHANGELOG.md");
        File.WriteAllText(file, text.ReplaceLineEndings("\n"));
        return ReleaseFiles.Run(shell!, _folder, "release-notes.sh", tag, ReleaseFiles.Slashes(file));
    }

    [Fact]
    public void A_beta_gets_its_own_entry_first_and_only_entries_of_its_own_channel_behind_it()
    {
        var result = Notes("v2026.11.20.5.100-beta");
        Assert.Equal(0, result.ExitCode);
        // The older beta entry of the fixture follows, so every entry stands behind its heading, the own one first
        Assert.StartsWith("## English\n\n## v2026.11.20.5.100 (β) · Unraid\n\nBeta intro EN.", result.Output);
        Assert.Contains("- Beta feature EN", result.Output);
        Assert.Contains("\n## Deutsch\n\n## v2026.11.20.5.100 (β) · Unraid\n\nBeta Einleitung DE.", result.Output);
        Assert.Contains("- Beta Funktion DE", result.Output);
        Assert.Contains("## v2026.11.1 (19.31258 β)\n\nOld beta form EN.", result.Output);
        Assert.Contains("## v2026.11.1 (19.31258 β)\n\nAlte Beta-Form DE.", result.Output);
        // Nightly and release entries are other channels
        Assert.DoesNotContain("Nightly", result.Output);
        Assert.DoesNotContain("Release", result.Output);
        Assert.DoesNotContain("---", result.Output);
    }

    private static string Block(string anchor, string language, params (string Heading, string Line)[] entries) =>
        $"<a name=\"{anchor}\"></a>\n## {language}\n\n" + string.Concat(entries.Select(e => $"{e.Heading}\n\n### Area\n- ✨ **New:** {e.Line}\n\n")) + "---\n\n";

    private static string Beta(int day) => $"## v2026.11.{day}.1.{day} (β) · 2026-11-{day:00}";

    private static string Channel(params int[] days) =>
        "# Changelog\n\n"
        + Block("english", "English", days.Select(d => (Beta(d), $"EN {d}")).ToArray())
        + Block("deutsch", "Deutsch", days.Select(d => (Beta(d), $"DE {d}")).ToArray());

    [Fact]
    public void The_next_entries_of_the_channel_follow_the_own_one_and_the_app_parser_reads_them_as_several_entries()
    {
        var result = Notes("v2026.11.20.1.20-beta", Channel(20, 19, 18));

        Assert.Equal(0, result.ExitCode);
        var output = result.Output.ReplaceLineEndings("\n");
        Assert.StartsWith("## English\n\n## v2026.11.20.1.20 (β) · 2026-11-20\n\n", output);
        // Newest first, in both languages
        Assert.True(output.IndexOf("EN 20", StringComparison.Ordinal) < output.IndexOf("EN 19", StringComparison.Ordinal));
        Assert.True(output.IndexOf("EN 19", StringComparison.Ordinal) < output.IndexOf("EN 18", StringComparison.Ordinal));
        Assert.True(output.IndexOf("## Deutsch", StringComparison.Ordinal) < output.IndexOf("DE 20", StringComparison.Ordinal));
        Assert.True(output.IndexOf("DE 20", StringComparison.Ordinal) < output.IndexOf("DE 18", StringComparison.Ordinal));
        Assert.DoesNotContain("DE 20", output[..output.IndexOf("## Deutsch", StringComparison.Ordinal)]);

        foreach (var (language, prefix) in new[] { ("en", "EN"), ("de", "DE") })
        {
            var entries = ChangelogParser.ReadReleaseNotes(output, language, "v2026.11.20.1.20 (β)");
            Assert.Equal(["v2026.11.20.1.20 (β)", "v2026.11.19.1.19 (β)", "v2026.11.18.1.18 (β)"], entries.Select(e => e.Version));
            Assert.Equal(["2026-11-20", "2026-11-19", "2026-11-18"], entries.Select(e => e.Date));
            Assert.Equal([$"{prefix} 20", $"{prefix} 19", $"{prefix} 18"], entries.Select(e => Assert.Single(e.Lines).Text));
        }
    }

    [Fact]
    public void Only_entries_behind_the_own_one_follow_and_the_neutral_text_stays_when_there_is_no_own_entry()
    {
        var result = Notes("v2026.11.19.1.19-beta", Channel(20, 19, 18));
        Assert.Equal(0, result.ExitCode);
        Assert.StartsWith("## English\n\n## v2026.11.19.1.19 (β) · 2026-11-19\n\n", result.Output);
        Assert.DoesNotContain("EN 20", result.Output);
        Assert.Contains("EN 18", result.Output);

        // The oldest entry has nothing behind it: the bare entry without a heading
        var oldest = Notes("v2026.11.18.1.18-beta", Channel(20, 19, 18));
        Assert.Equal("## English\n\n### Area\n- ✨ **New:** EN 18\n\n## Deutsch\n\n### Area\n- ✨ **New:** DE 18\n", oldest.Output.ReplaceLineEndings("\n"));

        var none = Notes("v2026.11.99.1.99-beta", Channel(20, 19, 18));
        Assert.Equal(NeutralText, none.Output.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void At_most_ten_older_entries_follow_and_the_text_stays_well_below_the_limit_of_a_release()
    {
        var days = Enumerable.Range(1, 25).Reverse().ToArray();
        var result = Notes("v2026.11.25.1.25-beta", Channel(days));
        Assert.Equal(0, result.ExitCode);
        var english = ChangelogParser.ReadReleaseNotes(result.Output, "en", "x");
        Assert.Equal(11, english.Count);
        Assert.Equal("v2026.11.15.1.15 (β)", english[^1].Version);

        // Very long entries: the older ones stop at the size limit of a language part, the own entry is always complete
        var big = new string('x', 9000);
        var heavy = "# Changelog\n\n"
            + Block("english", "English", Enumerable.Range(1, 10).Reverse().Select(d => (Beta(d), big + d)).ToArray())
            + Block("deutsch", "Deutsch", Enumerable.Range(1, 10).Reverse().Select(d => (Beta(d), big + d)).ToArray());
        var limited = Notes("v2026.11.10.1.10-beta", heavy);
        Assert.Equal(0, limited.ExitCode);
        Assert.True(limited.Output.Length < 100_000, limited.Output.Length.ToString());
        var entries = ChangelogParser.ReadReleaseNotes(limited.Output, "en", "x");
        Assert.InRange(entries.Count, 2, 6);
        Assert.Equal("v2026.11.10.1.10 (β)", entries[0].Version);
        // A run of the newest entries: nothing is skipped to fit a smaller one in
        Assert.Equal(Enumerable.Range(0, entries.Count).Select(i => $"v2026.11.{10 - i}.1.{10 - i} (β)"), entries.Select(e => e.Version));
    }

    [Fact]
    public void A_release_gets_the_release_entry_not_the_beta_or_nightly_of_other_commits()
    {
        var result = Notes("v2026.11.18");
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Release intro EN.", result.Output);
        Assert.Contains("Release Einleitung DE.", result.Output);
        Assert.DoesNotContain("Beta", result.Output);
    }

    [Theory]
    [InlineData("v2026.11.19.4.50-nightly", "Nightly fix EN", "Nightly Fehler DE")]
    [InlineData("v2026.11.12", "Older release form EN.", "Aeltere Release-Form DE.")]
    [InlineData("v2026.11.7.0.11-nightly", "Old nightly form EN.", "Alte Nightly-Form DE.")]
    [InlineData("v2026.11.1.19.31258-beta", "Old beta form EN.", "Alte Beta-Form DE.")]
    public void The_headings_of_older_forms_are_found_too(string tag, string english, string german)
    {
        var result = Notes(tag);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains(english, result.Output);
        Assert.Contains(german, result.Output);
    }

    private const string NeutralText = "## English\n\nNo user-visible changes.\n\n## Deutsch\n\nKeine sichtbaren Änderungen.\n";

    [Theory]
    [InlineData("v2026.11.20.5.100-nightly")]   // the entry is a beta
    [InlineData("v2026.11.20.5.100")]           // ... not a release
    [InlineData("v2026.11.20.5.101-beta")]      // other counters
    [InlineData("v2026.11.99")]                 // no entry at all
    [InlineData("v2026.11.7")]                  // only a nightly entry of that version exists
    public void A_build_without_an_entry_gets_the_neutral_text_instead_of_stopping_the_run(string tag)
    {
        var result = Notes(tag);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(NeutralText, result.Output.ReplaceLineEndings("\n"));
        Assert.Equal(string.Empty, result.Error);
    }

    [Fact]
    public void An_entry_that_holds_only_maintenance_lines_is_the_release_text_as_it_is()
    {
        const string text = """
            # Changelog

            **[English](#english) · [Deutsch](#deutsch)**

            ---

            <a name="english"></a>
            ## English

            ## v2026.11.21.6.40 (α)

            ### General

            - 🔄 Technical foundation updated.
            - 🔒 Security updates of the components used.

            ---

            <a name="deutsch"></a>
            ## Deutsch

            ## v2026.11.21.6.40 (α)

            ### Allgemein

            - 🔄 Technische Grundlage aktualisiert.
            - 🔒 Sicherheitsupdates der verwendeten Komponenten.
            """;

        var result = Notes("v2026.11.21.6.40-nightly", text);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("## English\n\n### General\n\n- 🔄 Technical foundation updated.\n- 🔒 Security updates of the components used.\n\n"
            + "## Deutsch\n\n### Allgemein\n\n- 🔄 Technische Grundlage aktualisiert.\n- 🔒 Sicherheitsupdates der verwendeten Komponenten.\n", result.Output.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void A_changelog_with_both_language_blocks_but_no_entry_at_all_gives_the_neutral_text()
    {
        var result = Notes("v2026.11.21.6.40-beta", "# Changelog\n\n<a name=\"english\"></a>\n## English\n\n---\n\n<a name=\"deutsch\"></a>\n## Deutsch\n");
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(NeutralText, result.Output.ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData("v2026.11.22.7.10-nightly", "CHANGELOG.nightly.md", "Nightly news EN", "Nightly news DE")]
    [InlineData("v2026.11.22.7.10-beta", "CHANGELOG.beta.md", "Beta news EN", "Beta news DE")]
    [InlineData("v2026.11.22", "CHANGELOG.md", "Release news EN", "Release news DE")]
    public void Without_a_file_argument_the_script_reads_the_changelog_of_the_tags_channel(string tag, string file, string english, string german)
    {
        var shell = ReleaseFiles.Shell();
        Assert.SkipUnless(shell is not null, "no POSIX shell on this machine");
        Directory.CreateDirectory(_folder);
        // Three files, each with an entry for its own channel only: a script that read the wrong file would find nothing and give the neutral text
        foreach (var (name, heading, en, de) in new[]
        {
            ("CHANGELOG.nightly.md", "## v2026.11.22.7.10 (α)", "Nightly news EN", "Nightly news DE"),
            ("CHANGELOG.beta.md", "## v2026.11.22.7.10 (β)", "Beta news EN", "Beta news DE"),
            ("CHANGELOG.md", "## v2026.11.22", "Release news EN", "Release news DE"),
        })
        {
            File.WriteAllText(Path.Combine(_folder, name),
                $"# Changelog\n\n<a name=\"english\"></a>\n## English\n\n{heading}\n\n{en}\n\n---\n\n<a name=\"deutsch\"></a>\n## Deutsch\n\n{heading}\n\n{de}\n");
        }

        var result = ReleaseFiles.Run(shell!, _folder, "release-notes.sh", tag);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal($"## English\n\n{english}\n\n## Deutsch\n\n{german}\n", result.Output.ReplaceLineEndings("\n"));
        // The name the release workflow's facts report is the same file
        Directory.CreateDirectory(Path.Combine(_folder, "meta"));
        File.WriteAllText(Path.Combine(_folder, "meta", "version.txt"), "v2026.11.22\nv2026.11.22.7.10\n");
        File.Copy(Path.Combine(ReleaseFiles.Root, "branding.json"), Path.Combine(_folder, "meta", "branding.json"), overwrite: true);
        var meta = ReleaseFiles.Run(shell!, _folder, "release-meta.sh", tag, ReleaseFiles.Slashes(Path.Combine(_folder, "meta")));
        Assert.True(meta.ExitCode == 0, meta.Error);
        Assert.Equal(file, meta.Values["changelog"]);
    }

    [Fact]
    public void The_customer_changelogs_of_all_channels_exist_and_a_build_without_news_gets_the_neutral_text()
    {
        var shell = ReleaseFiles.Shell();
        Assert.SkipUnless(shell is not null, "no POSIX shell on this machine");
        foreach (var file in new[] { "CHANGELOG.md", "CHANGELOG.beta.md", "CHANGELOG.nightly.md" })
        {
            var text = ReleaseFiles.Read(file);
            Assert.Contains("**[English](#english) · [Deutsch](#deutsch)**", text);
            Assert.Contains("<a name=\"english\"></a>", text);
            Assert.Contains("<a name=\"deutsch\"></a>", text);
        }
        // The new channel files hold no stamped entry yet: a tag of a version nobody wrote an entry for reads them without failing
        foreach (var tag in new[] { "v2026.11.99.1.1-nightly", "v2026.11.99.1.1-beta" })
        {
            var result = ReleaseFiles.Run(shell!, ReleaseFiles.Root, "release-notes.sh", tag);
            Assert.True(result.ExitCode == 0, result.Error);
            Assert.Equal(NeutralText, result.Output.ReplaceLineEndings("\n"));
        }
    }

    [Fact]
    public void An_entry_missing_in_one_language_stops_the_run()
    {
        var text = Changelog.ReplaceLineEndings("\n");
        var germanRelease = "## v2026.11.18.3.20\n\nRelease Einleitung DE.\n\n";
        Assert.Contains(germanRelease, text);

        var result = Notes("v2026.11.18", text.Replace(germanRelease, string.Empty, StringComparison.Ordinal));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("no German entry", result.Error);
    }

    [Fact]
    public void A_changelog_without_language_blocks_is_refused()
    {
        var result = Notes("v2026.11.18", "# Changelog\n\n## v2026.11.18.3.20\n\n- x\n");
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("one block per language", result.Error);
    }

    [Fact]
    public void Windows_line_endings_make_no_difference()
    {
        var shell = ReleaseFiles.Shell();
        Assert.SkipUnless(shell is not null, "no POSIX shell on this machine");
        var lf = Notes("v2026.11.20.5.100-beta").Output;
        Directory.CreateDirectory(_folder);
        var file = Path.Combine(_folder, "CHANGELOG-crlf.md");
        File.WriteAllText(file, Changelog.ReplaceLineEndings("\r\n"));
        var crlf = ReleaseFiles.Run(shell!, _folder, "release-notes.sh", "v2026.11.20.5.100-beta", ReleaseFiles.Slashes(file));
        Assert.Equal(0, crlf.ExitCode);
        Assert.Equal(lf, crlf.Output);
        Assert.DoesNotContain("\r", crlf.Output);
    }

    [Theory]
    [InlineData("v2026.11.20.5.100-beta", "v2026.11.20", "v2026.11.20.5.100", "beta", true)]
    [InlineData("v2026.11.20.5.100-nightly", "v2026.11.20", "v2026.11.20.5.100", "nightly", false)]
    [InlineData("v2026.11.20.5.100", "v2026.11.20", "v2026.11.20.5.100", "release", false)]
    [InlineData("v2026.11.18", "v2026.11.18", "v2026.11.18.3.20", "release", true)]
    [InlineData("v2026.11.19.4.50-nightly", "v2026.11.19", "v2026.11.19.4.50", "nightly", true)]
    [InlineData("v2026.11.12", "v2026.11.12", "v2026.11.12.13.557", "release", true)]
    [InlineData("v2026.11.7.0.11-nightly", "v2026.11.7", "v2026.11.7.0.11", "nightly", true)]
    [InlineData("v2026.11.1.19.31258-beta", "v2026.11.1", "v2026.11.1.19.31258", "beta", true)]
    [InlineData("v2026.11.7", "v2026.11.7", "v2026.11.7.0.11", "release", false)]
    public void The_script_and_the_apps_changelog_parser_agree_on_what_belongs_to_a_version(string tag, string shortVersion, string buildId, string channel, bool found)
    {
        var script = !Notes(tag).Output.Contains("No user-visible changes.", StringComparison.Ordinal);
        var parsed = ChangelogParser.FindEntry(Changelog, "en", shortVersion, buildId, channel) is not null;
        Assert.Equal(found, parsed);
        Assert.Equal(parsed, script);
    }

    [Fact]
    public void The_real_changelog_is_understood()
    {
        var shell = ReleaseFiles.Shell();
        Assert.SkipUnless(shell is not null, "no POSIX shell on this machine");
        var real = Path.Combine(ReleaseFiles.Root, "CHANGELOG.md");
        foreach (var tag in new[] { "v2026.11.7.0.11-nightly", "v2026.11.1.19.31258-beta" })
        {
            var result = ReleaseFiles.Run(shell!, ReleaseFiles.Root, "release-notes.sh", tag, ReleaseFiles.Slashes(real));
            Assert.True(result.ExitCode == 0, result.Error);
            Assert.Contains("## English", result.Output);
            Assert.Contains("## Deutsch", result.Output);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }
}

public sealed class ReleasePlatformTests : IDisposable
{
    private readonly string _repo = Path.Combine(Path.GetTempPath(), "cv-release-platform", Guid.NewGuid().ToString("N"));

    private static bool Git(string workingDirectory, params string[] arguments)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = workingDirectory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in new[] { "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", "-c", "tag.gpgsign=false" }.Concat(arguments)) info.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(info)!;
            process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private ReleaseFiles.Result Platform(string? tagMessage, string tag = "v2026.11.12.13.557-beta", bool lightweight = false, string commitMessage = "Commit")
    {
        var shell = ReleaseFiles.Shell();
        Assert.SkipUnless(shell is not null, "no POSIX shell on this machine");
        Directory.CreateDirectory(_repo);
        Assert.SkipUnless(Git(_repo, "init", "-q"), "git is not available");
        File.WriteAllText(Path.Combine(_repo, "a.txt"), "a");
        Assert.True(Git(_repo, "add", "a.txt"));
        Assert.True(Git(_repo, "commit", "-q", "-m", commitMessage));
        if (lightweight) Assert.True(Git(_repo, "tag", tag));
        else if (tagMessage is null) Assert.True(Git(_repo, "tag", "-a", tag, "-m", "Beta"));
        else Assert.True(Git(_repo, "tag", "-a", tag, "-m", "Beta", "-m", tagMessage));
        return ReleaseFiles.Run(shell!, _repo, "release-platform.sh", tag, ReleaseFiles.Slashes(_repo));
    }

    [Theory]
    [InlineData("platform: unraid", "true", "false", "Unraid")]
    [InlineData("platform: docker", "true", "false", "Docker")]
    [InlineData("platform: docker, windows-desktop", "true", "true", "Docker, Windows Desktop")]
    [InlineData("platform: windows-desktop", "false", "true", "Windows Desktop")]
    [InlineData("platform: unraid, windows-desktop", "true", "true", "Unraid, Windows Desktop")]
    [InlineData("platform: Unraid,Windows-Desktop", "true", "true", "Unraid, Windows Desktop")]
    [InlineData("platform: all", "true", "true", "All")]
    public void The_platform_line_of_the_annotated_tag_selects_the_targets(string line, string unraid, string windows, string label)
    {
        var result = Platform(line);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(unraid, result.Values["builds_unraid"]);
        Assert.Equal(windows, result.Values["builds_windows"]);
        Assert.Equal(label, result.Values["label"]);
    }

    [Fact]
    public void No_platform_line_means_all_targets()
    {
        var result = Platform(null);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("true", result.Values["builds_unraid"]);
        Assert.Equal("true", result.Values["builds_windows"]);
    }

    [Fact]
    public void A_lightweight_tag_has_no_message_of_its_own_so_the_commit_message_is_not_read()
    {
        var result = Platform(null, lightweight: true, commitMessage: "Fix\n\nplatform: unraid");
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("true", result.Values["builds_windows"]);
    }

    [Theory]
    [InlineData("platform: android")]
    [InlineData("platform: unraid, windows-server")]
    public void A_typo_stops_the_run_instead_of_building_nothing(string line)
    {
        var result = Platform(line);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("unknown platform", result.Error);
    }

    public void Dispose()
    {
        if (!Directory.Exists(_repo)) return;
        // Git marks object files read-only
        foreach (var file in Directory.EnumerateFiles(_repo, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_repo, recursive: true);
    }
}

public sealed class UnraidTemplateTests
{
    private static string Render(string tag)
    {
        var shell = ReleaseFiles.Shell();
        Assert.SkipUnless(shell is not null, "no POSIX shell on this machine");
        var result = ReleaseFiles.Run(shell!, ReleaseFiles.Root, "render-unraid-template.sh", tag, ReleaseFiles.Slashes(ReleaseFiles.Root));
        Assert.True(result.ExitCode == 0, result.Error);
        return result.Output;
    }

    [Fact]
    public void The_tracked_feed_file_is_the_rendered_template_for_latest()
    {
        Assert.Equal(Render("latest").TrimEnd('\n'), ReleaseFiles.Read("unraid", "vitafolio.xml").TrimEnd('\n'));
    }

    [Theory]
    [InlineData("latest")]
    [InlineData("beta")]
    [InlineData("nightly")]
    public void Each_rendered_template_is_valid_xml_that_starts_on_its_own_tag(string tag)
    {
        var text = Render(tag);
        var xml = XDocument.Parse(text);
        Assert.Equal($"ghcr.io/{Branding.Repository.ToLowerInvariant()}:{tag}", xml.Root!.Element("Repository")!.Value);
        Assert.DoesNotMatch(new Regex("__[A-Z_]+__"), text);
        Assert.Equal(["beta", "nightly"], xml.Root.Elements("Branch").Select(b => b.Element("Tag")!.Value).ToArray());
    }

    [Fact]
    public void Latest_beta_and_nightly_are_explained_in_both_languages()
    {
        var root = XDocument.Parse(Render("latest")).Root!;
        Assert.Contains("Full releases only", root.Element("DefaultTagDescription")!.Value);
        Assert.Contains("Nur Voll-Releases", root.Element("DefaultTagDescription")!.Value);
        var branches = root.Elements("Branch").ToDictionary(b => b.Element("Tag")!.Value, b => b.Element("TagDescription")!.Value);
        Assert.Contains("Beta builds", branches["beta"]);
        Assert.Contains("full releases", branches["beta"]);
        Assert.Contains("Beta-Versionen", branches["beta"]);
        Assert.Contains("Voll-Releases", branches["beta"]);
        Assert.Contains("Nightly builds", branches["nightly"]);
        Assert.Contains("Betas are skipped", branches["nightly"]);
        Assert.Contains("Betas werden übersprungen", branches["nightly"]);
    }

    [Fact]
    public void The_texts_are_english_first_then_german_without_technical_numbers()
    {
        var root = XDocument.Parse(Render("latest")).Root!;
        foreach (var name in new[] { "Overview", "Requires" })
        {
            var text = root.Element(name)!.Value;
            Assert.StartsWith("English:", text);
            Assert.True(text.IndexOf("English:", StringComparison.Ordinal) < text.IndexOf("Deutsch:", StringComparison.Ordinal), name);
            Assert.DoesNotMatch(new Regex(@"\d+\s?(ms|MB|GB|%)"), text);
        }
        // What the app does today: blocks of the CV, cover letters, attachments, PDF and Word, tracker, optional AI, accounts, backups
        var overview = root.Element("Overview")!.Value;
        foreach (var word in new[] { "cover letters", "attachments", "Word", "tracker", "AI help", "Backups", "Anschreiben", "Anlagen", "Tracker", "KI-Hilfe", "Sicherungen" })
        {
            Assert.Contains(word, overview);
        }
        Assert.StartsWith("https://github.com/", root.Element("ReadMe")!.Value);
    }

    [Fact]
    public void The_icon_is_a_png_of_this_repository_that_exists_and_is_big_enough()
    {
        // Unraid's Docker manager stores the downloaded icon under the name of a PNG file whatever it is, so a SVG there shows no icon at all.
        // The tracked feed file is what Community Applications and the Docker tab read.
        var icon = XDocument.Parse(ReleaseFiles.Read("unraid", "vitafolio.xml")).Root!.Element("Icon")!.Value;
        var prefix = $"https://raw.githubusercontent.com/{Branding.Repository}/master/";
        Assert.StartsWith(prefix, icon, StringComparison.Ordinal);
        Assert.EndsWith(".png", icon, StringComparison.Ordinal);

        var relative = icon[prefix.Length..];
        Assert.DoesNotContain("..", relative, StringComparison.Ordinal);
        var file = Path.Combine(ReleaseFiles.Root, relative.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(file), $"the icon file {relative} is not in the repository");

        // PNG signature (8 bytes), then the IHDR chunk: length (4), "IHDR" (4), width (4), height (4), all numbers big-endian
        var bytes = File.ReadAllBytes(file);
        byte[] signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        Assert.True(bytes.Length >= 24, "the icon file is too short to be a PNG");
        Assert.True(bytes.AsSpan(0, 8).SequenceEqual(signature), "the icon file does not start with the PNG signature (is it a renamed SVG?)");
        Assert.Equal("IHDR", Encoding.ASCII.GetString(bytes, 12, 4));
        var width = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16, 4));
        var height = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20, 4));
        Assert.True(width >= 256 && height >= 256, $"the icon is {width} x {height} px, at least 256 x 256 is needed");
    }

    [Fact]
    public void The_container_is_hardened_and_given_time_to_make_its_backup()
    {
        var extra = XDocument.Parse(Render("latest")).Root!.Element("ExtraParams")!.Value;
        foreach (var flag in new[] { "--cap-drop ALL", "--cap-add CHOWN", "--cap-add DAC_OVERRIDE", "--cap-add FOWNER", "--cap-add SETUID", "--cap-add SETGID", "--security-opt no-new-privileges:true", "--read-only", "--tmpfs /tmp:rw,noexec,nosuid,size=64m", "--restart=unless-stopped", "--memory=2g", "--memory-swap=2g" })
        {
            Assert.Contains(flag, extra);
        }
        // The app finishes its backup within its 30 seconds shutdown limit; Docker's default of 10 seconds would kill it first
        Assert.Contains("--stop-timeout 40", extra);
        var compose = ReleaseFiles.Read("docker-compose.yml");
        Assert.Contains("stop_grace_period: 40s", compose);
        // A memory limit as a safety net, the same in Compose and the template: one runaway render must not take the host down
        Assert.Matches(@"(?m)^    mem_limit: 2g$", compose);
        Assert.Matches(@"(?m)^    memswap_limit: 2g$", compose);
        Assert.Contains("--memory=2g --memory-swap=2g", compose);
        Assert.True(ServerApp.ShutdownTimeout < TimeSpan.FromSeconds(40));
    }

    [Fact]
    public void Every_variable_of_the_template_is_one_the_server_or_the_entrypoint_reads()
    {
        var root = XDocument.Parse(Render("latest")).Root!;
        var server = ReleaseFiles.Read("src", "Cv.Server", "Configuration", "ServerSettings.cs") + ReleaseFiles.Read("deploy", "docker-entrypoint.sh");
        var configs = root.Elements("Config").ToList();
        var variables = configs.Where(c => c.Attribute("Type")!.Value == "Variable").Select(c => c.Attribute("Target")!.Value).ToList();
        Assert.Equal(["BACKUP_DIR", "PUID", "PGID", "TZ", "ALLOWED_HOSTS", "TRUSTED_PROXIES"], variables);
        foreach (var name in variables.Where(v => v != "TZ")) Assert.Contains(name, server);
        // TZ is read by the .NET runtime itself and the image installs the time zone database (Dockerfile)
        Assert.Contains("zoneinfo", ReleaseFiles.Read("Dockerfile"));

        var port = configs.Single(c => c.Attribute("Type")!.Value == "Port");
        Assert.Equal("8080", port.Attribute("Target")!.Value);
        var paths = configs.Where(c => c.Attribute("Type")!.Value == "Path").ToList();
        Assert.Equal(2, paths.Count);
        var data = paths.Single(c => c.Attribute("Target")!.Value == "/data");
        // SQLite on the FUSE path /mnt/user can corrupt: the default is a cache or pool path
        Assert.StartsWith("/mnt/cache/", data.Attribute("Default")!.Value);
        // The backups get a folder of their own like in the Compose file (BACKUP_PATH:/backups with BACKUP_DIR=/backups). The mapping may be emptied;
        // the entrypoint then keeps the backups in the data folder instead of failing on the read-only root file system
        var backups = paths.Single(c => c.Attribute("Target")!.Value == "/backups");
        Assert.Equal("false", backups.Attribute("Required")!.Value);
        Assert.Equal("rw", backups.Attribute("Mode")!.Value);
        Assert.False(backups.Attribute("Default")!.Value.StartsWith(data.Attribute("Default")!.Value, StringComparison.Ordinal), "the backups must not lie inside the data folder");
        Assert.Equal("/backups", configs.Single(c => c.Attribute("Target")!.Value == "BACKUP_DIR").Value);
        var compose = ReleaseFiles.Read("docker-compose.yml");
        Assert.Contains("BACKUP_DIR: /backups", compose);
        Assert.Contains(":/backups", compose);
        Assert.Contains("backups", root.Element("Overview")!.Value, StringComparison.OrdinalIgnoreCase);
        // The most likely stumbling block: opening the app by a server name instead of an IP address is refused unless the name is allowed
        Assert.Contains("Allowed host names", root.Element("Requires")!.Value);
        Assert.Equal("ALLOWED_HOSTS", configs.Single(c => c.Attribute("Name")!.Value == "Allowed host names").Attribute("Target")!.Value);
    }
}

public sealed class ReleaseWorkflowTests
{
    private static readonly Regex Uses = new(@"^\s*(?:-\s+)?uses:\s*(?<action>\S+)", RegexOptions.Multiline);

    [Theory]
    [InlineData("release.yml")]
    [InlineData("ci.yml")]
    public void Every_action_is_pinned_to_a_commit(string file)
    {
        var text = ReleaseFiles.Read(".github", "workflows", file);
        var uses = Uses.Matches(text).Select(m => m.Groups["action"].Value).ToList();
        Assert.NotEmpty(uses);
        // A reusable workflow of this repository is referenced by path (it is versioned with the caller); every other action is pinned
        foreach (var action in uses.Where(a => !a.StartsWith("./.github/workflows/", StringComparison.Ordinal)))
            Assert.Matches(@"^[\w.-]+/[\w./-]+@[0-9a-f]{40}$", action);
    }

    /// <summary>Every workflow file of the repository (a new one is covered without touching the tests).</summary>
    private static List<string> WorkflowFiles() =>
        Directory.GetFiles(Path.Combine(ReleaseFiles.Root, ".github", "workflows"))
            .Where(f => f.EndsWith(".yml", StringComparison.Ordinal) || f.EndsWith(".yaml", StringComparison.Ordinal))
            .Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToList();

    /// <summary>The steps of all jobs of a workflow, split at every list item on the step level (named or not).</summary>
    private static List<string> Steps(string workflow) =>
        Regex.Split(workflow, @"\n(?=      - )").Skip(1).Select(s => s.TrimStart('\n')).ToList();

    /// <summary>The entries of a mapping of a step ("env:" or "with:"), only those directly under that key.</summary>
    private static Dictionary<string, string> StepMap(string step, string key)
    {
        var block = Regex.Match(step, $@"(?m)^        {key}:[ \t]*\n(?<body>(?:          [^\n]*(?:\n|$))+)");
        if (!block.Success) return new Dictionary<string, string>(StringComparer.Ordinal);
        return Regex.Matches(block.Groups["body"].Value, @"(?m)^          (?<k>[A-Za-z_][\w-]*):[ \t]*(?<v>[^\n]*?)[ \t]*$")
            .ToDictionary(m => m.Groups["k"].Value, m => m.Groups["v"].Value.Trim('"', '\''), StringComparer.Ordinal);
    }

    [Fact]
    public void No_image_build_lets_the_github_event_out()
    {
        // The GitHub event of the run (with the pusher's e-mail address) leaves a build in three ways, each closed per build step:
        // the provenance attestation in the image (provenance: false, and the SBOM with it), the provenance in buildx's metadata file that
        // the action prints in its "Metadata" log group (BUILDX_METADATA_PROVENANCE, buildx reads any value other than min, max, disabled
        // or a false boolean as "min"), and the build record (*.dockerbuild) the job summary exports and uploads as an artifact of the run
        // (DOCKER_BUILD_SUMMARY, DOCKER_BUILD_RECORD_UPLOAD). Set on the step itself: a step's env wins over job and workflow env.
        var total = 0;
        foreach (var file in WorkflowFiles())
        {
            var text = ReleaseFiles.Read(".github", "workflows", file);
            var builds = Steps(text).Where(step => step.Contains("docker/build-push-action@", StringComparison.Ordinal)).ToList();
            // One action per step: a step that swallowed another one would hide a build without the settings
            Assert.Equal(Regex.Matches(text, @"docker/build-push-action@").Count, builds.Sum(step => Regex.Matches(step, @"docker/build-push-action@").Count));
            Assert.All(builds, step => Assert.Single(Regex.Matches(step, @"(?m)^\s*(?:- )?uses:")));
            foreach (var step in builds)
            {
                var with = StepMap(step, "with");
                Assert.True(with.TryGetValue("provenance", out var provenance) && provenance == "false", $"{file}: provenance: false is missing in\n{step}");
                Assert.True(with.TryGetValue("sbom", out var sbom) && sbom == "false", $"{file}: sbom: false is missing in\n{step}");
                Assert.False(with.ContainsKey("attests"), $"{file}: attests can add a provenance attestation again in\n{step}");
                var env = StepMap(step, "env");
                Assert.True(env.TryGetValue("BUILDX_METADATA_PROVENANCE", out var metadata) && metadata == "disabled", $"{file}: env BUILDX_METADATA_PROVENANCE: disabled is missing in\n{step}");
                Assert.True(env.TryGetValue("DOCKER_BUILD_SUMMARY", out var summary) && summary == "false", $"{file}: env DOCKER_BUILD_SUMMARY: false is missing in\n{step}");
                Assert.True(env.TryGetValue("DOCKER_BUILD_RECORD_UPLOAD", out var upload) && upload == "false", $"{file}: env DOCKER_BUILD_RECORD_UPLOAD: false is missing in\n{step}");
            }
            total += builds.Count;
        }
        // ci.yml (image check) and release.yml (published image) build an image; if a refactoring moves them the test must notice it
        Assert.True(total >= 2, $"only {total} docker/build-push-action steps found");
    }

    [Fact]
    public void Every_artifact_download_names_what_it_fetches()
    {
        // A download without name or pattern fetches every artifact of the run: the image archive and any build record (*.dockerbuild,
        // no zip, since actions/download-artifact v8 saved as it is, and it carries the GitHub event)
        var downloads = 0;
        foreach (var file in WorkflowFiles())
        {
            foreach (var step in Steps(ReleaseFiles.Read(".github", "workflows", file)).Where(s => s.Contains("actions/download-artifact@", StringComparison.Ordinal)))
            {
                downloads++;
                var with = StepMap(step, "with");
                var named = with.TryGetValue("name", out var name) && name.Length > 0;
                var patterned = with.TryGetValue("pattern", out var pattern) && pattern.Length > 0 && pattern.Trim('*', '?', ' ').Length > 0;
                Assert.True(named || patterned, $"{file}: download without name or a real pattern:\n{step}");
            }
        }
        Assert.True(downloads > 0, "no artifact download found");

        // The publishing job takes exactly the notes, the Windows files and the Unraid template, each into the folder the release step reads,
        // and the platform downloads only run when their job built something (a Windows-only release has no template artifact)
        var release = ReleaseFiles.Read(".github", "workflows", "release.yml");
        var publish = Job(release, "publish");
        var fetched = Steps(publish).Where(s => s.Contains("actions/download-artifact@", StringComparison.Ordinal))
            .Select(s => (Name: StepMap(s, "with").GetValueOrDefault("name") ?? "", Path: StepMap(s, "with").GetValueOrDefault("path") ?? "", Step: s)).ToList();
        Assert.Equal(new[] { "release-notes", "unraid-template", "windows-release" }, fetched.Select(d => d.Name).Order(StringComparer.Ordinal));
        foreach (var (name, path, _) in fetched)
            Assert.Equal("${{ runner.temp }}/files/" + name, path);
        Assert.DoesNotContain("docker-image", publish);
        Assert.Contains("if: ${{ needs.inspect.outputs.builds_windows == 'true' }}", fetched.Single(d => d.Name == "windows-release").Step);
        Assert.Contains("if: ${{ needs.inspect.outputs.builds_unraid == 'true' }}", fetched.Single(d => d.Name == "unraid-template").Step);
        Assert.DoesNotContain("if:", fetched.Single(d => d.Name == "release-notes").Step);
        Assert.Contains("body_path: ${{ runner.temp }}/files/release-notes/release-notes.md", publish);
        Assert.Contains("${{ runner.temp }}/files/windows-release/*", publish);
        Assert.Contains("${{ runner.temp }}/files/unraid-template/vitafolio.xml", publish);
    }

    private static List<string> Jobs(string release) =>
        Regex.Split(release[release.IndexOf("\njobs:\n", StringComparison.Ordinal)..], @"\n  (?=[a-z_]+:\n)").Skip(1).ToList();

    private static string Job(string release, string name) => Jobs(release).Single(j => j.StartsWith(name + ":", StringComparison.Ordinal));

    private static string Step(string job, string namePrefix) =>
        Regex.Split(job, @"\n      - name: ").Skip(1).Single(step => step.StartsWith(namePrefix, StringComparison.Ordinal));

    [Fact]
    public void The_image_is_built_loaded_scanned_and_only_then_pushed()
    {
        var release = ReleaseFiles.Read(".github", "workflows", "release.yml");
        Assert.DoesNotContain("push: true", release);
        var image = Job(release, "image");
        var push = Job(release, "push");
        var build = image.IndexOf("- name: Build the image", StringComparison.Ordinal);
        var scan = image.IndexOf("aquasecurity/trivy-action@", StringComparison.Ordinal);
        var version = image.IndexOf("trivy version", StringComparison.Ordinal);
        var save = image.IndexOf("docker save", StringComparison.Ordinal);
        var upload = image.IndexOf("name: docker-image", StringComparison.Ordinal);
        Assert.True(build >= 0 && build < scan && scan < version && version < save && save < upload, "order: build, scan, log of the database version, save, upload");
        // Nothing reaches the registry from the scanning job; the pushing job only pushes what it loaded
        Assert.DoesNotContain("docker push", image);
        Assert.Contains("docker push", push);
        Assert.Matches(@"(?m)^    needs: \[[^\]]*\bimage\b[^\]]*\]", push);
        var buildStep = Step(image, "Build the image");
        Assert.Contains("load: true", buildStep);
        Assert.Contains("push: false", buildStep);
        var scanStep = Step(image, "Scan the image with Trivy");
        Assert.Contains("severity: CRITICAL,HIGH", scanStep);
        Assert.Contains("exit-code: \"1\"", scanStep);
        Assert.Contains("cache: \"false\"", scanStep);
        Assert.Contains("scanners: vuln,secret", scanStep);
        Assert.Matches(@"version: v\d+\.\d+\.\d+", scanStep);
        // Whoever reads the log can see which database the verdict rests on
        Assert.Contains("run: trivy version", Step(image, "Log the Trivy version"));
        // The archive is made only after the scan (a failed scan stops the job before) and kept for a day only
        Assert.Contains("retention-days: 1", Step(image, "Keep the scanned image"));
    }

    [Fact]
    public void The_registry_login_comes_after_the_scan_right_before_the_push()
    {
        // Third-party scanner code must not run while the push credential exists: login and push live in a job of their own that runs after the scan job
        var release = ReleaseFiles.Read(".github", "workflows", "release.yml");
        Assert.Single(Regex.Matches(release, @"docker/login-action@"));
        var image = Job(release, "image");
        var push = Job(release, "push");
        Assert.DoesNotContain("docker/login-action@", image);
        Assert.DoesNotContain("secrets.GITHUB_TOKEN", image);
        var load = push.IndexOf("docker load", StringComparison.Ordinal);
        var login = push.IndexOf("docker/login-action@", StringComparison.Ordinal);
        var send = push.IndexOf("docker push", StringComparison.Ordinal);
        Assert.True(load >= 0 && load < login && login < send, "order in the pushing job: load and check, login, push");
    }

    [Fact]
    public void The_job_with_write_access_to_packages_runs_no_scanner_and_the_scanning_job_cannot_write()
    {
        var release = ReleaseFiles.Read(".github", "workflows", "release.yml");
        var jobs = Jobs(release);
        var writers = jobs.Where(j => Regex.IsMatch(j, @"packages:\s*write")).ToList();
        Assert.Single(writers);
        var push = writers.Single();
        Assert.StartsWith("push:", push);
        // Only the actions that move the image around: no scanner, no installer of a scanner, nothing that builds
        Assert.NotEmpty(Uses.Matches(push));
        foreach (Match m in Uses.Matches(push))
            Assert.Matches(@"^(?:actions/download-artifact|docker/login-action)@", m.Groups["action"].Value);
        foreach (var word in new[] { "trivy", "aquasecurity", "setup-", "build-push-action", "checkout" })
            Assert.DoesNotContain(word, push, StringComparison.OrdinalIgnoreCase);

        // The job that runs the scanner has a read-only token and no registry secret
        var scanners = jobs.Where(j => j.Contains("aquasecurity/", StringComparison.Ordinal)).ToList();
        Assert.Single(scanners);
        var image = scanners.Single();
        Assert.StartsWith("image:", image);
        Assert.Matches(@"(?m)^    permissions:\n      contents: read\n(?!      )", image);
        Assert.DoesNotMatch(@"(?m):\s*write\b", image);
        Assert.DoesNotContain("secrets.", image);

        // The pushing job publishes exactly what was scanned: the archive checksum and the ID of every tag are compared before the login
        var check = Step(push, "Load the image and check that it is the scanned one");
        Assert.Contains("sha256sum --check", check);
        Assert.Contains("needs.image.outputs.archive_sha256", check);
        Assert.Contains("needs.image.outputs.image_id", check);
        Assert.Contains("docker image inspect", check);
        Assert.Contains("steps.archive.outputs.image_id", image);
        Assert.Contains("steps.archive.outputs.archive_sha256", image);
        // The release is only made public when the scan and the push both went through
        var publish = Job(release, "publish");
        Assert.Matches(@"(?m)^    needs: \[[^\]]*\bimage\b[^\]]*\bpush\b[^\]]*\]", publish);
        Assert.Contains("needs.image.result == 'success'", publish);
        Assert.Contains("needs.push.result == 'success'", publish);
    }

    [Fact]
    public void The_dependencies_are_scanned_before_anything_is_built()
    {
        var release = ReleaseFiles.Read(".github", "workflows", "release.yml");
        var jobs = Regex.Split(release[release.IndexOf("\njobs:\n", StringComparison.Ordinal)..], @"\n  (?=[a-z_]+:\n)").Skip(1).ToList();
        var licenses = jobs.Single(j => j.StartsWith("licenses:", StringComparison.Ordinal));
        // The exit code of "dotnet list package --vulnerable" is 0 even with findings, so the output is evaluated
        Assert.Contains("dotnet list Cv.slnx package --vulnerable --include-transitive", licenses);
        Assert.Contains("has the following vulnerable packages", licenses);
        Assert.Contains("has no vulnerable packages", licenses);
        Assert.Contains("DOTNET_CLI_UI_LANGUAGE: en", licenses);
        Assert.Contains("npm audit --omit=dev --audit-level=high", licenses);
        foreach (var job in new[] { "windows:", "image:", "push:" })
            Assert.Contains("licenses", jobs.Single(j => j.StartsWith(job, StringComparison.Ordinal)));
    }

    [Fact]
    public void The_windows_program_is_started_for_real_in_ci()
    {
        var ci = ReleaseFiles.Read(".github", "workflows", "ci.yml");
        var job = ci[ci.IndexOf("\n  desktop-smoke:", StringComparison.Ordinal)..];
        job = job[..job.IndexOf("\n  frontend:", StringComparison.Ordinal)];
        Assert.Contains("runs-on: windows-latest", job);
        Assert.Contains("dotnet publish src", job);
        Assert.Contains("'--smoke'", job);
        Assert.Contains("ExitCode", job);
        // What the self test checks is in the program (Smoke.cs): the setup, the preview and the policy that lets the frame show it
        var smoke = ReleaseFiles.Read("src", "Cv.Desktop", "Smoke.cs");
        Assert.Contains("api/setup/desktop", smoke);
        Assert.Contains("api/profile/preview/pdf", smoke);
        Assert.Contains("application/pdf", smoke);
        Assert.Contains("frame-src 'self' blob:", smoke);
    }

    [Fact]
    public void Nothing_is_built_or_published_unless_the_tests_passed()
    {
        var ci = ReleaseFiles.Read(".github", "workflows", "ci.yml");
        var release = ReleaseFiles.Read(".github", "workflows", "release.yml");
        // The checks live in ci.yml only; the tag run calls them and a tag push does not start them a second time
        Assert.Matches(@"(?m)^  workflow_call:", ci);
        Assert.Matches(@"(?m)^  push:\n    tags-ignore:\n      - ""v\*""", ci);
        Assert.Matches(@"(?m)^  tests:\n(?:    [^\n]*\n)*?    uses: \./\.github/workflows/ci\.yml\n", release);

        var jobs = Regex.Split(release[release.IndexOf("\njobs:\n", StringComparison.Ordinal)..], @"\n  (?=[a-z_]+:\n)").Skip(1).ToList();
        foreach (var name in new[] { "licenses", "windows", "image", "push", "publish" })
        {
            var job = jobs.Single(j => j.StartsWith(name + ":", StringComparison.Ordinal));
            var chain = new HashSet<string>();
            Collect(name);
            Assert.Contains("tests", chain);

            void Collect(string current)
            {
                var text = jobs.Single(j => j.StartsWith(current + ":", StringComparison.Ordinal));
                var needs = Regex.Match(text, @"(?m)^    needs: (?:\[(?<list>[^\]]*)\]|(?<one>\S+))");
                foreach (var dep in (needs.Groups["list"].Success ? needs.Groups["list"].Value : needs.Groups["one"].Value).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    if (chain.Add(dep)) Collect(dep);
            }
            // A job that overrides the default success check (!cancelled()) must test the result of the tests itself
            var condition = Regex.Match(job, @"(?m)^    if: (?<c>.*)$");
            if (condition.Success && condition.Groups["c"].Value.Contains("!cancelled()", StringComparison.Ordinal))
                Assert.Contains("needs.tests.result == 'success'", condition.Groups["c"].Value);
        }
    }

    [Fact]
    public void There_is_no_development_path_any_more()
    {
        var workflow = ReleaseFiles.Read(".github", "workflows", "release.yml");
        Assert.DoesNotMatch(new Regex(@"is_dev|:dev\b|-dev\b|-Dev\b"), workflow.Replace("development build", string.Empty, StringComparison.OrdinalIgnoreCase));
        var script = ReleaseFiles.Read("scripts", "build-windows.ps1");
        Assert.DoesNotContain("$Dev", script);
        Assert.DoesNotMatch(new Regex(@"\[switch\]\$Dev|-Dev\b"), script);
    }

    [Fact]
    public void The_run_uses_the_shared_scripts_and_the_strict_licence_check()
    {
        var workflow = ReleaseFiles.Read(".github", "workflows", "release.yml");
        Assert.Contains("scripts/release-meta.sh", workflow);
        Assert.Contains("scripts/release-notes.sh", workflow);
        Assert.Contains("scripts/release-platform.sh", workflow);
        Assert.Contains("scripts/render-unraid-template.sh", workflow);
        Assert.Contains("generate-third-party-notices.ts --check --strict", workflow);
        Assert.Contains("body_path:", workflow);
        Assert.Contains("platforms: linux/amd64", workflow);
        // The image labels get the same facts as the title: version, repository, company, date
        foreach (var arg in new[] { "REPOSITORY=", "APP_COMPANY=", "APP_VERSION=", "APP_VERSION_DETAIL=", "APP_CHANNEL=", "IMAGE_TAG=", "BUILD_DATE=", "VCS_REF=" }) Assert.Contains(arg, workflow);
        // The moving tags come from the script, not from a hand-written expression
        Assert.Contains("tags: ${{ needs.inspect.outputs.docker_tags }}", workflow);
    }

    [Fact]
    public void The_windows_feed_file_names_are_the_ones_the_update_check_looks_for()
    {
        var workflow = ReleaseFiles.Read(".github", "workflows", "release.yml");
        Assert.Equal("releases.win.json", UpdateChannels.PackageFeedName(ReleaseVersion.Parse("v2026.11.12")!.Value));
        Assert.Equal("releases.beta.json", UpdateChannels.PackageFeedName(ReleaseVersion.Parse("v2026.11.12.13.557-beta")!.Value));
        Assert.Equal("releases.nightly.json", UpdateChannels.PackageFeedName(ReleaseVersion.Parse("v2026.11.12.13.557-nightly")!.Value));
        Assert.Contains("releases.win.json", workflow);
        Assert.Contains("releases.${CHANNEL}.json", workflow);
        Assert.Contains("releases.$($env:CHANNEL).json", workflow);
    }

    // The installer carries the name of the release, not Velopack's <packId>-<channel>-Setup.exe: the tag without "v" and without the channel suffix,
    // then ".Beta" or ".Nightly". The build script renames the file; the Windows job and the publish job check for the new name.
    public static TheoryData<string, string, string> InstallerNames => new()
    {
        { "v2026.11.12", "release", "Vitafolio.2026.11.12.exe" },
        { "v2026.11.12.13.557-beta", "beta", "Vitafolio.2026.11.12.13.557.Beta.exe" },
        { "v2026.12.11.0.11924-nightly", "nightly", "Vitafolio.2026.12.11.0.11924.Nightly.exe" },
    };

    /// <summary>The consecutive lines of a script from the one containing <paramref name="first"/> to the one containing <paramref name="last"/>.</summary>
    private static string[] Lines(string text, string first, string last)
    {
        var lines = text.Split('\n').Select(l => l.Trim()).ToList();
        var from = lines.FindIndex(l => l.Contains(first, StringComparison.Ordinal));
        var to = lines.FindIndex(l => l.Contains(last, StringComparison.Ordinal));
        Assert.True(from >= 0 && to >= from, $"'{first}' ... '{last}' not found in the script");
        return lines.GetRange(from, to - from + 1).ToArray();
    }

    private static string? PowerShell() =>
        OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe") : null;

    private static string RunPowerShell(string script, params (string Name, string Value)[] environment)
    {
        var powershell = PowerShell();
        Assert.SkipUnless(powershell is not null && File.Exists(powershell), "no Windows PowerShell on this machine");
        var info = new ProcessStartInfo(powershell!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-NonInteractive");
        info.ArgumentList.Add("-EncodedCommand");
        info.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        foreach (var (name, value) in environment) info.Environment[name] = value;
        var run = ReleaseFiles.Start(info);
        Assert.True(run.ExitCode == 0, run.Error + run.Output);
        return run.Output.Trim();
    }

    [Theory]
    [MemberData(nameof(InstallerNames))]
    public void The_windows_job_expects_the_installer_under_the_name_of_the_release(string tag, string channel, string expected)
    {
        var release = ReleaseFiles.Read(".github", "workflows", "release.yml");
        var step = Step(Job(release, "windows"), "Check the installer files");
        Assert.Contains("TAG: ${{ needs.inspect.outputs.tag }}", step);
        Assert.Contains("PRODUCT: ${{ needs.inspect.outputs.product }}", step);
        Assert.Contains("if ($names -notcontains $setup)", step);
        var lines = Lines(step, "$version = ", "$setup = ");
        Assert.Equal(expected, RunPowerShell(string.Join("; ", lines) + "; Write-Output $setup", ("TAG", tag), ("CHANNEL", channel), ("PRODUCT", "Vitafolio")));
    }

    [Theory]
    [MemberData(nameof(InstallerNames))]
    public void The_publish_job_expects_the_installer_under_the_name_of_the_release(string tag, string channel, string expected)
    {
        var shell = ReleaseFiles.Shell();
        Assert.SkipUnless(shell is not null, "no POSIX shell on this machine");
        var release = ReleaseFiles.Read(".github", "workflows", "release.yml");
        var step = Step(Job(release, "publish"), "Check the files and publish");
        Assert.Contains("echo \"$assets\" | grep -Fxq \"$setup\"", step);
        var lines = Lines(step, "version=\"${TAG#v}\"", "setup=\"${PRODUCT}");
        var info = new ProcessStartInfo(shell!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add(string.Join("\n", lines) + "\necho \"$setup\"");
        info.Environment["TAG"] = tag;
        info.Environment["CHANNEL"] = channel;
        info.Environment["PRODUCT"] = "Vitafolio";
        var run = ReleaseFiles.Start(info);
        Assert.True(run.ExitCode == 0, run.Error + run.Output);
        Assert.Equal(expected, run.Output.Trim());
    }

    [Theory]
    [MemberData(nameof(InstallerNames))]
    public void The_build_script_renames_velopacks_setup_file_to_the_same_name(string tag, string channel, string expected)
    {
        var script = ReleaseFiles.Read("scripts", "build-windows.ps1");
        // Velopack's own name: <packId>-<channel>-Setup.exe, the default channel of a release (packed without --channel) is "win"
        Assert.Contains("$velopackChannel = if ($channel -eq 'release') { 'win' } else { $channel }", script);
        Assert.Contains("$velopackSetup = Join-Path $out \"$product-$velopackChannel-Setup.exe\"", script);
        Assert.Contains("if ($channel -ne 'release') { $pack += @('--channel', $channel) }", script);
        // The build fails when Velopack's file is not there, and exactly this one file is renamed (feed, nupkg, RELEASES-*, portable zip keep their names)
        Assert.Contains("if (-not (Test-Path -LiteralPath $velopackSetup)) { throw", script);
        Assert.Single(Regex.Matches(script, @"Move-Item|Rename-Item"));
        Assert.Contains("Move-Item -LiteralPath $velopackSetup -Destination (Join-Path $out $installerName) -Force", script);

        // The version part comes from version.txt like the tag does: the five-segment id of the tag without "v"
        var version = tag[1..].Replace("-beta", string.Empty, StringComparison.Ordinal).Replace("-nightly", string.Empty, StringComparison.Ordinal);
        var lines = Lines(script, "$suffix = switch ($channel)", "$installerName = ");
        var name = RunPowerShell($"$product = 'Vitafolio'; $fileVersion = '{version}'; $channel = '{channel}'; " + string.Join("; ", lines) + "; Write-Output $installerName");
        Assert.Equal(expected, name);
    }

    [Fact]
    public void No_check_looks_for_velopacks_own_setup_name_any_more()
    {
        var release = ReleaseFiles.Read(".github", "workflows", "release.yml");
        // Comments may explain Velopack's name; no check (a line that is not a comment) may use it
        Assert.DoesNotContain(release.Split('\n'), line => !line.TrimStart().StartsWith('#') && line.Contains("Setup.exe", StringComparison.Ordinal));
    }

    [Fact]
    public void The_nightly_package_label_matches_the_nightly_tag()
    {
        // Package version 2026.11.12-13.557.Nightly <-> tag v2026.11.12.13.557-nightly: the channel word comes last like in the name of the installer
        // (Velopack takes exactly three core parts, so the counters sit in the pre-release label); the update check parses the tag
        var script = ReleaseFiles.Read("scripts", "build-windows.ps1");
        Assert.Contains("$label = if ($channel -eq 'nightly') { 'Nightly' } else { 'Beta' }", script);
        Assert.Contains("'--channel', $channel", script);
        Assert.DoesNotContain("'alpha'", script);
        var nightly = ReleaseVersion.Parse("v2026.11.12.13.557-nightly")!.Value;
        var beta = ReleaseVersion.Parse("v2026.11.12.13.557-beta")!.Value;
        var release = ReleaseVersion.Parse("v2026.11.12")!.Value;
        Assert.True(nightly < beta && beta < release);
        Assert.Equal("nightly", UpdateChannels.PackageChannel(nightly));
    }

    [Theory]
    [InlineData("nightly", "v2026.12.13\nv2026.12.13.0.145\n", "2026.12.13-0.145.Nightly", "Vitafolio.2026.12.13.0.145.Nightly.exe")]
    [InlineData("beta", "v2026.12.13\nv2026.12.13.0.145\n", "2026.12.13-0.145.Beta", "Vitafolio.2026.12.13.0.145.Beta.exe")]
    [InlineData("release", "v2026.12.13\nv2026.12.13.0.145\n", "2026.12.13", "Vitafolio.2026.12.13.exe")]
    [InlineData("nightly", "v2026.11.12\nv2026.11.12.13.557\n", "2026.11.12-13.557.Nightly", "Vitafolio.2026.11.12.13.557.Nightly.exe")]
    [InlineData("nightly", "v2026.11.12\n", "2026.11.12-Nightly", "Vitafolio.2026.11.12.Nightly.exe")]
    // Only ASCII digits count (a .NET \d also matches e.g. Arabic-Indic digits) and a counter has no leading zero (the Rust semver crate of Velopack's setup refuses it)
    [InlineData("nightly", "v\u0662\u0660\u0662\u0666.12.13\nv\u0662\u0660\u0662\u0666.12.13.0.145\n", "0.0.1", "Vitafolio.0.0.1.Nightly.exe")]
    [InlineData("nightly", "v2026.12.13\nv2026.12.13.0.\u0661\u0664\u0665\n", "2026.12.13-Nightly", "Vitafolio.2026.12.13.Nightly.exe")]
    [InlineData("nightly", "v2026.12.13\nv2026.12.13.007.145\n", "2026.12.13-Nightly", "Vitafolio.2026.12.13.Nightly.exe")]
    [InlineData("nightly", "v2026.12.13;calc\nv2026.12.13.0.145\n", "0.0.1", "Vitafolio.0.0.1.Nightly.exe")]
    public void The_build_script_derives_package_version_and_installer_name_from_version_txt(string channel, string versionTxt, string package, string installer)
    {
        var script = ReleaseFiles.Read("scripts", "build-windows.ps1").Replace("\r\n", "\n", StringComparison.Ordinal);
        var from = script.IndexOf("$versionFile = Join-Path", StringComparison.Ordinal);
        var to = script.IndexOf("Write-Host \"== $product $semver", StringComparison.Ordinal);
        Assert.True(from >= 0 && to > from, "version block not found in build-windows.ps1");
        var block = script[from..to];
        var root = Path.Combine(Path.GetTempPath(), "cv-version-block", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // With a byte order mark: Windows PowerShell reads a file without one in the ANSI code page, which would hide non-ASCII digits
            File.WriteAllText(Path.Combine(root, "version.txt"), versionTxt, new UTF8Encoding(true));
            var suffix = "$suffix = switch ($channel) { 'beta' { '.Beta' } 'nightly' { '.Nightly' } default { '' } }";
            var output = RunPowerShell($"$WarningPreference = 'SilentlyContinue'; $root = '{root}'; $channel = '{channel}'; $product = 'Vitafolio'\n{block}\n{suffix}\nWrite-Output \"$semver|$product.$fileVersion$($suffix).exe\"");
            Assert.Equal($"{package}|{installer}", output);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Dockerfile_defaults_equal_branding_json_and_carry_the_new_company_name()
    {
        var dockerfile = ReleaseFiles.Read("Dockerfile");
        Assert.Contains($"ARG APP_COMPANY=\"{Branding.Company}\"", dockerfile);
        Assert.Contains($"ARG REPOSITORY={Branding.Repository}", dockerfile);
        Assert.Contains("org.opencontainers.image.source=\"https://github.com/${REPOSITORY}\"", dockerfile);
        Assert.Contains("org.opencontainers.image.vendor=\"${APP_COMPANY}\"", dockerfile);
        // The base image brings its own description (shown on the package page): the runtime stage sets one of its own
        var runtime = dockerfile[dockerfile.IndexOf("AS runtime", StringComparison.Ordinal)..];
        Assert.Matches(@"org\.opencontainers\.image\.description=""[^""]*job applications", runtime);
        Assert.DoesNotContain("Ubuntu", runtime);
        Assert.Equal("SushiFlux", Branding.Company);
        Assert.Equal("sushiflux/Vitafolio", Branding.Repository);
    }

    [Fact]
    public void Every_artifact_carries_the_licence_texts()
    {
        Assert.Contains("THIRD-PARTY-NOTICES.md", ReleaseFiles.Read("Dockerfile"));
        Assert.Contains("THIRD-PARTY-NOTICES.md", ReleaseFiles.Read("src", "Cv.Desktop", "Cv.Desktop.csproj"));
        Assert.Contains("THIRD-PARTY-NOTICES.md", ReleaseFiles.Read("scripts", "build-windows.ps1"));
        Assert.DoesNotContain("THIRD-PARTY", ReleaseFiles.Read(".dockerignore"));
    }
}

public sealed class EntrypointTempTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "cv-entrypoint", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Uploads_and_working_copies_go_to_a_temp_folder_inside_the_data_folder_which_is_emptied_at_every_start()
    {
        var shell = ReleaseFiles.Shell();
        Assert.SkipUnless(shell is not null, "no POSIX shell on this machine");
        var data = Path.Combine(_folder, "data");
        var bin = Path.Combine(_folder, "bin");
        Directory.CreateDirectory(Path.Combine(data, "tmp", "left-over"));
        File.WriteAllText(Path.Combine(data, "tmp", "left-over", "upload.tmp"), "x");
        File.WriteAllText(Path.Combine(data, "app.db"), "database");
        Directory.CreateDirectory(bin);
        // A stand-in for the dotnet command that reports what the app would see
        File.WriteAllText(Path.Combine(bin, "dotnet"), "#!/bin/sh\necho \"ASPNETCORE_TEMP=$ASPNETCORE_TEMP\"\necho \"TMPDIR=$TMPDIR\"\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Path.Combine(bin, "dotnet"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var info = new ProcessStartInfo(shell!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        info.ArgumentList.Add(ReleaseFiles.Slashes(Path.Combine(ReleaseFiles.Root, "deploy", "docker-entrypoint.sh")));
        info.Environment["DATA_DIR"] = ReleaseFiles.Slashes(data);
        info.Environment["PATH"] = ReleaseFiles.Slashes(bin) + Path.PathSeparator + info.Environment["PATH"];
        var run = ReleaseFiles.Start(info);
        var output = run.Output.ReplaceLineEndings("\n");

        Assert.True(run.ExitCode == 0, run.Error + output);
        var expected = Normal(ReleaseFiles.Slashes(data) + "/tmp");
        var values = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToDictionary(l => l[..l.IndexOf('=')], l => l[(l.IndexOf('=') + 1)..]);
        Assert.Equal(expected, Normal(values["ASPNETCORE_TEMP"]));
        Assert.Equal(expected, Normal(values["TMPDIR"]));
        Assert.True(Directory.Exists(Path.Combine(data, "tmp")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(data, "tmp")));
        Assert.Equal("database", File.ReadAllText(Path.Combine(data, "app.db")));
    }

    /// <summary>
    /// Runs the entrypoint in a shell whose PATH starts with the folder of stand-in commands. The PATH is set inside the shell, after its start: Git's
    /// sh.exe on Windows puts its own /usr/bin in front of the inherited PATH, so a stand-in for "id" or "setpriv" in an inherited PATH would never win there.
    /// </summary>
    private static ProcessStartInfo EntrypointWithFakes(string shell, string bin)
    {
        var posix = Regex.Replace(ReleaseFiles.Slashes(bin), "^([A-Za-z]):/", m => "/" + m.Groups[1].Value.ToLowerInvariant() + "/");
        var script = ReleaseFiles.Slashes(Path.Combine(ReleaseFiles.Root, "deploy", "docker-entrypoint.sh"));
        var info = new ProcessStartInfo(shell) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("PATH=\"$1:$PATH\"; export PATH; exec sh \"$2\"");
        info.ArgumentList.Add("entrypoint-test");
        info.ArgumentList.Add(posix);
        info.ArgumentList.Add(script);
        return info;
    }

    // Git's shell may hand a drive path on as /c/...: compare both forms alike
    private static string Normal(string path) => Regex.Replace(path.Replace('\\', '/'), "^/([A-Za-z])/", m => m.Groups[1].Value + ":/").ToLowerInvariant();

    [Fact]
    public void The_entrypoint_hands_over_only_the_backup_folder_itself_and_what_the_app_writes_into_it()
    {
        var script = ReleaseFiles.Read("deploy", "docker-entrypoint.sh");
        // Never a pass over the whole backup folder: it is a host folder that may hold other things
        Assert.DoesNotMatch(@"for dir in .*backup_dir", script);
        Assert.Contains("fix_owner tree \"$data_dir\"", script);
        Assert.Contains("fix_owner folder \"$backup_dir\"", script);
        var names = Regex.Match(script, @"for name in (?<names>[^;\n]+); do").Groups["names"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // Exactly what BackupService and the backup schedule write at the top of the backup folder
        Assert.Equal(
            new[] { Cv.Server.Backups.BackupService.TierRecent, Cv.Server.Backups.BackupService.TierDaily, Cv.Server.Backups.BackupService.TierUploaded, "incoming", ".last-hash", ".last-scheduled" }.Order(),
            names.Order());
        // The hardening stays: umask, no root user, the privilege drop
        Assert.Contains("umask 077", script);
        Assert.Contains("PUID=0", script);
        Assert.Contains("--no-new-privs", script);
        Assert.Contains("only for Vitafolio's", ReleaseFiles.Read("docker-compose.yml"));
    }

    // "00" is root as well: setpriv reads it as 0, so a plain string compare with "0" let the app start as root
    [Theory]
    [InlineData("00", "100", "PUID=0")]
    [InlineData("0000", "100", "PUID=0")]
    [InlineData("99", "00", "PGID=0")]
    [InlineData("99", "000", "PGID=0")]
    public void Root_ids_written_with_leading_zeros_are_refused(string puid, string pgid, string expected)
    {
        var shell = ReleaseFiles.Shell();
        Assert.SkipUnless(shell is not null, "no POSIX shell on this machine");
        var data = Path.Combine(_folder, "data");
        var bin = Path.Combine(_folder, "bin");
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(bin);
        // Stand-ins: "id -u" says root, so the script takes its root branch; nothing may really change owner, mode or user
        var fakes = new Dictionary<string, string>
        {
            ["id"] = "#!/bin/sh\necho 0\n",
            ["setpriv"] = "#!/bin/sh\necho SETPRIV-CALLED \"$@\"\n",
            ["chown"] = "#!/bin/sh\nexit 0\n",
            ["chmod"] = "#!/bin/sh\nexit 0\n",
            ["dotnet"] = "#!/bin/sh\necho DOTNET-CALLED\n",
        };
        foreach (var (name, content) in fakes)
        {
            File.WriteAllText(Path.Combine(bin, name), content);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Path.Combine(bin, name), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var info = EntrypointWithFakes(shell!, bin);
        info.Environment["DATA_DIR"] = ReleaseFiles.Slashes(data);
        info.Environment["PUID"] = puid;
        info.Environment["PGID"] = pgid;
        var run = ReleaseFiles.Start(info);

        Assert.True(run.ExitCode == 1, $"exit {run.ExitCode}: {run.Error}{run.Output}");
        Assert.Contains(expected, run.Error);
        Assert.DoesNotContain("SETPRIV-CALLED", run.Output);
        Assert.DoesNotContain("DOTNET-CALLED", run.Output);
    }

    [Fact]
    public void A_backup_folder_that_is_not_mounted_does_not_stop_the_start_and_the_backups_stay_in_the_data_folder()
    {
        // The Unraid template names /backups as BACKUP_DIR even when its folder mapping was emptied; the read-only root file system then cannot
        // create the folder. The start goes on without BACKUP_DIR (the app then uses its own folder inside the data folder).
        var shell = ReleaseFiles.Shell();
        Assert.SkipUnless(shell is not null, "no POSIX shell on this machine");
        var data = Path.Combine(_folder, "data");
        var bin = Path.Combine(_folder, "bin");
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(bin);
        // A file where a parent folder would have to be: mkdir -p fails there, as it does on a read-only root file system
        var blocker = Path.Combine(_folder, "blocker");
        File.WriteAllText(blocker, "x");
        var fakes = new Dictionary<string, string>
        {
            ["id"] = "#!/bin/sh\necho 0\n",
            ["setpriv"] = "#!/bin/sh\necho \"SETPRIV-CALLED backup=[${BACKUP_DIR:-}]\"\n",
            ["chown"] = "#!/bin/sh\nexit 0\n",
            ["chmod"] = "#!/bin/sh\nexit 0\n",
        };
        foreach (var (name, content) in fakes)
        {
            File.WriteAllText(Path.Combine(bin, name), content);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Path.Combine(bin, name), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var info = EntrypointWithFakes(shell!, bin);
        info.Environment["DATA_DIR"] = ReleaseFiles.Slashes(data);
        info.Environment["BACKUP_DIR"] = ReleaseFiles.Slashes(blocker) + "/backups";
        var run = ReleaseFiles.Start(info);

        Assert.True(run.ExitCode == 0, $"exit {run.ExitCode}: {run.Error}{run.Output}");
        Assert.Contains("SETPRIV-CALLED backup=[]", run.Output);
        Assert.Contains("nicht eingebunden", run.Error);
    }

    [Fact]
    public void The_root_pass_never_chmods_through_a_symbolic_link()
    {
        // chmod follows links: a link the app user placed in /data (or in a backup folder) would let the root pass change the mode of any file it
        // points to, and a dangling link would stop the start (seen on a real container). Every chmod pass must skip links.
        var script = ReleaseFiles.Read("deploy", "docker-entrypoint.sh");
        var chmodLines = script.Split('\n').Where(line => line.Contains("-exec chmod", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(chmodLines);
        Assert.All(chmodLines, line => Assert.Contains("! -type l", line));
        // chown keeps -h (the link itself, never its target)
        Assert.All(script.Split('\n').Where(line => line.Contains("-exec chown", StringComparison.Ordinal)), line => Assert.Contains("chown -h", line));
    }

    [Fact]
    public void The_entrypoint_sets_the_temp_folder_for_both_ways_it_can_start()
    {
        var script = ReleaseFiles.Read("deploy", "docker-entrypoint.sh");
        Assert.Equal(2, Regex.Matches(script, @"^\s+use_data_temp$|^use_data_temp$", RegexOptions.Multiline).Count);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }
}

public sealed class BrandingNamesTests
{
    [Theory]
    [InlineData(null, 0)]
    [InlineData("", 0)]
    [InlineData("   ", 0)]
    [InlineData("\"SushiFlux Develop\"", 1)]
    [InlineData("\n    \"SushiFlux Develop\",\n    \"SushiFlux Development\"\n  ", 2)]
    [InlineData("\"A\", \"a\"", 1)]
    public void The_names_in_the_raw_list_text_are_read(string? raw, int count) => Assert.Equal(count, Branding.ParseNames(raw).Count);

    [Fact]
    public void The_company_has_its_final_name_and_the_earlier_one_is_remembered()
    {
        Assert.Equal("SushiFlux", Branding.Company);
        // Both earlier names are remembered: the Windows program moves the data folder of either one
        Assert.Contains("SushiFlux Develop", Branding.PreviousCompanies);
        Assert.Contains("SushiFlux Development", Branding.PreviousCompanies);
    }
}

/// <summary>The pre-commit hook run for real in a throw-away repository: each customer changelog gets only its own placeholder stamped.</summary>
public sealed class CommitHookTests : IDisposable
{
    private readonly string _repo = Path.Combine(Path.GetTempPath(), "cv-hook", Guid.NewGuid().ToString("N"));

    private static ReleaseFiles.Result Git(string workingDirectory, params string[] arguments)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = workingDirectory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in new[] { "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false" }.Concat(arguments)) info.ArgumentList.Add(argument);
        try
        {
            return ReleaseFiles.Start(info);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return new ReleaseFiles.Result(-1, string.Empty, "git is not available");
        }
    }

    private static string Changelog(string heading) =>
        $"# Changelog\n\n<a name=\"english\"></a>\n## English\n\n{heading}\n\n### ✨ New\n\n- Something\n\n## v2026.11.1 (19.31258 β)\n\nOld entry.\n";

    /// <summary>A changelog with both language blocks, as the release script and the app read it.</summary>
    private static string BilingualChangelog(string heading) =>
        $"# Changelog\n\n<a name=\"english\"></a>\n## English\n\n{heading}\n\n### Area\n- ✨ **New:** Something\n\n---\n\n"
        + $"<a name=\"deutsch\"></a>\n## Deutsch\n\n{heading}\n\n### Bereich\n- ✨ **Neu:** Etwas\n";

    private ReleaseFiles.Result Hook(string releaseHeading, string betaHeading, string nightlyHeading, Func<string, string>? changelog = null)
    {
        changelog ??= heading => Changelog(heading);
        var shell = ReleaseFiles.Shell();
        Assert.SkipUnless(shell is not null, "no POSIX shell on this machine");
        Directory.CreateDirectory(Path.Combine(_repo, "scripts"));
        Assert.SkipUnless(Git(_repo, "init", "-q").ExitCode == 0, "git is not available");
        File.Copy(Path.Combine(ReleaseFiles.Root, "scripts", "version-display.sh"), Path.Combine(_repo, "scripts", "version-display.sh"));
        File.Copy(Path.Combine(ReleaseFiles.Root, "scripts", "git-hooks", "pre-commit"), Path.Combine(_repo, "hook.sh"));
        File.WriteAllText(Path.Combine(_repo, "CHANGELOG.md"), changelog(releaseHeading));
        File.WriteAllText(Path.Combine(_repo, "CHANGELOG.beta.md"), changelog(betaHeading));
        File.WriteAllText(Path.Combine(_repo, "CHANGELOG.nightly.md"), changelog(nightlyHeading));
        Assert.Equal(0, Git(_repo, "add", "-A").ExitCode);
        return ReleaseFiles.Start(new ProcessStartInfo(shell!, "hook.sh") { WorkingDirectory = _repo, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false });
    }

    private string Heading(string file) => File.ReadAllLines(Path.Combine(_repo, file)).First(line => line.StartsWith("## v", StringComparison.Ordinal) && !line.Contains("19.31258", StringComparison.Ordinal) && !line.StartsWith("## English", StringComparison.Ordinal));

    [Fact]
    public void Each_changelog_gets_the_symbol_of_its_channel_the_date_and_keeps_the_platform_suffix_behind_the_date()
    {
        var result = Hook("## vNEXT", "## vNEXT β · Unraid", "## vNEXT α");

        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Matches(@"^## v\d+\.\d+\.\d+\.\d+\.\d+ · \d{4}-\d{2}-\d{2}$", Heading("CHANGELOG.md"));
        Assert.Matches(@"^## v\d+\.\d+\.\d+\.\d+\.\d+ \(β\) · \d{4}-\d{2}-\d{2} · Unraid$", Heading("CHANGELOG.beta.md"));
        Assert.Matches(@"^## v\d+\.\d+\.\d+\.\d+\.\d+ \(α\) · \d{4}-\d{2}-\d{2}$", Heading("CHANGELOG.nightly.md"));
        // The stamped files are part of the commit (staged again)
        var staged = Git(_repo, "diff", "--cached", "--name-only").Output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("CHANGELOG.beta.md", staged);
        Assert.Contains("CHANGELOG.nightly.md", staged);
        // The old entry below keeps its heading
        Assert.Contains("## v2026.11.1 (19.31258 β)", File.ReadAllText(Path.Combine(_repo, "CHANGELOG.beta.md")));
    }

    [Fact]
    public void The_stamped_heading_with_its_date_is_found_by_the_release_script_and_by_the_apps_parser()
    {
        var shell = ReleaseFiles.Shell();
        Assert.SkipUnless(shell is not null, "no POSIX shell on this machine");
        var result = Hook("## vNEXT", "## vNEXT β · Unraid", "## vNEXT α", BilingualChangelog);
        Assert.True(result.ExitCode == 0, result.Error);

        var versions = File.ReadAllText(Path.Combine(_repo, "version.txt")).ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var shortVersion = versions[0];
        var buildId = versions[1];
        var beta = Path.Combine(_repo, "CHANGELOG.beta.md");
        var date = Regex.Match(Heading("CHANGELOG.beta.md"), @"(\d{4}-\d{2}-\d{2})").Groups[1].Value;

        // The release text of the beta: the script finds the dated heading with its platform and prints the entry
        var notes = ReleaseFiles.Run(shell!, _repo, "release-notes.sh", buildId + "-beta", ReleaseFiles.Slashes(beta));
        Assert.True(notes.ExitCode == 0, notes.Error);
        Assert.Contains("- ✨ **New:** Something", notes.Output);
        Assert.Contains("- ✨ **Neu:** Etwas", notes.Output);
        Assert.DoesNotContain("No user-visible changes.", notes.Output);

        // The server's parser reads the same heading, version and date apart
        var entry = ChangelogParser.FindEntry(File.ReadAllText(beta).ReplaceLineEndings("\n"), "en", shortVersion, buildId, "beta");
        Assert.NotNull(entry);
        Assert.Equal(date, entry.Date);
        Assert.Matches(@"^v\d+\.\d+\.\d+\.\d+\.\d+ \(β\)$", entry.Version);
        Assert.Equal("Something", Assert.Single(entry.Lines).Text);
    }

    [Theory]
    [InlineData("## vNEXT α", "## vNEXT β", "## vNEXT α")]        // the nightly placeholder in the release file
    [InlineData("## vNEXT", "## vNEXT", "## vNEXT α")]             // the release placeholder in the beta file
    [InlineData("## vNEXT", "## vNEXT β", "## vNEXT β")]           // the beta placeholder in the nightly file
    public void A_placeholder_of_another_channel_stops_the_commit_and_changes_and_stages_none_of_the_files(string release, string beta, string nightly)
    {
        var result = Hook(release, beta, nightly);

        Assert.Equal(1, result.ExitCode);
        var headings = new Dictionary<string, string> { ["CHANGELOG.md"] = release, ["CHANGELOG.beta.md"] = beta, ["CHANGELOG.nightly.md"] = nightly };
        // The refused file is named
        Assert.Contains(headings.Keys.Single(file => !IsOwnPlaceholder(file, headings[file])), result.Error);
        foreach (var (file, heading) in headings)
        {
            var original = Changelog(heading).ReplaceLineEndings("\n");
            // No file is stamped, and none is staged in a stamped state (so a second try starts from the same state)
            Assert.Equal(original, File.ReadAllText(Path.Combine(_repo, file)).ReplaceLineEndings("\n"));
            Assert.Equal(original, Git(_repo, "show", ":" + file).Output.ReplaceLineEndings("\n"));
        }
    }

    private static bool IsOwnPlaceholder(string file, string heading) => heading == file switch
    {
        "CHANGELOG.md" => "## vNEXT",
        "CHANGELOG.beta.md" => "## vNEXT β",
        _ => "## vNEXT α",
    };

    public void Dispose()
    {
        if (!Directory.Exists(_repo)) return;
        // Git marks object files read-only
        foreach (var file in Directory.EnumerateFiles(_repo, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_repo, recursive: true);
    }
}

/// <summary>The customer stack files and the scripts around them (compose template, start script, port settings).</summary>
public sealed class StackFilesTests
{
    [Fact]
    public void The_compose_file_is_the_customer_template_with_the_backups_on_the_host()
    {
        var compose = ReleaseFiles.Read("docker-compose.yml");
        Assert.Matches(@"(?m)^name: vitafolio$", compose);
        Assert.Contains($"image: ghcr.io/{Branding.Repository.ToLowerInvariant()}:latest", compose);
        Assert.DoesNotContain("build:", compose);
        Assert.DoesNotContain("vitafolio-live", compose);
        // The backups are a bind mount of a host folder, the data a named volume
        Assert.Contains("BACKUP_DIR: /backups", compose);
        Assert.Matches(@"(?m)^\s+- \$\{BACKUP_PATH:-\./backups\}:/backups$", compose);
        Assert.Matches(@"(?m)^\s+- data:/data$", compose);
        Assert.Equal(2, Regex.Matches(compose, @"(?m)^\s+- (?:data|\$\{BACKUP_PATH:-\./backups\}):/").Count);
    }

    [Fact]
    public void There_is_no_local_production_stack_in_the_start_script()
    {
        var start = ReleaseFiles.Read("start.ps1");
        Assert.DoesNotContain("-Env", start);
        Assert.DoesNotContain("Start-Live", start);
        Assert.DoesNotContain("vitafolio-live", start);
        Assert.DoesNotContain("live-http", ReleaseFiles.Read("scripts", "dev-common.ps1"));
    }

    [Fact]
    public void The_status_counts_the_zip_backups_and_the_old_database_copies()
    {
        var start = ReleaseFiles.Read("start.ps1");
        Assert.Contains("app-*.zip", start);
        Assert.Contains("app-*.db", start);
    }

    [Fact]
    public void The_ports_come_from_the_fixed_defaults_and_are_overridden_only_on_purpose()
    {
        var common = ReleaseFiles.Read("scripts", "dev-common.ps1");
        // No search in the user's profile folders
        Assert.DoesNotContain("USERPROFILE", common);
        Assert.DoesNotContain("ports.json", common);
        Assert.Contains("CV_PORTS_FILE", common);
        Assert.Contains("dev.local.json", common);
    }

    [Fact]
    public void The_windows_program_goes_to_a_monitor_that_is_not_the_main_screen()
    {
        var start = ReleaseFiles.Read("start.ps1");
        Assert.Contains("CV_DEV_MONITOR", start);
        Assert.Contains("'auto'", ReleaseFiles.Read("scripts", "dev-common.ps1") + start);
        // The monitor is picked by role before the program starts: never the main screen (also not a named one that has become it),
        // and with only one screen the start stops instead of opening there
        Assert.Contains("Resolve-DevMonitor", start);
        var pick = ReleaseFiles.Read("scripts", "monitor-pick.ps1");
        Assert.Contains("-not $_.Primary", pick);
        Assert.Contains("elseif ($found.Primary)", pick);
        Assert.Contains("throw", pick);
        Assert.DoesNotContain("normalen Bildschirm", start);
    }

    [Fact]
    public void The_concept_and_manual_build_takes_the_playwright_version_from_the_package_file()
    {
        var script = ReleaseFiles.Read("scripts", "build-konzept.ps1");
        Assert.DoesNotMatch(@"\d+\.\d+\.\d+", script);
        Assert.Contains("frontend\\package.json", script);
        Assert.Contains("devDependencies.'@playwright/test'", script);
    }

    [Fact]
    public void Frontend_stage_gets_the_script_files_its_typechecked_tests_import()
    {
        var dockerfile = ReleaseFiles.Read("Dockerfile");
        var ignore = ReleaseFiles.Read(".dockerignore");
        var frontendStage = dockerfile[..dockerfile.IndexOf("AS backend", StringComparison.Ordinal)];
        foreach (var file in new[] { "handbook-anchors.ts", "license-policy.ts", "license-policy.json" })
        {
            Assert.Contains($"!scripts/{file}", ignore);
            Assert.Contains($"scripts/{file}", frontendStage);
            Assert.True(File.Exists(Path.Combine(ReleaseFiles.Root, "scripts", file)), file);
        }
        // Only those files: the rest of scripts/ stays out of the context and the runtime image never copies from it
        Assert.Contains("scripts/*", ignore);
        Assert.DoesNotContain("scripts/", dockerfile[dockerfile.IndexOf("AS runtime", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void Every_channel_changelog_travels_with_the_image_and_the_windows_package()
    {
        var names = new[] { "CHANGELOG.md", "CHANGELOG.beta.md", "CHANGELOG.nightly.md" };
        var dockerfile = ReleaseFiles.Read("Dockerfile");
        var csproj = ReleaseFiles.Read("src", "Cv.Desktop", "Cv.Desktop.csproj");
        var build = ReleaseFiles.Read("scripts", "build-windows.ps1");
        foreach (var name in names)
        {
            Assert.Contains(name, dockerfile);
            Assert.Contains($"Include=\"..\\..\\{name}\"", csproj);
            Assert.Contains($"'{name}'", build);
        }
    }
}
