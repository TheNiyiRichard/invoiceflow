namespace Invoiceflow.Api.Hosting;

// Headers on every API response. The API only returns JSON, files and one-word health checks,
// so its policy is "load nothing, frame nothing". The web app's own policy is in web/security-headers.js.
public static class SecurityHeaders
{
    const string Policy = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";

    public static void UseSecurityHeaders(this WebApplication app) => app.Use(async (ctx, next) =>
    {
        var h = ctx.Response.Headers;
        // Swagger UI (development only) is a web page with its own scripts and styles, so it's left out
        if (!(app.Environment.IsDevelopment() && ctx.Request.Path.StartsWithSegments("/swagger")))
            h.ContentSecurityPolicy = Policy;
        h.XContentTypeOptions = "nosniff";  // a JSON response is never run as a script
        h.XFrameOptions = "DENY";           // older browsers' version of frame-ancestors 'none'
        h["Referrer-Policy"] = "no-referrer";
        h["Cross-Origin-Opener-Policy"] = "same-origin";
        h["Cross-Origin-Resource-Policy"] = "same-origin";
        h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";
        await next();
    });
}