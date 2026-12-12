using MailKit.Net.Imap;
using MailKit.Search;
using TransactionalInbox;
using Xunit;

namespace KeelMatrix.MailDelta.Tests;

public sealed class ObservationFailureTests
{
    private static readonly MailboxBinding Binding = new("consumer", "Archive");

    private static LoopbackInbox Mailbox(bool extended) => new()
    {
        ExtendedSearch = extended,
        Flags = { [2] = "\\Seen old", [9] = "ticket" }
    };

    private static async Task<MailDeltaSession> SelectAsync(ImapClient client, MailDeltaOptions? options = null) =>
        new(await ClientTests.SelectAsync(client, Binding.FolderName), Binding, options);

    private static async Task CheckRecoveryAsync(LoopbackInbox server, ImapClient client, SavedMailbox saved)
    {
        server.Override = null;
        if (!client.IsConnected) await server.OpenAsync(client);
        var recovered = await SelectAsync(client);
        var batch = await recovered.PrepareAsync(saved.Previous);
        Assert.Equal(MailDeltaKind.Unchanged, batch.Kind);
        Assert.Equal(saved.Previous.Revision, batch.NextCheckpoint.Revision);
    }

    public static TheoryData<bool, MailDeltaPhase, string> SearchFailures()
    {
        var cases = new TheoryData<bool, MailDeltaPhase, string>();
        foreach (var phase in new[] { MailDeltaPhase.Search, MailDeltaPhase.Recheck })
        {
            foreach (string form in new[] { "missing", "duplicate", "conflict-first", "crossed" })
            {
                cases.Add(false, phase, form);
                cases.Add(true, phase, form);
            }
            foreach (string form in new[] { "uncorrelated", "sequence", "repeated-all", "previous-tag" })
                cases.Add(true, phase, form);
        }
        return cases;
    }

    [Theory]
    [MemberData(nameof(SearchFailures))]
    public async Task ArchiveRecoversAfterUnattributedSearchFollowingHostUse(bool extended, MailDeltaPhase phase, string form)
    {
        await using var server = Mailbox(extended);
        using var client = await server.OpenAsync();
        var folder = await ClientTests.SelectAsync(client, Binding.FolderName);
        var session = new MailDeltaSession(folder, Binding);
        using var saved = new SavedMailbox(await session.PrepareAsync(null));
        Assert.Equal(server.Flags.Keys, (await folder.SearchAsync(SearchQuery.All)).Select(id => id.Id));
        int searches = 0;
        server.Override = cmd => Task.FromResult(cmd.StartsWith("UID SEARCH ", StringComparison.Ordinal) &&
            (phase == MailDeltaPhase.Search || ++searches % 2 == 0)
            ? SearchMembershipTests.Replies(form, extended, empty: false) : null);
        var code = form == "previous-tag" ? MailDeltaErrorCode.ProtocolError : MailDeltaErrorCode.IncompleteObservation;
        await saved.RejectAsync(session.PrepareAsync(saved.Previous), code, phase);
        await CheckRecoveryAsync(server, client, saved);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IncompleteSearchAndRetryShareOneDeadline(bool extended)
    {
        await using var server = Mailbox(extended);
        using var client = await server.OpenAsync();
        var session = await SelectAsync(client);
        using var saved = new SavedMailbox(await session.PrepareAsync(null));
        var limited = await SelectAsync(client, new() { OperationTimeout = TimeSpan.FromSeconds(1) });
        int searches = 0;
        server.Override = async cmd =>
        {
            if (!cmd.StartsWith("UID SEARCH ", StringComparison.Ordinal)) return null;
            Interlocked.Increment(ref searches);
            // Either reply fits a fresh budget. Together they must time out on retry.
            await Task.Delay(650);
            return ["{tag} OK incomplete"];
        };
        await saved.RejectAsync(limited.PrepareAsync(saved.Previous), MailDeltaErrorCode.Timeout, MailDeltaPhase.Search);
        Assert.Equal(2, searches);
        await CheckRecoveryAsync(server, client, saved);
    }

    [Theory]
    [InlineData(false, MailDeltaPhase.Search)]
    [InlineData(true, MailDeltaPhase.Search)]
    [InlineData(false, MailDeltaPhase.Fetch)]
    [InlineData(true, MailDeltaPhase.Fetch)]
    [InlineData(false, MailDeltaPhase.Recheck)]
    [InlineData(true, MailDeltaPhase.Recheck)]
    public async Task CancellationAtCommandBoundaryPreservesSavedState(bool extended, MailDeltaPhase boundary)
    {
        await using var server = Mailbox(extended);
        using var client = await server.OpenAsync();
        var session = await SelectAsync(client);
        using var saved = new SavedMailbox(await session.PrepareAsync(null));
        using var caller = new CancellationTokenSource();
        int searches = 0;
        server.Override = cmd =>
        {
            var phase = cmd.StartsWith("UID SEARCH ", StringComparison.Ordinal)
                ? (++searches == 1 ? MailDeltaPhase.Search : MailDeltaPhase.Recheck)
                : MailDeltaPhase.Fetch;
            if (phase == boundary) caller.Cancel();
            return Task.FromResult<string[]?>(null);
        };
        await saved.CancelAsync(session.PrepareAsync(saved.Previous, caller.Token), caller.Token);
        await CheckRecoveryAsync(server, client, saved);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreCancellationWrongBindingAndOverlapIssueNoCommands(bool extended)
    {
        await using var server = Mailbox(extended);
        using var client = await server.OpenAsync();
        var folder = await ClientTests.SelectAsync(client, Binding.FolderName);
        var session = new MailDeltaSession(folder, Binding);
        using var saved = new SavedMailbox(await session.PrepareAsync(null));
        int before = server.Commands.Count;
        var cancelled = new CancellationToken(true);
        await saved.CancelAsync(session.PrepareAsync(saved.Previous, cancelled), cancelled);
        var wrong = new MailDeltaSession(folder, new MailboxBinding(Binding.AccountKey, "archive"));
        await saved.RejectAsync(wrong.PrepareAsync(saved.Previous), MailDeltaErrorCode.BindingMismatch, MailDeltaPhase.Validation);
        Assert.Equal(before, server.Commands.Count);

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.Override = async _ =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(10));
            return null;
        };
        var active = session.PrepareAsync(saved.Previous);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var overlap = session.PrepareAsync(saved.Previous);
            Assert.True(overlap.IsCompleted);
            await saved.RejectAsync(overlap, MailDeltaErrorCode.Busy, MailDeltaPhase.Validation);
            Assert.Equal(before + 1, server.Commands.Count);
        }
        finally { release.TrySetResult(); }
        Assert.Equal(MailDeltaKind.Unchanged, (await active).Kind);
        saved.AssertPreserved();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PartialFetchesCannotCombineAndLastCompleteUpdateWins(bool extended)
    {
        await using var server = Mailbox(extended);
        using var client = await server.OpenAsync();
        var session = await SelectAsync(client);
        using var saved = new SavedMailbox(await session.PrepareAsync(null));
        const string uid = "* 1 FETCH (UID 2)";
        const string flags = "* 1 FETCH (FLAGS (partial))";
        void Respond(params string[] reports) =>
            server.Override = cmd => Task.FromResult<string[]?>(cmd.StartsWith("UID FETCH ", StringComparison.Ordinal)
                ? [.. reports, "* 2 FETCH (UID 9 FLAGS (ticket))", "* 3 FETCH (UID 42 FLAGS (extra))", "{tag} OK fetched"]
                : null);

        foreach (var partial in new string[][] { [uid], [flags], [uid, flags], [flags, uid] })
        {
            Respond(partial);
            await saved.RejectAsync(session.PrepareAsync(saved.Previous), MailDeltaErrorCode.IncompleteObservation, MailDeltaPhase.Recheck);
            server.Override = null;
            Assert.Equal(MailDeltaKind.Unchanged, (await session.PrepareAsync(saved.Previous)).Kind);
        }

        Respond("* 1 FETCH (UID 2 FLAGS (first))", "* 1 FETCH (UID 2 FLAGS (\\Draft last))", flags, uid);
        var delta = await session.PrepareAsync(saved.Previous);
        Assert.Equal(MailDeltaKind.Delta, delta.Kind);
        var change = Assert.Single(delta.FlagsChanged);
        Assert.Equal((2U, MailFlags.Draft, "LAST"), (change.After.Uid, change.After.Flags, Assert.Single(change.After.Keywords)));
        Assert.Empty(delta.Added);
        Assert.Empty(delta.Removed);
        saved.AssertPreserved();
    }
}
