using System.Text.Json;
using Cv.Server.Backups;
using Cv.Server.Configuration;
using Cv.Server.Errors;

namespace Cv.Server.Updates;

/// <summary>Everything the host has to do to install a Windows update; the server does not know how an installer works.</summary>
public interface IUpdateInstaller
{
    /// <summary>Whether this copy can replace itself at all: not in a development run, not in a copy the setup program did not install.</summary>
    bool IsAvailable { get; }

    /// <summary>Downloads and verifies the package of the release (<see cref="UpdateInstallException"/> on failure). Nothing on disk or in the running program changes.</summary>
    Task PrepareAsync(UpdateTarget target, Action<int> progress, CancellationToken ct);

    /// <summary>Asks the host to close (the server stops gracefully) and to run the prepared update afterwards. Does not wait for that.</summary>
    void CloseAndApply();

    /// <summary>
    /// Books the prepared update for the next time the program closes, or takes the booking back. The host installs it after the server has stopped,
    /// without starting the program again.
    /// </summary>
    void SetApplyOnExit(bool apply);
}

/// <summary><see cref="Tag"/> is the GitHub tag of the release, <see cref="PackageChannel"/> the Velopack channel it was packed into.</summary>
public sealed record UpdateTarget(string Tag, string PackageChannel);

/// <summary>A failed step of the update, with a stable code for the UI and the full technical text.</summary>
public sealed class UpdateInstallException(string code, string message, Exception? inner = null) : Exception(message, inner)
{
    public string Code { get; } = code;
}

/// <summary>Used by hosts that cannot update themselves (Docker, development).</summary>
public sealed class NoUpdateInstaller : IUpdateInstaller
{
    public bool IsAvailable => false;

    public Task PrepareAsync(UpdateTarget target, Action<int> progress, CancellationToken ct) =>
        throw new UpdateInstallException("updates.not_supported", "This program cannot install updates itself.");

    public void CloseAndApply() => throw new UpdateInstallException("updates.not_supported", "This program cannot install updates itself.");

    public void SetApplyOnExit(bool apply) => throw new UpdateInstallException("updates.not_supported", "This program cannot install updates itself.");
}

/// <summary>
/// The update of the Windows program, the way other programs do it: as soon as a check finds an update the package is downloaded and verified in
/// the background (<see cref="UpdateInstallState.Downloading"/>, then <see cref="UpdateInstallState.Ready"/>) without anybody asking. Then only the
/// restart is left, and it waits for the person: "restart now" makes a database backup of its own (<see cref="BackupKinds.PreUpdate"/>), closes the
/// program and lets the installer take over; "install when closing" books the update for the next time the program ends
/// (<see cref="UpdateInstallState.OnExit"/>), with the backup made while it stops. A download that failed leaves everything as it was and keeps the complete
/// error text; the next check tries again by itself and the person can retry at once. A failed backup keeps the downloaded package ready.
/// </summary>
public sealed class UpdateInstallCoordinator(
    IUpdateInstaller installer,
    UpdateService updates,
    BackupService backups,
    MaintenanceGate maintenance,
    ServerSettings settings,
    IHostApplicationLifetime lifetime,
    ILogger<UpdateInstallCoordinator> logger) : IHostedService
{
    private readonly Lock _lock = new();
    private UpdateInstallDto _state = UpdateInstallDto.Idle;
    private Task? _run;
    private DateTimeOffset? _observedCheck;
    private DateTimeOffset? _failedAfterCheck;
    private bool _failureIsDownload;

    /// <summary>What the last run left behind (a dropped booking), shown with the next states until the person acts; (code, message).</summary>
    private (string Code, string Message)? _notice;

    public bool CanInstall => settings.IsDesktop && !updates.IsDevelopmentBuild && installer.IsAvailable;

    public UpdateInstallDto State
    {
        get
        {
            lock (_lock) return _state;
        }
    }

    /// <summary>The status endpoints add the install state to what the update service knows. Looking at the status also starts the download when an update is on offer.</summary>
    public UpdateStatusDto Decorate(UpdateStatusDto status)
    {
        Observe(status);
        return status with { CanInstall = CanInstall, Install = State };
    }

    /// <summary>The running work of a started run; tests wait for it.</summary>
    internal Task Completion
    {
        get
        {
            lock (_lock) return _run ?? Task.CompletedTask;
        }
    }

    /// <summary>Tests put the coordinator into a state a finished run would have left (e.g. a failed download) without running one.</summary>
    internal void SetStateForTests(UpdateInstallDto state)
    {
        lock (_lock) _state = state;
    }

    /// <summary>
    /// Called with every status the server hands out and after every check of the background worker: when an update is on offer and nothing is going on,
    /// the download starts by itself. After a failed download the next check (a newer check time than the failure saw) tries again.
    /// </summary>
    public void Observe(UpdateStatusDto status)
    {
        if (!CanInstall) return;
        lock (_lock)
        {
            // A prepared package belongs to one release. When the offer changed meanwhile (a newer release, another channel, nothing any more),
            // the package must not be installed under a different name than the UI shows: drop it and download the current offer instead.
            // "error" means no check ever succeeded, so there is nothing to compare with.
            if (_state.State is UpdateInstallState.Ready or UpdateInstallState.OnExit && status.State != "error"
                && status.Available?.Tag != _state.TargetTag)
            {
                installer.SetApplyOnExit(false);
                logger.LogInformation("Update auf {Tag}: Das Angebot hat sich geändert ({Offer}), das vorbereitete Paket wird nicht mehr verwendet.",
                    _state.TargetTag, status.Available?.Tag ?? "kein Update");
                _state = IdleState();
            }
            if (status.Available is not { } release || ReleaseVersion.Parse(release.Tag) is not { } version) return;
            _observedCheck = status.CheckedAt;
            var retry = _state.State == UpdateInstallState.Failed && _failureIsDownload && _failedAfterCheck != status.CheckedAt;
            if (_state.State != UpdateInstallState.Idle && !retry) return;
            BeginDownload(new UpdateTarget(release.Tag, UpdateChannels.PackageChannel(version)), release);
        }
    }

    /// <summary>
    /// "Erneut versuchen": starts the download of the available version again. Everything that can be checked at once is refused with a clear answer:
    /// not this kind of program, another run in progress, nothing to install.
    /// </summary>
    public async Task DownloadAsync(CancellationToken ct)
    {
        EnsureCanInstall();
        var status = await updates.GetStatusAsync(forceManualCheck: false, ct);
        if (status.Available is not { } release || ReleaseVersion.Parse(release.Tag) is not { } version)
        {
            throw Conflict("updates.none", "There is no update to install.");
        }
        lock (_lock)
        {
            if (_state.State is not (UpdateInstallState.Idle or UpdateInstallState.Failed)) throw Conflict("updates.in_progress", "An update is already running.");
            BeginDownload(new UpdateTarget(release.Tag, UpdateChannels.PackageChannel(version)), release);
        }
    }

    /// <summary>
    /// "Jetzt neu starten": backup, then the program closes and the installer takes over. Only for an update that has been downloaded; a running
    /// backup or restore is refused with a clear answer instead of being cut off by the closing program.
    /// </summary>
    public void Restart()
    {
        EnsureCanInstall();
        lock (_lock)
        {
            if (_state.State is not (UpdateInstallState.Ready or UpdateInstallState.OnExit))
            {
                throw Conflict(_state.State is UpdateInstallState.Idle or UpdateInstallState.Failed ? "updates.not_ready" : "updates.in_progress",
                    _state.State is UpdateInstallState.Idle or UpdateInstallState.Failed ? "The update has not been downloaded yet." : "An update is already running.");
            }
            ThrowIfBusy();
            installer.SetApplyOnExit(false);
            _notice = null;
            _state = _state with { State = UpdateInstallState.BackingUp, Progress = null, ErrorCode = null, Error = null, ErrorDetails = null };
            _run = Task.Run(() => RunRestartAsync(lifetime.ApplicationStopping), CancellationToken.None);
        }
    }

    /// <summary>"Beim Beenden installieren" and "Vormerkung aufheben": books or cancels the installation for the next time the program closes.</summary>
    public void SetInstallOnExit(bool install)
    {
        EnsureCanInstall();
        lock (_lock)
        {
            var from = install ? UpdateInstallState.Ready : UpdateInstallState.OnExit;
            if (_state.State == (install ? UpdateInstallState.OnExit : UpdateInstallState.Ready)) return;
            if (_state.State != from) throw Conflict("updates.not_ready", "The update has not been downloaded yet.");
            installer.SetApplyOnExit(install);
            _notice = null;
            _state = _state with { State = install ? UpdateInstallState.OnExit : UpdateInstallState.Ready, ErrorCode = null, Error = null, ErrorDetails = null };
            logger.LogInformation("Update auf {Tag}: {Action}.", _state.TargetTag, install ? "wird beim Beenden installiert" : "Vormerkung aufgehoben");
        }
    }

    private void EnsureCanInstall()
    {
        if (!settings.IsDesktop) throw Conflict("updates.not_supported", "Only the Windows program installs updates itself.");
        if (updates.IsDevelopmentBuild) throw Conflict("updates.dev_build", "A development build does not install updates.");
        if (!installer.IsAvailable) throw Conflict("updates.not_supported", "This copy of the program was not installed by the setup program and cannot update itself.");
    }

    /// <summary>Called with the lock held.</summary>
    private void BeginDownload(UpdateTarget target, UpdateReleaseDto release)
    {
        _state = new UpdateInstallDto(UpdateInstallState.Downloading, 0, release.Tag, release.Display, _notice?.Code, _notice?.Message, null, null);
        _run = Task.Run(() => RunDownloadAsync(target, release, lifetime.ApplicationStopping), CancellationToken.None);
    }

    /// <summary>A running backup or restore must not be cut off by the closing program; the caller says so instead of closing.</summary>
    private void ThrowIfBusy()
    {
        if (maintenance.Active) throw Conflict("updates.busy", "A backup is being restored right now. Install the update afterwards.", "restore");
        if (backups.Gate.CurrentCount == 0) throw Conflict("updates.busy", "A backup is running right now. Install the update afterwards.", "backup");
    }

    private async Task RunDownloadAsync(UpdateTarget target, UpdateReleaseDto release, CancellationToken ct)
    {
        try
        {
            await installer.PrepareAsync(target, progress => Report(p => p with { Progress = Math.Clamp(progress, 0, 100) }), ct);
            Report(p => p with { State = UpdateInstallState.Ready, Progress = null });
            logger.LogInformation("Update auf {Tag}: Paket heruntergeladen und geprüft, wartet auf den Neustart.", release.Tag);
        }
        catch (UpdateInstallException ex)
        {
            FailDownload(ex.Code, ex.Message, ex.ToString());
        }
        catch (OperationCanceledException)
        {
            // The program closes during the download: nothing was changed and nothing needs saying
            logger.LogInformation("Update auf {Tag} abgebrochen, weil das Programm beendet wird.", release.Tag);
            Report(_ => UpdateInstallDto.Idle);
        }
        catch (Exception ex)
        {
            FailDownload("updates.failed", ex.Message, ex.ToString());
        }
    }

    private async Task RunRestartAsync(CancellationToken ct)
    {
        string? backupFile = null;
        try
        {
            if (maintenance.Active) throw new UpdateInstallException("updates.busy", "A backup is being restored right now. Install the update afterwards.");
            backupFile = await MakeBackupAsync(ct);

            if (maintenance.Active) throw new UpdateInstallException("updates.busy", "A backup is being restored right now. Install the update afterwards.");
            Report(p => p with { State = UpdateInstallState.Restarting, BackupFile = backupFile });
            logger.LogInformation("Update auf {Tag}: Sicherung {File} angelegt, das Programm wird beendet und installiert.", State.TargetTag, backupFile);
            installer.CloseAndApply();
        }
        catch (UpdateInstallException ex)
        {
            FailRestart(ex.Code, ex.Message, ex.ToString(), backupFile);
        }
        catch (OperationCanceledException)
        {
            // The program closes by itself while the backup is made: the downloaded package stays prepared
            Report(p => p with { State = UpdateInstallState.Ready });
        }
        catch (Exception ex)
        {
            FailRestart("updates.failed", ex.Message, ex.ToString(), backupFile);
        }
    }

    private async Task<string> MakeBackupAsync(CancellationToken ct)
    {
        Report(p => p with { State = UpdateInstallState.BackingUp, Progress = null });
        var result = await backups.RunAsync(BackupKinds.PreUpdate, force: true, ct);
        if (result.Outcome != BackupOutcome.Created || result.Entry is null)
        {
            throw new UpdateInstallException("updates.backup_failed", "The backup before the update failed: " + (result.Problem ?? result.Outcome.ToString()));
        }
        await backups.KeepOnlyPreUpdateAsync(result.Entry);
        return result.Entry.File;
    }

    private void FailDownload(string code, string message, string details)
    {
        logger.LogError("Update fehlgeschlagen ({Code}): {Details}", code, details);
        lock (_lock)
        {
            _notice = null;
            _failureIsDownload = true;
            _failedAfterCheck = _observedCheck;
            _state = _state with { State = UpdateInstallState.Failed, Progress = null, ErrorCode = code, Error = message, ErrorDetails = details };
        }
    }

    /// <summary>A step after the download failed: the package is still there, so the update stays ready and shows what went wrong.</summary>
    private void FailRestart(string code, string message, string details, string? backupFile)
    {
        logger.LogError("Update fehlgeschlagen ({Code}): {Details}", code, details);
        Report(p => p with { State = UpdateInstallState.Ready, Progress = null, ErrorCode = code, Error = message, ErrorDetails = details, BackupFile = backupFile });
    }

    private void Report(Func<UpdateInstallDto, UpdateInstallDto> change)
    {
        lock (_lock) _state = change(_state);
    }

    /// <summary>
    /// Reads and removes the marker a closing program left when it had to drop a booked update (see <see cref="StopAsync"/>). The reason is then
    /// shown once, with the state of this run, so the person learns why the update did not install and that it is offered again.
    /// </summary>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!CanInstall) return Task.CompletedTask;
        var file = DroppedMarkerFile;
        try
        {
            if (!File.Exists(file)) return Task.CompletedTask;
            var marker = JsonSerializer.Deserialize<DroppedMarker>(File.ReadAllText(file));
            File.Delete(file);
            if (marker is null) return Task.CompletedTask;
            lock (_lock)
            {
                _notice = (DroppedCode, string.IsNullOrWhiteSpace(marker.Message) ? "The update booked for closing was not installed." : marker.Message);
                if (_state.State == UpdateInstallState.Idle) _state = IdleState();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(ex, "Die Merkdatei eines nicht installierten Updates ist nicht lesbar.");
        }
        return Task.CompletedTask;
    }

    /// <summary>Error code of a booked update that was dropped while closing; the text says what happened and that the update is offered again.</summary>
    internal const string DroppedCode = "updates.on_exit_dropped";

    private string DroppedMarkerFile => Path.Combine(settings.DataDirectory, "update-dropped.json");

    private sealed record DroppedMarker(string? Tag, string? Message);

    /// <summary>The idle state, carrying the notice of the last run (if any) so it is shown before and while the update is fetched again.</summary>
    private UpdateInstallDto IdleState() =>
        _notice is { } notice ? UpdateInstallDto.Idle with { ErrorCode = notice.Code, Error = notice.Message } : UpdateInstallDto.Idle;

    /// <summary>
    /// The program is closing. An update booked for this moment gets its database backup now, while the server stops; when the backup does not work
    /// (fails, or is cut off by the shutdown timeout) the booking is taken back (the installed version and the data stay as they are), the reason is
    /// written to the log and a marker file in the data folder, which the next start turns into a notice (<see cref="StartAsync"/>): nobody is looking
    /// at the screen while the program closes, so the log alone would leave the person wondering why the update did not arrive.
    /// </summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (State.State != UpdateInstallState.OnExit) return;
        var tag = State.TargetTag;
        try
        {
            var file = await MakeBackupAsync(cancellationToken);
            Report(p => p with { State = UpdateInstallState.OnExit, BackupFile = file });
            logger.LogInformation("Update auf {Tag}: Sicherung {File} angelegt, der Installer läuft nach dem Beenden.", State.TargetTag, file);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            installer.SetApplyOnExit(false);
            var reason = ex is OperationCanceledException ? "The backup before the update was cut off because the program was closing." : ex.Message;
            Report(p => p with { State = UpdateInstallState.Ready });
            logger.LogError(ex, "Update beim Beenden nicht installiert: die Sicherung vor dem Update ist fehlgeschlagen.");
            try
            {
                File.WriteAllText(DroppedMarkerFile, JsonSerializer.Serialize(new DroppedMarker(tag, reason)));
            }
            catch (Exception writeFailure) when (writeFailure is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(writeFailure, "Die Merkdatei zum nicht installierten Update kann nicht geschrieben werden.");
            }
        }
    }

    private static ApiException Conflict(string code, string detail, string? reason = null) =>
        new(StatusCodes.Status409Conflict, code, detail, reason is null ? null : new Dictionary<string, object?> { ["reason"] = reason });
}
