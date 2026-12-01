using System.Diagnostics;
using System.Net.Sockets;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;

namespace KeelMatrix.MailDelta;

/// <summary>Prepares checkpoint-relative observations on a caller-owned, exclusively held, read-only folder.</summary>
public sealed class MailDeltaSession
{
    private readonly IMailFolder folder;
    private readonly SearchObserver observer;
    private readonly MailboxBinding binding;
    private readonly MailDeltaOptions limits;
    private int active;

    /// <summary>Creates a caller-owned MailKit client that can verify UID search replies.</summary>
    /// <remarks>The host connects, authenticates, selects a folder read-only and disposes the client.
    /// Await host commands before giving PrepareAsync exclusive use of the client.</remarks>
    public static ImapClient CreateImapClient() => new ObservedImapClient();

    /// <summary>Binds a session to a folder from <see cref="CreateImapClient"/>. The caller owns authentication, selection, IDLE and recovery.</summary>
    /// <exception cref="ArgumentException">The folder belongs to a client created outside the factory.</exception>
    public MailDeltaSession(IMailFolder folder, MailboxBinding binding, MailDeltaOptions? options = null)
    {
        this.folder = folder ?? throw new ArgumentNullException(nameof(folder));
        this.binding = binding ?? throw new ArgumentNullException(nameof(binding));
        observer = ObservedImapClient.ForFolder(folder);
        limits = (options ?? new MailDeltaOptions()).Snapshot();
    }

    /// <summary>Returns a complete observation relative to the last committed checkpoint. An overlapping call fails immediately.</summary>
    /// <remarks>Each UID search requires one membership reply for that command, including an empty result.
    /// An extended reply must carry its command tag and the UID marker. An incomplete attempt discards its
    /// observations. Keep the committed state on failure. Persist a successful batch and its next checkpoint
    /// together using BaseRevision as a compare-and-swap condition.</remarks>
    public async Task<MailDeltaBatch> PrepareAsync(MailCheckpoint? previous, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref active, 1, 0) != 0)
            throw new MailDeltaException(MailDeltaErrorCode.Busy, MailDeltaPhase.Validation);
        try
        {
            var elapsed = Stopwatch.StartNew();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(limits.OperationTimeout);
            var phase = MailDeltaPhase.Validation;
            void CheckDeadline()
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (deadline.IsCancellationRequested || elapsed.Elapsed >= limits.OperationTimeout)
                    throw new MailDeltaException(MailDeltaErrorCode.Timeout, phase);
            }
            try
            {
                if (previous != null && !binding.Matches(previous.Binding) ||
                    MailboxBinding.CanonicalFolder(folder.FullName) != binding.FolderName)
                    throw new MailDeltaException(MailDeltaErrorCode.BindingMismatch, phase);
                if (!folder.IsOpen || folder.Access != FolderAccess.ReadOnly)
                    throw new MailDeltaException(MailDeltaErrorCode.SessionNotReady, phase);
                if (previous != null)
                {
                    CheckCount(previous.Messages.Count, phase);
                    int total = 0;
                    foreach (var message in previous.Messages) KeywordRules.Count(message, limits, phase, ref total);
                }

                uint generation = folder.UidValidity;
                if (generation == 0) throw new MailDeltaException(MailDeltaErrorCode.ProtocolError, phase);
                for (int attempt = 0; attempt < limits.MaxAttempts; attempt++)
                {
                    CheckDeadline();
                    CheckGeneration(generation, phase);
                    CheckCount(folder.Count, phase);
                    phase = MailDeltaPhase.Search;
                    var membership = await SearchAsync(phase, deadline.Token).ConfigureAwait(false);
                    CheckGeneration(generation, phase);
                    if (membership == null) continue;
                    var states = new List<MailMessageState>(membership.Length);
                    int totalBytes = 0;
                    phase = MailDeltaPhase.Fetch;
                    for (int offset = 0; offset < membership.Length; offset += limits.FetchBatchSize)
                    {
                        CheckDeadline();
                        var batch = new ArraySegment<UniqueId>(membership, offset, Math.Min(limits.FetchBatchSize, membership.Length - offset));
                        var complete = await FetchBatch.ReadAsync(folder, batch, deadline.Token).ConfigureAwait(false);
                        CheckGeneration(generation, phase);
                        foreach (var id in batch)
                        {
                            if (!complete.TryGetValue(id.Id, out var summary)) continue;
                            var keywords = KeywordRules.Normalize(summary.Keywords, limits, phase, rejectDuplicates: false);
                            var state = new MailMessageState(id.Id, MapFlags(summary.Flags!.Value), keywords);
                            KeywordRules.Count(state, limits, phase, ref totalBytes);
                            states.Add(state);
                        }
                    }
                    phase = MailDeltaPhase.Recheck;
                    CheckDeadline();
                    var recheck = await SearchAsync(phase, deadline.Token).ConfigureAwait(false);
                    CheckGeneration(generation, phase);
                    CheckDeadline();
                    if (recheck == null || states.Count != membership.Length || !membership.SequenceEqual(recheck)) continue;

                    phase = MailDeltaPhase.Publish;
                    var result = CheckpointDiff.Prepare(previous, binding, generation, new Snapshot<MailMessageState>(states));
                    if (result.Kind != MailDeltaKind.Unchanged && MailCheckpointCodec.Encode(result.NextCheckpoint).Length > MailCheckpointCodec.MaxBytes)
                        throw new MailDeltaException(MailDeltaErrorCode.CapacityExceeded, phase);
                    CheckGeneration(generation, phase);
                    CheckDeadline();
                    return result;
                }
                throw new MailDeltaException(MailDeltaErrorCode.IncompleteObservation, phase);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                CheckDeadline();
                if (error is MailDeltaException) throw;
                var code = error switch
                {
                    CommandException => MailDeltaErrorCode.ServerRejected,
                    ProtocolException protocol when protocol.ErrorType is ProtocolErrorType.UnexpectedDisconnect or ProtocolErrorType.ServerDisconnected
                        => MailDeltaErrorCode.TransportError,
                    ProtocolException => MailDeltaErrorCode.ProtocolError,
                    IOException or SocketException => MailDeltaErrorCode.TransportError,
                    ObjectDisposedException or ServiceNotAuthenticatedException or FolderNotOpenException or ServiceNotConnectedException
                        => MailDeltaErrorCode.SessionNotReady,
                    OperationCanceledException => MailDeltaErrorCode.TransportError,
                    _ => MailDeltaErrorCode.ProtocolError
                };
                throw new MailDeltaException(code, phase);
            }
        }
        finally
        {
            Volatile.Write(ref active, 0);
        }
    }

    private async Task<UniqueId[]?> SearchAsync(MailDeltaPhase phase, CancellationToken token)
    {
        var evidence = observer.Begin();
        IList<UniqueId> ids;
        try
        {
            ids = await folder.SearchAsync(SearchQuery.All, token).ConfigureAwait(false);
            if (!evidence.Accepted) return null;
        }
        finally
        {
            observer.End();
        }
        var sorted = new SortedSet<uint>();
        // A MailKit set can contain overlapping or reversed ranges. Its raw count
        // includes repetitions, and its enumerator can wrap at the largest UID.
        if (ids is UniqueIdSet set)
        {
            foreach (string part in set.ToString().Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                token.ThrowIfCancellationRequested();
                if (UniqueId.TryParse(part, out var single))
                    Add(single);
                else if (UniqueIdRange.TryParse(part, out var range))
                {
                    uint lower = Math.Min(range.Start.Id, range.End.Id);
                    uint upper = Math.Max(range.Start.Id, range.End.Id);
                    for (ulong uid = lower; uid <= upper; uid++) Add(new UniqueId((uint)uid));
                }
                else throw new MailDeltaException(MailDeltaErrorCode.ProtocolError, phase);
            }
        }
        else
        {
            foreach (var uid in ids) Add(uid);
        }

        void Add(UniqueId uid)
        {
            if (!uid.IsValid) throw new MailDeltaException(MailDeltaErrorCode.ProtocolError, phase);
            sorted.Add(uid.Id);
            CheckCount(sorted.Count, phase);
        }
        return sorted.Select(id => new UniqueId(id)).ToArray();
    }

    private void CheckCount(int count, MailDeltaPhase phase)
    {
        if (count > limits.MaxTrackedMessages) throw new MailDeltaException(MailDeltaErrorCode.CapacityExceeded, phase);
    }

    private void CheckGeneration(uint expected, MailDeltaPhase phase)
    {
        if (folder.UidValidity != expected) throw new MailDeltaException(MailDeltaErrorCode.GenerationChangedDuringRead, phase);
    }

    private static MailFlags MapFlags(MessageFlags flags)
    {
        MailFlags result = MailFlags.None;
        if ((flags & MessageFlags.Seen) != 0) result |= MailFlags.Seen;
        if ((flags & MessageFlags.Answered) != 0) result |= MailFlags.Answered;
        if ((flags & MessageFlags.Flagged) != 0) result |= MailFlags.Flagged;
        if ((flags & MessageFlags.Deleted) != 0) result |= MailFlags.Deleted;
        if ((flags & MessageFlags.Draft) != 0) result |= MailFlags.Draft;
        return result;
    }
}
