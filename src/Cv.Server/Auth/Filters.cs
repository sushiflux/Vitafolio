using Cv.Server.Configuration;
using Cv.Server.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Cv.Server.Auth;

/// <summary>The endpoint exists only in desktop mode; a server answers 404.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class DesktopModeOnlyAttribute : Attribute, IResourceFilter
{
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        if (!context.HttpContext.RequestServices.GetRequiredService<ServerSettings>().IsDesktop)
        {
            context.Result = ServerModeOnlyAttribute.NotFound(context.HttpContext);
        }
    }

    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }
}

/// <summary>The endpoint exists only in server mode; the Windows program answers 404 (e.g. the setup with a setup code).</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class ServerModeOnlyAttribute : Attribute, IResourceFilter
{
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        if (context.HttpContext.RequestServices.GetRequiredService<ServerSettings>().IsDesktop)
        {
            context.Result = NotFound(context.HttpContext);
        }
    }

    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }

    internal static ObjectResult NotFound(HttpContext http) =>
        new(ApiProblem.Create(http, StatusCodes.Status404NotFound, "not_found", "Not found."))
        {
            StatusCode = StatusCodes.Status404NotFound,
            ContentTypes = { "application/problem+json" },
        };
}

/// <summary>Marks the endpoints a user who must replace an initial password may still call (me, preferences, own password change).</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class AllowDuringPasswordChangeAttribute : Attribute;

/// <summary>
/// While the signed-in user still has an initial password an admin set (<c>User.MustChangePassword</c>), every authenticated API answers
/// 403 <c>auth.password_change_required</c> - except endpoints marked <see cref="AllowDuringPasswordChangeAttribute"/> and anonymous ones
/// (logout, refresh). Registered before <see cref="TwoFactorSetupFilter"/>: with both demands the password comes first, so the 2FA setup
/// endpoints are deliberately not marked here, while the own password change carries both attributes.
/// </summary>
public sealed class PasswordChangeFilter : IAuthorizationFilter
{
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var user = context.HttpContext.User;
        if (user.Identity?.IsAuthenticated != true || !user.HasClaim(AuthConstants.ClaimMustChangePassword, "true")) return;
        var metadata = context.ActionDescriptor.EndpointMetadata;
        if (metadata.OfType<IAllowAnonymous>().Any() || metadata.OfType<AllowDuringPasswordChangeAttribute>().Any()) return;
        context.Result = new ObjectResult(ApiProblem.Create(context.HttpContext, StatusCodes.Status403Forbidden, "auth.password_change_required",
            "Choose your own password before you can continue."))
        {
            StatusCode = StatusCodes.Status403Forbidden,
            ContentTypes = { "application/problem+json" },
        };
    }
}

/// <summary>Marks the endpoints a user who must set up 2FA may still call (2FA setup itself, me, preferences, own password change).</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class AllowDuringTwoFactorSetupAttribute : Attribute;

/// <summary>
/// While the instance requires 2FA and the signed-in user has not set it up, every authenticated API answers 403
/// <c>auth.twofactor_setup_required</c> - except endpoints marked <see cref="AllowDuringTwoFactorSetupAttribute"/> and anonymous ones
/// (logout, refresh).
/// </summary>
public sealed class TwoFactorSetupFilter : IAuthorizationFilter
{
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var user = context.HttpContext.User;
        if (user.Identity?.IsAuthenticated != true || !user.HasClaim(AuthConstants.ClaimMustSetupTwoFactor, "true")) return;
        var metadata = context.ActionDescriptor.EndpointMetadata;
        if (metadata.OfType<IAllowAnonymous>().Any() || metadata.OfType<AllowDuringTwoFactorSetupAttribute>().Any()) return;
        context.Result = new ObjectResult(ApiProblem.Create(context.HttpContext, StatusCodes.Status403Forbidden, "auth.twofactor_setup_required",
            "Two-factor authentication must be set up before you can continue."))
        {
            StatusCode = StatusCodes.Status403Forbidden,
            ContentTypes = { "application/problem+json" },
        };
    }
}
