namespace WellSiteAutoPilot.Server.Security;

/// <summary>
/// Browser protections sent with every Server response: scripts, styles and connections only from this origin, no
/// framing, no content-type guessing. A change to what the web app loads may need a matching change here.
/// </summary>
public static class SecurityHeaders
{
    // 'unsafe-inline' for styles only: the code editor adds style elements and components set style attributes.
    // data: images are the dropdown arrows in the design tokens. 'self' also covers the same-origin WebSocket.
    public const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; " +
        "font-src 'self'; connect-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; " +
        "frame-ancestors 'none'";

    public static IApplicationBuilder UseWellSiteSecurityHeaders(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // Added as the response starts, so an error response that cleared its headers still carries them.
        return app.Use((context, next) =>
        {
            context.Response.OnStarting(
                static state =>
                {
                    Apply((HttpContext)state);
                    return Task.CompletedTask;
                },
                context);
            return next(context);
        });
    }

    public static void Apply(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var headers = context.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        headers["Permissions-Policy"] = "camera=(), geolocation=(), microphone=()";

        // The API explorer, off unless enabled, relies on inline script and so cannot run under this policy.
        if (!context.Request.Path.StartsWithSegments("/swagger", StringComparison.OrdinalIgnoreCase))
        {
            headers.ContentSecurityPolicy = ContentSecurityPolicy;
        }
    }
}
