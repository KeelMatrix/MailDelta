namespace KeelMatrix.MailDelta;

/// <summary>Durable IMAP system flags.</summary>
[Flags]
public enum MailFlags
{
    /// <summary>No tracked flag.</summary>
    None = 0,
    /// <summary>The message was read.</summary>
    Seen = 1,
    /// <summary>The message was answered.</summary>
    Answered = 2,
    /// <summary>The message was flagged.</summary>
    Flagged = 4,
    /// <summary>Marked for deletion, still a member until expunged.</summary>
    Deleted = 8,
    /// <summary>The message is a draft.</summary>
    Draft = 16,
}

/// <summary>A UID and its normalized durable flags.</summary>
public sealed class MailMessageState
{
    internal MailMessageState(uint uid, MailFlags flags, IReadOnlyList<string> keywords)
    {
        Uid = uid;
        Flags = flags;
        Keywords = keywords;
    }

    /// <summary>Gets the nonzero UID within the current generation.</summary>
    public uint Uid { get; }

    /// <summary>Gets the five tracked system-flag bits.</summary>
    public MailFlags Flags { get; }

    /// <summary>Gets immutable, unique uppercase ASCII keywords in ordinal order, excluding reserved IMAP flags.</summary>
    public IReadOnlyList<string> Keywords { get; }
}

/// <summary>An immutable observation for one bound mailbox generation.</summary>
public sealed class MailCheckpoint
{
    internal MailCheckpoint(MailboxBinding binding, uint uidValidity, Guid revision, IReadOnlyList<MailMessageState> messages)
    {
        Binding = binding;
        UidValidity = uidValidity;
        Revision = revision;
        Messages = messages;
    }

    /// <summary>Gets the account and folder identity.</summary>
    public MailboxBinding Binding { get; }

    /// <summary>Gets the nonzero UID generation.</summary>
    public uint UidValidity { get; }

    /// <summary>Gets the revision used for compare-and-swap persistence.</summary>
    public Guid Revision { get; }

    /// <summary>Gets the complete observation in ascending UID order.</summary>
    public IReadOnlyList<MailMessageState> Messages { get; }
}
