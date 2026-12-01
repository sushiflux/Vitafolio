using System.Text.Json;
using Cv.Server.Security;
using Cv.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Cv.Server.Services;

/// <summary>
/// Admin accounts only manage the app and own no application data. Data from before that rule (an admin who used to write applications
/// too) or a restored older backup can break it, so at every start and after every restore each admin account with content becomes a
/// normal account. Idempotent: a second run finds nothing. The legacy owner of the Windows program is left alone - the desktop setup
/// converts it into the first person account. Afterwards there may be no active admin any more; the setup is then due again (server mode:
/// with a new setup code, announced by the caller).
/// </summary>
public static class AdminContentCleanup
{
    /// <summary>Returns how many accounts were changed.</summary>
    public static async Task<int> RunAsync(IServiceProvider services, ILogger logger, CancellationToken ct)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;

        var admins = await db.Users.Where(u => u.Role == Roles.Admin && !u.IsLocalOwner).ToListAsync(ct);
        if (admins.Count == 0) return 0;
        var withContent = await Accounts.ContentOwnersAsync(db, null, ct);
        var changed = admins.Where(a => withContent.Contains(a.Id)).ToList();
        foreach (var user in changed)
        {
            user.Role = Roles.User;
            user.UpdatedAt = now;
            db.ActivityLog.Add(new ActivityEntry
            {
                At = now,
                Action = "user.role_auto_user",
                Target = user.Username,
                Details = JsonSerializer.Serialize(new { userId = user.Id, from = Roles.Admin, to = Roles.User }, JsonSerializerOptions.Web),
            });
        }
        if (changed.Count == 0) return 0;
        await db.SaveChangesAsync(ct);
        foreach (var user in changed)
        {
            logger.LogWarning(
                "Admin-Konto '{User}' hat eigene Bewerbungsdaten und ist jetzt ein normales Konto. Admin-Konten verwalten nur die App und haben keine eigenen Daten.",
                LogText.Clean(user.Username));
        }
        return changed.Count;
    }
}
