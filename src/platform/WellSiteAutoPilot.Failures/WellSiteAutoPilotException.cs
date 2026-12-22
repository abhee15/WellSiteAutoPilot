namespace WellSiteAutoPilot.Failures;

public sealed class WellSiteAutoPilotException : Exception
{
    public WellSiteAutoPilotException(
        string code,
        FailureKind kind,
        string safeDetail,
        bool retryable = false,
        Exception? innerException = null)
        : base(safeDetail, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(safeDetail);

        Code = code;
        Kind = kind;
        SafeDetail = safeDetail;
        Retryable = retryable;
    }

    public string Code { get; }

    public FailureKind Kind { get; }

    public string SafeDetail { get; }

    public bool Retryable { get; }

    /// <summary>
    /// What the provider itself said about the failure, when an adapter reports it (see <see cref="ProviderMessages"/>).
    /// Always normalized: plain one-line text, bounded, with nothing invisible in it. Null when the provider said nothing usable.
    /// </summary>
    public string? ProviderMessage
    {
        get => _providerMessage;
        init => _providerMessage = ProviderMessages.Normalize(value);
    }

    private readonly string? _providerMessage;
}
