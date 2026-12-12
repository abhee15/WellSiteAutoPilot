using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Integration.ForeSite;

/// <summary>One numeric field of the latest reported well test, as a scalar reading timed at the test's sample date.</summary>
public static class ForeSiteLatestWellTestValue
{
    public const string Source = "foresite:well-tests";
    public const string ValidSource = "foresite:well-tests-valid";
    public const string TimestampKind = "WellTestSampleDate";

    // ForeSite's own enums: WellTestQuality.RejectedTest = 9 (the SPTCode) and WellTestValidationStatus.ValidatedRejected = 2.
    // Any other classification, including a test nobody has validated yet, is served; the reading's quality stays
    // Uncertain so a module must opt in, as for daily values. A rejected test must never feed a module silently.
    private const string RejectedClassificationCode = "9";
    private const string RejectedValidationCode = "2";

    public static async Task<EngineeringValue> ReadAsync(ForeSiteSession session, string externalId, string field,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!ForeSiteLatestWellTestContract.QuantityFields.Contains(field))
            throw new ForeSiteMeasurementException("FORESITE_QUANTITY_UNSUPPORTED");
        var result = await new ForeSiteLatestWellTestReader(session)
            .ReadAsync(new(externalId), cancellationToken);
        return Select(result, field);
    }

    /// <summary>
    /// Reads the field from ForeSite's own "latest valid" well test (see
    /// <see cref="AdapterReadRules.EngineeringWellTestValidCapability"/>) instead of the plain latest reported test.
    /// </summary>
    public static async Task<EngineeringValue> ReadValidAsync(ForeSiteSession session, string externalId, string field,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!ForeSiteLatestWellTestContract.QuantityFields.Contains(field))
            throw new ForeSiteMeasurementException("FORESITE_QUANTITY_UNSUPPORTED");
        var result = await new ForeSiteLatestWellTestReader(session)
            .ReadLatestValidAsync(new(externalId), cancellationToken);
        return Select(result, field);
    }

    public static EngineeringValue Select(LatestWellTestResult result, string field)
    {
        ArgumentNullException.ThrowIfNull(result);
        var test = result.Test ?? throw new ForeSiteMeasurementException("EXECUTION_INPUT_WELL_TEST_MISSING");
        if (test.Validation.ClassificationCode == RejectedClassificationCode || test.Validation.Code == RejectedValidationCode)
            throw new ForeSiteMeasurementException("EXECUTION_INPUT_WELL_TEST_NOT_VALID");
        var quantity = test.Quantities?.FirstOrDefault(item => item.Name == field) ??
            throw new ForeSiteMeasurementException("EXECUTION_INPUT_WELL_TEST_MISSING");
        if (string.IsNullOrWhiteSpace(quantity.UnitKey)) throw new ForeSiteMeasurementException("FORESITE_WELL_TEST_UNIT_MISSING");
        var sampled = test.SampleDate ?? throw new ForeSiteMeasurementException("FORESITE_WELL_TEST_TIMESTAMP_INVALID");
        return new(field, quantity.Value, quantity.UnitKey, sampled.ToUniversalTime(), "Uncertain", result.Source, result.RetrievedAtUtc, TimestampKind);
    }
}
