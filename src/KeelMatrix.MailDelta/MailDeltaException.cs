namespace KeelMatrix.MailDelta;

/// <summary>Identifies an unsuccessful checkpoint operation.</summary>
public enum MailDeltaErrorCode
{
    /// <summary>Another preparation is active on this session.</summary>
    Busy,
    /// <summary>The checkpoint does not conform to schema v1 or its limits.</summary>
    InvalidCheckpoint,
    /// <summary>The checkpoint declares an unsupported schema version.</summary>
    UnsupportedCheckpointVersion,
    /// <summary>The account or selected folder differs from the supplied binding.</summary>
    BindingMismatch,
    /// <summary>Reconnect, authenticate and select the folder read-only before trying again.</summary>
    SessionNotReady,
    /// <summary>The message count or canonical checkpoint size exceeds its limit.</summary>
    CapacityExceeded,
    /// <summary>A keyword or the total metadata exceeds the accepted envelope.</summary>
    MetadataLimitExceeded,
    /// <summary>Membership moved or requested summaries were incomplete.</summary>
    IncompleteObservation,
    /// <summary>The folder changed UID generation during observation. Reselect before retrying.</summary>
    GenerationChangedDuringRead,
    /// <summary>The server rejected the command.</summary>
    ServerRejected,
    /// <summary>The server supplied invalid protocol data.</summary>
    ProtocolError,
    /// <summary>The connection or stream failed.</summary>
    TransportError,
    /// <summary>The overall operation deadline elapsed.</summary>
    Timeout,
}

/// <summary>Identifies the operation in progress when an error occurred.</summary>
public enum MailDeltaPhase
{
    /// <summary>Validating the caller's state and selected folder.</summary>
    Validation,
    /// <summary>Listing initial membership.</summary>
    Search,
    /// <summary>Reading UID and flag summaries.</summary>
    Fetch,
    /// <summary>Confirming generation and membership.</summary>
    Recheck,
    /// <summary>Preparing the immutable result.</summary>
    Publish,
    /// <summary>Reading or writing schema v1.</summary>
    Codec,
}

/// <summary>A categorized operation failure with a redacted message.</summary>
public sealed class MailDeltaException : Exception
{
    internal MailDeltaException(MailDeltaErrorCode code, MailDeltaPhase phase)
        : base(code == MailDeltaErrorCode.SessionNotReady
            ? "Inspect the connection, reconnect if necessary and select the folder read-only."
            : $"MailDelta {phase} failed ({code}).")
    {
        Code = code;
        Phase = phase;
    }

    /// <summary>Gets the stable failure category.</summary>
    public MailDeltaErrorCode Code { get; }

    /// <summary>Gets the phase where the failure was detected.</summary>
    public MailDeltaPhase Phase { get; }
}
