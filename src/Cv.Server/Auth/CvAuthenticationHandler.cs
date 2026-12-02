using System.Security.Claims;
using System.Text.Encodings.Web;
using Cv.Server.Data;
using Cv.Server.Errors;
using Cv.Server.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Cv.Server.Auth;

/// <summary>
/// The one authentication scheme of the server, the same in both modes: the JWT from cookie <c>cv_access</c>; its session must still be
/// active and its user enabled (checked on every request, so revoking a session or disabling an account takes effect at once). In desktop
/// mode every <c>/api</c> request has passed the program's own guard before (exact host and the per-run cookie <c>cv_desktop</c>, see
/// <c>HostGuard.UseDesktopHostGuard</c>).
/// Failures answer 401 with a code: <c>auth.required</c> (nothing presented), <c>auth.expired</c> (refresh and retry),
/// <c>auth.invalid</c> (bad token or ended session), <c>auth.disabled</c>, <c>auth.initial_password_expired</c> (the account still has
/// an admin-set initial password that ran out, see <c>Accounts.InitialPasswordExpired</c>).
/// </summary>
public sealed class CvAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    TokenService tokens,
    SettingsService instanceSettings,
    AppDbContext db,
    TimeProvider time)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var token = Request.Cookies[AuthConstants.AccessCookie];
        if (string.IsNullOrEmpty(token)) return Fail("auth.required");
        if (token.Length > 4096) return Fail("auth.invalid");

        var result = await tokens.ValidateAccessTokenAsync(token);
        if (!result.Valid) return Fail(result.Expired ? "auth.expired" : "auth.invalid");

        var now = time.GetUtcNow().UtcDateTime;
        var row = await db.Sessions.AsNoTracking()
            .Where(s => s.Id == result.SessionId && s.UserId == result.UserId)
            .Select(s => new { s.RevokedAt, s.ExpiresAt, s.User })
            .FirstOrDefaultAsync(Context.RequestAborted);
        if (row?.User is null || row.RevokedAt is not null || row.ExpiresAt <= now) return Fail("auth.invalid");
        if (row.User.Disabled) return Fail("auth.disabled");
        // An initial password that ran out makes the account unusable, also for sessions started while it was still valid
        if (Accounts.InitialPasswordExpired(row.User, now)) return Fail("auth.initial_password_expired");

        var instance = await instanceSettings.GetAsync(Context.RequestAborted);
        return Success(row.User, result.SessionId, instance.RequireTwoFactor && !row.User.TotpEnabled);
    }

    private AuthenticateResult Success(User user, Guid? sessionId, bool mustSetupTwoFactor)
    {
        var claims = new List<Claim>
        {
            new(AuthConstants.ClaimUserId, user.Id.ToString()),
            new(AuthConstants.ClaimName, user.Username),
            new(AuthConstants.ClaimRole, user.Role),
        };
        if (sessionId is { } sid) claims.Add(new Claim(AuthConstants.ClaimSessionId, sid.ToString()));
        if (mustSetupTwoFactor) claims.Add(new Claim(AuthConstants.ClaimMustSetupTwoFactor, "true"));
        if (user.MustChangePassword) claims.Add(new Claim(AuthConstants.ClaimMustChangePassword, "true"));
        var principal = new ClaimsPrincipal(TokenService.Identity(claims));
        return AuthenticateResult.Success(new AuthenticationTicket(principal, AuthConstants.Scheme));
    }

    private AuthenticateResult Fail(string code)
    {
        Context.Items[AuthConstants.FailureCodeItem] = code;
        // "Nothing presented" is no failure of a credential, just an anonymous request
        return code == "auth.required" ? AuthenticateResult.NoResult() : AuthenticateResult.Fail(code);
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        var code = Context.Items[AuthConstants.FailureCodeItem] as string ?? "auth.required";
        var detail = code switch
        {
            "auth.expired" => "The sign-in token has expired. Refresh it and try again.",
            "auth.disabled" => "This account is disabled.",
            "auth.initial_password_expired" => "The initial password has expired. Ask your administrator to set a new one.",
            "auth.invalid" => "The sign-in is not valid any more. Please sign in again.",
            _ => "Sign-in required.",
        };
        return ApiProblem.WriteAsync(Context, StatusCodes.Status401Unauthorized, code, detail);
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties) =>
        ApiProblem.WriteAsync(Context, StatusCodes.Status403Forbidden, "auth.forbidden", "You are not allowed to do this.");
}
