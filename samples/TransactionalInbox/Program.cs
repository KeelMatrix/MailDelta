using KeelMatrix.MailDelta;
using MailKit.Search;
using TransactionalInbox;

// The validation harness runs these two modes in disposable processes and databases.
if (args.Length == 2 && args[0] is "--stop-before-commit" or "--stop-after-commit")
{
    await using var crashServer = new LoopbackInbox();
    crashServer.Flags[1] = "after";
    using var crashClient = await crashServer.OpenAsync();
    var crashBinding = new MailboxBinding("crash-control", "INBOX");
    using var crashStore = new ProjectionStore(args[1]);
    var crashSession = new MailDeltaSession(crashClient.Inbox, crashBinding);
    var batch = await crashSession.PrepareAsync(crashStore.Load(crashBinding));
    var expected = args[0] == "--stop-before-commit" ? 41 : 42;
    crashStore.Commit(batch, () => { if (expected == 41) Environment.Exit(expected); });
    Environment.Exit(expected);
}
if (args.Length == 2 && args[0] is "--check-rollback" or "--check-commit")
{
    using var reopened = new ProjectionStore(args[1]);
    var key = new MailboxBinding("crash-control", "INBOX");
    var checkpoint = reopened.Load(key);
    var rows = reopened.ReadProjection(key);
    if (args[0] == "--check-rollback") Require(checkpoint == null && rows.Count == 0);
    else Require(checkpoint?.Messages.Single().Keywords.Single() == "AFTER" && rows.Single().Keywords == "[\"AFTER\"]");
    return;
}

string database = Path.Combine(Path.GetTempPath(), $"maildelta-{Guid.NewGuid():N}.sqlite");
try
{
    await using var server = new LoopbackInbox();
    server.Flags.Add(2, "\\Seen");
    server.Flags.Add(4, "");
    using var client = await server.OpenAsync();
    var binding = new MailboxBinding("sample-account", client.Inbox.FullName);
    var session = new MailDeltaSession(client.Inbox, binding);
    using var store = new ProjectionStore(database);
    var initial = await session.PrepareAsync(store.Load(binding));
    var competingInitial = await session.PrepareAsync(null);
    Require(initial.Kind == MailDeltaKind.Initial && store.Commit(initial) == CommitResult.Applied);
    Require(store.Commit(competingInitial) == CommitResult.Conflict);

    using var workerStore = new ProjectionStore(database);
    using var workerClient = await server.OpenAsync();
    var worker = new MailDeltaSession(workerClient.Inbox, binding);
    var committed = workerStore.Load(binding)!;
    // An application search can finish on the same client immediately before a poll.
    var hostIds = await client.Inbox.SearchAsync(SearchQuery.All);
    Require(hostIds.Select(id => id.Id).SequenceEqual(new uint[] { 2, 4 }));
    Require(store.Commit(await session.PrepareAsync(committed)) == CommitResult.Unchanged);

    server.Flags.Remove(2);
    server.Flags[4] = "\\Deleted ticket";
    server.Flags.Add(7, "");
    var competing = await Task.WhenAll(session.PrepareAsync(committed), worker.PrepareAsync(committed));
    var delta = competing[0];
    Require(delta.Kind == MailDeltaKind.Delta && delta.Removed.Single() == 2 &&
        delta.Added.Single().Uid == 7 && delta.FlagsChanged.Single().After.Flags == MailFlags.Deleted);

    // Simulate an interruption after both SQL writes but before COMMIT.
    try { store.Commit(delta, () => throw new OperationCanceledException()); }
    catch (OperationCanceledException) { }
    Require(workerStore.Load(binding)!.Revision == committed.Revision &&
        workerStore.ReadProjection(binding).Select(row => row.Uid).SequenceEqual(new long[] { 2, 4 }));
    Require(store.Commit(delta) == CommitResult.Applied);
    Require(workerStore.Commit(competing[1]) == CommitResult.Conflict);
    Require(workerStore.Commit(delta) == CommitResult.AlreadyCommitted);
    Require(workerStore.ReadProjection(binding).Select(row => row.Uid).SequenceEqual(new long[] { 4, 7 }));

    var beforeFailure = store.Load(binding)!;
    server.Override = cmd => Task.FromResult<string[]?>(cmd == "UID SEARCH ALL" ? ["{tag} NO unavailable"] : null);
    try { await session.PrepareAsync(beforeFailure); throw new InvalidOperationException("Expected server failure."); }
    catch (MailDeltaException e) when (e.Code == MailDeltaErrorCode.ServerRejected) { }
    Require(store.Load(binding)!.Revision == beforeFailure.Revision);

    server.Override = cmd => Task.FromResult<string[]?>(cmd == "UID SEARCH ALL" ? ["{tag} OK"] : null);
    try { store.Commit(await session.PrepareAsync(beforeFailure)); throw new InvalidOperationException("Expected incomplete search."); }
    catch (MailDeltaException e) when (e.Code == MailDeltaErrorCode.IncompleteObservation) { }
    Require(workerStore.Load(binding)!.Revision == beforeFailure.Revision &&
        workerStore.ReadProjection(binding).Select(row => row.Uid).SequenceEqual(new long[] { 4, 7 }));

    using var cancelled = new CancellationTokenSource();
    server.Override = cmd =>
    {
        if (cmd.StartsWith("UID FETCH ")) cancelled.Cancel();
        return Task.FromResult<string[]?>(null);
    };
    try { await session.PrepareAsync(beforeFailure, cancelled.Token); throw new InvalidOperationException("Expected cancellation."); }
    catch (OperationCanceledException e) when (e.CancellationToken == cancelled.Token) { }
    Require(store.Load(binding)!.Revision == beforeFailure.Revision);

    server.Override = null;
    server.Generation++;
    server.Flags.Clear();
    server.Flags.Add(4, "\\Draft");
    using var reconnected = await server.OpenAsync();
    var reset = await new MailDeltaSession(reconnected.Inbox, binding).PrepareAsync(store.Load(binding));
    Require(reset.Kind == MailDeltaKind.Reset && store.Commit(reset) == CommitResult.Applied);
    using var restart = new ProjectionStore(database);
    Require(restart.Load(binding)!.Revision == reset.NextCheckpoint.Revision &&
        restart.ReadProjection(binding).Single() == (4L, (long)MailFlags.Draft, "[]"));
    Console.WriteLine("Initial, unchanged, delta, competing writers, rollback, retry, cancellation, reconnect and reset passed.");
}
finally
{
    File.Delete(database);
}

static void Require(bool condition)
{
    if (!condition) throw new InvalidOperationException("Unexpected checkpoint or projection.");
}
