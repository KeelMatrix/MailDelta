namespace KeelMatrix.MailDelta;

/// <summary>Describes how to apply an observation.</summary>
public enum MailDeltaKind
{
    /// <summary>Create the projection from Current.</summary>
    Initial,
    /// <summary>Replace the prior generation with Current.</summary>
    Reset,
    /// <summary>Apply Added, Removed and FlagsChanged.</summary>
    Delta,
    /// <summary>Keep the existing checkpoint and projection.</summary>
    Unchanged,
}

/// <summary>A tracked state change for one UID in one generation.</summary>
public sealed class MailFlagChange
{
    internal MailFlagChange(MailMessageState before, MailMessageState after)
    {
        Before = before;
        After = after;
    }

    /// <summary>Gets the previously committed state.</summary>
    public MailMessageState Before { get; }

    /// <summary>Gets the observed replacement state.</summary>
    public MailMessageState After { get; }
}

/// <summary>An immutable prepared result. The host commits projection and checkpoint in one transaction.</summary>
public sealed class MailDeltaBatch
{
    internal MailDeltaBatch(MailDeltaKind kind, Guid? baseRevision, MailCheckpoint nextCheckpoint, IReadOnlyList<MailMessageState> current, IReadOnlyList<MailMessageState> added, IReadOnlyList<MailFlagChange> flagsChanged, IReadOnlyList<uint> removed)
    {
        Kind = kind;
        BaseRevision = baseRevision;
        NextCheckpoint = nextCheckpoint;
        Current = current;
        Added = added;
        FlagsChanged = flagsChanged;
        Removed = removed;
    }

    /// <summary>Gets the kind of update.</summary>
    public MailDeltaKind Kind { get; }

    /// <summary>Gets the expected prior revision, or null for Initial.</summary>
    public Guid? BaseRevision { get; }

    /// <summary>Gets the checkpoint to persist with the projection.</summary>
    public MailCheckpoint NextCheckpoint { get; }

    /// <summary>Gets the full initial or reset state.</summary>
    public IReadOnlyList<MailMessageState> Current { get; }

    /// <summary>Gets added UIDs with current flags in ascending UID order.</summary>
    public IReadOnlyList<MailMessageState> Added { get; }

    /// <summary>Gets changed flags for retained UIDs in ascending UID order.</summary>
    public IReadOnlyList<MailFlagChange> FlagsChanged { get; }

    /// <summary>Gets removed UIDs in ascending order.</summary>
    public IReadOnlyList<uint> Removed { get; }
}
