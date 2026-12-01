using Cv.Server.Errors;

namespace Cv.Server.Security;

public static class SecurityMiddleware
{
    public const string CsrfHeader = "X-Cv-Request";

    /// <summary>
    /// The content security policy of the served UI: only the server's own origin for scripts, styles, fonts, images and API calls; no
    /// framing; no plugins. Inline style attributes are allowed (the UI's animation library sets them), inline scripts are not.
    /// The exceptions for embedded content: the PDF previews are shown in an <c>&lt;iframe&gt;</c> whose source is a <c>blob:</c> URL
    /// the page created itself from a response of its own API, and the manual is shown in an <c>&lt;iframe&gt;</c> that loads
    /// <see cref="ManualPath"/> from the server itself, so frames may load <c>blob:</c> and the own origin (and nothing else);
    /// <c>object-src</c> stays <c>'none'</c>. The manual page itself gets <see cref="ManualContentSecurityPolicy"/>.
    /// No <c>data:</c> anywhere: the build emits every asset as a file of its own (Vite <c>assetsInlineLimit: 0</c>), the fonts are files,
    /// the QR code is drawn as SVG; images may come from the own origin and from <c>blob:</c> URLs the page made itself.
    /// </summary>
    public const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' blob:; font-src 'self'; " +
        "connect-src 'self'; frame-src 'self' blob:; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";

    /// <summary>The address of the manual as HTML; the one answer that may be framed (by this app only).</summary>
    public const string ManualPath = "/api/docs/handbook/html";

    /// <summary>
    /// The policy of the manual page: no script of any kind, no network, only its own inline style and its pictures as data; no form,
    /// no base tag; framed only by the app's own pages (frame-ancestors, with X-Frame-Options SAMEORIGIN for old browsers); sandboxed as a
    /// page of its own, so it never has the app's origin even when opened directly - links to the web may still open a tab of their own.
    /// </summary>
    public const string ManualContentSecurityPolicy =
        "default-src 'none'; style-src 'unsafe-inline'; img-src data:; base-uri 'none'; form-action 'none'; " +
        "frame-ancestors 'self'; sandbox allow-popups allow-popups-to-escape-sandbox";

    /// <summary>Standard security headers on every response; API answers are never cached.</summary>
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            var manual = context.Request.Path.Equals(ManualPath, StringComparison.OrdinalIgnoreCase);
            headers.XFrameOptions = manual ? "SAMEORIGIN" : "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            headers["Cross-Origin-Opener-Policy"] = "same-origin";
            headers["Cross-Origin-Resource-Policy"] = "same-origin";
            headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=(), usb=()";
            headers.ContentSecurityPolicy = manual ? ManualContentSecurityPolicy : ContentSecurityPolicy;
            if (context.Request.Path.StartsWithSegments("/api") && !headers.ContainsKey("Cache-Control"))
            {
                headers.CacheControl = "no-store";
            }
            return Task.CompletedTask;
        });
        await next();
    });

    /// <summary>
    /// CSRF protection: every state-changing request to <c>/api</c> (anything but GET/HEAD) must carry <c>X-Cv-Request: 1</c>. A foreign web
    /// page cannot set a custom header on a cross-site request without a CORS preflight, and the server allows no CORS at all.
    /// </summary>
    public static IApplicationBuilder UseCsrfHeaderCheck(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        var request = context.Request;
        if (request.Path.StartsWithSegments("/api") && !HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method)
            && !string.Equals(request.Headers[CsrfHeader].ToString(), "1", StringComparison.Ordinal))
        {
            await ApiProblem.WriteAsync(context, StatusCodes.Status403Forbidden, "csrf.missing",
                $"The request header {CsrfHeader}: 1 is missing.");
            return;
        }
        await next();
    });
}
