using System.Text;
using MailKit.Net.Imap;
using TransactionalInbox;
using Xunit;

namespace KeelMatrix.MailDelta.Tests;

public sealed class SearchEvidenceTests
{
    private static readonly MailboxBinding Binding = new("sample", "INBOX");

    public static TheoryData<bool, bool, bool, int, string> MembershipCases()
    {
        var cases = new TheoryData<bool, bool, bool, int, string>();
        foreach (bool extended in new[] { false, true })
            foreach (bool empty in new[] { false, true })
                foreach (bool committed in new[] { false, true })
                    foreach (int invalidSearches in new[] { 0, 1, 2, 3 })
                        foreach (string form in extended && invalidSearches != 0 ? new[] { "missing", "sequence", "other-tag" } : ["missing"])
                            cases.Add(extended, empty, committed, invalidSearches, form);
        return cases;
    }

    [Theory]
    [MemberData(nameof(MembershipCases))]
    public async Task OnlyAffirmativeMembershipCanBeCommitted(bool extended, bool empty, bool committed, int invalidSearches, string form)
    {
        await using var server = new LoopbackInbox { ExtendedSearch = extended };
        server.Flags[2] = "inbox";
        server.Flags[9] = "ticket";
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            using var store = new ProjectionStore(path);
            if (committed)
            {
                using var initial = await server.OpenAsync();
                store.Commit(await new MailDeltaSession(initial.Inbox, Binding).PrepareAsync(null));
            }
            var previous = store.Load(Binding);
            var rows = store.ReadProjection(Binding);
            if (empty) server.Flags.Clear();
            using var client = await server.OpenAsync();
            var session = new MailDeltaSession(client.Inbox, Binding, new() { MaxAttempts = 1 });
            int searches = 0;
            server.Override = cmd =>
            {
                if (!cmd.StartsWith("UID SEARCH ") || (invalidSearches & (1 << searches++)) == 0)
                    return Task.FromResult<string[]?>(null);
                string[] reply = form switch
                {
                    "sequence" => [empty ? "* ESEARCH (TAG \"{tag}\")" : "* ESEARCH (TAG \"{tag}\") ALL 2", "{tag} OK"],
                    "other-tag" => ["* ESEARCH (TAG \"other\") UID ALL 2,9", "{tag} OK"],
                    _ => ["{tag} OK"]
                };
                return Task.FromResult<string[]?>(reply);
            };

            if (invalidSearches == 0)
            {
                store.Commit(await session.PrepareAsync(previous));
                using var reopened = new ProjectionStore(path);
                Assert.NotNull(reopened.Load(Binding));
                Assert.Equal(server.Flags.Keys.Select(id => (long)id), reopened.ReadProjection(Binding).Select(row => row.Uid));
            }
            else
            {
                var error = await Assert.ThrowsAsync<MailDeltaException>(() => session.PrepareAsync(previous));
                Assert.Equal(form == "other-tag" ? MailDeltaErrorCode.ProtocolError : MailDeltaErrorCode.IncompleteObservation, error.Code);
                Assert.Equal((invalidSearches & 1) != 0 ? MailDeltaPhase.Search : MailDeltaPhase.Recheck, error.Phase);
                using var reopened = new ProjectionStore(path);
                Assert.Equal(previous?.Revision, reopened.Load(Binding)?.Revision);
                Assert.Equal(rows, reopened.ReadProjection(Binding));
            }
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public async Task RetryReadsBothSearchesAndFlagsFromScratch(bool extended, int missing)
    {
        await using var server = new LoopbackInbox { ExtendedSearch = extended };
        server.Flags[2] = "old";
        using var client = await server.OpenAsync();
        var session = new MailDeltaSession(client.Inbox, Binding);
        int searches = 0;
        server.Override = cmd =>
        {
            if (!cmd.StartsWith("UID SEARCH ") || ++searches != missing) return Task.FromResult<string[]?>(null);
            server.Flags[2] = "fresh";
            return Task.FromResult<string[]?>(["{tag} OK"]);
        };
        var batch = await session.PrepareAsync(null);
        Assert.Equal("FRESH", Assert.Single(Assert.Single(batch.Current).Keywords));
        Assert.Equal(missing + 2, searches);
        Assert.Equal(missing, server.Commands.Count(c => c.StartsWith("UID FETCH ")));

        server.Override = cmd => Task.FromResult<string[]?>(cmd.StartsWith("UID SEARCH ") ? ["{tag} OK"] : null);
        int before = server.Commands.Count;
        var exhausted = await Assert.ThrowsAsync<MailDeltaException>(() => session.PrepareAsync(batch.NextCheckpoint));
        Assert.Equal(MailDeltaErrorCode.IncompleteObservation, exhausted.Code);
        Assert.Equal(2, server.Commands.Count - before);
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

    [Theory]
    [InlineData("* SEARCH", true)]
    [InlineData("* SEARCH 2 9", true)]
    [InlineData("* esearch uid", true)]
    [InlineData("* ESEARCH (TAG \"A00000001\") UID ALL 2:9", true)]
    [InlineData("* ESEARCH (TAG \"A00000002\") UID", false)]
    [InlineData("* ESEARCH UID COUNT 2", false)]
    [InlineData("* ESEARCH UID ALL 2 ALL 9", false)]
    [InlineData("* ESEARCH UID\r\n* SEARCH", false)]
    [InlineData("* ESEARCH UID ALL 2\r\n* ESEARCH UID ALL 9", false)]
    [InlineData("* OK no data", false)]
    public void ReplyFramingIsIndependentOfCallbackBoundaries(string reply, bool accepted)
    {
        const string command = "A00000001 UID SEARCH RETURN (ALL) ALL\r\n";
        const string noise = "* OK connection note {40}\r\n* LIST () \"/\" {5}\r\nINBOX\r\n* 1 FETCH (BODY[] {7}\r\nab\r\ncde FLAGS ())\r\n";
        string response = noise + reply + "\r\nA00000001 OK complete\r\n";
        for (int width = 1; width <= response.Length; width++)
        {
            using var observer = new SearchObserver();
            var evidence = observer.Begin();
            Deliver(command, width, observer.LogClient);
            Deliver(response, width, observer.LogServer);
            Assert.Equal(accepted, evidence.Accepted);
            observer.End();
        }
    }

    [Fact]
    public void PartialUnsolicitedDataAndAbandonedCommandsCannotSupplyEvidence()
    {
        using var observer = new SearchObserver();
        const string command = "B00000007 UID SEARCH ALL\r\n";
        Deliver("* 1 FETCH (BODY[] {5}\r\nAB", 2, observer.LogServer);
        var uncertain = observer.Begin();
        Deliver(command, 3, observer.LogClient);
        Deliver("CDE)\r\n* SEARCH\r\nB00000007 OK\r\n", 1, observer.LogServer);
        Assert.False(uncertain.Accepted);
        observer.End();

        var abandoned = observer.Begin();
        Deliver(command, 2, observer.LogClient);
        Deliver("* SEARCH\r\n", 1, observer.LogServer);
        observer.Reset();
        Assert.False(abandoned.Accepted);

        var fresh = observer.Begin();
        Deliver(command, 1, observer.LogClient);
        Deliver("B00000007 OK\r\n", 2, observer.LogServer);
        Assert.False(fresh.Accepted);
    }

    private static void Deliver(string text, int width, Action<byte[], int, int> callback)
    {
        var bytes = Encoding.ASCII.GetBytes("padding" + text + "padding");
        for (int offset = 0; offset < text.Length; offset += width)
            callback(bytes, 7 + offset, Math.Min(width, text.Length - offset));
    }
}
