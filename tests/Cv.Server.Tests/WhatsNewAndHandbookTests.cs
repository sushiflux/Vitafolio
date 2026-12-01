using System.Net;
using Cv.Server.Configuration;
using Cv.Server.Security;
using Cv.Server.Tests.Support;
using Cv.Server.Updates;

namespace Cv.Server.Tests;

public sealed class ChangelogParserTests
{
    private const string Changelog = """
        # Changelog

        **[English](#english) · [Deutsch](#deutsch)**

        ---

        <a name="english"></a>
        ## English

        ## v2026.11.14.1.1 (β) · 2026-11-28 · Unraid

        ### Sketch
        - ✨ **New:** Draw a rectangle with two clicks.
        - 🔧 **Fix:** Dimensions no longer jump
          when the view is turned.

        ### Modeling
        - 🔄 **Change:** Fillets show a preview.

        ### 🛠️ For admins

        **Settings**
        - ✨ **New:** The update check can run daily.

        ### General
        - 🔧 Several small bugs fixed.

        ## v2026.11.13.1.1 (β) · 2026-11-27

        ### General
        - 🔄 Technical foundation updated.
        - 🔒 Security updates of the components used.

        ## v2026.11.12.13.557 (β)

        What this beta is about, in a short paragraph
        over two lines.

        ### ✨ New

        - **First thing:** does something
          and goes on on a second line.
        - Second thing.

        ### 🔧 Fix

        - Crash fixed.

        ## v2026.11.11.2.9

        ### 🔒 Security

        - Hardened.

        ## v2026.11.7 (0.11 α)

        ### ✨ New

        - Older nightly.

        ## v2026.11.1 (19.31258 β)

        Old beta.

        ### ✨ New

        - Old beta thing.

        ## v2026.11.0 (4.7)

        ### 🔄 Changed

        - Old release heading form.

        ---

        <a name="deutsch"></a>
        ## Deutsch

        ## v2026.11.14.1.1 (β) · 2026-11-28 · Unraid

        ### Skizze
        - ✨ **Neu:** Rechteck mit zwei Klicks zeichnen.

        ### 🛠️ Für Admins

        **Einstellungen**
        - ✨ **Neu:** Die Update-Suche kann täglich laufen.

        ### Allgemein
        - 🔧 Mehrere kleine Fehler behoben.

        ## v2026.11.12.13.557 (β)

        Worum es in dieser Beta geht.

        ### ✨ Neu

        - **Erstes:** tut etwas.

        ### 🔧 Behoben

        - Absturz behoben.
        """;

    [Fact]
    public void The_new_heading_form_is_found_with_summary_categories_and_continued_bullets()
    {
        var entry = ChangelogParser.FindEntry(Changelog, "en", "v2026.11.12", "v2026.11.12.13.557", "beta");
        Assert.NotNull(entry);
        Assert.Equal("What this beta is about, in a short paragraph over two lines.", entry.Summary);
        // The older form: the heading names the category, the lines carry no area
        Assert.Equal(["new", "new", "fixed"], entry.Lines.Select(l => l.Category));
        Assert.All(entry.Lines, l => Assert.Null(l.Area));
        Assert.All(entry.Lines, l => Assert.False(l.Maintenance));
        Assert.Equal("**First thing:** does something and goes on on a second line.", entry.Lines[0].Text);
        Assert.Equal("Second thing.", entry.Lines[1].Text);
    }

    [Fact]
    public void A_grouped_entry_gives_area_category_audience_and_maintenance_per_line()
    {
        var entry = ChangelogParser.FindEntry(Changelog, "en", "v2026.11.14", "v2026.11.14.1.1", "beta");
        Assert.NotNull(entry);
        Assert.Equal("v2026.11.14.1.1 (β)", entry.Version);
        Assert.Equal("2026-11-28", entry.Date);
        Assert.Null(entry.Summary);

        Assert.Equal(
            [("Sketch", "new", "all", false), ("Sketch", "fixed", "all", false), ("Modeling", "changed", "all", false), ("Settings", "new", "admin", false), (null, "fixed", "all", true)],
            entry.Lines.Select(l => (l.Area, l.Category, l.Audience, l.Maintenance)));
        Assert.Equal("Draw a rectangle with two clicks.", entry.Lines[0].Text);
        Assert.Equal("Dimensions no longer jump when the view is turned.", entry.Lines[1].Text);
        Assert.Equal("Several small bugs fixed.", entry.Lines[^1].Text);

        var german = ChangelogParser.FindEntry(Changelog, "de", "v2026.11.14", "v2026.11.14.1.1", "beta");
        Assert.NotNull(german);
        Assert.Equal([("Skizze", "new", "all"), ("Einstellungen", "new", "admin"), (null, "fixed", "all")], german.Lines.Select(l => (l.Area, l.Category, l.Audience)));
    }

    [Fact]
    public void A_person_who_is_not_an_admin_never_receives_the_admin_lines()
    {
        var entry = ChangelogParser.FindEntry(Changelog, "en", "v2026.11.14", "v2026.11.14.1.1", "beta")!;
        Assert.Contains(entry.Lines, l => l.Audience == ChangelogAudience.Admin);
        var forUser = entry.ForAudience(admin: false);
        Assert.DoesNotContain(forUser.Lines, l => l.Audience == ChangelogAudience.Admin);
        Assert.Equal(4, forUser.Lines.Count);
        Assert.Equal(5, entry.ForAudience(admin: true).Lines.Count);
    }

    [Fact]
    public void An_entry_with_only_maintenance_lines_has_no_user_content()
    {
        var maintenance = ChangelogParser.FindEntry(Changelog, "en", "v2026.11.13", "v2026.11.13.1.1", "beta")!;
        Assert.Equal(["changed", "security"], maintenance.Lines.Select(l => l.Category));
        Assert.All(maintenance.Lines, l => Assert.True(l.Maintenance));
        Assert.False(maintenance.HasUserContent);

        // An admin-only line counts for an admin but not for a user
        var grouped = ChangelogParser.FindEntry(Changelog, "en", "v2026.11.14", "v2026.11.14.1.1", "beta")!;
        Assert.True(grouped.ForAudience(admin: false).HasUserContent);
        var onlyAdmin = grouped with { Lines = grouped.Lines.Where(l => l.Audience == ChangelogAudience.Admin || l.Maintenance).ToList() };
        Assert.True(onlyAdmin.ForAudience(admin: true).HasUserContent);
        Assert.False(onlyAdmin.ForAudience(admin: false).HasUserContent);
    }

    [Fact]
    public void The_whole_history_is_read_newest_first_with_version_and_date()
    {
        var english = ChangelogParser.ReadAll(Changelog, "en");
        Assert.Equal(
            ["v2026.11.14.1.1 (β)", "v2026.11.13.1.1 (β)", "v2026.11.12.13.557 (β)", "v2026.11.11.2.9", "v2026.11.7 (0.11 α)", "v2026.11.1 (19.31258 β)", "v2026.11.0 (4.7)"],
            english.Select(e => e.Version));
        Assert.Equal(["2026-11-28", "2026-11-27", null, null, null, null, null], english.Select(e => e.Date));
        Assert.Equal(["v2026.11.14.1.1 (β)", "v2026.11.12.13.557 (β)"], ChangelogParser.ReadAll(Changelog, "de").Select(e => e.Version));
    }

    [Fact]
    public void A_product_area_called_security_stays_an_area_and_only_an_emoji_heading_is_a_category()
    {
        var notes = """
            ## English

            ### Security
            - 🔧 **Fix:** Sessions end when a password is reset.

            ### 🔒 Security

            - Hardened.

            ## Deutsch

            ### Sicherheit
            - ✨ **Neu:** Zwei-Faktor-Anmeldung.
            """;
        var english = Assert.Single(ChangelogParser.ReadReleaseNotes(notes, "en", "v2026.11.14.1.1 (β)"));
        Assert.Equal([("Security", "fixed"), (null, "security")], english.Lines.Select(l => (l.Area, l.Category)));
        var german = Assert.Single(ChangelogParser.ReadReleaseNotes(notes, "de", "v2026.11.14.1.1 (β)"));
        Assert.Equal([("Sicherheit", "new")], german.Lines.Select(l => (l.Area, l.Category)));
    }

    [Fact]
    public void The_release_text_of_github_is_read_by_the_same_rules()
    {
        var notes = """
            ## English

            ### Sketch
            - ✨ **New:** Draw a rectangle with two clicks.

            ### 🛠️ For admins

            **Settings**
            - 🔧 **Fix:** The channel is kept.

            ## Deutsch

            ### Skizze
            - ✨ **Neu:** Rechteck mit zwei Klicks zeichnen.
            """;
        var english = Assert.Single(ChangelogParser.ReadReleaseNotes(notes, "en", "v2026.11.14.1.1 (β)"));
        Assert.Equal("v2026.11.14.1.1 (β)", english.Version);
        Assert.Equal([("Sketch", "all"), ("Settings", "admin")], english.Lines.Select(l => (l.Area, l.Audience)));
        var german = Assert.Single(ChangelogParser.ReadReleaseNotes(notes, "de", "v2026.11.14.1.1 (β)"));
        Assert.Equal("Rechteck mit zwei Klicks zeichnen.", Assert.Single(german.Lines).Text);

        // Several entries of the channel behind their own headings
        var several = """
            ## English

            ## v2026.11.14.1.1 (β) · 2026-11-28

            ### Sketch
            - ✨ **New:** Newer.

            ## v2026.11.13.1.1 (β) · 2026-11-27

            ### Sketch
            - ✨ **New:** Older.
            """;
        Assert.Equal(["Newer.", "Older."], ChangelogParser.ReadReleaseNotes(several, "en", "x").Select(e => e.Lines[0].Text));
        Assert.Empty(ChangelogParser.ReadReleaseNotes("", "en", "x"));
    }

    [Fact]
    public void Old_stamped_entries_with_category_headings_stay_readable_in_the_old_and_the_new_reader()
    {
        var entry = ChangelogParser.FindEntry(Changelog, "en", "v2026.11.1", "v2026.11.1.19.31258", "beta")!;
        Assert.Equal("Old beta.", entry.Summary);
        var line = Assert.Single(entry.Lines);
        Assert.Equal(("new", "Old beta thing.", ChangelogAudience.All), (line.Category, line.Text, line.Audience));
    }

    [Fact]
    public void The_language_block_decides()
    {
        var entry = ChangelogParser.FindEntry(Changelog, "de", "v2026.11.12", "v2026.11.12.13.557", "beta");
        Assert.NotNull(entry);
        Assert.Equal("Worum es in dieser Beta geht.", entry.Summary);
        Assert.Equal(["new", "fixed"], entry.Lines.Select(l => l.Category));
        Assert.Equal("**Erstes:** tut etwas.", entry.Lines[0].Text);
    }

    [Theory]
    // Stamped by the earlier format and left as they are
    [InlineData("v2026.11.7", "v2026.11.7.0.11", "nightly", "Older nightly.")]
    [InlineData("v2026.11.1", "v2026.11.1.19.31258", "beta", "Old beta thing.")]
    [InlineData("v2026.11.0", "v2026.11.0.4.7", "release", "Old release heading form.")]
    // The new release form, and a build without counters
    [InlineData("v2026.11.11", "v2026.11.11.2.9", "release", "Hardened.")]
    [InlineData("v2026.11.11", null, "release", "Hardened.")]
    public void Headings_of_every_form_are_found(string shortVersion, string? buildId, string channel, string firstItem)
    {
        var entry = ChangelogParser.FindEntry(Changelog, "en", shortVersion, buildId, channel);
        Assert.NotNull(entry);
        Assert.Equal(firstItem, entry.Lines[0].Text);
    }

    [Theory]
    [InlineData("v2026.11.99", "v2026.11.99.1.1", "release")]
    [InlineData("v2026.11.11", "v2026.11.11.2.9", "beta")]
    [InlineData("v2026.11.12", "v2026.11.12.13.557", "nightly")]
    [InlineData("v2026.11.11", "v2026.11.11.7.7", "release")]
    public void A_version_without_a_matching_entry_finds_nothing(string shortVersion, string buildId, string channel) =>
        Assert.Null(ChangelogParser.FindEntry(Changelog, "en", shortVersion, buildId, channel));

    [Fact]
    public void The_real_changelog_of_this_repository_is_found()
    {
        var file = Path.Combine(RepoRoot.Find()!, "CHANGELOG.md");
        var entry = ChangelogParser.FindEntry(File.ReadAllText(file), "en", "v2026.11.7", "v2026.11.7.0.11", "nightly");
        Assert.NotNull(entry);
        Assert.True(entry.Lines.Count(l => l.Category == "new") > 3);
    }
}

public sealed class WhatsNewFixture : ServerFixture
{
    public string VersionFile => Path.Combine(DataDir, "version.txt");

    public string ChangelogFile => Path.Combine(DataDir, "CHANGELOG.md");

    public string HandbookDir => Path.Combine(DataDir, "docs-handbuch");

    public void SetVersion(string shortVersion, string buildId) => File.WriteAllText(VersionFile, $"{shortVersion}\n{buildId}\n");

    public const string Changelog = """
        <a name="english"></a>
        ## English

        ## v2026.11.40.5.5 (β)

        ### General
        - 🔧 Several small bugs fixed.

        ## v2026.11.20.5.5 (β)

        Second beta notes.

        ### Sketch
        - ✨ **New:** Newer feature.

        ### 🛠️ For admins

        **Settings**
        - ✨ **New:** Admin-only feature.

        ### General
        - 🔧 Several small bugs fixed.

        ## v2026.11.10.5.5 (β)

        ### ✨ New

        - Earlier feature.

        <a name="deutsch"></a>
        ## Deutsch

        ## v2026.11.20.5.5 (β)

        Zweite Beta.

        ### ✨ Neu

        - Neuere Funktion.
        """;

    protected override Dictionary<string, string?> Settings
    {
        get
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(ChangelogFile, Changelog);
            SetVersion("v2026.11.10", "v2026.11.10.5.5");
            var settings = base.Settings;
            settings["APP_CHANNEL"] = "beta";
            settings["VERSION_FILE"] = VersionFile;
            settings["CHANGELOG_FILE"] = ChangelogFile;
            settings["HANDBOOK_DIR"] = HandbookDir;
            return settings;
        }
    }
}

public sealed class WhatsNewEndpointTests(WhatsNewFixture server) : IClassFixture<WhatsNewFixture>
{
    private static async Task<bool> ShowAsync(TestClient client, string lang = "en") =>
        (await (await client.GetAsync($"/api/whats-new?lang={lang}")).JsonAsync()).GetProperty("show").GetBoolean();

    [Fact]
    public async Task A_new_account_sees_nothing_the_update_shows_once_and_the_mark_is_per_person()
    {
        server.SetVersion("v2026.11.10", "v2026.11.10.5.5");
        // Two accounts made for this test: the mark lives in the account, and the other tests of this class move the mark of the first
        // (the order of the tests of a class is not fixed), so the first is not "a new account" here
        var (first, _) = await server.UserAsync(await server.AdminAsync(), "whatsnew-first");
        var (other, _) = await server.UserAsync(await server.AdminAsync(), "whatsnew-other");

        Assert.False(await ShowAsync(first));
        Assert.False(await ShowAsync(other));

        // The first contact set the mark; now an update arrives
        server.SetVersion("v2026.11.20", "v2026.11.20.5.5");
        var body = await (await first.GetAsync("/api/whats-new?lang=en")).JsonAsync();
        Assert.True(body.GetProperty("show").GetBoolean());
        Assert.Equal("v2026.11.20.5.5 (β)", body.GetProperty("version").GetString());
        Assert.Equal("Second beta notes.", body.GetProperty("summary").GetString());
        Assert.Equal("Newer feature.", body.GetProperty("lines")[0].GetProperty("text").GetString());
        // The person is not an admin: the admin line is not part of the answer
        Assert.DoesNotContain(body.GetProperty("lines").EnumerateArray(), l => l.GetProperty("audience").GetString() == "admin");

        // Language of the UI
        var german = await (await first.GetAsync("/api/whats-new?lang=de")).JsonAsync();
        Assert.Equal("Zweite Beta.", german.GetProperty("summary").GetString());

        (await first.PostAsync("/api/whats-new/seen")).EnsureSuccessStatusCode();
        Assert.False(await ShowAsync(first));
        // Another person has not seen it yet
        Assert.True(await ShowAsync(other));
    }

    [Fact]
    public async Task A_version_without_an_entry_shows_nothing_but_the_later_call_answers_for_a_version_with_one()
    {
        var admin = await server.AdminAsync();
        server.SetVersion("v2026.11.10", "v2026.11.10.5.5");
        await ShowAsync(admin);

        server.SetVersion("v2026.11.30", "v2026.11.30.5.5");
        Assert.False(await ShowAsync(admin));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/whats-new/current?lang=en")).StatusCode);

        server.SetVersion("v2026.11.20", "v2026.11.20.5.5");
        var later = await admin.GetAsync("/api/whats-new/current?lang=en");
        Assert.Equal(HttpStatusCode.OK, later.StatusCode);
        var body = await later.JsonAsync();
        Assert.False(body.GetProperty("show").GetBoolean());
        Assert.Equal("Newer feature.", body.GetProperty("lines")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task A_person_who_is_not_an_admin_never_gets_the_admin_lines_and_the_admin_does()
    {
        server.SetVersion("v2026.11.20", "v2026.11.20.5.5");
        var admin = await server.AdminAsync();
        var (person, _) = await server.UserAsync(admin, "whatsnew-audience");

        foreach (var path in new[] { "/api/whats-new/current?lang=en", "/api/whats-new/history?lang=en" })
        {
            var forAdmin = (await (await admin.GetAsync(path)).JsonAsync()).ToString();
            var forPerson = (await (await person.GetAsync(path)).JsonAsync()).ToString();
            Assert.Contains("Admin-only feature.", forAdmin, StringComparison.Ordinal);
            Assert.DoesNotContain("Admin-only feature.", forPerson, StringComparison.Ordinal);
            Assert.DoesNotContain("\"admin\"", forPerson, StringComparison.Ordinal);
            Assert.Contains("Newer feature.", forPerson, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_version_with_only_maintenance_lines_opens_nothing_but_can_be_read_later()
    {
        var (person, _) = await server.UserAsync(await server.AdminAsync(), "whatsnew-maintenance");
        server.SetVersion("v2026.11.20", "v2026.11.20.5.5");
        Assert.False(await ShowAsync(person));
        (await person.PostAsync("/api/whats-new/seen")).EnsureSuccessStatusCode();

        server.SetVersion("v2026.11.40", "v2026.11.40.5.5");
        Assert.False(await ShowAsync(person));
        var later = await (await person.GetAsync("/api/whats-new/current?lang=en")).JsonAsync();
        Assert.Equal("Several small bugs fixed.", later.GetProperty("lines")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task The_history_lists_every_entry_of_the_channel_file_newest_first_in_the_language()
    {
        var admin = await server.AdminAsync();
        var history = await (await admin.GetAsync("/api/whats-new/history?lang=en")).JsonAsync();
        Assert.Equal("beta", history.GetProperty("channel").GetString());
        Assert.Equal(["v2026.11.40.5.5 (β)", "v2026.11.20.5.5 (β)", "v2026.11.10.5.5 (β)"], history.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("version").GetString()));
        var german = await (await admin.GetAsync("/api/whats-new/history?lang=de")).JsonAsync();
        Assert.Equal(["v2026.11.20.5.5 (β)"], german.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("version").GetString()));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/whats-new/history?lang=fr")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.Client().GetAsync("/api/whats-new/history?lang=en")).StatusCode);
    }

    [Fact]
    public async Task An_older_version_after_a_restore_does_not_bring_back_old_notes()
    {
        var admin = await server.AdminAsync();
        server.SetVersion("v2026.11.20", "v2026.11.20.5.5");
        await ShowAsync(admin);
        (await admin.PostAsync("/api/whats-new/seen")).EnsureSuccessStatusCode();

        server.SetVersion("v2026.11.10", "v2026.11.10.5.5");
        Assert.False(await ShowAsync(admin));
    }

    [Fact]
    public async Task The_language_is_checked_and_signing_in_is_required()
    {
        var admin = await server.AdminAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/whats-new?lang=fr")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.Client().GetAsync("/api/whats-new")).StatusCode);
    }

    private void EmptyManualFolder(string language)
    {
        var folder = Path.Combine(server.HandbookDir, language);
        Directory.CreateDirectory(folder);
        foreach (var file in Directory.GetFiles(folder)) File.Delete(file);
    }

    [Fact]
    public async Task The_manual_is_reported_missing_until_it_exists_then_served_inline()
    {
        var admin = await server.AdminAsync();
        // Other tests of this class leave manuals behind (in either language): start from empty folders, whatever ran before
        EmptyManualFolder("de");
        EmptyManualFolder("en");

        var missing = await admin.GetAsync("/api/docs/handbook?lang=de");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("handbook.not_available", await missing.CodeAsync());

        var about = await (await server.Client().GetAsync("/api/about")).JsonAsync();
        Assert.False(about.GetProperty("handbook").GetProperty("de").GetBoolean());
        Assert.False(about.GetProperty("handbookPdf").GetProperty("de").GetBoolean());
        Assert.StartsWith("https://github.com/", about.GetProperty("sourceUrl").GetString(), StringComparison.Ordinal);
        Assert.Equal("/third-party-licenses.json", about.GetProperty("thirdPartyLicensesUrl").GetString());
        Assert.Equal("AGPL-3.0-only", about.GetProperty("license").GetString());

        await File.WriteAllBytesAsync(Path.Combine(server.HandbookDir, "de", "Vitafolio-Handbuch.pdf"), "%PDF-1.7 test"u8.ToArray(), TestContext.Current.CancellationToken);
        var present = await admin.GetAsync("/api/docs/handbook?lang=de");
        Assert.Equal(HttpStatusCode.OK, present.StatusCode);
        Assert.Equal("application/pdf", present.Content.Headers.ContentType!.MediaType);
        Assert.Equal("inline", present.Content.Headers.ContentDisposition!.DispositionType);
        Assert.StartsWith("%PDF", await present.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/docs/handbook?lang=en")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/docs/handbook?lang=../../")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.Client().GetAsync("/api/docs/handbook?lang=de")).StatusCode);
    }

    private static readonly string ManualPage =
        "<!doctype html>\n<html lang=\"de\" data-theme=\"auto\">\n<head><meta charset=\"utf-8\"><title>Handbuch</title></head>\n<body><h1 id=\"anschreiben\">Anschreiben</h1></body>\n</html>\n";

    [Fact]
    public async Task The_manual_to_read_in_the_app_is_served_with_its_own_strict_policy_and_the_colours_of_the_theme()
    {
        var admin = await server.AdminAsync();
        var folder = Path.Combine(server.HandbookDir, "de");
        Directory.CreateDirectory(folder);
        foreach (var file in Directory.GetFiles(folder, "*.html")) File.Delete(file);

        // Missing: a plain "not part of this version" answer, and the facts of the build say so
        var missing = await admin.GetAsync("/api/docs/handbook/html?lang=de");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("handbook.not_available", await missing.CodeAsync());
        var before = await (await server.Client().GetAsync("/api/about")).JsonAsync();
        Assert.False(before.GetProperty("handbook").GetProperty("de").GetBoolean());

        await File.WriteAllTextAsync(Path.Combine(folder, "Vitafolio-Handbuch.html"), ManualPage, TestContext.Current.CancellationToken);
        var about = await (await server.Client().GetAsync("/api/about")).JsonAsync();
        Assert.True(about.GetProperty("handbook").GetProperty("de").GetBoolean());
        Assert.False(about.GetProperty("handbook").GetProperty("en").GetBoolean());

        var page = await admin.GetAsync("/api/docs/handbook/html?lang=de");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType!.MediaType);
        Assert.Equal("inline", page.Content.Headers.ContentDisposition!.DispositionType);
        // Without a theme the system setting decides: the file is sent as it is
        Assert.Equal(ManualPage, await page.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        // The page may be framed by this app only, can run nothing and load nothing but its own inline style and data pictures
        Assert.Equal("SAMEORIGIN", page.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("nosniff", page.Headers.GetValues("X-Content-Type-Options").Single());
        var policy = page.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Equal(SecurityMiddleware.ManualContentSecurityPolicy, policy);
        Assert.Contains("default-src 'none'", policy);
        Assert.Contains("frame-ancestors 'self'", policy);
        Assert.DoesNotContain("script-src", policy);
        Assert.DoesNotContain("'unsafe-eval'", policy);
        Assert.DoesNotContain("connect-src", policy);

        // The theme of the app goes into the page; anything else is ignored
        var dark = await (await admin.GetAsync("/api/docs/handbook/html?lang=de&theme=dark")).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ManualPage.Replace("data-theme=\"auto\"", "data-theme=\"dark\"", StringComparison.Ordinal), dark);
        var light = await (await admin.GetAsync("/api/docs/handbook/html?lang=de&theme=light")).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("data-theme=\"light\"", light);
        var odd = await (await admin.GetAsync("/api/docs/handbook/html?lang=de&theme=%22%3E%3Cscript%3E")).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ManualPage, odd);

        // Language and sign-in are checked like for the PDF
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/docs/handbook/html?lang=en")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/docs/handbook/html?lang=../../")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.Client().GetAsync("/api/docs/handbook/html?lang=de")).StatusCode);

        // The other tests of this class count on a folder without the page
        File.Delete(Path.Combine(folder, "Vitafolio-Handbuch.html"));
    }

    [Fact]
    public async Task Only_the_manual_page_may_be_framed_every_other_answer_forbids_it()
    {
        var admin = await server.AdminAsync();
        var other = await admin.GetAsync("/api/docs/handbook?lang=de");
        Assert.Equal("DENY", other.Headers.GetValues("X-Frame-Options").Single());
        Assert.Contains("frame-ancestors 'none'", other.Headers.GetValues("Content-Security-Policy").Single());
        var api = await admin.GetAsync("/api/auth/me");
        Assert.Equal("DENY", api.Headers.GetValues("X-Frame-Options").Single());
    }

    [Fact]
    public async Task The_pdf_is_reported_separately_for_the_download()
    {
        Directory.CreateDirectory(Path.Combine(server.HandbookDir, "en"));
        foreach (var file in Directory.GetFiles(Path.Combine(server.HandbookDir, "en"))) File.Delete(file);
        await File.WriteAllBytesAsync(Path.Combine(server.HandbookDir, "en", "Vitafolio-Handbook.pdf"), "%PDF-1.7 test"u8.ToArray(), TestContext.Current.CancellationToken);

        var about = await (await server.Client().GetAsync("/api/about")).JsonAsync();
        Assert.True(about.GetProperty("handbookPdf").GetProperty("en").GetBoolean());
        // The PDF alone is not a manual to read in the app
        Assert.False(about.GetProperty("handbook").GetProperty("en").GetBoolean());
    }

    [Fact]
    public void The_public_repository_is_read_from_branding_json() => Assert.Contains('/', Branding.Repository);
}

public sealed class WhatsNewDevBuildTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    [Fact]
    public async Task A_development_build_shows_nothing_and_sets_no_mark()
    {
        var admin = await server.AdminAsync();
        Assert.False((await (await admin.GetAsync("/api/whats-new?lang=en")).JsonAsync()).GetProperty("show").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/whats-new/current?lang=en")).StatusCode);
        (await admin.PostAsync("/api/whats-new/seen")).EnsureSuccessStatusCode();
    }
}
