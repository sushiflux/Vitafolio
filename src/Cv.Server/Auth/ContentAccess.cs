using Cv.Server.Data;
using Cv.Server.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace Cv.Server.Auth;

/// <summary>
/// Requirement of the content policy (<see cref="AuthConstants.ContentPolicy"/>): only person accounts (role <c>user</c>) own and see
/// application data. Admin accounts manage the app only (admin model "private data per user"), so they get 403
/// <c>auth.admin_no_content</c> on every content endpoint instead of an empty profile of their own.
/// </summary>
public sealed class ContentAccessRequirement : IAuthorizationRequirement;

public sealed class ContentAccessHandler : AuthorizationHandler<ContentAccessRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, ContentAccessRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated == true && context.User.IsInRole(Roles.User)) context.Succeed(requirement);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Gives a refused content request its own code, so the UI can tell "admins have no application data" apart from a generic
/// <c>auth.forbidden</c>. Everything else is left to the framework's default handling.
/// </summary>
public sealed class ContentAccessResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Forbidden
            && authorizeResult.AuthorizationFailure?.FailedRequirements.OfType<ContentAccessRequirement>().Any() == true)
        {
            return ApiProblem.WriteAsync(context, StatusCodes.Status403Forbidden, "auth.admin_no_content",
                "Admin accounts only manage the app and have no application data of their own.");
        }
        return _default.HandleAsync(next, context, policy, authorizeResult);
    }
}
