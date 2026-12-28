using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.ModuleSdk;

internal static class InputPolicyChecks
{
    public static void Run()
    {
        var now = new DateTimeOffset(2026, 10, 27, 12, 0, 0, TimeSpan.Zero);
        var requirement = new LogicDataRequirement("pump-fillage", "well", "PumpFillage", "Current", "%", 60, false);
        var input = new LogicInputValue("pump-fillage", Guid.NewGuid(), "PumpFillage", 72.5m, "%", now.AddSeconds(-90), "Good", "synthetic");
        Reject(input, requirement, "EXECUTION_INPUT_STALE");
        Accept(input, requirement with { MaximumAgeSeconds = 120 });
        Accept(input with { TimestampUtc = now.AddSeconds(-60) }, requirement);
        Accept(input with { TimestampUtc = now.AddSeconds(30) }, requirement);
        Reject(input with { TimestampUtc = now.AddSeconds(31) }, requirement, "EXECUTION_INPUT_FUTURE");
        Accept(input with { TimestampUtc = now, Quality = "Uncertain" }, requirement with { AllowUncertainQuality = true });
        Reject(input with { TimestampUtc = now, Quality = "Uncertain" }, requirement, "EXECUTION_INPUT_QUALITY_REJECTED");
        foreach (var quality in new[] { "Bad", "Unknown", "" })
            Reject(input with { TimestampUtc = now, Quality = quality }, requirement with { AllowUncertainQuality = true }, "EXECUTION_INPUT_QUALITY_REJECTED");
        Reject(input with { TimestampUtc = default }, requirement, "EXECUTION_INPUT_TIMESTAMP_INVALID");
        Reject(input, requirement with { CanonicalUnit = "fraction" }, "EXECUTION_INPUT_UNIT_MISMATCH");
        Reject(input with { Quantity = "OtherQuantity" }, requirement, "EXECUTION_INPUT_QUANTITY_MISMATCH");
        // Gap 62: the check compares labels only (case aside) and learns no provider's spellings; naming both units is left to
        // InputUnitMismatch, and accepting another spelling of the declared unit is the adapter's job.
        Accept(input with { TimestampUtc = now, Unit = "SPM", Quantity = "PumpFillage" }, requirement with { CanonicalUnit = "spm" });
        Reject(input with { TimestampUtc = now, Unit = "second" }, requirement with { CanonicalUnit = "s" }, "EXECUTION_INPUT_UNIT_MISMATCH");
        UnitMismatchChecks();
        Console.WriteLine("Shared manifest-derived input policy checks passed.");

        static void UnitMismatchChecks()
        {
            if (InputUnitMismatch.Of("EXECUTION_INPUT_UNIT_MISMATCH", " second ", "s") != new InputUnitMismatch("second", "s"))
                throw new InvalidOperationException("A unit mismatch must name the reported and the declared unit.");
            foreach (var (code, reported, declared) in new (string, string?, string?)[]
            {
                ("EXECUTION_INPUT_STALE", "second", "s"), ("EXECUTION_INPUT_UNIT_MISMATCH", null, "s"),
                ("EXECUTION_INPUT_UNIT_MISMATCH", "second", null), ("EXECUTION_INPUT_UNIT_MISMATCH", "sec\u202Eond", "s"),
                ("EXECUTION_INPUT_UNIT_MISMATCH", new string('x', LogicModuleInputValidation.MaximumUnitLength + 1), "s")
            })
                if (InputUnitMismatch.Of(code, reported, declared) is not null)
                    throw new InvalidOperationException($"No unit pair may be shown for {code} '{reported}' / '{declared}'.");
            if (LogicModuleInputValidation.UnitLabel("bbl/d") != "bbl/d" || LogicModuleInputValidation.UnitLabel("two\nlines") is not null ||
                LogicModuleInputValidation.UnitLabel("  ") is not null)
                throw new InvalidOperationException("A unit label must be one short line of plain text.");
        }

        void Accept(LogicInputValue value, LogicDataRequirement policy) => LogicModuleInputValidation.Validate(value, policy, now);
        void Reject(LogicInputValue value, LogicDataRequirement policy, string code)
        {
            try { Accept(value, policy); }
            catch (WellSiteAutoPilotException failure) when (failure.Code == code) { return; }
            throw new InvalidOperationException("Input policy did not reject with " + code);
        }
    }
}
