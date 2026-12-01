using Cv.Server.Backups;
using Cv.Server.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace Cv.Server.Tests;

/// <summary>
/// The default rotation keeps exactly two automatic backups (manual ones are outside it, see the retention tests). The order is what matters: the new one is complete and verified first, only then does the
/// oldest surplus one go - and a failed run touches nothing. Uses the low-limits server so a run can be made to fail on purpose.
/// </summary>
public sealed class BackupRotationTests(LowBackupLimitsFixture server) : IClassFixture<LowBackupLimitsFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private BackupService Backups => server.Factory.Services.GetRequiredService<BackupService>();

    private string[] RecentFiles() =>
        Directory.GetFiles(Path.Combine(server.DataDir, "backups", "recent"), "app-*").Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!;

    /// <summary>A change of the content, so the next backup is not skipped as "unchanged".</summary>
    private async Task ChangeAsync(TestClient admin, string name) => await server.UserAsync(admin, name);

    [Fact]
    public async Task Three_backups_in_a_row_leave_the_two_newest_and_a_failed_third_leaves_both_old_ones()
    {
        var admin = await server.AdminAsync();
        var first = await Backups.RunAsync(BackupKinds.Scheduled, force: false, Ct);
        await ChangeAsync(admin, "rotation1");
        var second = await Backups.RunAsync(BackupKinds.Scheduled, force: false, Ct);
        Assert.Equal(BackupOutcome.Created, first.Outcome);
        Assert.Equal(BackupOutcome.Created, second.Outcome);
        Assert.Equal(2, RecentFiles().Length);

        // Fails while the archive is being made: the data is over the file limit (5). Nothing may be pruned for it
        var before = RecentFiles();
        var folder = Path.Combine(server.DataDir, "attachments", "rotation");
        Directory.CreateDirectory(folder);
        try
        {
            for (var i = 0; i < 10; i++) await File.WriteAllBytesAsync(Path.Combine(folder, $"{i}.pdf"), [1], Ct);
            var failed = await Backups.RunAsync(BackupKinds.Scheduled, force: true, Ct);
            Assert.Equal(BackupOutcome.Failed, failed.Outcome);
            Assert.Equal(before, RecentFiles());
            Assert.Empty(Directory.GetFiles(Path.Combine(server.DataDir, "backups", "recent"), ".tmp-*"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        // A third that works replaces the oldest of the two
        await ChangeAsync(admin, "rotation2");
        var third = await Backups.RunAsync(BackupKinds.Scheduled, force: false, Ct);
        Assert.Equal(BackupOutcome.Created, third.Outcome);
        var after = RecentFiles();
        Assert.Equal(2, after.Length);
        Assert.Contains(second.Entry!.File, after);
        Assert.Contains(third.Entry!.File, after);
        Assert.DoesNotContain(first.Entry!.File, after);
        Assert.Empty(Directory.GetFiles(Path.Combine(server.DataDir, "backups", "daily")));
    }

    [Fact]
    public void Retention_ignores_safety_backups_when_counting_and_deleting()
    {
        var now = new DateTime(2026, 11, 8, 12, 0, 0);
        string Recent(int hoursAgo, string kind) => $"/b/recent/app-{now.AddHours(-hoursAgo):yyyyMMdd-HHmmss}-{kind}.zip";
        var recent = new[] { Recent(0, "scheduled"), Recent(1, "pre-restore"), Recent(2, "scheduled"), Recent(3, "scheduled") };

        var deleted = BackupService.Retention.ToDelete(recent, [], now, keepRecent: 2, keepDailyDays: 0).ToList();

        Assert.Equal([recent[3]], deleted);
    }

    [Fact]
    public void Manual_backups_are_never_deleted_and_do_not_push_automatic_ones_out()
    {
        var now = new DateTime(2026, 11, 30, 12, 0, 0);
        string Recent(int hoursAgo, string kind) => $"/b/recent/app-{now.AddHours(-hoursAgo):yyyyMMdd-HHmmss}-{kind}.zip";
        // Five manual ones (the oldest a year old) between the automatic ones: only the automatic surplus goes
        var manual = new[] { Recent(0, "manual"), Recent(1, "manual"), Recent(2, "manual"), Recent(3, "manual"), $"/b/recent/app-{now.AddYears(-1):yyyyMMdd-HHmmss}-manual.zip" };
        var automatic = new[] { Recent(4, "start"), Recent(5, "shutdown"), Recent(6, "scheduled") };

        var deleted = BackupService.Retention.ToDelete([.. manual, .. automatic], [], now, keepRecent: 2, keepDailyDays: 0).ToList();

        Assert.Equal([automatic[2]], deleted);

        // The daily folder: the manual exemption belongs to the recent tier only. A manual copy there is a leftover of an earlier version (new
        // manual copies get no daily copy) and expires like the automatic ones; a safety copy stays whatever the number of days
        var daily = new[]
        {
            $"/b/daily/app-{now.AddDays(-400):yyyyMMdd-HHmmss}-manual.zip",
            $"/b/daily/app-{now.AddDays(-400):yyyyMMdd-HHmmss}-start.zip",
            $"/b/daily/app-{now.AddDays(-400):yyyyMMdd-HHmmss}-pre-update.zip",
            $"/b/daily/app-{now.AddDays(-10):yyyyMMdd-HHmmss}-manual.zip",
        };
        Assert.Equal([daily[0], daily[1]], BackupService.Retention.ToDelete([], daily, now, 2, keepDailyDays: 60).ToList());
        Assert.Equal([daily[0], daily[1], daily[3]], BackupService.Retention.ToDelete([], daily, now, 2, keepDailyDays: 0).ToList());
    }
}

/// <summary>Own server, so the exact file list is known.</summary>
public sealed class BackupSafetyRotationTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private BackupService Backups => server.Factory.Services.GetRequiredService<BackupService>();

    private string[] RecentFiles() =>
        Directory.GetFiles(Path.Combine(server.DataDir, "backups", "recent"), "app-*").Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!;

    private async Task ChangeAsync(TestClient admin, string name) => await server.UserAsync(admin, name);

    [Fact]
    public async Task The_safety_backup_is_outside_the_rotation_and_older_ones_go_after_a_successful_restore()
    {
        var admin = await server.AdminAsync();
        await ChangeAsync(admin, "safety1");
        var a = await Backups.RunAsync(BackupKinds.Scheduled, force: false, Ct);
        await ChangeAsync(admin, "safety2");
        var b = await Backups.RunAsync(BackupKinds.Scheduled, force: false, Ct);
        var safety1 = await Backups.RunAsync(BackupKinds.PreRestore, force: true, Ct);
        await ChangeAsync(admin, "safety3");
        var c = await Backups.RunAsync(BackupKinds.Scheduled, force: false, Ct);

        // The safety copy neither counted (a was still there until c arrived) nor was it pruned
        var files = RecentFiles();
        Assert.Contains(safety1.Entry!.File, files);
        Assert.Contains(b.Entry!.File, files);
        Assert.Contains(c.Entry!.File, files);
        Assert.DoesNotContain(a.Entry!.File, files);
        Assert.Equal(3, files.Length);

        // A restore that succeeded keeps only its own safety backup
        var safety2 = await Backups.RunAsync(BackupKinds.PreRestore, force: true, Ct);
        Backups.RemoveOlderSafetyBackups(safety2.Entry!);
        files = RecentFiles();
        Assert.DoesNotContain(safety1.Entry.File, files);
        Assert.Contains(safety2.Entry!.File, files);
        Assert.Contains(b.Entry.File, files);
        Assert.Contains(c.Entry.File, files);
    }
}

/// <summary>Own server again (the file list must be exactly known): a manual backup is outside the rotation of the automatic ones.</summary>
public sealed class BackupManualRetentionTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private BackupService Backups => server.Factory.Services.GetRequiredService<BackupService>();

    private string[] RecentFiles() =>
        Directory.GetFiles(Path.Combine(server.DataDir, "backups", "recent"), "app-*").Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!;

    [Fact]
    public async Task A_manual_backup_survives_the_rotation_of_the_automatic_ones()
    {
        var admin = await server.AdminAsync();
        await server.UserAsync(admin, "manual1");
        var manual = await Backups.RunAsync(BackupKinds.Manual, force: false, Ct);
        var automatic = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            await server.UserAsync(admin, $"manual-auto{i}");
            automatic.Add((await Backups.RunAsync(BackupKinds.Scheduled, force: false, Ct)).Entry!.File);
        }

        var files = RecentFiles();
        Assert.Contains(manual.Entry!.File, files);
        // The default keeps the two newest automatic ones; the manual one is not counted among them
        Assert.Equal(3, files.Length);
        Assert.Contains(automatic[2], files);
        Assert.Contains(automatic[3], files);

        // A second manual one next to it: both stay, however many automatic ones come after
        await server.UserAsync(admin, "manual2");
        var second = await Backups.RunAsync(BackupKinds.Manual, force: false, Ct);
        await server.UserAsync(admin, "manual-auto4");
        await Backups.RunAsync(BackupKinds.Scheduled, force: false, Ct);
        files = RecentFiles();
        Assert.Contains(manual.Entry.File, files);
        Assert.Contains(second.Entry!.File, files);
        Assert.Equal(4, files.Length);
    }
}
