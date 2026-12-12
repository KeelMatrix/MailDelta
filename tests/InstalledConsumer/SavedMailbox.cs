using TransactionalInbox;
using Xunit;

namespace KeelMatrix.MailDelta.Tests;

// Keep one real host transaction boundary for every failed poll, including
// cancellation and overlapping calls. Reopen SQLite to verify the persisted data.
internal sealed class SavedMailbox : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.sqlite");
    private readonly List<(long Uid, long Flags, string Keywords)> rows;
    private readonly byte[] bytes;
    private readonly Guid revision;

    internal MailCheckpoint Previous { get; }

    internal SavedMailbox(MailDeltaBatch initial)
    {
        using var store = new ProjectionStore(path);
        Assert.Equal(MailDeltaKind.Initial, initial.Kind);
        Assert.Equal(CommitResult.Applied, store.Commit(initial));
        Previous = store.Load(initial.NextCheckpoint.Binding)!;
        revision = initial.NextCheckpoint.Revision;
        bytes = MailCheckpointCodec.Encode(initial.NextCheckpoint);
        rows = store.ReadProjection(Previous.Binding);
        Assert.Equal(2, rows.Count);
    }

    internal async Task RejectAsync(Task<MailDeltaBatch> poll, MailDeltaErrorCode code, MailDeltaPhase phase)
    {
        var error = await Assert.ThrowsAsync<MailDeltaException>(() => ApplyAsync(poll));
        Assert.Equal((code, phase), (error.Code, error.Phase));
        AssertPreserved();
    }

    internal async Task CancelAsync(Task<MailDeltaBatch> poll, CancellationToken token)
    {
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ApplyAsync(poll));
        Assert.Equal(token, error.CancellationToken);
        AssertPreserved();
    }

    private async Task ApplyAsync(Task<MailDeltaBatch> poll)
    {
        var batch = await poll;
        using var store = new ProjectionStore(path);
        store.Commit(batch);
    }

    internal void AssertPreserved()
    {
        Assert.Equal(revision, Previous.Revision);
        Assert.Equal(bytes, MailCheckpointCodec.Encode(Previous));
        var stored = SearchMembershipTests.StoredCheckpoint(path);
        Assert.Equal(revision.ToString("D"), stored.Revision);
        Assert.Equal(bytes, stored.Bytes);
        using var reopened = new ProjectionStore(path);
        Assert.Equal(rows, reopened.ReadProjection(Previous.Binding));
    }

    public void Dispose() => File.Delete(path);
}
