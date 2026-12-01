using Cv.Server.Auth;
using Cv.Server.Data;
using Cv.Server.Errors;
using Cv.Server.Services;
using Cv.Server.Updates;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Cv.Server.Controllers;

public sealed record UpdateChannelRequest(string? Channel);

public sealed record UpdateAutoCheckRequest(string? Mode);

public sealed record UpdateInstallOnExitRequest(bool? Enabled);

[ApiController]
public sealed class UpdatesController(
    UpdateService updateService,
    UpdateInstallCoordinator install,
    SettingsService instanceSettings,
    UpdateScheduleStore schedule,
    AppDbContext db,
    ActivityLogger activity,
    Configuration.ServerSettings settings) : ControllerBase
{
    /// <summary>
    /// Signed-in users only (a version number tells an attacker which known holes apply). Failure texts, technical details and the name of the
    /// backup file are for administrators; everybody keeps the stable error code (the UI words it) and the state.
    /// </summary>
    [HttpGet("/api/updates/status")]
    [Authorize]
    public async Task<ActionResult<UpdateStatusDto>> GetStatus(CancellationToken ct)
    {
        var status = install.Decorate(await updateService.GetStatusAsync(forceManualCheck: false, ct));
        return Ok(User.IsInRole(Roles.Admin) ? status : status with
        {
            Error = null,
            Install = status.Install with { Error = null, ErrorDetails = null, BackupFile = null },
        });
    }

    [HttpPost("/api/admin/updates/check")]
    [Authorize(Policy = AuthConstants.AdminPolicy)]
    public async Task<ActionResult<UpdateStatusDto>> CheckForUpdates(CancellationToken ct)
    {
        var status = await updateService.GetStatusAsync(forceManualCheck: true, ct);
        return Ok(install.Decorate(status));
    }

    /// <summary>
    /// Administrators choose the channel of the Windows program. With Docker or Unraid the channel follows the tag of the image (the build channel),
    /// so there it cannot be changed here.
    /// </summary>
    [HttpPut("/api/admin/updates/channel")]
    [Authorize(Policy = AuthConstants.AdminPolicy)]
    public async Task<ActionResult<UpdateStatusDto>> SetChannel([FromBody] UpdateChannelRequest body, CancellationToken ct)
    {
        // Server mode: APP_CHANNEL / the image tag decides, a stored choice would only show something that is not what the container runs
        if (!settings.IsDesktop)
        {
            throw ApiException.Conflict("updates.channel_fixed", "With Docker the update channel follows the tag of the image and cannot be changed here.");
        }
        var errors = new FieldErrors();
        if (string.IsNullOrEmpty(body.Channel)) errors.Add("channel", "validation.required");
        else if (!UpdateChannels.IsValid(body.Channel)) errors.Add("channel", "validation.one_of", new() { ["allowed"] = UpdateChannels.All });
        errors.ThrowIfAny();

        var before = (await instanceSettings.GetAsync(ct)).UpdateChannel;
        if (before != body.Channel)
        {
            activity.Record(HttpContext, "updates.channel_changed", body.Channel, new { before, after = body.Channel });
        }
        await instanceSettings.SaveUpdateChannelAsync(db, body.Channel!, ct);
        return Ok(install.Decorate(await updateService.GetStatusAsync(forceManualCheck: false, ct)));
    }

    /// <summary>"Automatisch nach Updates suchen": at every start, daily, weekly or by hand only.</summary>
    [HttpPut("/api/admin/updates/auto-check")]
    [Authorize(Policy = AuthConstants.AdminPolicy)]
    public async Task<ActionResult<UpdateStatusDto>> SetAutoCheck([FromBody] UpdateAutoCheckRequest body, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (string.IsNullOrEmpty(body.Mode)) errors.Add("mode", "validation.required");
        else if (!UpdateCheckModes.IsValid(body.Mode)) errors.Add("mode", "validation.one_of", new() { ["allowed"] = UpdateCheckModes.All });
        errors.ThrowIfAny();

        await schedule.SaveModeAsync(body.Mode!, ct);
        return Ok(install.Decorate(await updateService.GetStatusAsync(forceManualCheck: false, ct)));
    }

    /// <summary>The changes of the update on offer from the text of its release, in the language; 404 while nothing is on offer. For administrators, so with their lines.</summary>
    [HttpGet("/api/admin/updates/changes")]
    [Authorize(Policy = AuthConstants.AdminPolicy)]
    public async Task<ActionResult<UpdateChangesDto>> Changes([FromQuery] string? lang, [FromQuery] string? tag, CancellationToken ct)
    {
        var language = ChangelogParser.NormalizeLanguage(lang);
        if (language.Length == 0)
        {
            var errors = new FieldErrors();
            errors.Add("lang", "validation.one_of", new() { ["allowed"] = new[] { "de", "en" } });
            errors.ThrowIfAny();
        }
        // Without a tag the release on offer; with one, the offer or the prepared target of the install (what "restart now" really installs)
        var changes = await updateService.GetChangesAsync(language, tag, install.State.TargetTag, ct);
        return changes is null ? throw new ApiException(StatusCodes.Status404NotFound, "updates.none", "There is no update to read about.") : changes;
    }

    /// <summary>"Erneut versuchen": starts the download of the available version again after a failed one. The first download starts by itself after a check.</summary>
    [HttpPost("/api/admin/updates/download")]
    [Authorize(Policy = AuthConstants.AdminPolicy)]
    public async Task<ActionResult<UpdateStatusDto>> Download(CancellationToken ct)
    {
        await install.DownloadAsync(ct);
        return Accepted(install.Decorate(await updateService.GetStatusAsync(forceManualCheck: false, ct)));
    }

    /// <summary>"Jetzt neu starten": backup, close, install, start again. Only after the download; the UI asks about unsent input before it calls this.</summary>
    [HttpPost("/api/admin/updates/install")]
    [Authorize(Policy = AuthConstants.AdminPolicy)]
    public async Task<ActionResult<UpdateStatusDto>> Install(CancellationToken ct)
    {
        install.Restart();
        return Accepted(install.Decorate(await updateService.GetStatusAsync(forceManualCheck: false, ct)));
    }

    /// <summary>"Beim Beenden installieren" (<c>enabled</c> true) and "Vormerkung aufheben" (false) for a downloaded update.</summary>
    [HttpPut("/api/admin/updates/install-on-exit")]
    [Authorize(Policy = AuthConstants.AdminPolicy)]
    public async Task<ActionResult<UpdateStatusDto>> InstallOnExit([FromBody] UpdateInstallOnExitRequest body, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (body.Enabled is null) errors.Add("enabled", "validation.required");
        errors.ThrowIfAny();

        install.SetInstallOnExit(body.Enabled!.Value);
        return Ok(install.Decorate(await updateService.GetStatusAsync(forceManualCheck: false, ct)));
    }
}
