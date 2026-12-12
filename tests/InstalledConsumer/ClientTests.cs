using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using TransactionalInbox;
using Xunit;

namespace KeelMatrix.MailDelta.Tests;

public sealed class ClientTests
{
    private sealed class HostClient : ImapClient { }

    public static TheoryData<bool, string, string> HostCases()
    {
        var cases = new TheoryData<bool, string, string>();
        foreach (bool extended in new[] { false, true })
            foreach (string name in new[] { "INBOX", "Archive" })
                foreach (string host in new[] { "plain", "subclass", "logger" })
                    cases.Add(extended, name, host);
        return cases;
    }

    [Theory]
    [MemberData(nameof(HostCases))]
    public async Task RejectionLeavesHostUsableBesideFactoryClient(bool extended, string name, string host)
    {
        await using var server = new LoopbackInbox { ExtendedSearch = extended };
        server.Flags[2] = "first";
        server.Flags[9] = "second";
        using var log = new MemoryStream();
        using var logger = new ProtocolLogger(log, leaveOpen: true);
        using ImapClient client = host switch
        {
            "plain" => new ImapClient(),
            "subclass" => new HostClient(),
            "logger" => new ImapClient(logger),
            _ => throw new ArgumentOutOfRangeException(nameof(host))
        };
        await server.OpenAsync(client);
        var folder = await SelectAsync(client, name);
        var binding = new MailboxBinding("consumer", name);
        int before = server.Commands.Count;
        long logged = log.Length;
        var rejection = Assert.Throws<ArgumentException>("folder", () => new MailDeltaSession(folder, binding));
        Assert.Contains(nameof(MailDeltaSession.CreateImapClient), rejection.Message);
        Assert.Equal(before, server.Commands.Count);
        Assert.Equal(logged, log.Length);
        AssertSelected(client, folder, name);

        using var separate = await server.OpenAsync();
        var selected = await SelectAsync(separate, name);
        var session = new MailDeltaSession(selected, binding);
        var initial = await session.PrepareAsync(null);
        Assert.Equal(MailDeltaKind.Initial, initial.Kind);
        Assert.Equal(server.Flags.Keys, initial.Current.Select(m => m.Uid));
        Assert.Equal(logged, log.Length);
        AssertSelected(client, folder, name);
        Assert.Equal(server.Flags.Keys, (await folder.SearchAsync(SearchQuery.All)).Select(id => id.Id));
        if (host == "logger")
        {
            Assert.Same(logger, client.ProtocolLogger);
            Assert.True(log.Length > logged);
        }
        Assert.Equal(MailDeltaKind.Unchanged, (await session.PrepareAsync(initial.NextCheckpoint)).Kind);
    }

    [Theory]
    [InlineData(false, "INBOX")]
    [InlineData(true, "INBOX")]
    [InlineData(false, "Archive")]
    [InlineData(true, "Archive")]
    public async Task FactorySessionFollowsHostActivityReselectionAndReconnect(bool extended, string name)
    {
        await using var server = new LoopbackInbox { ExtendedSearch = extended };
        server.Flags[2] = "first";
        server.Flags[9] = "second";
        using var client = await server.OpenAsync();
        var folder = await SelectAsync(client, name);
        var binding = new MailboxBinding("consumer", name);
        var session = new MailDeltaSession(folder, binding);
        var initial = await session.PrepareAsync(null);
        Assert.Equal(server.Flags.Keys, initial.Current.Select(m => m.Uid));
        Assert.Equal(name, initial.NextCheckpoint.Binding.FolderName);
        using var saved = new SavedMailbox(initial);

        var ids = await folder.SearchAsync(SearchQuery.All);
        Assert.Equal(server.Flags.Keys, ids.Select(id => id.Id));
        var summaries = await folder.FetchAsync(ids, new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.Flags));
        Assert.Equal(server.Flags.Keys, summaries.Select(m => m.UniqueId.Id));
        var same = await session.PrepareAsync(saved.Previous);
        Assert.Equal(MailDeltaKind.Unchanged, same.Kind);
        Assert.Equal(saved.Previous.Revision, same.NextCheckpoint.Revision);

        await SelectAsync(client, name == "INBOX" ? "Archive" : "INBOX");
        int before = server.Commands.Count;
        await saved.RejectAsync(session.PrepareAsync(saved.Previous), MailDeltaErrorCode.SessionNotReady, MailDeltaPhase.Validation);
        Assert.Equal(before, server.Commands.Count);
        await folder.OpenAsync(FolderAccess.ReadOnly);
        server.Flags.Remove(2);
        server.Flags[9] = "\\Seen";
        server.Flags[12] = "new";
        var delta = await session.PrepareAsync(saved.Previous);
        Assert.Equal(MailDeltaKind.Delta, delta.Kind);
        Assert.Equal(saved.Previous.Revision, delta.BaseRevision);
        Assert.Equal(2U, Assert.Single(delta.Removed));
        Assert.Equal(12U, Assert.Single(delta.Added).Uid);
        var changed = Assert.Single(delta.FlagsChanged);
        Assert.Equal((9U, MailFlags.Seen), (changed.After.Uid, changed.After.Flags));
        saved.AssertPreserved();

        await client.DisconnectAsync(false);
        server.Generation++;
        server.Flags[9] = "\\Draft";
        await server.OpenAsync(client);
        var reopened = await SelectAsync(client, name);
        if (!ReferenceEquals(folder, reopened)) session = new MailDeltaSession(reopened, binding);
        var reset = await session.PrepareAsync(delta.NextCheckpoint);
        Assert.Equal(MailDeltaKind.Reset, reset.Kind);
        Assert.Equal(delta.NextCheckpoint.Revision, reset.BaseRevision);
        Assert.Equal(server.Generation, reset.NextCheckpoint.UidValidity);
        Assert.Equal(server.Flags.Keys, reset.Current.Select(m => m.Uid));
        Assert.Empty(reset.FlagsChanged);
        Assert.Empty(reset.Added);
        Assert.Empty(reset.Removed);

        server.Flags.Clear();
        var empty = await session.PrepareAsync(reset.NextCheckpoint);
        Assert.Equal(MailDeltaKind.Delta, empty.Kind);
        Assert.Equal(new uint[] { 9, 12 }, empty.Removed);
        Assert.Empty(empty.NextCheckpoint.Messages);
        var emptyInitial = await session.PrepareAsync(null);
        Assert.Equal(MailDeltaKind.Initial, emptyInitial.Kind);
        Assert.Empty(emptyInitial.Current);
    }

    internal static async Task<IMailFolder> SelectAsync(ImapClient client, string name)
    {
        var folder = name == "INBOX" ? client.Inbox : await client.GetFolderAsync(name);
        if (!folder.IsOpen) await folder.OpenAsync(FolderAccess.ReadOnly);
        AssertSelected(client, folder, name);
        return folder;
    }

    private static void AssertSelected(ImapClient client, IMailFolder folder, string name)
    {
        Assert.True(client.IsConnected && client.IsAuthenticated);
        Assert.True(folder.IsOpen);
        Assert.Equal(FolderAccess.ReadOnly, folder.Access);
        Assert.Equal(name, folder.FullName);
    }
}
