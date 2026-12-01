using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace Cv.Server.Errors;

/// <summary>
/// The answers MVC produces itself (a body in a format no input formatter reads, a bare <c>NotFound()</c> of a controller) go through
/// <see cref="IClientErrorFactory"/>. The framework's default writes a problem body without our stable <c>code</c>, so the UI could only show
/// a generic status text. This one writes the same <see cref="ProblemBody"/> as every other error, with a code per status.
/// </summary>
public sealed class ApiClientErrorFactory : IClientErrorFactory
{
    public IActionResult GetClientError(ActionContext actionContext, IClientErrorActionResult clientError)
    {
        var context = actionContext.HttpContext;
        var status = clientError.StatusCode ?? StatusCodes.Status400BadRequest;
        var body = status switch
        {
            StatusCodes.Status400BadRequest =>
                ApiProblem.Create(context, StatusCodes.Status400BadRequest, "request.invalid", "The request could not be read."),
            StatusCodes.Status404NotFound =>
                ApiProblem.Create(context, StatusCodes.Status404NotFound, "not_found", "This entry does not exist (any more)."),
            StatusCodes.Status406NotAcceptable =>
                ApiProblem.Create(context, StatusCodes.Status406NotAcceptable, "request.not_acceptable",
                    "The server cannot answer in the requested format; it answers in JSON."),
            StatusCodes.Status415UnsupportedMediaType =>
                ApiProblem.Create(context, StatusCodes.Status415UnsupportedMediaType, "request.unsupported_media_type",
                    "The request body must be JSON (Content-Type: application/json)."),
            // Any other status MVC may produce: still a stable code, with the status for the text
            _ => ApiProblem.Create(context, status, "request.rejected", "The server rejected the request.",
                new Dictionary<string, object?> { ["status"] = status }),
        };
        context.Response.Headers.CacheControl = "no-store";
        return new ObjectResult(body) { StatusCode = status, ContentTypes = { "application/problem+json" } };
    }
}
