namespace WellSiteAutoPilot.Api.Contracts.Logic;

/// <summary>
/// The new draft an imported module project became. IgnoredFiles are files in the project that nothing reads, and
/// UnservedInputs the inputs the installed adapter cannot read; neither stops the import, both are shown to the author.
/// </summary>
public sealed record ModuleProjectImportResponse(Guid DraftId, int Revision, string DisplayName,
    IReadOnlyList<string> IgnoredFiles, IReadOnlyList<ModuleProjectUnservedInputResponse> UnservedInputs);

/// <summary>An input the adapter cannot read, with the reason code the live preview uses and a sentence explaining it.</summary>
public sealed record ModuleProjectUnservedInputResponse(string InputId, string Quantity, string Reason, string Explanation);
