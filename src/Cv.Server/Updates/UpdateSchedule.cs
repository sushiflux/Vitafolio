using Cv.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Cv.Server.Updates;

/// <summary>When the program looks for updates by itself (the setting "Automatisch nach Updates suchen"); the button always works.</summary>
public static class UpdateCheckModes
{
    /// <summary>At every start of the program (the default); a long-running program asks again after <see cref="UpdateService.CacheDuration"/>.</summary>
    public const string Startup = "startup";
    public const string Daily = "daily";
    public const string Weekly = "weekly";
    public const string Manual = "manual";

    public static readonly IReadOnlyList<string> All = [Startup, Daily, Weekly, Manual];

    public static bool IsValid(string? mode) => mode is Startup or Daily or Weekly or Manual;

    /// <summary>The wait between two automatic checks; null for "manual only".</summary>
    public static TimeSpan? Interval(string mode) => mode switch
    {
        Startup => UpdateService.CacheDuration,
        Daily => TimeSpan.FromDays(1),
        Weekly => TimeSpan.FromDays(7),
        _ => null,
    };
}

/// <summary>The saved schedule of the automatic checks and when the last successful check was; stored with the instance settings.</summary>
public interface IUpdateScheduleSetting
{
    Task<string> GetModeAsync(CancellationToken ct);

    Task<DateTimeOffset?> GetLastCheckAsync(CancellationToken ct);

    Task SetLastCheckAsync(DateTimeOffset at, CancellationToken ct);
}

/// <summary>
/// Keeps the two values in the settings table (<c>updates.check_mode</c>, <c>updates.last_check</c>). The mode is remembered for a few seconds,
/// because the status is asked for every second while an update downloads.
/// </summary>
public sealed class UpdateScheduleStore(IServiceScopeFactory scopes, TimeProvider time) : IUpdateScheduleSetting
{
    public const string ModeKey = "updates.check_mode";
    public const string LastCheckKey = "updates.last_check";

    private static readonly TimeSpan Remember = TimeSpan.FromSeconds(5);

    private readonly Lock _lock = new();
    private string? _mode;
    private DateTimeOffset _modeAt;

    public async Task<string> GetModeAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            if (_mode is not null && time.GetUtcNow() - _modeAt < Remember) return _mode;
        }
        var stored = await ReadAsync(ModeKey, ct);
        var mode = UpdateCheckModes.IsValid(stored) ? stored! : UpdateCheckModes.Startup;
        lock (_lock)
        {
            _mode = mode;
            _modeAt = time.GetUtcNow();
        }
        return mode;
    }

    public async Task SaveModeAsync(string mode, CancellationToken ct)
    {
        await WriteAsync(ModeKey, mode, ct);
        lock (_lock)
        {
            _mode = mode;
            _modeAt = time.GetUtcNow();
        }
    }

    public async Task<DateTimeOffset?> GetLastCheckAsync(CancellationToken ct) =>
        DateTimeOffset.TryParse(await ReadAsync(LastCheckKey, ct), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var at) ? at : null;

    public Task SetLastCheckAsync(DateTimeOffset at, CancellationToken ct) =>
        WriteAsync(LastCheckKey, at.ToString("O", System.Globalization.CultureInfo.InvariantCulture), ct);

    private async Task<string?> ReadAsync(string key, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.AppSettings.AsNoTracking().Where(s => s.Key == key).Select(s => s.Value).FirstOrDefaultAsync(ct);
    }

    private async Task WriteAsync(string key, string value, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = time.GetUtcNow().UtcDateTime;
        var row = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (row is null) db.AppSettings.Add(new AppSetting { Key = key, Value = value, UpdatedAt = now });
        else
        {
            row.Value = value;
            row.UpdatedAt = now;
        }
        await db.SaveChangesAsync(ct);
    }
}
