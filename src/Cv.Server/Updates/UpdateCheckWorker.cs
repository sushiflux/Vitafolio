using Cv.Server.Configuration;
using Cv.Server.Data;
using Cv.Server.Services;

namespace Cv.Server.Updates;

/// <summary>
/// Runs for as long as the program does. A beta or nightly build saves its own channel when nothing is saved yet: a full release later arrives
/// under the same image tag (the channel stays) instead of silently dropping the person out of the channel. Then it looks for updates by the saved
/// schedule (at every start, once a day, once a week or never by itself, see <see cref="UpdateCheckModes"/>): <see cref="UpdateService"/> decides at each
/// round whether a check is due, and a found update on the Windows program starts its download in the background
/// (<see cref="UpdateInstallCoordinator.Observe"/>). A development build does none of it.
/// </summary>
public sealed class UpdateCheckWorker(
    UpdateService updates,
    UpdateInstallCoordinator install,
    SettingsService instanceSettings,
    AppVersion appVersion,
    IServiceScopeFactory scopes,
    ILogger<UpdateCheckWorker> logger) : BackgroundService
{
    /// <summary>How often the schedule is looked at; a daily or weekly check happens at most this late.</summary>
    public static readonly TimeSpan Round = TimeSpan.FromMinutes(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (updates.IsDevelopmentBuild) return;
        try
        {
            if ((await instanceSettings.GetAsync(stoppingToken)).UpdateChannel is null
                && UpdateChannels.FromBuild(appVersion.Current.Channel) is var channel and not UpdateChannels.None)
            {
                using var scope = scopes.CreateScope();
                await instanceSettings.SaveUpdateChannelAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), channel, stoppingToken);
            }

            using var timer = new PeriodicTimer(Round);
            do
            {
                await LookAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Closed while waiting or checking
        }
        catch (Exception ex)
        {
            // A failed check must never stop the server; GetStatusAsync already records GitHub errors for the UI
            logger.LogWarning(ex, "Update-Prüfung nicht möglich.");
        }
    }

    private async Task LookAsync(CancellationToken ct)
    {
        try
        {
            // The first status after the start fetches (the cache starts empty), later ones only when the schedule says so
            install.Observe(await updates.GetStatusAsync(forceManualCheck: false, ct));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Update-Prüfung nicht möglich.");
        }
    }
}
