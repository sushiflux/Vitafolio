using Cv.Server.Data;
using Cv.Server.Errors;
using Cv.Server.Security;
using Cv.Server.Services;
using Microsoft.EntityFrameworkCore;

namespace Cv.Server.Auth;

/// <summary>
/// Step-up check for actions that touch everyone's data (backup download, upload, restore): the admin's current password and - when 2FA
/// is on - a code (TOTP or recovery code) in the same request. The same in both modes.
/// </summary>
public sealed class StepUp(AppDbContext db, Accounts accounts, TwoFactorService twoFactor, ActivityLogger activity, AccountAttemptLimiter accountLimiter)
{
    public async Task VerifyAsync(HttpContext context, string? password, string? code, string action, CancellationToken ct)
    {
        var id = context.User.RequiredUserId();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct)
            ?? throw new ApiException(StatusCodes.Status401Unauthorized, "auth.invalid", "The account no longer exists.");
        accountLimiter.EnsureAllowed(context, user.NormalizedUsername);
        var ok = !string.IsNullOrEmpty(password) && password.Length <= InputRules.LoginFieldMax && accounts.CheckPassword(user, password);
        if (ok && user.TotpEnabled)
        {
            var factor = await twoFactor.VerifyAsync(user, code, ct);
            if (factor == SecondFactor.AlreadyUsed) throw TwoFactorService.CodeAlreadyUsed(StatusCodes.Status403Forbidden);
            ok = factor != SecondFactor.Invalid;
        }
        if (!ok)
        {
            accountLimiter.RecordFailure(context, user.NormalizedUsername);
            await activity.RecordNowAsync(context, "auth.reauth_failed", user.Username, new { action }, ct: ct);
            throw new ApiException(StatusCodes.Status403Forbidden, "auth.reauth_failed",
                user.TotpEnabled ? "Password or two-factor code is wrong." : "The password is wrong.",
                new Dictionary<string, object?> { ["twoFactorRequired"] = user.TotpEnabled });
        }
        await db.SaveChangesAsync(ct); // a re-hashed password
    }
}
