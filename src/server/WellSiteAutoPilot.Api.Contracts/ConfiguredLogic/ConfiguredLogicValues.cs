using System.Text.Json.Serialization;
using WellSiteAutoPilot.Api.Contracts.Serialization;

namespace WellSiteAutoPilot.Api.Contracts.ConfiguredLogic;

// Closed wire vocabulary. Member names are the JSON values; numeric values are
// private to the contract and 0 is deliberately undefined.
[JsonConverter(typeof(ClosedStringEnumConverter<ConfiguredLogicRevisionStatus>))]
public enum ConfiguredLogicRevisionStatus
{
    Draft = 1,
    Validated = 2,
    Active = 3,
    Superseded = 4
}

[JsonConverter(typeof(ClosedStringEnumConverter<ConfiguredLogicScheduleChangeKind>))]
public enum ConfiguredLogicScheduleChangeKind
{
    Paused = 1,
    Resumed = 2,
    FrequencyChanged = 3,
    Reset = 4
}

/// <summary>How one declared input stands on one selected asset when a module is assigned.</summary>
[JsonConverter(typeof(ClosedStringEnumConverter<ConfiguredLogicInputReadiness>))]
public enum ConfiguredLogicInputReadiness
{
    Ready = 1,
    NotReported = 2,
    Unsupported = 3
}
