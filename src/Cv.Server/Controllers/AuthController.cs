using Cv.Server.Auth;
using Cv.Server.Data;
using Cv.Server.Errors;
using Cv.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Cv.Server.Controllers;

/// <summary>Sign-in, second factor, token refresh, sign-out, registration and "who am I".</summary>
[ApiController]
[Route("api/auth")]
public sealed class AuthController(
    AppDbContext db,
    Accounts accounts,
    SessionService sessions,
    TwoFactorService twoFactor,
    LoginChallengeStore challenges,
    ActivityLogger activity,
    SettingsService instanceSettings,
    Security.AccountAttemptLimiter accountLimiter,
    TimeProvider time) : ControllerBase
{
    /// <summary>
    /// The initial password an admin set is older than <see cref="Accounts.InitialPasswordLifetime"/>: no session, 403
    /// <c>auth.initial_password_expired</c>, recorded like any refused sign-in. Call only after the password was confirmed.
    /// </summary>
    private async Task EnsureInitialPasswordValidAsync(User user, CancellationToken ct)
    {
        if (!Accounts.InitialPasswordExpired(user, time.GetUtcNow().UtcDateTime)) return;
        await activity.RecordNowAsync(HttpContext, "auth.login_failed", user.Username, new { reason = "initial_password_expired" }, user.Id, user.Username, ct);
        throw ApiException.Forbidden("auth.initial_password_expired",
            "The initial password has expired. Ask your administrator to set a new one.");
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Login)]
    public async Task<IActionResult> Login([FromBody] LoginRequest body, CancellationToken ct)
    {
        // No rules are revealed here: only presence and an upper bound
        var errors = new FieldErrors();
        InputRules.Required(errors, "username", body.Username);
        InputRules.Required(errors, "password", body.Password);
        errors.ThrowIfAny();

        var normalized = Accounts.Normalize(body.Username!);
        var user = await db.Users.FirstOrDefaultAsync(u => u.NormalizedUsername == normalized && !u.IsLocalOwner, ct);
        // An account with an admin-set initial password has one budget for all networks (see AccountAttemptLimiter); an unknown name
        // is counted like any other account, per network
        var initialPassword = user?.MustChangePassword == true;
        accountLimiter.EnsureAllowed(HttpContext, normalized, initialPassword);
        if (!accounts.CheckPassword(user, body.Password!))
        {
            accountLimiter.RecordFailure(HttpContext, normalized, initialPassword);
            await activity.RecordNowAsync(HttpContext, "auth.login_failed", body.Username, new { reason = "invalid_credentials" },
                user?.Id, user?.Username, ct);
            throw new ApiException(StatusCodes.Status401Unauthorized, "auth.invalid_credentials", "Username or password is wrong.");
        }
        if (user!.Disabled)
        {
            await activity.RecordNowAsync(HttpContext, "auth.login_failed", user.Username, new { reason = "disabled" }, user.Id, user.Username, ct);
            throw ApiException.Forbidden("auth.disabled", "This account is disabled.");
        }
        // Only after the password was confirmed: whoever does not know it learns nothing about the state of the account
        await EnsureInitialPasswordValidAsync(user, ct);
        if (user.TotpEnabled)
        {
            await db.SaveChangesAsync(ct); // a re-hashed password
            return Ok(new { twoFactorRequired = true, challengeId = challenges.Create(user.Id) });
        }
        return Ok(await CompleteLoginAsync(user, "password", ct));
    }

    [HttpPost("login/2fa")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.TwoFactor)]
    public async Task<ActionResult<UserResponse>> LoginTwoFactor([FromBody] LoginTwoFactorRequest body, CancellationToken ct)
    {
        var errors = new FieldErrors();
        InputRules.Required(errors, "challengeId", body.ChallengeId, 128);
        InputRules.Required(errors, "code", body.Code, 64);
        errors.ThrowIfAny();

        var userId = challenges.Use(body.ChallengeId);
        if (userId is null)
        {
            throw new ApiException(StatusCodes.Status401Unauthorized, "auth.challenge_invalid",
                "The sign-in step has expired or was used too often. Please enter your password again.");
        }
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null || user.Disabled)
        {
            challenges.Complete(body.ChallengeId!);
            throw ApiException.Forbidden("auth.disabled", "This account is disabled.");
        }
        // The password step was passed with a still valid initial password, but it may have run out since (the challenge holder knows
        // the password, so the answer reveals nothing new)
        if (Accounts.InitialPasswordExpired(user, time.GetUtcNow().UtcDateTime))
        {
            challenges.Complete(body.ChallengeId!);
            await EnsureInitialPasswordValidAsync(user, ct);
        }
        accountLimiter.EnsureAllowed(HttpContext, user);
        var factor = await twoFactor.VerifyAsync(user, body.Code, ct);
        if (factor != SecondFactor.Totp && factor != SecondFactor.RecoveryCode)
        {
            if (factor == SecondFactor.Invalid) accountLimiter.RecordFailure(HttpContext, user);
            await activity.RecordNowAsync(HttpContext, "auth.twofactor_failed", user.Username, null, user.Id, user.Username, ct);
            if (factor == SecondFactor.AlreadyUsed) throw TwoFactorService.CodeAlreadyUsed(StatusCodes.Status401Unauthorized);
            throw ApiException.Field("code", "auth.twofactor_invalid", "The code is wrong or was already used.", StatusCodes.Status401Unauthorized);
        }
        challenges.Complete(body.ChallengeId!);
        return await CompleteLoginAsync(user, factor == SecondFactor.Totp ? "totp" : "recovery_code", ct);
    }

    [HttpPost("refresh")]
    [AllowAnonymous]
    public async Task<ActionResult<UserResponse>> Refresh(CancellationToken ct)
    {
        var user = await sessions.RefreshAsync(HttpContext, ct);
        return new UserResponse(UserDto.From(user, (await instanceSettings.GetAsync(ct)).RequireTwoFactor));
    }

    /// <summary>Ends the current session. Anonymous on purpose: it also works with an expired access token (via the refresh cookie).</summary>
    [HttpPost("logout")]
    [AllowAnonymous]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        var session = await sessions.FindCurrentAsync(HttpContext, ct);
        if (session is not null && session.RevokedAt is null)
        {
            await sessions.RevokeAsync(session, "logout", ct);
            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == session.UserId, ct);
            await activity.RecordNowAsync(HttpContext, "auth.logout", user?.Username, null, session.UserId, user?.Username, ct);
        }
        SessionService.ClearCookies(HttpContext);
        return NoContent();
    }

    [HttpPost("register")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Register)]
    public async Task<ActionResult<UserResponse>> Register([FromBody] SetupRequest body, [FromServices] Configuration.ServerSettings settings,
        CancellationToken ct)
    {
        if (await Accounts.SetupRequiredAsync(db, ct)) throw ApiException.Conflict("setup.required", "The admin account must be created through setup first.");
        // The Windows program always lets people on this PC register (its guard admits only the program window); a server only when the admin opened it
        if (!settings.IsDesktop && !(await instanceSettings.GetAsync(ct)).RegistrationOpen)
        {
            throw ApiException.Forbidden("registration.closed", "Registration is closed. Ask an administrator for an account.");
        }
        var user = await accounts.CreateAsync(body.Username, body.DisplayName, body.Password, Roles.User, ct);
        activity.Record(HttpContext, "auth.register", user.Username, null, user.Id, user.Username);
        await db.SaveChangesAsync(ct);
        return await CompleteLoginAsync(user, "register", ct);
    }

    [HttpPost("emergency-reset/request")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.EmergencyReset)]
    public async Task<IActionResult> RequestEmergencyReset(
        [FromServices] EmergencyToken emergencyToken,
        CancellationToken ct)
    {
        // The same answer in every case: a stranger learns neither how many administrators exist nor whether a code is already waiting
        if (await ActiveAdmins().CountAsync(ct) == 1) emergencyToken.EnsureAndAnnounce();
        return Ok(new { requested = true });
    }

    [HttpPost("emergency-reset/confirm")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.EmergencyReset)]
    public async Task<IActionResult> ConfirmEmergencyReset(
        [FromBody] EmergencyResetConfirmRequest body,
        [FromServices] EmergencyToken emergencyToken,
        [FromServices] ILogger<AuthController> logger,
        CancellationToken ct)
    {
        var errors = new FieldErrors();
        InputRules.Required(errors, "code", body.Code, 128);
        InputRules.Password(errors, "newPassword", body.NewPassword);
        errors.ThrowIfAny();

        ApiException Refused()
        {
            logger.LogWarning("Admin-Notfall-Reset mit ungültigem oder abgelaufenem Code abgewiesen (IP {Ip}).", ClientInfo.Ip(HttpContext));
            return ApiException.Field("code", "emergency_reset.code_invalid", "The emergency reset code is missing, expired or wrong.", StatusCodes.Status403Forbidden);
        }

        // Check and reservation are one step, so one code cannot be redeemed twice at the same moment
        if (!emergencyToken.TryReserve(body.Code)) throw Refused();
        User admin;
        try
        {
            var admins = await ActiveAdmins().ToListAsync(ct);
            if (admins.Count != 1) throw Refused();
            admin = admins[0];
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            accounts.SetPassword(admin, body.NewPassword!);
            await twoFactor.DisableAsync(admin, ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch
        {
            emergencyToken.Release();
            throw;
        }
        // Only now, after the new password is stored: a failure above leaves the code usable
        emergencyToken.Complete();

        await sessions.RevokeAllAsync(admin.Id, "emergency_reset", null, ct);
        await activity.RecordNowAsync(HttpContext, "admin.emergency_reset", admin.Username, new { resetTwoFactor = true }, admin.Id, admin.Username, ct);
        logger.LogWarning("Passwort und 2FA für Administrator '{Admin}' per Notfall-Reset zurückgesetzt (IP {Ip}).", admin.Username, ClientInfo.Ip(HttpContext));

        return Ok(new { success = true, username = admin.Username });
    }

    private IQueryable<User> ActiveAdmins() => Accounts.ActiveAdmins(db);

    [HttpGet("me")]
    [Authorize]
    [AllowDuringPasswordChange]
    [AllowDuringTwoFactorSetup]
    public async Task<ActionResult<UserResponse>> Me(CancellationToken ct)
    {
        var id = User.RequiredUserId();
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct)
            ?? throw new ApiException(StatusCodes.Status401Unauthorized, "auth.invalid", "The account no longer exists.");
        return new UserResponse(UserDto.From(user, (await instanceSettings.GetAsync(ct)).RequireTwoFactor));
    }

    private async Task<UserResponse> CompleteLoginAsync(User user, string method, CancellationToken ct)
    {
        await sessions.StartAsync(HttpContext, user, ct);
        await activity.RecordNowAsync(HttpContext, "auth.login", user.Username, new { method }, user.Id, user.Username, ct);
        return new UserResponse(UserDto.From(user, (await instanceSettings.GetAsync(ct)).RequireTwoFactor));
    }
}
