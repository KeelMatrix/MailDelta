using MailKit.Net.Imap;
using MailKit.Search;
using Microsoft.Data.Sqlite;
using TransactionalInbox;
using Xunit;

namespace KeelMatrix.MailDelta.Tests;

public sealed class SearchMembershipTests
{
    private static readonly MailboxBinding Binding = new("sample", "INBOX");

    public static TheoryData<bool, bool, bool, int, string> MembershipCases()
    {
        var cases = new TheoryData<bool, bool, bool, int, string>();
        foreach (bool extended in new[] { false, true })
            foreach (bool empty in new[] { false, true })
                foreach (bool committed in new[] { false, true })
                    foreach (int invalidSearches in new[] { 0, 1, 2, 3 })
                        foreach (string form in Forms(extended, invalidSearches))
                            cases.Add(extended, empty, committed, invalidSearches, form);
        return cases;
    }

    private static string[] Forms(bool extended, int invalidSearches)
    {
        if (invalidSearches == 0) return ["missing"];
        if (invalidSearches == 3) return ["missing", "crossed"];
        string[] common = ["missing", "crossed", "duplicate", "conflict-first", "conflict-last", "crossed-first", "crossed-last"];
        return extended ? [.. common, "sequence", "other-tag", "previous-tag", "uncorrelated", "count", "repeated-all", "uncorrelated-first", "uncorrelated-last"] : common;
    }

    internal static string[] Replies(string form, bool extended, bool empty)
    {
        const string correlated = "* ESEARCH (TAG \"{tag}\") UID";
        string basic = empty ? "* SEARCH" : "* SEARCH 2 9";
        string esearch = empty ? correlated : correlated + " ALL 2,9";
        string valid = extended ? esearch : basic;
        string crossed = extended ? basic : esearch;
        string conflicting = extended ? correlated + " ALL 2" : "* SEARCH 2";
        string unrelated = empty ? "* ESEARCH UID" : "* ESEARCH UID ALL 2";
        string[] membership = form switch
        {
            "missing" => [],
            "sequence" => [empty ? "* ESEARCH (TAG \"{tag}\")" : "* ESEARCH (TAG \"{tag}\") ALL 2"],
            "other-tag" => ["* ESEARCH (TAG \"other\") UID ALL 2,9"],
            "previous-tag" => ["* ESEARCH (TAG \"{previous-search-tag}\") UID ALL 2"],
            "count" => [correlated + " COUNT 2"],
            "repeated-all" => [correlated + " ALL 2 ALL 9"],
            "uncorrelated" => [unrelated],
            "uncorrelated-first" => [unrelated, valid],
            "uncorrelated-last" => [valid, unrelated],
            "crossed" => [crossed],
            "crossed-first" => [crossed, valid],
            "crossed-last" => [valid, crossed],
            "duplicate" => [valid, valid],
            "conflict-first" => [conflicting, valid],
            "conflict-last" => [valid, conflicting],
            _ => throw new ArgumentOutOfRangeException(nameof(form))
        };
        return [.. membership, "{tag} OK"];
    }

    internal static (string? Revision, byte[]? Bytes) StoredCheckpoint(string path)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT revision,checkpoint FROM mailbox";
        using var row = cmd.ExecuteReader();
        if (!row.Read()) return (null, null);
        var value = (row.GetString(0), (byte[])row.GetValue(1));
        Assert.False(row.Read());
        return value;
    }

    [Theory]
    [MemberData(nameof(MembershipCases))]
    public async Task OnlyAffirmativeMembershipCanBeCommitted(bool extended, bool empty, bool committed, int invalidSearches, string form)
    {
        await using var server = new LoopbackInbox { ExtendedSearch = extended };
        server.Flags[2] = "\\Seen inbox";
        server.Flags[9] = "\\Draft ticket";
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            MailCheckpoint? previous;
            List<(long Uid, long Flags, string Keywords)> rows;
            using (var store = new ProjectionStore(path))
            {
                if (committed)
                {
                    using var initial = await server.OpenAsync();
                    store.Commit(await new MailDeltaSession(initial.Inbox, Binding).PrepareAsync(null));
                }
                previous = store.Load(Binding);
                rows = store.ReadProjection(Binding);
            }
            var stored = StoredCheckpoint(path);
            Assert.Equal(committed ? 2 : 0, rows.Count);
            if (empty) server.Flags.Clear();
            using var client = await server.OpenAsync();
            if (form == "previous-tag") await client.Inbox.SearchAsync(SearchQuery.All);
            int attempts = invalidSearches == 3 ? 1 : 2;
            var session = new MailDeltaSession(client.Inbox, Binding, new() { MaxAttempts = attempts });
            int searches = 0;
            server.Override = cmd =>
            {
                if (!cmd.StartsWith("UID SEARCH ")) return Task.FromResult<string[]?>(null);
                searches++;
                bool ambiguous = (invalidSearches & 1) != 0 || invalidSearches == 2 && searches % 2 == 0;
                return Task.FromResult(ambiguous ? Replies(form, extended, empty) : null);
            };

            if (invalidSearches == 0)
            {
                var batch = await session.PrepareAsync(previous);
                Assert.Equal(2, searches);
                if (committed && empty)
                {
                    Assert.Equal(MailDeltaKind.Delta, batch.Kind);
                    Assert.Equal(new uint[] { 2, 9 }, batch.Removed);
                    Assert.NotEqual(previous!.Revision, batch.NextCheckpoint.Revision);
                }
                using (var store = new ProjectionStore(path)) store.Commit(batch);
                using var reopened = new ProjectionStore(path);
                Assert.Equal(batch.NextCheckpoint.Revision, reopened.Load(Binding)?.Revision);
                Assert.Equal(server.Flags.Keys.Select(id => (long)id), reopened.ReadProjection(Binding).Select(row => row.Uid));
            }
            else
            {
                MailDeltaException error;
                using (var store = new ProjectionStore(path))
                    error = await Assert.ThrowsAsync<MailDeltaException>(async () => store.Commit(await session.PrepareAsync(previous)));
                // MailKit also rejects an empty basic result following a populated one
                // while updating the accumulated result's minimum and maximum UIDs.
                bool parserFailure = form is "other-tag" or "previous-tag" || !extended && empty && form == "conflict-first";
                Assert.Equal(parserFailure ? MailDeltaErrorCode.ProtocolError : MailDeltaErrorCode.IncompleteObservation, error.Code);
                Assert.Equal((invalidSearches & 1) != 0 ? MailDeltaPhase.Search : MailDeltaPhase.Recheck, error.Phase);
                int searchesPerAttempt = error.Phase == MailDeltaPhase.Search ? 1 : 2;
                Assert.Equal(searchesPerAttempt * (parserFailure ? 1 : attempts), searches);
                var actual = StoredCheckpoint(path);
                Assert.Equal(stored.Revision, actual.Revision);
                Assert.Equal(stored.Bytes, actual.Bytes);
                if (previous != null) Assert.Equal(stored.Bytes, MailCheckpointCodec.Encode(previous));
                using var reopened = new ProjectionStore(path);
                Assert.Equal(previous?.Revision, reopened.Load(Binding)?.Revision);
                Assert.Equal(rows, reopened.ReadProjection(Binding));
            }
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(false, 1, "missing")]
    [InlineData(false, 2, "missing")]
    [InlineData(true, 1, "missing")]
    [InlineData(true, 2, "missing")]
    [InlineData(false, 1, "duplicate")]
    [InlineData(false, 2, "duplicate")]
    [InlineData(true, 1, "uncorrelated-last")]
    [InlineData(true, 2, "uncorrelated-first")]
    public async Task RetryReadsBothSearchesAndFlagsFromScratch(bool extended, int incompleteSearch, string form)
    {
        await using var server = new LoopbackInbox { ExtendedSearch = extended };
        server.Flags[2] = "old";
        using var client = await server.OpenAsync();
        var session = new MailDeltaSession(client.Inbox, Binding);
        int searches = 0;
        server.Override = cmd =>
        {
            if (!cmd.StartsWith("UID SEARCH ") || ++searches != incompleteSearch) return Task.FromResult<string[]?>(null);
            server.Flags[2] = "fresh";
            return Task.FromResult<string[]?>(Replies(form, extended, false));
        };
        var batch = await session.PrepareAsync(null);
        Assert.Equal("FRESH", Assert.Single(Assert.Single(batch.Current).Keywords));
        Assert.Equal(incompleteSearch + 2, searches);
        Assert.Equal(incompleteSearch, server.Commands.Count(c => c.StartsWith("UID FETCH ")));

        server.Override = cmd => Task.FromResult<string[]?>(cmd.StartsWith("UID SEARCH ") ? ["{tag} OK"] : null);
        int before = server.Commands.Count;
        var exhausted = await Assert.ThrowsAsync<MailDeltaException>(() => session.PrepareAsync(batch.NextCheckpoint));
        Assert.Equal(MailDeltaErrorCode.IncompleteObservation, exhausted.Code);
        Assert.Equal(2, server.Commands.Count - before);
        server.Override = null;
        Assert.Equal(MailDeltaKind.Unchanged, (await session.PrepareAsync(batch.NextCheckpoint)).Kind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompletedHostSearchLeavesNextPollIndependent(bool extended)
    {
        await using var server = new LoopbackInbox { ExtendedSearch = extended };
        server.Flags[2] = "first";
        server.Flags[9] = "second";
        using var client = await server.OpenAsync();
        var session = new MailDeltaSession(client.Inbox, Binding, new() { MaxAttempts = 1 });
        Assert.Equal(server.Flags.Keys, (await client.Inbox.SearchAsync(SearchQuery.All)).Select(uid => uid.Id));
        server.Override = cmd => Task.FromResult<string[]?>(cmd.StartsWith("UID SEARCH ") ? ["{tag} OK"] : null);
        var error = await Assert.ThrowsAsync<MailDeltaException>(() => session.PrepareAsync(null));
        Assert.Equal((MailDeltaErrorCode.IncompleteObservation, MailDeltaPhase.Search), (error.Code, error.Phase));
        server.Override = null;
        Assert.Equal(server.Flags.Keys, (await session.PrepareAsync(null)).Current.Select(s => s.Uid));
    }

    [Fact]
    public async Task PlainSelectedFolderIsRejectedBeforeAnyCommand()
    {
        await using var server = new LoopbackInbox();
        using var client = await server.OpenAsync(new ImapClient());
        int before = server.Commands.Count;
        Assert.Throws<ArgumentException>("folder", () => new MailDeltaSession(client.Inbox, Binding));
        Assert.Equal(before, server.Commands.Count);
        Assert.True(client.Inbox.IsOpen);
    }

    public static TheoryData<bool, bool, bool, int> HostUseCases()
    {
        var cases = new TheoryData<bool, bool, bool, int>();
        foreach (bool extended in new[] { false, true })
            foreach (bool saved in new[] { false, true })
                foreach (bool hostSearch in new[] { false, true })
                    foreach (int attempts in new[] { 1, 2 })
                        cases.Add(extended, saved, hostSearch, attempts);
        return cases;
    }

    [Theory]
    [MemberData(nameof(HostUseCases))]
    public async Task HealthyPollSharesTheHostsClient(bool extended, bool saved, bool hostSearch, int attempts)
    {
        await using var server = new LoopbackInbox { ExtendedSearch = extended };
        server.Flags[2] = "first";
        server.Flags[9] = "second";
        using var client = await server.OpenAsync();
        var session = new MailDeltaSession(client.Inbox, Binding, new() { MaxAttempts = attempts });
        var previous = saved ? (await session.PrepareAsync(null)).NextCheckpoint : null;
        if (hostSearch)
            Assert.Equal(server.Flags.Keys, (await client.Inbox.SearchAsync(SearchQuery.All)).Select(id => id.Id));

        int before = server.Commands.Count;
        var batch = await session.PrepareAsync(previous);
        Assert.Equal(saved ? MailDeltaKind.Unchanged : MailDeltaKind.Initial, batch.Kind);
        Assert.Equal(server.Flags.Keys, batch.NextCheckpoint.Messages.Select(m => m.Uid));
        Assert.Equal(2, server.Commands.Skip(before).Count(cmd => cmd.StartsWith("UID SEARCH ")));

        before = server.Commands.Count;
        var later = await session.PrepareAsync(batch.NextCheckpoint);
        Assert.Equal(MailDeltaKind.Unchanged, later.Kind);
        Assert.Same(batch.NextCheckpoint, later.NextCheckpoint);
        Assert.Equal(2, server.Commands.Skip(before).Count(cmd => cmd.StartsWith("UID SEARCH ")));
    }
}
