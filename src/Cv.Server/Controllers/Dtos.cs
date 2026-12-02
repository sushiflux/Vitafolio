using Cv.Server.Data;
using Cv.Server.Services;

namespace Cv.Server.Controllers;

// Request bodies: every property is nullable so that a missing value becomes our own "validation.required" field error
// (instead of the framework's generic model-binding message).

public sealed record SetupRequest(string? Username, string? DisplayName, string? Password, string? SetupToken = null);

/// <summary>
/// Setup of the Windows program: the password of the fixed admin account <c>Administrator</c> and, when the setup also creates the
/// first person account (or converts the legacy owner), that account's username, display name and password.
/// </summary>
public sealed record DesktopSetupRequest(string? AdminPassword, string? Username, string? DisplayName, string? Password);

public sealed record LoginRequest(string? Username, string? Password);

public sealed record LoginTwoFactorRequest(string? ChallengeId, string? Code);

public sealed record PreferencesRequest(string? Language, string? Theme, string? DateFormat);

public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);

/// <summary><see cref="CurrentPassword"/> is needed unless the instance forces 2FA and the session is fresh (see AccountController.TotpEnable).</summary>
public sealed record TotpEnableRequest(string? Code, string? CurrentPassword = null);

public sealed record TwoFactorDisableRequest(string? Password, string? Code);

/// <summary>
/// The step-up of the acting admin (password, and the 2FA code when that admin has 2FA) for account actions that hand out a password or
/// admin rights; nested, because these bodies already carry a <c>password</c> of their own (see AdminUsersController).
/// </summary>
public sealed record ReauthRequest(string? Password, string? Code);

public sealed record CreateUserRequest(string? Username, string? DisplayName, string? Password, string? Role, ReauthRequest? Reauth = null);

public sealed record UpdateUserRequest(string? DisplayName, string? Role, bool? Disabled, ReauthRequest? Reauth = null);

public sealed record SetPasswordRequest(string? NewPassword, ReauthRequest? Reauth = null);

public sealed record ResetTwoFactorRequest(ReauthRequest? Reauth = null);

public sealed record EmergencyResetConfirmRequest(string? Code, string? NewPassword);

/// <summary><c>password</c>/<c>code</c>: the step-up for changes that weaken the instance's protection (see AdminController).</summary>
public sealed record SettingsRequest(bool? RegistrationOpen, bool? RequireTwoFactor, IReadOnlyList<string>? AiAllowedHosts = null, string? Password = null, string? Code = null);

// Responses

/// <summary>
/// The signed-in user as the UI sees it (<c>/api/auth/me</c> and every sign-in answer). <see cref="MustChangePassword"/>: the password
/// is an initial one set by an admin; until the person chooses their own, everything but me, preferences, the own password change and
/// sign-out answers 403 <c>auth.password_change_required</c>.
/// </summary>
public sealed record UserDto(string Id, string Username, string DisplayName, string Role, bool TwoFactorEnabled, bool MustSetupTwoFactor,
    string? Language, string Theme, string DateFormat, bool MustChangePassword)
{
    public static UserDto From(User user, bool requireTwoFactor) => new(user.Id.ToString(), user.Username, user.DisplayName, user.Role,
        user.TotpEnabled, requireTwoFactor && !user.TotpEnabled && !user.IsLocalOwner, user.Language, user.Theme, user.DateFormat,
        user.MustChangePassword);
}

public sealed record UserResponse(UserDto User);

/// <summary>
/// An account in the admin list. <see cref="HasContent"/>: the account owns application data and therefore cannot become an admin
/// (see <c>Accounts.ContentOwnersAsync</c>). <see cref="MustChangePassword"/>: the account still has the initial password an admin set.
/// <see cref="InitialPasswordExpired"/>: that initial password is older than <c>Accounts.InitialPasswordLifetime</c>, so the account
/// cannot sign in until an admin sets a new one.
/// </summary>
public sealed record AdminUserDto(string Id, string Username, string DisplayName, string Role, bool Disabled, bool TwoFactorEnabled,
    DateTime CreatedAt, DateTime? LastLoginAt, bool HasContent, bool MustChangePassword, bool InitialPasswordExpired)
{
    public static AdminUserDto From(User user, bool hasContent, DateTime utcNow) => new(user.Id.ToString(), user.Username, user.DisplayName,
        user.Role, user.Disabled, user.TotpEnabled, user.CreatedAt, user.LastLoginAt, hasContent, user.MustChangePassword,
        Accounts.InitialPasswordExpired(user, utcNow));
}

public sealed record SessionDto(string Id, DateTime CreatedAt, DateTime LastUsedAt, string? Ip, string? UserAgent, bool Current);

/// <summary>Step-up credentials (password and, with 2FA, a code), required in both modes.</summary>
public sealed record StepUpRequest(string? Password, string? Code);
