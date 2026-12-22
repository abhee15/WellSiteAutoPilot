using WellSiteAutoPilot.Failures;

var cases = new[]
{
    new Case(
        new ArgumentException("internal validation detail"),
        FailureCodes.ValidationFailed,
        FailureKind.Validation,
        false,
        "The request was invalid."),
    new Case(
        new KeyNotFoundException("sensitive lookup key"),
        FailureCodes.ResourceNotFound,
        FailureKind.NotFound,
        false,
        "The requested resource was not found."),
    new Case(
        new UnauthorizedAccessException("internal authorization rule"),
        FailureCodes.AuthorizationDenied,
        FailureKind.Authorization,
        false,
        "The requested operation is not permitted."),
    new Case(
        new TimeoutException("socket timeout detail"),
        FailureCodes.DependencyTimeout,
        FailureKind.DependencyTimeout,
        true,
        "A required dependency did not respond in time."),
    new Case(
        new HttpRequestException("provider host detail"),
        FailureCodes.DependencyUnavailable,
        FailureKind.DependencyUnavailable,
        true,
        "A required dependency is unavailable."),
    new Case(
        new InvalidOperationException("must never leak"),
        FailureCodes.UnexpectedError,
        FailureKind.Unexpected,
        false,
        "An unexpected error occurred.")
};

foreach (var item in cases)
{
    var actual = FailureClassifier.Classify(item.Exception);

    AssertEqual(item.Code, actual.Code, nameof(actual.Code));
    AssertEqual(item.Kind, actual.Kind, nameof(actual.Kind));
    AssertEqual(item.Retryable, actual.Retryable, nameof(actual.Retryable));
    AssertEqual(item.Detail, actual.Detail, nameof(actual.Detail));

    if (actual.Detail.Contains(item.Exception.Message, StringComparison.Ordinal) &&
        item.Exception is not WellSiteAutoPilotException)
    {
        throw new InvalidOperationException(
            $"Failure classifier leaked the original exception message for {item.Exception.GetType().Name}.");
    }
}

var known = new WellSiteAutoPilotException(
    "DATA_STALE",
    FailureKind.Validation,
    "Required engineering data is stale.");

var knownDescriptor = FailureClassifier.Classify(known);
AssertEqual("DATA_STALE", knownDescriptor.Code, nameof(knownDescriptor.Code));
AssertEqual("Required engineering data is stale.", knownDescriptor.Detail, nameof(knownDescriptor.Detail));

AssertEqual(true, knownDescriptor.ProviderMessage is null, "provider message absent by default");

// ADR-014: a provider-reported message is plain one-line text, bounded, with nothing invisible in it.
const string unitDown = "Failed to execute UIS command GETSPDATA on well 12646 (UNIT05.UIS::AEPOC_00001)";
AssertEqual(unitDown, ProviderMessages.Normalize(unitDown)!, "plain message kept");
AssertEqual("line one line two", ProviderMessages.Normalize("  line one\r\n\tline   two \u0007")!, "whitespace and controls folded");
AssertEqual("abc", ProviderMessages.Normalize("a\u202Eb\u200Bc\uFEFF")!, "bidirectional and zero-width removed");
AssertEqual("ab", ProviderMessages.Normalize("a\uD800b")!, "lone surrogate removed");
AssertEqual(true, ProviderMessages.Normalize(" \r\n\u200B ") is null, "nothing readable is null");
AssertEqual(true, ProviderMessages.Normalize(null) is null, "null stays null");
var exact = new string('x', ProviderMessages.MaximumLength);
AssertEqual(exact, ProviderMessages.Normalize(exact)!, "a message at the limit is not shortened");
var shortened = ProviderMessages.Normalize(new string('y', ProviderMessages.MaximumLength + 40))!;
AssertEqual(ProviderMessages.MaximumLength, shortened.Length, "shortened to the limit");
AssertEqual(true, shortened.EndsWith('\u2026'), "a shortened message says so");
var pairs = string.Concat(Enumerable.Repeat("\U0001F6E2", ProviderMessages.MaximumLength));
var cut = ProviderMessages.Normalize(pairs)!;
AssertEqual(true, cut.Length <= ProviderMessages.MaximumLength && !char.IsHighSurrogate(cut[^2]), "never splits a surrogate pair");
AssertEqual(true, ProviderMessages.IsNormalized(shortened) && ProviderMessages.IsNormalized(null), "normalized text stays normalized");
AssertEqual(false, ProviderMessages.IsNormalized("two\nlines"), "raw text is not normalized");

var reported = new WellSiteAutoPilotException("FORESITE_SETPOINTS_ERROR", FailureKind.DependencyUnavailable,
    "The saved ForeSite connection did not provide the requested data.") { ProviderMessage = unitDown + "\r\n" };
var reportedDescriptor = FailureClassifier.Classify(reported);
AssertEqual(unitDown, reported.ProviderMessage!, "exception normalizes on init");
AssertEqual(unitDown, reportedDescriptor.ProviderMessage!, "classifier carries the provider message");
AssertEqual("The saved ForeSite connection did not provide the requested data.", reportedDescriptor.Detail,
    "the safe detail stays the platform's own words");
AssertEqual(true, FailureClassifier.Classify(new HttpRequestException(unitDown)).ProviderMessage is null,
    "an exception message never becomes a provider message");

Console.WriteLine("Failure contract checks passed.");
return 0;

static void AssertEqual<T>(T expected, T actual, string member)
    where T : notnull
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException(
            $"Failure contract assertion failed for {member}. Expected '{expected}', actual '{actual}'.");
    }
}

internal sealed record Case(
    Exception Exception,
    string Code,
    FailureKind Kind,
    bool Retryable,
    string Detail);
