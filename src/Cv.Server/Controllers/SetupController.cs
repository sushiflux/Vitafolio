using Cv.Server.Auth;
using Cv.Server.Configuration;
using Cv.Server.Data;
using Cv.Server.Errors;
using Cv.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Cv.Server.Controllers;

/// <summary>
/// Public start information for the UI and the creation of the admin account. The setup is due while no active admin exists (both modes):
/// at the first start, and again when every admin became a normal account (<see cref="AdminContentCleanup"/>). Server mode needs the
/// one-time setup code from the log; the Windows program needs none (its guard lets only the program's own window through).
/// </summary>
[ApiController]
[AllowAnonymous]
public sealed class SetupController(AppDbContext db, ServerSettings settings, SettingsService instanceSettings) : ControllerBase
{
    // Setup must happen exactly once even when two requests arrive at the same moment
    private static readonly SemaphoreSlim SetupGate = new(1, 1);

    [HttpGet("/api/bootstrap")]
    public async Task<IActionResult> Bootstrap(CancellationToken ct)
    {
        var server = !settings.IsDesktop;
        var setupRequired = await Accounts.SetupRequiredAsync(db, ct);
        var instance = await instanceSettings.GetAsync(ct);
        var desktopSetup = server ? null : await DesktopSetupStateAsync(ct);
        return Ok(new
        {
            productName = Branding.ProductName,
            mode = server ? "server" : "desktop",
            setupRequired,
            // At least one account somebody can sign in with (the legacy owner of the Windows program has no password)
            hasAccounts = await db.Users.AnyAsync(u => !u.IsLocalOwner && !u.Disabled, ct),
            setupCreatesPersonAccount = desktopSetup?.CreatesPersonAccount ?? false,
            legacyOwnerName = desktopSetup?.LegacyOwner?.DisplayName,
            // Registration exists only once an admin does; the Windows program always allows it, the server only when the admin opened it
            registrationOpen = !setupRequired && (!server || instance.RegistrationOpen),
            // The first admin of a server needs the one-time setup code from the server log
            setupTokenRequired = setupRequired && server,
            rules = InputRules.Describe(),
            languages = new[] { "de", "en" },
            // The fonts documents can use: one list for the CV, the cover letter and the dossier
            documentFonts = Documents.DocumentFonts.Describe(),
            // The CV designs on offer, in the order the UI shows them
            documentDesigns = Documents.DocumentDesigns.Describe(),
        });
    }

    [HttpPost("/api/setup")]
    [ServerModeOnly]
    [EnableRateLimiting(RateLimitPolicies.Setup)]
    public async Task<ActionResult<UserResponse>> Setup([FromBody] SetupRequest body, [FromServices] Accounts accounts,
        [FromServices] SessionService sessions, [FromServices] ActivityLogger activity, [FromServices] SetupToken setupToken,
        [FromServices] ILogger<SetupController> logger, CancellationToken ct)
    {
        await SetupGate.WaitAsync(ct);
        try
        {
            if (!await Accounts.SetupRequiredAsync(db, ct))
            {
                throw ApiException.Conflict("setup.already_done", "An administrator account already exists.");
            }
            if (!setupToken.Matches(body.SetupToken))
            {
                logger.LogWarning("Einrichtung mit fehlendem oder falschem Einrichtungscode abgewiesen (IP {Ip}).", ClientInfo.Ip(HttpContext));
                throw ApiException.Field("setupToken", "setup.token_invalid",
                    "The setup code is missing or wrong. It is in the server log (Docker / Unraid: the container's logs).", StatusCodes.Status403Forbidden);
            }
            var user = await accounts.CreateAsync(body.Username, body.DisplayName, body.Password, Roles.Admin, ct);
            activity.Record(HttpContext, "setup.completed", user.Username, null, user.Id, user.Username);
            await db.SaveChangesAsync(ct);
            setupToken.Consume();
            await sessions.StartAsync(HttpContext, user, ct);
            await activity.RecordNowAsync(HttpContext, "auth.login", user.Username, new { method = "setup" }, user.Id, user.Username, ct);
            return new UserResponse(UserDto.From(user, (await instanceSettings.GetAsync(ct)).RequireTwoFactor));
        }
        finally
        {
            SetupGate.Release();
        }
    }

    /// <summary>
    /// Setup of the Windows program, without a setup code: creates the admin account <c>Administrator</c> (or reuses an empty old one) and - when no person account
    /// that can sign in exists yet - the first person account. If the legacy owner of an earlier version is there, that account becomes
    /// the person account (same id, so all its data stays with it) instead of a new one. Everything in one transaction; signs in as the
    /// person (without a person part: as the admin).
    /// </summary>
    [HttpPost("/api/setup/desktop")]
    [DesktopModeOnly]
    [EnableRateLimiting(RateLimitPolicies.Setup)]
    public async Task<ActionResult<UserResponse>> DesktopSetup([FromBody] DesktopSetupRequest body, [FromServices] Accounts accounts,
        [FromServices] SessionService sessions, [FromServices] ActivityLogger activity,
        [FromServices] TwoFactorService twoFactor, [FromServices] ILogger<SetupController> logger, CancellationToken ct)
    {
        await SetupGate.WaitAsync(ct);
        try
        {
            if (!await Accounts.SetupRequiredAsync(db, ct))
            {
                throw ApiException.Conflict("setup.already_done", "An administrator account already exists.");
            }
            var state = await DesktopSetupStateAsync(ct);

            // All field errors in one answer, named like the request fields
            var errors = new FieldErrors();
            InputRules.Password(errors, "adminPassword", body.AdminPassword);
            if (state.CreatesPersonAccount)
            {
                InputRules.Username(errors, "username", body.Username);
                InputRules.DisplayName(errors, "displayName", body.DisplayName);
                InputRules.Password(errors, "password", body.Password);
            }
            errors.ThrowIfAny();

            var adminNormalized = Accounts.Normalize(AuthConstants.DesktopAdminUsername);
            if (state.CreatesPersonAccount && Accounts.Normalize(body.Username!) == adminNormalized)
            {
                throw ApiException.Field("username", "user.username_taken", "This username is already taken.", StatusCodes.Status409Conflict);
            }

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var admin = await ClaimAdministratorAccountAsync(adminNormalized, body.AdminPassword!, accounts, sessions, twoFactor, ct);
            activity.Record(HttpContext, "setup.completed", admin.Username, null, admin.Id, admin.Username);

            User? person = null;
            if (state.CreatesPersonAccount && state.LegacyOwner is { } legacy)
            {
                person = await ConvertLegacyOwnerAsync(legacy.Id, body, accounts, ct);
                activity.Record(HttpContext, "setup.legacy_owner_converted", person.Username, new { userId = person.Id }, admin.Id, admin.Username);
            }
            else if (state.CreatesPersonAccount)
            {
                person = await accounts.CreateAsync(body.Username, body.DisplayName, body.Password, Roles.User, ct);
                activity.Record(HttpContext, "user.created", person.Username, new { role = person.Role }, admin.Id, admin.Username);
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            if (person is not null && state.LegacyOwner is not null)
            {
                logger.LogInformation("Das alte Besitzerkonto des Windows-Programms ist jetzt das Konto '{User}'; seine Daten bleiben erhalten.", LogText(person.Username));
            }

            var signedIn = person ?? admin;
            await sessions.StartAsync(HttpContext, signedIn, ct);
            await activity.RecordNowAsync(HttpContext, "auth.login", signedIn.Username, new { method = "setup" }, signedIn.Id, signedIn.Username, ct);
            return new UserResponse(UserDto.From(signedIn, (await instanceSettings.GetAsync(ct)).RequireTwoFactor));
        }
        finally
        {
            SetupGate.Release();
        }
    }

    /// <summary>
    /// The account the desktop setup signs the admin in with. Normally a new <c>Administrator</c>; but another admin may have demoted or
    /// disabled the old one, after which the setup is due again while the name is still taken. An account of that name without
    /// application data is therefore reused (admin, enabled, new password, 2FA off, sessions ended) - nothing is lost by that. One that
    /// holds application data stays untouched and the setup is refused: making it an admin would let an admin reach that data.
    /// </summary>
    private async Task<User> ClaimAdministratorAccountAsync(string adminNormalized, string password, Accounts accounts,
        SessionService sessions, TwoFactorService twoFactor, CancellationToken ct)
    {
        var existing = await db.Users.FirstOrDefaultAsync(u => u.NormalizedUsername == adminNormalized, ct);
        if (existing is null)
        {
            return await accounts.CreateAsync(AuthConstants.DesktopAdminUsername, AuthConstants.DesktopAdminUsername, password, Roles.Admin, ct);
        }
        if (existing.IsLocalOwner || await accounts.HasContentAsync(existing.Id, ct))
        {
            throw ApiException.Field("adminPassword", "user.username_taken",
                $"Another account already uses the username {AuthConstants.DesktopAdminUsername}.", StatusCodes.Status409Conflict);
        }
        existing.Role = Roles.Admin;
        existing.Disabled = false;
        accounts.SetPassword(existing, password);
        await twoFactor.DisableAsync(existing, ct);
        await sessions.RevokeAllAsync(existing.Id, "setup_reset", null, ct);
        return existing;
    }

    /// <summary>The legacy owner keeps its id (and with it all data) and becomes a normal account with the chosen sign-in details.</summary>
    private async Task<User> ConvertLegacyOwnerAsync(Guid ownerId, DesktopSetupRequest body, Accounts accounts, CancellationToken ct)
    {
        var owner = await db.Users.FirstAsync(u => u.Id == ownerId, ct);
        var normalized = Accounts.Normalize(body.Username!);
        if (await db.Users.AnyAsync(u => u.NormalizedUsername == normalized && u.Id != owner.Id, ct))
        {
            throw ApiException.Field("username", "user.username_taken", "This username is already taken.", StatusCodes.Status409Conflict);
        }
        owner.Username = body.Username!;
        owner.NormalizedUsername = normalized;
        owner.DisplayName = body.DisplayName!.Trim();
        owner.Role = Roles.User;
        owner.IsLocalOwner = false;
        owner.Disabled = false;
        accounts.SetPassword(owner, body.Password!);
        return owner;
    }

    private sealed record DesktopSetupState(bool CreatesPersonAccount, User? LegacyOwner);

    /// <summary>
    /// Windows program: the setup also creates the first person account while no person account that can sign in exists; a legacy owner
    /// is then converted instead of creating a new one.
    /// </summary>
    private async Task<DesktopSetupState> DesktopSetupStateAsync(CancellationToken ct)
    {
        // The account named like the admin does not count: the setup turns it into the admin (ClaimAdministratorAccountAsync), so it cannot be the person
        var adminNormalized = Accounts.Normalize(AuthConstants.DesktopAdminUsername);
        var hasPerson = await db.Users.AnyAsync(u => u.Role == Roles.User && !u.IsLocalOwner && !u.Disabled && u.NormalizedUsername != adminNormalized, ct);
        var legacy = hasPerson ? null : await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.IsLocalOwner, ct);
        return new DesktopSetupState(!hasPerson, legacy);
    }

    private static string LogText(string value) => Security.LogText.Clean(value);
}
