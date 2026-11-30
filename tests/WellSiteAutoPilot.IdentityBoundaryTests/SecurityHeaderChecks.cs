using Microsoft.AspNetCore.Http;
using WellSiteAutoPilot.Server.Security;

internal static class SecurityHeaderChecks
{
    public static void Run()
    {
        var page = Apply("/");
        var policy = page.ContentSecurityPolicy.ToString();
        string[] required =
        [
            "default-src 'self';", "script-src 'self';", "object-src 'none';", "base-uri 'self';",
            "frame-ancestors 'none'"
        ];
        if (!required.All(directive => policy.Contains(directive, StringComparison.Ordinal)) ||
            policy.Contains("unsafe-eval", StringComparison.Ordinal) ||
            page.XContentTypeOptions != "nosniff" || page.XFrameOptions != "DENY" ||
            page["Referrer-Policy"] != "no-referrer" || page["Permissions-Policy"].Count != 1)
            throw new InvalidOperationException("The Server did not set its browser security headers.");

        var explorer = Apply("/swagger/index.html");
        if (explorer.ContentSecurityPolicy.Count != 0 || explorer.XContentTypeOptions != "nosniff")
            throw new InvalidOperationException("Only the content policy may be left off the API explorer.");
        if (Apply("/swaggerish").ContentSecurityPolicy.Count != 1)
            throw new InvalidOperationException("A path that only resembles the API explorer lost the content policy.");
        Console.WriteLine("Browser security headers restrict content sources and framing.");
    }

    private static IHeaderDictionary Apply(string path)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        SecurityHeaders.Apply(context);
        return context.Response.Headers;
    }
}
