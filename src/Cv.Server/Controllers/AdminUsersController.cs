using Cv.Server.Auth;
using Cv.Server.Data;
using Cv.Server.Errors;
using Cv.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Cv.Server.Controllers;

/// <summary>
/// Account management for admins (both modes). Rules: there is always at least one enabled admin; an admin cannot demote,
/// disable or delete themselves, and cannot set their own password or reset their own two-factor authentication here (that needs
/// "My account" and the current password, see <see cref="IsSelf"/>); an account that owns application data cannot become an admin. Admins manage accounts only - they never
/// see other users' application data. The legacy owner of the Windows program is not listed and cannot be changed here.
/// Every action that hands out a password or admin rights needs the step-up of the acting admin (<see cref="StepUp"/>), see
/// <see cref="VerifyStepUpAsync"/>.
/// </summary>
[ApiController]
[Route("api/admin/users")]
[Authorize(Policy = AuthConstants.AdminPolicy)]
public sealed class AdminUsersController(
    AppDbContext db,
    Accounts accounts,
    SessionService sessions,
    TwoFactorService twoFactor,
    ActivityLogger activity,
    Storage.DataFiles files,
    StepUp stepUp,
    Security.AccountAttemptLimiter accountLimiter,
    TimeProvider time) : ControllerBase
{
    [HttpGet]
    public async Task<IReadOnlyList<AdminUserDto>> List(CancellationToken ct)
    {
        var users = await db.Users.AsNoTracking().Where(u => !u.IsLocalOwner).OrderBy(u => u.NormalizedUsername).ToListAsync(ct);
        var withContent = await Accounts.ContentOwnersAsync(db, null, ct);
        var now = Now;
        return users.Select(u => AdminUserDto.From(u, withContent.Contains(u.Id), now)).ToList();
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateUserRequest body, CancellationToken ct)
    {
        // All fields in one answer (CreateWithInitialPasswordAsync checks the account fields again, which is harmless). The password is
        // an initial one: shorter rule, and the account must choose its own at its first sign-in
        var errors = new FieldErrors();
        InputRules.Username(errors, "username", body.Username);
        InputRules.DisplayName(errors, "displayName", body.DisplayName);
        InputRules.InitialPassword(errors, "password", body.Password);
        InputRules.OneOf(errors, "role", body.Role, Roles.Admin, Roles.User);
        errors.ThrowIfAny();
        if (body.Role == Roles.Admin)
        {
            // A taken name is answered before the step-up, so a used 2FA code is not wasted on it
            await accounts.EnsureUsernameFreeAsync(body.Username!, ct);
            await VerifyStepUpAsync(body.Reauth, "user.create_admin", ct);
        }
        var user = await accounts.CreateWithInitialPasswordAsync(body.Username, body.DisplayName, body.Password, body.Role!, ct);
        activity.Record(HttpContext, "user.created", user.Username, new { role = user.Role, initial = true });
        await db.SaveChangesAsync(ct);
        // Failures guessed at this name before the account existed must not block the password just handed out
        accountLimiter.Reset(user.NormalizedUsername);
        return StatusCode(StatusCodes.Status201Created, AdminUserDto.From(user, hasContent: false, Now));
    }

    [HttpPatch("{id:guid}")]
    public async Task<AdminUserDto> Update(Guid id, [FromBody] UpdateUserRequest body, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (body.DisplayName is not null) InputRules.DisplayName(errors, "displayName", body.DisplayName);
        if (body.Role is not null) InputRules.OneOf(errors, "role", body.Role, Roles.Admin, Roles.User);
        errors.ThrowIfAny();

        // Becoming an admin needs the step-up; outside the gate and the transaction, so a failed attempt stays in the activity log. The
        // refusal for an account with application data comes first, so a 2FA code is not used up for an answer known beforehand.
        // Enabling a disabled admin account hands out active admin rights again, so it needs the same step-up (otherwise a stolen admin
        // session could re-enable an old admin account whose password is known, and so get around the step-up of backups and settings).
        var verified = false;
        if (body.Role == Roles.Admin || body.Disabled == false)
        {
            var current = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id && !u.IsLocalOwner, ct)
                ?? throw ApiException.NotFound("user.not_found", "This account does not exist.");
            if (body.Role == Roles.Admin && current.Role != Roles.Admin)
            {
                if (await accounts.HasContentAsync(id, ct)) throw RoleHasContent();
                await VerifyStepUpAsync(body.Reauth, "user.promote", ct);
                verified = true;
            }
            else if (ReactivatesAdmin(current, body))
            {
                await VerifyStepUpAsync(body.Reauth, "user.enable_admin", ct);
                verified = true;
            }
        }

        await using var _ = await AdminChangeGate.EnterAsync(ct);
        // SQLite transactions start IMMEDIATE (write lock), so nothing can be saved between the content check and the role change. A
        // content request of that account that authenticated just before the change could still save afterwards; that rare case is
        // corrected at the next start (AdminContentCleanup)
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var result = await UpdateCoreAsync(id, body, verified, ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    private async Task<AdminUserDto> UpdateCoreAsync(Guid id, UpdateUserRequest body, bool stepUpVerified, CancellationToken ct)
    {
        var user = await FindAsync(id, ct);
        var self = user.Id == User.RequiredUserId();
        var losesAdmin = user.Role == Roles.Admin && !user.Disabled
            && ((body.Role is not null && body.Role != Roles.Admin) || body.Disabled == true);
        if (losesAdmin && await accounts.OtherActiveAdminsAsync(user.Id, ct) == 0)
        {
            throw ApiException.Conflict("user.last_admin", "This is the last active administrator; it must stay an enabled administrator.");
        }
        await EnsureActorStillAdminAsync(ct);
        if (self && body.Role is not null && body.Role != Roles.Admin)
        {
            throw ApiException.Conflict("user.self_demote", "You cannot remove your own administrator role.");
        }
        if (self && body.Disabled == true) throw ApiException.Conflict("user.self_disable", "You cannot disable your own account.");
        var hasContent = await accounts.HasContentAsync(user.Id, ct);
        if (body.Role == Roles.Admin && user.Role != Roles.Admin && hasContent)
        {
            throw RoleHasContent();
        }
        // The account was demoted by somebody else between the check above and the gate: it is a promotion after all
        if (body.Role == Roles.Admin && user.Role != Roles.Admin && !stepUpVerified)
        {
            throw new ApiException(StatusCodes.Status403Forbidden, "auth.reauth_failed", "Confirm this change with your password.");
        }
        // Likewise the account was disabled by somebody else between the check above and the gate: it is a re-activation after all
        if (ReactivatesAdmin(user, body) && !stepUpVerified)
        {
            throw new ApiException(StatusCodes.Status403Forbidden, "auth.reauth_failed", "Confirm this change with your password.");
        }

        if (body.DisplayName is not null && body.DisplayName.Trim() != user.DisplayName)
        {
            // The master profile created automatically from the display name follows the rename; otherwise its names would no longer
            // match the display name and the account would count as having content (Accounts.ContentOwnersAsync)
            var profile = await db.Profiles.FirstOrDefaultAsync(p => p.UserId == user.Id, ct);
            // Only while the account has no content at all: a profile the person filled in keeps its names even if they equal the display name
            if (!hasContent && profile is not null && Accounts.IsAutoNamed(profile, user.DisplayName))
            {
                (profile.FirstName, profile.LastName) = Accounts.SplitDisplayName(body.DisplayName);
                profile.UpdatedAt = time.GetUtcNow().UtcDateTime;
            }
            activity.Record(HttpContext, "user.updated", user.Username, new { displayName = new { from = user.DisplayName, to = body.DisplayName.Trim() } });
            user.DisplayName = body.DisplayName.Trim();
        }
        if (body.Role is not null && body.Role != user.Role)
        {
            activity.Record(HttpContext, "user.role_changed", user.Username, new { from = user.Role, to = body.Role });
            user.Role = body.Role;
        }
        var disabledNow = false;
        if (body.Disabled is { } disabled && disabled != user.Disabled)
        {
            activity.Record(HttpContext, disabled ? "user.disabled" : "user.enabled", user.Username);
            user.Disabled = disabled;
            disabledNow = disabled;
        }
        user.UpdatedAt = time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        if (disabledNow) await sessions.RevokeAllAsync(user.Id, "user_disabled", null, ct);
        return AdminUserDto.From(user, hasContent, Now);
    }

    [HttpPost("{id:guid}/reset-2fa")]
    public async Task<AdminUserDto> ResetTwoFactor(Guid id, [FromBody] ResetTwoFactorRequest body, CancellationToken ct)
    {
        var user = await FindAsync(id, ct);
        if (IsSelf(user))
        {
            throw ApiException.Conflict("user.self_reset_2fa", "You cannot reset your own two-factor authentication here; use \"My account\".");
        }
        await VerifyStepUpAsync(body.Reauth, "user.reset_2fa", ct);
        await twoFactor.DisableAsync(user, ct);
        activity.Record(HttpContext, "twofactor.reset", user.Username);
        await db.SaveChangesAsync(ct);
        return AdminUserDto.From(user, await accounts.HasContentAsync(user.Id, ct), Now);
    }

    [HttpPost("{id:guid}/password")]
    public async Task<IActionResult> SetPassword(Guid id, [FromBody] SetPasswordRequest body, CancellationToken ct)
    {
        // An initial password: shorter rule, and the account must choose its own at its next sign-in
        var errors = new FieldErrors();
        InputRules.InitialPassword(errors, "newPassword", body.NewPassword);
        errors.ThrowIfAny();

        var user = await FindAsync(id, ct);
        if (IsSelf(user))
        {
            throw ApiException.Conflict("user.self_password",
                "You cannot set your own password here; change it under \"My account\" with your current password.");
        }
        await VerifyStepUpAsync(body.Reauth, "user.set_password", ct);
        accounts.SetPassword(user, body.NewPassword!, initial: true);
        activity.Record(HttpContext, "user.password_set", user.Username, new { initial = true });
        await db.SaveChangesAsync(ct);
        await sessions.RevokeAllAsync(user.Id, "password_set", null, ct);
        // A new initial password lifts a lockout, also one an attacker keeps up by guessing (see AccountAttemptLimiter)
        accountLimiter.Reset(user.NormalizedUsername);
        return NoContent();
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await using var _ = await AdminChangeGate.EnterAsync(ct);
        return await DeleteCoreAsync(id, ct);
    }

    private async Task<IActionResult> DeleteCoreAsync(Guid id, CancellationToken ct)
    {
        var user = await FindAsync(id, ct);
        if (user.Role == Roles.Admin && !user.Disabled && await accounts.OtherActiveAdminsAsync(user.Id, ct) == 0)
        {
            throw ApiException.Conflict("user.last_admin", "This is the last active administrator and cannot be deleted.");
        }
        await EnsureActorStillAdminAsync(ct);
        if (user.Id == User.RequiredUserId()) throw ApiException.Conflict("user.self_delete", "You cannot delete your own account.");
        db.Users.Remove(user);
        activity.Record(HttpContext, "user.deleted", user.Username, new { userId = user.Id });
        await db.SaveChangesAsync(ct);
        // After the commit: the rows are gone, the files follow (photo, signatures, attachments, archived dossiers)
        files.DeleteAllOfUser(user.Id);
        return NoContent();
    }

    /// <summary>
    /// The admin actions that replace credentials skip every check of the old ones. That is right for somebody else's account but not
    /// for the own one: password and two-factor code are exactly what the step-up (<see cref="StepUp"/>) asks before backups, restores
    /// and weakening settings, so with only a stolen session, resetting the own 2FA and then setting an own password would satisfy it.
    /// The own account goes through "My account", which asks for the current password.
    /// </summary>
    private bool IsSelf(User user) => user.Id == User.RequiredUserId();

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Creating an admin, making an account one, enabling a disabled one, setting a password and resetting 2FA all end with an account whose sign-in the acting
    /// admin knows or chooses. With only a stolen admin session that would be a way around the step-up of backups and settings (sign in
    /// as that account, whose password is known). So these actions ask the acting admin's own password (and 2FA code) first, like the
    /// backup actions. Call it before anything is added to the context: the step-up saves the context (a re-hashed password).
    /// </summary>
    private Task VerifyStepUpAsync(ReauthRequest? reauth, string action, CancellationToken ct) =>
        stepUp.VerifyAsync(HttpContext, reauth?.Password, reauth?.Code, action, ct);

    /// <summary>
    /// The request turns an account that is a disabled admin now into an enabled admin (the role may be sent along unchanged). A disabled
    /// admin that is demoted in the same request ends as a normal account and is not affected; promotions are checked separately.
    /// </summary>
    private static bool ReactivatesAdmin(User current, UpdateUserRequest body) =>
        current is { Role: Roles.Admin, Disabled: true } && body.Disabled == false && (body.Role ?? current.Role) == Roles.Admin;

    private static ApiException RoleHasContent() => ApiException.Conflict("user.role_has_content",
        "This account has application data of its own and therefore cannot become an admin account.");

    /// <summary>
    /// Inside the gate: the acting admin may have lost the role a moment ago through a concurrent request (the authorization ran before).
    /// </summary>
    private async Task EnsureActorStillAdminAsync(CancellationToken ct)
    {
        var actor = User.RequiredUserId();
        if (!await db.Users.AnyAsync(u => u.Id == actor && u.Role == Roles.Admin && !u.Disabled, ct))
        {
            throw ApiException.Forbidden("auth.forbidden", "You are not allowed to do this.");
        }
    }

    private async Task<User> FindAsync(Guid id, CancellationToken ct) =>
        await db.Users.FirstOrDefaultAsync(u => u.Id == id && !u.IsLocalOwner, ct)
        ?? throw ApiException.NotFound("user.not_found", "This account does not exist.");
}
