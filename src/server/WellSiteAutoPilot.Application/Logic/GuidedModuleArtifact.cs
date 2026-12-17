namespace WellSiteAutoPilot.Application.Logic;

/// <summary>
/// The immutable package built from a guided draft: the exact bytes that are reviewed, approved and run,
/// beside the inspection of those same bytes.
/// </summary>
public sealed class GuidedModuleArtifact
{
    internal GuidedModuleArtifact(ReadOnlyMemory<byte> bytes, InspectedLogicModulePackage package)
    {
        Bytes = bytes;
        Package = package;
    }

    public ReadOnlyMemory<byte> Bytes { get; }
    public InspectedLogicModulePackage Package { get; }
}
