using System.Net;
using System.Text.Json;
using Cv.Server.Backups;
using Cv.Server.Configuration;
using Cv.Server.Errors;
using Cv.Server.Tests.Support;
using Cv.Server.Updates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cv.Server.Tests;

/// <summary>
/// The update of the Windows program: the background download after a check, the states ready and booked for the close, and the restart that only a
/// person starts. The real backup service runs on the fixture's database.
/// </summary>
public sealed class UpdateInstallTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private BackupService Backups => server.Factory.Services.GetRequiredService<BackupService>();

    private MaintenanceGate Maintenance => server.Factory.Services.GetRequiredService<MaintenanceGate>();

    private sealed class FakeInstaller(bool available = true, Exception? prepareFailure = null) : IUpdateInstaller
    {
        public bool IsAvailable => available;

        public List<string> Steps { get; } = [];

        public UpdateTarget? Target { get; private set; }

        public TaskCompletionSource? HoldPrepare { get; init; }

        public async Task PrepareAsync(UpdateTarget target, Action<int> progress, CancellationToken ct)
        {
            Steps.Add("prepare");
            Target = target;
            progress(40);
            if (HoldPrepare is not null) await HoldPrepare.Task.WaitAsync(ct);
            if (prepareFailure is not null) throw prepareFailure;
        }

        public void CloseAndApply() => Steps.Add("close");

        public bool ApplyOnExit { get; private set; }

        public void SetApplyOnExit(bool apply)
        {
            ApplyOnExit = apply;
            Steps.Add(apply ? "book" : "unbook");
        }
    }

    private sealed class Lifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => CancellationToken.None;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication()
        {
        }
    }

    private static string Releases(params string[] tags) => "[" + string.Join(",", tags.Select(tag =>
        JsonSerializer.Serialize(new { tag_name = tag, draft = false, assets = new[] { new { name = UpdateChannels.PackageFeedName(ReleaseVersion.Parse(tag)!.Value) } } }))) + "]";

    private static UpdateService Updates(HostMode mode, string channel, string json)
    {
        var file = Path.Combine(Path.GetTempPath(), "cv-install-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(file, "v2026.11.10\nv2026.11.10.3.50\n");
        var settings = new ServerSettings { Mode = mode, DataDirectory = Path.GetTempPath(), BackupDirectory = Path.GetTempPath(), Channel = channel, VersionFilePath = file };
        var handler = new TestDoubles.StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        return new UpdateService(new TestDoubles.StubFactory(handler), new AppVersion(settings), settings, new TestDoubles.NoChannelSaved(), TimeProvider.System, NullLogger<UpdateService>.Instance);
    }

    private UpdateInstallCoordinator Coordinator(IUpdateInstaller installer, UpdateService updates, BackupService? backups = null, HostMode mode = HostMode.Desktop, string? dataDir = null) =>
        new(installer, updates, backups ?? Backups, Maintenance, TestDoubles.Settings(mode, dataDir: dataDir), new Lifetime(), NullLogger<UpdateInstallCoordinator>.Instance);

    private static string[] PreUpdateFiles(BackupService backups) =>
        Directory.GetFiles(backups.Dir(BackupService.TierRecent), "app-*-pre-update.*");

    private static async Task<string?> RefusedAsync(UpdateInstallCoordinator coordinator)
    {
        var error = await Assert.ThrowsAsync<ApiException>(() => coordinator.DownloadAsync(Ct));
        Assert.Equal(409, error.Status);
        return error.Code;
    }

    private static string? RefusedNow(Action action)
    {
        var error = Assert.Throws<ApiException>(action);
        Assert.Equal(409, error.Status);
        return error.Code;
    }

    /// <summary>A check found the update: the coordinator starts the download by itself and the test waits for the run to end.</summary>
    private static async Task FindAndDownloadAsync(UpdateInstallCoordinator coordinator, UpdateService updates)
    {
        coordinator.Observe(await updates.GetStatusAsync(ct: Ct));
        await coordinator.Completion.WaitAsync(Ct);
    }

    [Fact]
    public async Task A_found_update_downloads_by_itself_and_waits_for_the_restart()
    {
        var installer = new FakeInstaller();
        var updates = Updates(HostMode.Desktop, "release", Releases("v2026.11.12"));
        var coordinator = Coordinator(installer, updates);

        await FindAndDownloadAsync(coordinator, updates);

        // Downloaded and verified, but nothing closed and no backup yet: the person decides about the restart
        Assert.Equal(["prepare"], installer.Steps);
        Assert.Equal("v2026.11.12", installer.Target!.Tag);
        Assert.Equal("win", installer.Target.PackageChannel);
        Assert.Equal(UpdateInstallState.Ready, coordinator.State.State);
        Assert.Equal("v2026.11.12", coordinator.State.TargetTag);

        // Looking at the status again does not download a second time
        coordinator.Observe(await updates.GetStatusAsync(ct: Ct));
        await coordinator.Completion.WaitAsync(Ct);
        Assert.Equal(["prepare"], installer.Steps);
    }

    [Fact]
    public async Task The_restart_makes_a_backup_and_only_then_closes()
    {
        var installer = new FakeInstaller();
        var updates = Updates(HostMode.Desktop, "release", Releases("v2026.11.12"));
        var coordinator = Coordinator(installer, updates);
        await FindAndDownloadAsync(coordinator, updates);

        coordinator.Restart();
        await coordinator.Completion.WaitAsync(Ct);

        Assert.Equal(["prepare", "unbook", "close"], installer.Steps);
        Assert.Equal(UpdateInstallState.Restarting, coordinator.State.State);
        Assert.NotNull(coordinator.State.BackupFile);
        Assert.True(File.Exists(Path.Combine(Backups.Dir(BackupService.TierRecent), coordinator.State.BackupFile!)));
    }

    [Fact]
    public void The_restart_is_refused_until_the_update_has_been_downloaded()
    {
        var installer = new FakeInstaller();
        var coordinator = Coordinator(installer, Updates(HostMode.Desktop, "release", Releases("v2026.11.12")));
        Assert.Equal("updates.not_ready", RefusedNow(coordinator.Restart));
        Assert.Equal("updates.not_ready", RefusedNow(() => coordinator.SetInstallOnExit(true)));
        Assert.Empty(installer.Steps);
    }

    [Fact]
    public async Task A_failed_download_leaves_everything_alone_keeps_the_complete_message_and_the_next_check_tries_again()
    {
        var installer = new FakeInstaller(prepareFailure: new UpdateInstallException("updates.download_failed", "Nothing arrived.", new IOException("the wire broke")));
        var updates = Updates(HostMode.Desktop, "release", Releases("v2026.11.12"));
        var coordinator = Coordinator(installer, updates);

        var first = await updates.GetStatusAsync(ct: Ct);
        coordinator.Observe(first);
        await coordinator.Completion.WaitAsync(Ct);

        Assert.DoesNotContain("close", installer.Steps);
        Assert.Equal(UpdateInstallState.Failed, coordinator.State.State);
        Assert.Equal("updates.download_failed", coordinator.State.ErrorCode);
        Assert.Equal("Nothing arrived.", coordinator.State.Error);
        Assert.Contains("the wire broke", coordinator.State.ErrorDetails, StringComparison.Ordinal);

        // The same check again (every status poll) does not start another try ...
        coordinator.Observe(first);
        await coordinator.Completion.WaitAsync(Ct);
        Assert.Single(installer.Steps, step => step == "prepare");

        // ... a newer check does
        coordinator.Observe(first with { CheckedAt = first.CheckedAt!.Value.AddHours(4) });
        await coordinator.Completion.WaitAsync(Ct);
        Assert.Equal(2, installer.Steps.Count(step => step == "prepare"));
    }

    [Fact]
    public async Task Retry_starts_the_download_again_at_once()
    {
        var installer = new FakeInstaller(prepareFailure: new UpdateInstallException("updates.download_failed", "Nothing arrived."));
        var updates = Updates(HostMode.Desktop, "release", Releases("v2026.11.12"));
        var coordinator = Coordinator(installer, updates);
        await FindAndDownloadAsync(coordinator, updates);
        Assert.Equal(UpdateInstallState.Failed, coordinator.State.State);

        await coordinator.DownloadAsync(Ct);
        await coordinator.Completion.WaitAsync(Ct);

        Assert.Equal(2, installer.Steps.Count(step => step == "prepare"));
    }

    [Fact]
    public async Task Without_a_backup_the_program_does_not_close_and_the_update_stays_ready()
    {
        var installer = new FakeInstaller();
        // A backup service whose database file does not exist fails its run
        var noDatabase = TestDoubles.Settings(HostMode.Desktop, dataDir: Path.Combine(Path.GetTempPath(), "cv-no-db-" + Guid.NewGuid().ToString("N")));
        var failing = new BackupService(noDatabase, server.Factory.Services.GetRequiredService<BackupSettingsStore>(), server.Factory.Services.GetRequiredService<Storage.DataFiles>(),
            new AppVersion(noDatabase), NullLogger<BackupService>.Instance, TimeProvider.System);
        var updates = Updates(HostMode.Desktop, "release", Releases("v2026.11.12"));
        var coordinator = Coordinator(installer, updates, failing);
        await FindAndDownloadAsync(coordinator, updates);

        coordinator.Restart();
        await coordinator.Completion.WaitAsync(Ct);

        Assert.DoesNotContain("close", installer.Steps);
        // The downloaded package is still there: ready again, with the reason
        Assert.Equal(UpdateInstallState.Ready, coordinator.State.State);
        Assert.Equal("updates.backup_failed", coordinator.State.ErrorCode);
    }

    [Fact]
    public async Task A_running_backup_blocks_the_restart_with_a_clear_answer()
    {
        var installer = new FakeInstaller();
        var updates = Updates(HostMode.Desktop, "release", Releases("v2026.11.12"));
        var coordinator = Coordinator(installer, updates);
        await FindAndDownloadAsync(coordinator, updates);
        await Backups.Gate.WaitAsync(Ct);
        try
        {
            var error = Assert.Throws<ApiException>(coordinator.Restart);
            Assert.Equal("updates.busy", error.Code);
            Assert.Equal("backup", error.Parameters!["reason"]);
        }
        finally
        {
            Backups.Gate.Release();
        }
        Assert.DoesNotContain("close", installer.Steps);
        Assert.Equal(UpdateInstallState.Ready, coordinator.State.State);
    }

    [Fact]
    public async Task A_running_restore_blocks_the_restart_with_a_clear_answer()
    {
        var installer = new FakeInstaller();
        var updates = Updates(HostMode.Desktop, "release", Releases("v2026.11.12"));
        var coordinator = Coordinator(installer, updates);
        await FindAndDownloadAsync(coordinator, updates);
        Maintenance.Close();
        try
        {
            var error = Assert.Throws<ApiException>(coordinator.Restart);
            Assert.Equal("updates.busy", error.Code);
            Assert.Equal("restore", error.Parameters!["reason"]);
        }
        finally
        {
            Maintenance.Open();
        }
        Assert.DoesNotContain("close", installer.Steps);
    }

    [Fact]
    public async Task A_second_download_is_refused_while_one_is_running()
    {
        var hold = new TaskCompletionSource();
        var installer = new FakeInstaller { HoldPrepare = hold };
        var updates = Updates(HostMode.Desktop, "release", Releases("v2026.11.12"));
        var coordinator = Coordinator(installer, updates);

        coordinator.Observe(await updates.GetStatusAsync(ct: Ct));
        Assert.Equal(UpdateInstallState.Downloading, coordinator.State.State);
        Assert.Equal("updates.in_progress", await RefusedAsync(coordinator));
        Assert.Equal("updates.in_progress", RefusedNow(coordinator.Restart));
        hold.SetResult();
        await coordinator.Completion.WaitAsync(Ct);
        Assert.Equal(UpdateInstallState.Ready, coordinator.State.State);
    }

    [Fact]
    public async Task Install_when_closing_books_the_update_takes_it_back_and_makes_the_backup_while_closing()
    {
        var installer = new FakeInstaller();
        var updates = Updates(HostMode.Desktop, "release", Releases("v2026.11.12"));
        var coordinator = Coordinator(installer, updates);
        await FindAndDownloadAsync(coordinator, updates);

        coordinator.SetInstallOnExit(true);
        Assert.Equal(UpdateInstallState.OnExit, coordinator.State.State);
        Assert.True(installer.ApplyOnExit);

        coordinator.SetInstallOnExit(false);
        Assert.Equal(UpdateInstallState.Ready, coordinator.State.State);
        Assert.False(installer.ApplyOnExit);

        // Booked again: nothing is installed or saved until the program closes; then the backup is made and the booking stays
        coordinator.SetInstallOnExit(true);
        Assert.DoesNotContain("close", installer.Steps);
        await coordinator.StopAsync(Ct);
        Assert.True(installer.ApplyOnExit);
        Assert.Equal(UpdateInstallState.OnExit, coordinator.State.State);
        Assert.NotNull(PreUpdateFiles(Backups).FirstOrDefault());
    }

    [Fact]
    public async Task A_booked_update_is_not_installed_when_the_backup_while_closing_fails()
    {
        var installer = new FakeInstaller();
        var data = Directory.CreateTempSubdirectory("cv-update-").FullName;
        try
        {
            var updates = Updates(HostMode.Desktop, "release", Releases("v2026.11.12"));
            var coordinator = Coordinator(installer, updates, FailingBackups(), dataDir: data);
            await FindAndDownloadAsync(coordinator, updates);
            coordinator.SetInstallOnExit(true);

            await coordinator.StopAsync(Ct);

            Assert.False(installer.ApplyOnExit);
            Assert.Equal(UpdateInstallState.Ready, coordinator.State.State);
        }
        finally
        {
            TestFiles.DeleteDirectory(data);
        }
    }

    [Fact]
    public async Task A_dropped_booking_is_announced_once_at_the_next_start_and_the_update_is_offered_again()
    {
        var data = Directory.CreateTempSubdirectory("cv-update-").FullName;
        try
        {
            var updates = Updates(HostMode.Desktop, "release", Releases("v2026.11.12"));
            var closing = Coordinator(new FakeInstaller(), updates, FailingBackups(), dataDir: data);
            await FindAndDownloadAsync(closing, updates);
            closing.SetInstallOnExit(true);
            await closing.StopAsync(Ct);
            Assert.True(File.Exists(Path.Combine(data, "update-dropped.json")));

            // The next start: the reason is part of the state, then the marker is gone and the update is fetched again
            var next = Coordinator(new FakeInstaller(), updates, dataDir: data);
            await next.StartAsync(Ct);
            Assert.False(File.Exists(Path.Combine(data, "update-dropped.json")));
            Assert.Equal(UpdateInstallState.Idle, next.State.State);
            Assert.Equal("updates.on_exit_dropped", next.State.ErrorCode);
            Assert.Contains("backup", next.State.Error, StringComparison.OrdinalIgnoreCase);

            await FindAndDownloadAsync(next, updates);
            Assert.Equal(UpdateInstallState.Ready, next.State.State);
            Assert.Equal("updates.on_exit_dropped", next.State.ErrorCode);

            // Acting on the update clears the notice; a start after that finds nothing
            next.SetInstallOnExit(true);
            Assert.Null(next.State.ErrorCode);
            var third = Coordinator(new FakeInstaller(), updates, dataDir: data);
            await third.StartAsync(Ct);
            Assert.Null(third.State.ErrorCode);
        }
        finally
        {
            TestFiles.DeleteDirectory(data);
        }
    }

    [Fact]
    public async Task A_newer_release_while_ready_replaces_the_prepared_package()
    {
        var installer = new FakeInstaller();
        var updates = Updates(HostMode.Desktop, "release", Releases("v2026.11.12"));
        var coordinator = Coordinator(installer, updates);
        await FindAndDownloadAsync(coordinator, updates);
        Assert.Equal("v2026.11.12", coordinator.State.TargetTag);

        var status = await updates.GetStatusAsync(ct: Ct);
        coordinator.Observe(status with { Available = status.Available! with { Tag = "v2026.11.13", Display = "v2026.11.13" } });
        await coordinator.Completion.WaitAsync(Ct);

        // The package of the new offer is fetched and the state names it, so a restart installs what the screen shows
        Assert.Equal("v2026.11.13", installer.Target!.Tag);
        Assert.Equal(["prepare", "unbook", "prepare"], installer.Steps);
        Assert.Equal(UpdateInstallState.Ready, coordinator.State.State);
        Assert.Equal("v2026.11.13", coordinator.State.TargetTag);
        Assert.Equal("v2026.11.13", coordinator.State.TargetDisplay);
    }

    [Fact]
    public async Task A_channel_change_while_booked_for_closing_takes_the_booking_back()
    {
        var installer = new FakeInstaller();
        var updates = Updates(HostMode.Desktop, "release", Releases("v2026.11.12"));
        var coordinator = Coordinator(installer, updates);
        await FindAndDownloadAsync(coordinator, updates);
        coordinator.SetInstallOnExit(true);
        Assert.True(installer.ApplyOnExit);

        // The channel now offers nothing: the prepared package is dropped and not installed when closing
        var status = await updates.GetStatusAsync(ct: Ct);
        coordinator.Observe(status with { Available = null, HasUpdate = false, State = "upToDate" });
        Assert.False(installer.ApplyOnExit);
        Assert.Equal(UpdateInstallState.Idle, coordinator.State.State);
        Assert.Null(coordinator.State.TargetTag);
        await coordinator.StopAsync(Ct);
        Assert.DoesNotContain("close", installer.Steps);
        Assert.Single(installer.Steps, step => step == "prepare");

        // The offer comes back (channel switched again): it is downloaded again
        coordinator.Observe(status);
        await coordinator.Completion.WaitAsync(Ct);
        Assert.Equal(2, installer.Steps.Count(step => step == "prepare"));
        Assert.Equal(UpdateInstallState.Ready, coordinator.State.State);
    }

    [Fact]
    public async Task People_without_the_admin_role_get_the_error_code_of_a_failed_install_but_no_texts_or_file_names()
    {
        var person = await server.PersonAsync();
        var admin = await server.AdminAsync();
        var coordinator = server.Factory.Services.GetRequiredService<UpdateInstallCoordinator>();
        coordinator.SetStateForTests(new UpdateInstallDto(UpdateInstallState.Failed, null, "v2026.11.12", "v2026.11.12",
            "updates.backup_failed", "The backup failed: C:\\secret\\path", "stack trace of the failure", "app-20261101-pre-update.zip"));
        try
        {
            var seen = (await (await person.GetAsync("/api/updates/status")).JsonAsync()).GetProperty("install");
            Assert.Equal("failed", seen.GetProperty("state").GetString());
            Assert.Equal("updates.backup_failed", seen.GetProperty("errorCode").GetString());
            Assert.Equal(JsonValueKind.Null, seen.GetProperty("error").ValueKind);
            Assert.Equal(JsonValueKind.Null, seen.GetProperty("errorDetails").ValueKind);
            Assert.Equal(JsonValueKind.Null, seen.GetProperty("backupFile").ValueKind);

            var adminSeen = (await (await admin.GetAsync("/api/updates/status")).JsonAsync()).GetProperty("install");
            Assert.Equal("stack trace of the failure", adminSeen.GetProperty("errorDetails").GetString());
            Assert.Equal("app-20261101-pre-update.zip", adminSeen.GetProperty("backupFile").GetString());
        }
        finally
        {
            coordinator.SetStateForTests(UpdateInstallDto.Idle);
        }
    }

    private BackupService FailingBackups()
    {
        // A backup service whose database file does not exist fails its run
        var noDatabase = TestDoubles.Settings(HostMode.Desktop, dataDir: Path.Combine(Path.GetTempPath(), "cv-no-db-" + Guid.NewGuid().ToString("N")));
        return new BackupService(noDatabase, server.Factory.Services.GetRequiredService<BackupSettingsStore>(), server.Factory.Services.GetRequiredService<Storage.DataFiles>(),
            new AppVersion(noDatabase), NullLogger<BackupService>.Instance, TimeProvider.System);
    }

    [Fact]
    public async Task Closing_without_a_booked_update_does_nothing()
    {
        var installer = new FakeInstaller();
        var updates = Updates(HostMode.Desktop, "release", Releases("v2026.11.12"));
        var coordinator = Coordinator(installer, updates);
        await FindAndDownloadAsync(coordinator, updates);
        await coordinator.StopAsync(Ct);
        Assert.Equal(["prepare"], installer.Steps);
    }

    [Fact]
    public async Task Nothing_to_install_is_refused()
    {
        var coordinator = Coordinator(new FakeInstaller(), Updates(HostMode.Desktop, "release", Releases("v2026.11.1")));
        Assert.Equal("updates.none", await RefusedAsync(coordinator));
    }

    [Fact]
    public async Task A_development_run_never_downloads_or_installs()
    {
        var installer = new FakeInstaller();
        var updates = Updates(HostMode.Desktop, "dev", Releases("v2030.1.1"));
        var coordinator = Coordinator(installer, updates);
        Assert.False(coordinator.CanInstall);
        Assert.Equal("updates.dev_build", await RefusedAsync(coordinator));
        coordinator.Observe(await updates.GetStatusAsync(ct: Ct));
        Assert.Empty(installer.Steps);
    }

    [Fact]
    public async Task The_docker_version_does_not_install_itself_and_downloads_nothing()
    {
        var installer = new FakeInstaller();
        var updates = Updates(HostMode.Server, "release", Releases("v2026.11.12"));
        var coordinator = Coordinator(installer, updates, mode: HostMode.Server);
        Assert.False(coordinator.CanInstall);
        Assert.Equal("updates.not_supported", await RefusedAsync(coordinator));
        coordinator.Observe(await updates.GetStatusAsync(ct: Ct));
        Assert.Empty(installer.Steps);
    }

    [Fact]
    public async Task A_copy_that_was_not_installed_cannot_update()
    {
        var installer = new FakeInstaller(available: false);
        var updates = Updates(HostMode.Desktop, "release", Releases("v2026.11.12"));
        var coordinator = Coordinator(installer, updates);
        Assert.False(coordinator.CanInstall);
        Assert.Equal("updates.not_supported", await RefusedAsync(coordinator));
        coordinator.Observe(await updates.GetStatusAsync(ct: Ct));
        Assert.Empty(installer.Steps);
    }

    [Fact]
    public async Task A_new_backup_before_an_update_replaces_the_previous_one_and_stays_outside_the_rotation()
    {
        var backups = Backups;
        var first = await backups.RunAsync(BackupKinds.PreUpdate, force: true, Ct);
        await backups.KeepOnlyPreUpdateAsync(first.Entry!);
        var second = await backups.RunAsync(BackupKinds.PreUpdate, force: true, Ct);
        await backups.KeepOnlyPreUpdateAsync(second.Entry!);

        var files = PreUpdateFiles(backups);
        Assert.Single(files);
        Assert.Equal(second.Entry!.File, Path.GetFileName(files[0]));

        // Ordinary rotation: a run with a keep count of 2 must not count or prune the safety copy
        var names = new[] { $"app-20261101-100000-scheduled{BackupService.ArchiveExtension}", $"app-20261102-100000-scheduled{BackupService.ArchiveExtension}", $"app-20261103-100000-scheduled{BackupService.ArchiveExtension}", $"app-20261103-110000-pre-update{BackupService.ArchiveExtension}" };
        var delete = BackupService.Retention.ToDelete(names, [], new DateTime(2026, 11, 8), 2, 0).ToArray();
        Assert.Equal([names[0]], delete);
    }
}
