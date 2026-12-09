using Microsoft.AspNetCore.Http;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Http;

internal static class RequestFailureChecks
{
    public static void Run()
    {
        var missing = GlobalExceptionHandler.Classify(new BadHttpRequestException("Required parameter \"int expectedRevision\" was not provided from query string."));
        if (missing.Kind != FailureKind.Validation || missing.Code != FailureCodes.ValidationFailed || missing.Detail.Contains("expectedRevision", StringComparison.Ordinal))
            throw new InvalidOperationException("A malformed request must be a validation failure that does not echo framework text.");
        if (GlobalExceptionHandler.Classify(new InvalidOperationException("boom")).Kind != FailureKind.Unexpected)
            throw new InvalidOperationException("An unknown exception must stay unexpected.");
        Console.WriteLine("Malformed request failure checks passed.");
    }
}
