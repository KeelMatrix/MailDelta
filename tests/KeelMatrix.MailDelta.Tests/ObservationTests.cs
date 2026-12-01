using System.Diagnostics;
using MailKit;
using TransactionalInbox;
using Xunit;
using Xunit.Abstractions;

namespace KeelMatrix.MailDelta.Tests;

public sealed class ObservationTests(ITestOutputHelper output)
{
    private static readonly MailboxBinding Binding = new("private-account", "inbox");
    private static readonly string[] Done = ["{tag} OK complete"];

    [Fact]
    public async Task DiffsCommittedStateWithinOneGeneration()
    {
        await using var server = new LoopbackInbox();
        using var client = await server.OpenAsync();
        var session = new MailDeltaSession(client.Inbox, Binding);
        var empty = await session.PrepareAsync(null);
        Assert.Equal(MailDeltaKind.Initial, empty.Kind);
        Assert.Null(empty.BaseRevision);
        Assert.Empty(empty.Current);
        server.Flags[uint.MaxValue] = "\\Recent \\Deleted private PRIVATE \\X";
        server.Flags[1] = "\\Seen \\Answered \\Flagged \\Draft";
        var added = await session.PrepareAsync(empty.NextCheckpoint);
        Assert.Equal(new uint[] { 1, uint.MaxValue }, added.Added.Select(s => s.Uid));
        Assert.Equal((MailFlags)23, added.Added[0].Flags);
        Assert.Equal(MailFlags.Deleted, added.Added[1].Flags);
        Assert.Equal(new[] { "PRIVATE", "\\X" }, added.Added[1].Keywords);
        server.Flags[uint.MaxValue] = "\\Deleted PrIvAtE \\X";
        var unchanged = await session.PrepareAsync(added.NextCheckpoint);
        Assert.Same(added.NextCheckpoint, unchanged.NextCheckpoint);
        Assert.Equal(MailDeltaKind.Unchanged, unchanged.Kind);
        Assert.Empty(unchanged.Current);
        Assert.Empty(unchanged.Added);
        Assert.Empty(unchanged.Removed);
        Assert.Empty(unchanged.FlagsChanged);

        server.Flags.Remove(uint.MaxValue);
        server.Flags[1] = "\\Deleted";
        server.Flags[42] = "x";
        var diff = await session.PrepareAsync(added.NextCheckpoint);
        Assert.Equal(MailDeltaKind.Delta, diff.Kind);
        Assert.Equal(added.NextCheckpoint.Revision, diff.BaseRevision);
        Assert.Equal(uint.MaxValue, Assert.Single(diff.Removed));
        Assert.Equal(42U, Assert.Single(diff.Added).Uid);
        var change = Assert.Single(diff.FlagsChanged);
        Assert.Equal((MailFlags)23, change.Before.Flags);
        Assert.Equal(MailFlags.Deleted, change.After.Flags);
        Assert.Empty(diff.Current);
        server.Generation++;
        using var selected = await server.OpenAsync();
        var reset = await new MailDeltaSession(selected.Inbox, Binding).PrepareAsync(diff.NextCheckpoint);
        Assert.Equal(MailDeltaKind.Reset, reset.Kind);
        Assert.Equal(diff.NextCheckpoint.Revision, reset.BaseRevision);
        Assert.NotEqual(diff.NextCheckpoint.Revision, reset.NextCheckpoint.Revision);
        Assert.Equal(2, reset.Current.Count);
        Assert.Empty(reset.FlagsChanged);
        Assert.Empty(reset.Removed);
        Assert.Empty(reset.Added);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingRequestedFieldsCannotBeFilledByUnsolicitedUids(bool missingFlags)
    {
        await using var server = new LoopbackInbox();
        server.Flags[1] = "a";
        server.Flags[2] = "b";
        using var client = await server.OpenAsync();
        var session = new MailDeltaSession(client.Inbox, Binding, new() { FetchBatchSize = 1 });
        var prior = (await session.PrepareAsync(null)).NextCheckpoint;
        int firstBatches = 0;
        server.Override = cmd =>
        {
            if (!cmd.StartsWith("UID FETCH 1 ")) return Task.FromResult<string[]?>(null);
            firstBatches++;
            return Task.FromResult<string[]?>([missingFlags ? "* 1 FETCH (UID 1)" : "* 1 FETCH (FLAGS (secret))",
                "* 2 FETCH (UID 2 FLAGS (secret))", Done[0]]);
        };
        var bytes = MailCheckpointCodec.Encode(prior);
        var e = await Assert.ThrowsAsync<MailDeltaException>(() => session.PrepareAsync(prior));
        Assert.Equal(MailDeltaErrorCode.IncompleteObservation, e.Code);
        Assert.Equal(2, firstBatches);
        Assert.Equal(bytes, MailCheckpointCodec.Encode(prior));
        Assert.Null(e.InnerException);
        server.Override = null;
        Assert.Equal(MailDeltaKind.Unchanged, (await session.PrepareAsync(prior)).Kind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MembershipMovementRetriesTheWholeObservation(bool continuous)
    {
        await using var server = new LoopbackInbox();
        server.Flags[1] = "";
        server.Flags[2] = "";
        using var client = await server.OpenAsync();
        int searches = 0;
        server.Override = cmd => Task.FromResult<string[]?>(cmd == "UID SEARCH ALL"
            ? [$"* SEARCH {(++searches == 1 || continuous && searches % 2 == 1 ? 1 : 2)}", Done[0]] : null);
        var session = new MailDeltaSession(client.Inbox, Binding);
        if (continuous)
            Assert.Equal(MailDeltaErrorCode.IncompleteObservation, (await Assert.ThrowsAsync<MailDeltaException>(() => session.PrepareAsync(null))).Code);
        else
            Assert.Equal(2U, Assert.Single((await session.PrepareAsync(null)).Current).Uid);
        Assert.Equal(4, searches);
    }

    [Fact]
    public async Task LastCompleteUpdateWinsAndOtherBatchUidsAreIgnored()
    {
        await using var server = new LoopbackInbox();
        server.Flags[5] = "";
        using var client = await server.OpenAsync();
        server.Override = cmd => Task.FromResult<string[]?>(cmd.StartsWith("UID FETCH")
            ? ["* 1 FETCH (UID 5 FLAGS (one))", "* 1 FETCH (UID 5 FLAGS (two))", "* 2 FETCH (UID 99 FLAGS (extra))", Done[0]] : null);
        var msg = Assert.Single((await new MailDeltaSession(client.Inbox, Binding).PrepareAsync(null)).Current);
        Assert.Equal(new[] { "TWO" }, msg.Keywords);
    }

    [Theory]
    [InlineData("search", "cancel")]
    [InlineData("fetch", "cancel")]
    [InlineData("recheck", "cancel")]
    [InlineData("search", "disconnect")]
    [InlineData("fetch", "disconnect")]
    [InlineData("recheck", "disconnect")]
    [InlineData("search", "reject")]
    [InlineData("fetch", "reject")]
    [InlineData("recheck", "reject")]
    [InlineData("search", "bad")]
    [InlineData("fetch", "bad")]
    [InlineData("recheck", "bad")]
    public async Task CommandFailuresPublishNothing(string boundary, string failure)
    {
        await using var server = new LoopbackInbox();
        server.Flags[2] = "secret-keyword";
        using var client = await server.OpenAsync();
        var session = new MailDeltaSession(client.Inbox, Binding);
        var prior = (await session.PrepareAsync(null)).NextCheckpoint;
        var before = MailCheckpointCodec.Encode(prior);
        using var caller = new CancellationTokenSource();
        int searches = 0;
        server.Override = cmd =>
        {
            string phase = cmd == "UID SEARCH ALL" ? (++searches == 1 ? "search" : "recheck") : "fetch";
            if (phase != boundary) return Task.FromResult<string[]?>(null);
            if (failure == "cancel") caller.Cancel();
            string[]? reply = failure switch
            {
                "reject" => ["{tag} NO secret-account secret-password INBOX secret-keyword"],
                "disconnect" => ["{disconnect}"],
                "bad" => [boundary == "fetch" ? "* 1 FETCH (UID invalid-uid)" : "* SEARCH invalid-uid", "{tag} OK invalid"],
                _ => null
            };
            return Task.FromResult(reply);
        };
        if (failure == "cancel")
            Assert.Equal(caller.Token, (await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.PrepareAsync(prior, caller.Token))).CancellationToken);
        else
        {
            var e = await Assert.ThrowsAsync<MailDeltaException>(() => session.PrepareAsync(prior));
            Assert.Equal(failure switch
            {
                "disconnect" => MailDeltaErrorCode.TransportError,
                "bad" => MailDeltaErrorCode.ProtocolError,
                _ => MailDeltaErrorCode.ServerRejected
            }, e.Code);
            Assert.Equal(boundary, e.Phase.ToString().ToLowerInvariant());
            Assert.Null(e.InnerException);
            foreach (var value in new[] { "secret", "INBOX", "private-account", "invalid-uid" })
                Assert.DoesNotContain(value, e.ToString(), StringComparison.Ordinal);
        }
        Assert.Equal(before, MailCheckpointCodec.Encode(prior));
        if (failure == "disconnect")
        {
            server.Override = null;
            await server.OpenAsync(client);
            var recovered = await new MailDeltaSession(client.Inbox, Binding).PrepareAsync(prior);
            Assert.Equal(MailDeltaKind.Unchanged, recovered.Kind);
        }
    }

    [Fact]
    public async Task GenerationChangeDuringFinalSearchInvalidatesEvenCompleteData()
    {
        await using var server = new LoopbackInbox();
        server.Flags[5] = "";
        using var client = await server.OpenAsync();
        int searches = 0;
        server.Override = cmd => Task.FromResult<string[]?>(cmd == "UID SEARCH ALL" && ++searches == 2
            ? ["* OK [UIDVALIDITY 8] changed", "* SEARCH 5", Done[0]] : null);
        var error = await Assert.ThrowsAsync<MailDeltaException>(() => new MailDeltaSession(client.Inbox, Binding).PrepareAsync(null));
        Assert.Equal(MailDeltaErrorCode.GenerationChangedDuringRead, error.Code);
        Assert.Equal(2, searches);
    }

    [Fact]
    public async Task NoIoOnBusyPreCancellationBindingOrReadinessFailure()
    {
        await using var server = new LoopbackInbox();
        server.Flags[1] = "";
        using var client = await server.OpenAsync();
        var session = new MailDeltaSession(client.Inbox, Binding);
        var prior = (await session.PrepareAsync(null)).NextCheckpoint;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.Override = async cmd =>
        {
            start.TrySetResult();
            await finish.Task;
            return null;
        };
        int count = server.Commands.Count;
        var active = session.PrepareAsync(prior);
        try
        {
            await start.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(MailDeltaErrorCode.Busy, (await Assert.ThrowsAsync<MailDeltaException>(() => session.PrepareAsync(null))).Code);
            var token = new CancellationToken(true);
            Assert.Equal(token, (await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.PrepareAsync(null, token))).CancellationToken);
            Assert.Equal(count + 1, server.Commands.Count);
        }
        finally { finish.TrySetResult(); }
        Assert.Equal(MailDeltaKind.Unchanged, (await active).Kind);
        count = server.Commands.Count;
        foreach (var binding in new[] { new MailboxBinding("another", "inbox"), new MailboxBinding("private-account", "Inbox/other") })
            Assert.Equal(MailDeltaErrorCode.BindingMismatch,
                (await Assert.ThrowsAsync<MailDeltaException>(() => new MailDeltaSession(client.Inbox, binding).PrepareAsync(prior))).Code);
        Assert.Equal(count, server.Commands.Count);
        using var writer = await server.OpenAsync(FolderAccess.ReadWrite);
        count = server.Commands.Count;
        Assert.Equal(MailDeltaErrorCode.SessionNotReady,
            (await Assert.ThrowsAsync<MailDeltaException>(() => new MailDeltaSession(writer.Inbox, Binding).PrepareAsync(null))).Code);
        Assert.Equal(count, server.Commands.Count);
    }

    [Fact]
    public async Task OneDeadlineCoversMultipleCommands()
    {
        await using var server = new LoopbackInbox();
        server.Flags[1] = "";
        using var client = await server.OpenAsync();
        server.Override = async cmd => { await Task.Delay(120); return null; };
        var session = new MailDeltaSession(client.Inbox, Binding, new() { OperationTimeout = TimeSpan.FromMilliseconds(220) });
        Assert.Equal(MailDeltaErrorCode.Timeout, (await Assert.ThrowsAsync<MailDeltaException>(() => session.PrepareAsync(null))).Code);
    }

    [Fact]
    public async Task CapacityEnvelopeUsesFiftySequentialBatches()
    {
        await using var server = new LoopbackInbox();
        for (uint i = 1; i <= 10_000; i++) server.Flags[i] = "\\Seen Project Ticket";
        using var client = await server.OpenAsync();
        var session = new MailDeltaSession(client.Inbox, Binding);
        long before = GC.GetTotalAllocatedBytes(true);
        var timer = Stopwatch.StartNew();
        var batch = await session.PrepareAsync(null);
        output.WriteLine("10,000 UIDs including fixture: {0} ms, {1} allocated bytes", timer.ElapsedMilliseconds, GC.GetTotalAllocatedBytes(true) - before);
        Assert.Equal(10_000, batch.Current.Count);
        Assert.Equal(50, server.Commands.Count(c => c.StartsWith("UID FETCH ")));
        Assert.Equal(2, server.Commands.Count(c => c == "UID SEARCH ALL"));
        Assert.All(server.Commands.Where(c => c.StartsWith("UID FETCH ")), c => Assert.Matches(@"^UID FETCH [0-9:,]+ \(UID FLAGS\)$", c));
    }
}
