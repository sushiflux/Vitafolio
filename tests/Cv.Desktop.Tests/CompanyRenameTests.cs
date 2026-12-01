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
        var result = Paths().PrepareDataFolder();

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
        var result = TwoPrevious().PrepareDataFolder();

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
