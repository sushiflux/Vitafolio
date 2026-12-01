// Copyright (c) 2026 SushiFlux
using Cv.Desktop.Hosting;
using Cv.Server.Configuration;

namespace Cv.Desktop.Tests;

/// <summary>
/// The data folder of the Windows program is %LOCALAPPDATA%\&lt;Company&gt;\&lt;Product&gt;; when the company name changes (branding.json
/// "previousCompanies"), the folder of the earlier name is moved once - all at once, never merged, never lost.
/// </summary>
public sealed class CompanyRenameTests : IDisposable
{
    private readonly string _local = Path.Combine(Path.GetTempPath(), "cv-rename-tests", Guid.NewGuid().ToString("N"));

    private string OldFolder => Path.Combine(_local, "Old Company", "Product");

    private string NewFolder => Path.Combine(_local, "New Company", "Product");

    private DesktopPaths Paths(string? legacy = null) => new(NewFolder, legacy, [OldFolder]);

    private void FillOld(string? folder = null, string content = "database")
    {
        var root = folder ?? OldFolder;
        Directory.CreateDirectory(Path.Combine(root, "keys"));
        Directory.CreateDirectory(Path.Combine(root, "backups"));
        Directory.CreateDirectory(Path.Combine(root, "webview", "EBWebView"));
        File.WriteAllText(Path.Combine(root, "app.db"), content);
        File.WriteAllText(Path.Combine(root, "keys", "jwt-signing.key"), "key");
        File.WriteAllText(Path.Combine(root, "backups", "one.zip"), "backup");
        File.WriteAllText(Path.Combine(root, "webview", "EBWebView", "cookies"), "cookie");
        File.WriteAllText(Path.Combine(root, "window.json"), "{}");
    }

    [Fact]
    public void The_whole_folder_of_the_earlier_company_name_moves_once_and_the_empty_company_folder_goes()
    {
        FillOld();

        var result = Paths().PrepareDataFolder();

        Assert.Null(result.Problem);
        Assert.NotNull(result.LogMessage);
        Assert.Equal(NewFolder, result.Paths.DataDirectory);
        Assert.Equal("database", File.ReadAllText(Path.Combine(NewFolder, "app.db")));
        Assert.Equal("key", File.ReadAllText(Path.Combine(NewFolder, "keys", "jwt-signing.key")));
        Assert.Equal("backup", File.ReadAllText(Path.Combine(NewFolder, "backups", "one.zip")));
        Assert.Equal("cookie", File.ReadAllText(Path.Combine(NewFolder, "webview", "EBWebView", "cookies")));
        Assert.False(Directory.Exists(OldFolder));
        Assert.False(Directory.Exists(Path.GetDirectoryName(OldFolder)), "the company folder is empty and is removed");

        // The second start finds nothing to do
        Assert.Null(Paths().PrepareDataFolder().LogMessage);
    }

    [Fact]
    public void The_company_folder_stays_when_it_holds_something_else()
    {
        FillOld();
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(OldFolder)!, "other.txt"), "x");

        Assert.Null(Paths().PrepareDataFolder().Problem);

        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(OldFolder)!, "other.txt")));
    }

    [Fact]
    public void An_existing_new_folder_is_never_merged_or_overwritten()
    {
        FillOld();
        Directory.CreateDirectory(NewFolder);
        File.WriteAllText(Path.Combine(NewFolder, "app.db"), "newer database");

        var result = Paths().PrepareDataFolder();

        Assert.Null(result.Problem);
        Assert.Equal(NewFolder, result.Paths.DataDirectory);
        Assert.Contains(OldFolder, result.LogMessage);
        Assert.Contains(NewFolder, result.LogMessage);
        Assert.Equal("newer database", File.ReadAllText(Path.Combine(NewFolder, "app.db")));
        Assert.Equal("database", File.ReadAllText(Path.Combine(OldFolder, "app.db")));
        Assert.False(File.Exists(Path.Combine(NewFolder, "keys", "jwt-signing.key")));
    }

    [Fact]
    public void A_folder_without_data_is_left_alone()
    {
        Directory.CreateDirectory(Path.Combine(OldFolder, "logs"));

        var result = Paths().PrepareDataFolder();

        Assert.Null(result.LogMessage);
        Assert.Null(result.Problem);
        Assert.True(Directory.Exists(OldFolder));
        Assert.False(Directory.Exists(Path.GetDirectoryName(NewFolder)));
    }

    [Fact]
    public void A_failed_move_loses_nothing_and_the_program_runs_on_the_old_folder()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows refuses to rename a folder with an open file; other systems do not");
        FillOld();

        // Another program has the database open (no sharing): the rename of the folder cannot succeed
        using var held = new FileStream(Path.Combine(OldFolder, "app.db"), FileMode.Open, FileAccess.Read, FileShare.None);
        var result = Paths().PrepareDataFolder(ShortRetry);

        Assert.NotNull(result.Problem);
        Assert.Equal(OldFolder, result.Problem.From);
        Assert.Equal(NewFolder, result.Problem.To);
        Assert.False(string.IsNullOrWhiteSpace(result.Problem.Reason));
        Assert.Equal(OldFolder, result.Paths.DataDirectory);
        Assert.False(Directory.Exists(NewFolder), "nothing arrived half-way");
        Assert.True(File.Exists(Path.Combine(OldFolder, "keys", "jwt-signing.key")));
        Assert.True(File.Exists(Path.Combine(OldFolder, "backups", "one.zip")));

        // After the other program let go, the next start moves everything
        held.Dispose();
        var again = Paths().PrepareDataFolder();
        Assert.Null(again.Problem);
        Assert.Equal("database", File.ReadAllText(Path.Combine(NewFolder, "app.db")));
    }

    /// <summary>Short enough that a test with a handle that never goes away stays fast; still several attempts.</summary>
    private static readonly DesktopPaths.MoveRetry ShortRetry = new(TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(100));

    [Fact]
    public async Task A_file_held_for_a_moment_after_the_previous_program_ended_is_waited_for_and_the_move_succeeds()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows refuses to rename a folder with an open file; other systems do not");
        FillOld();

        // The leftover of the previous program (its WebView2 browser process) still has a file of its profile open and lets go a moment later
        var held = new FileStream(Path.Combine(OldFolder, "webview", "EBWebView", "cookies"), FileMode.Open, FileAccess.Read, FileShare.None);
        var cancel = TestContext.Current.CancellationToken;
        var release = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(700), cancel);
            await held.DisposeAsync();
        }, cancel);

        // The move blocks while it waits; it runs beside the release, as at a real start
        var result = await Task.Run(() => Paths().PrepareDataFolder(new DesktopPaths.MoveRetry(TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(100))), cancel);
        await release;

        Assert.Null(result.Problem);
        Assert.Equal(NewFolder, result.Paths.DataDirectory);
        Assert.Equal("database", File.ReadAllText(Path.Combine(NewFolder, "app.db")));
        Assert.Equal("cookie", File.ReadAllText(Path.Combine(NewFolder, "webview", "EBWebView", "cookies")));
        Assert.False(Directory.Exists(OldFolder));
        Assert.Matches(@"\d+ Versuche in \d+,\d Sekunden", result.LogMessage);
    }

    [Fact]
    public void A_handle_that_stays_open_ends_the_bounded_retry_with_nothing_moved_and_the_attempts_in_the_log()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows refuses to rename a folder with an open file; other systems do not");
        FillOld();

        // Shared for reading, writing and deleting - Windows still refuses the folder rename while it is open
        using var held = new FileStream(Path.Combine(OldFolder, "keys", "jwt-signing.key"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = Paths().PrepareDataFolder(ShortRetry);
        clock.Stop();

        Assert.NotNull(result.Problem);
        Assert.Equal(OldFolder, result.Problem.From);
        Assert.Equal(OldFolder, result.Paths.DataDirectory);
        Assert.False(Directory.Exists(NewFolder), "nothing arrived half-way");
        Assert.Equal("database", File.ReadAllText(Path.Combine(OldFolder, "app.db")));
        Assert.Equal("backup", File.ReadAllText(Path.Combine(OldFolder, "backups", "one.zip")));
        Assert.Equal("cookie", File.ReadAllText(Path.Combine(OldFolder, "webview", "EBWebView", "cookies")));
        Assert.Matches(@"\(\d+ Versuche in \d+,\d Sekunden\)", result.LogMessage);
        Assert.Contains("beim nächsten Start", result.LogMessage);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"the retry is bounded (took {clock.Elapsed})");
    }

    [Fact]
    public void Without_anything_holding_the_folder_the_move_succeeds_at_the_first_attempt_without_waiting()
    {
        FillOld();

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = Paths().PrepareDataFolder();
        clock.Stop();

        Assert.Null(result.Problem);
        Assert.Contains("1 Versuch)", result.LogMessage);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"no waiting in the normal case (took {clock.Elapsed})");
    }

    [Fact]
    public void Only_failures_caused_by_another_process_are_retried()
    {
        Assert.True(DesktopPaths.IsHeldByAnotherProcess(new UnauthorizedAccessException()));
        Assert.True(DesktopPaths.IsHeldByAnotherProcess(new IOException("denied", unchecked((int)0x80070005))));
        Assert.True(DesktopPaths.IsHeldByAnotherProcess(new IOException("sharing", unchecked((int)0x80070020))));
        Assert.False(DesktopPaths.IsHeldByAnotherProcess(new IOException("exists", unchecked((int)0x800700B7))));
        Assert.False(DesktopPaths.IsHeldByAnotherProcess(new IOException("other drive", unchecked((int)0x80070011))));
        Assert.False(DesktopPaths.IsHeldByAnotherProcess(new DirectoryNotFoundException()));
    }

    [Fact]
    public void The_earlier_company_wins_over_the_old_installer_folder()
    {
        FillOld();
        var installerFolder = Path.Combine(_local, "Product");
        Directory.CreateDirectory(installerFolder);
        File.WriteAllText(Path.Combine(installerFolder, "app.db"), "very old database");
        File.WriteAllText(Path.Combine(installerFolder, "Update.exe"), "installer");

        var result = Paths(installerFolder).PrepareDataFolder();

        Assert.Null(result.Problem);
        Assert.Equal("database", File.ReadAllText(Path.Combine(NewFolder, "app.db")));
        Assert.Equal("very old database", File.ReadAllText(Path.Combine(installerFolder, "app.db")));
        Assert.True(File.Exists(Path.Combine(installerFolder, "Update.exe")));
    }

    // Two earlier company names (the real case: "SushiFlux Develop" and later "SushiFlux Development") that both left a data folder
    private string FirstOld => Path.Combine(_local, "Company One", "Product");

    private string SecondOld => Path.Combine(_local, "Company Two", "Product");

    private DesktopPaths TwoPrevious() => new(NewFolder, null, [FirstOld, SecondOld]);

    private void FillTwo(DateTime firstWritten, DateTime secondWritten)
    {
        FillOld(FirstOld, "database one");
        FillOld(SecondOld, "database two");
        File.SetLastWriteTimeUtc(Path.Combine(FirstOld, "app.db"), firstWritten);
        File.SetLastWriteTimeUtc(Path.Combine(SecondOld, "app.db"), secondWritten);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void With_two_earlier_folders_only_the_one_written_last_moves_whatever_the_list_order(bool secondIsNewer)
    {
        var older = new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);
        var newer = older.AddDays(20);
        FillTwo(secondIsNewer ? older : newer, secondIsNewer ? newer : older);
        var winner = secondIsNewer ? SecondOld : FirstOld;
        var loser = secondIsNewer ? FirstOld : SecondOld;

        var result = TwoPrevious().PrepareDataFolder();

        Assert.Null(result.Problem);
        Assert.Equal(NewFolder, result.Paths.DataDirectory);
        Assert.Equal(secondIsNewer ? "database two" : "database one", File.ReadAllText(Path.Combine(NewFolder, "app.db")));
        Assert.False(Directory.Exists(winner));
        // The other one is not merged, not moved, not touched - and the log line names it
        Assert.Equal(secondIsNewer ? "database one" : "database two", File.ReadAllText(Path.Combine(loser, "app.db")));
        Assert.True(File.Exists(Path.Combine(loser, "keys", "jwt-signing.key")));
        Assert.Contains(loser, result.LogMessage);
    }

    [Fact]
    public void With_two_earlier_folders_and_an_existing_new_one_nothing_moves_and_both_are_named()
    {
        FillTwo(DateTime.UtcNow.AddDays(-5), DateTime.UtcNow.AddDays(-2));
        Directory.CreateDirectory(NewFolder);
        File.WriteAllText(Path.Combine(NewFolder, "app.db"), "current database");

        var result = TwoPrevious().PrepareDataFolder();

        Assert.Null(result.Problem);
        Assert.Contains(FirstOld, result.LogMessage);
        Assert.Contains(SecondOld, result.LogMessage);
        Assert.Equal("current database", File.ReadAllText(Path.Combine(NewFolder, "app.db")));
        Assert.Equal("database one", File.ReadAllText(Path.Combine(FirstOld, "app.db")));
        Assert.Equal("database two", File.ReadAllText(Path.Combine(SecondOld, "app.db")));
    }

    [Fact]
    public void A_locked_newest_folder_is_reported_as_the_source_and_the_program_runs_on_it()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows refuses to rename a folder with an open file; other systems do not");
        FillTwo(DateTime.UtcNow.AddDays(-9), DateTime.UtcNow.AddDays(-1));

        using var held = new FileStream(Path.Combine(SecondOld, "app.db"), FileMode.Open, FileAccess.Read, FileShare.None);
        var result = TwoPrevious().PrepareDataFolder(ShortRetry);

        Assert.NotNull(result.Problem);
        Assert.Equal(SecondOld, result.Problem.From);
        Assert.Equal(SecondOld, result.Paths.DataDirectory);
        Assert.False(Directory.Exists(NewFolder));
        Assert.True(File.Exists(Path.Combine(FirstOld, "app.db")));
    }

    [Fact]
    public void The_real_company_names_move_to_the_new_company_folder_inside_a_temporary_local_app_data()
    {
        // A stand-in for %LOCALAPPDATA% below the temp folder: the real folder of the installed program is never touched
        var local = Path.Combine(_local, "LocalAppData");
        var product = Branding.ProductName;
        var oldFolders = Branding.PreviousCompanies.Select(company => Path.Combine(local, company, product)).ToList();
        Assert.Equal(oldFolders, Branding.PreviousDesktopDataDirectories(local));
        Assert.Equal(Path.Combine(local, Branding.Company, product), Branding.DesktopDataDirectory(local));

        // Every earlier name left a folder; the last one in the list was written last
        for (var i = 0; i < oldFolders.Count; i++)
        {
            FillOld(oldFolders[i], $"database {i}");
            File.SetLastWriteTimeUtc(Path.Combine(oldFolders[i], "app.db"), new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(i));
        }
        var paths = new DesktopPaths(Branding.DesktopDataDirectory(local), Branding.LegacyDesktopDataDirectory(local), Branding.PreviousDesktopDataDirectories(local));

        var result = paths.PrepareDataFolder();

        Assert.Null(result.Problem);
        Assert.Equal(Branding.DesktopDataDirectory(local), result.Paths.DataDirectory);
        Assert.Equal($"database {oldFolders.Count - 1}", File.ReadAllText(Path.Combine(result.Paths.DataDirectory, "app.db")));
        Assert.True(File.Exists(Path.Combine(result.Paths.DataDirectory, "keys", "jwt-signing.key")));
        Assert.Equal(oldFolders.Count - 1, oldFolders.Count(Directory.Exists));
    }

    [Fact]
    public void The_branding_names_the_earlier_company_and_the_folder_it_used()
    {
        Assert.Equal("SushiFlux", Branding.Company);
        Assert.Contains("SushiFlux Develop", Branding.PreviousCompanies);
        Assert.Contains("SushiFlux Development", Branding.PreviousCompanies);
        Assert.DoesNotContain(Branding.Company, Branding.PreviousCompanies);
        var directories = Branding.PreviousDesktopDataDirectories(@"C:\Users\someone\AppData\Local");
        Assert.Contains(Path.Combine(@"C:\Users\someone\AppData\Local", "SushiFlux Develop", Branding.ProductName), directories);
        Assert.DoesNotContain(Branding.DesktopDataDirectory(@"C:\Users\someone\AppData\Local"), directories);
    }

    public void Dispose()
    {
        if (Directory.Exists(_local)) Directory.Delete(_local, recursive: true);
    }
}
