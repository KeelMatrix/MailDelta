using System.Collections;
using System.Text;
using System.Text.Json;
using TransactionalInbox;
using Xunit;

namespace KeelMatrix.MailDelta.Tests;

public sealed class CheckpointIntegrityTests
{
    private const string Revision = "abcdefab-abcd-abcd-abcd-abcdefabcdef";
    private static byte[] Bytes(string revision, int flags = 0, params string[] keywords) =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = 1,
            mailbox = new { account = "a", folder = "INBOX" },
            uidValidity = 1,
            revision,
            messages = new[] { new { uid = 1, flags, keywords } }
        });

    private static void Invalid(byte[] input)
    {
        var e = Assert.Throws<MailDeltaException>(() => MailCheckpointCodec.Decode(input));
        Assert.Equal((MailDeltaErrorCode.InvalidCheckpoint, MailDeltaPhase.Codec), (e.Code, e.Phase));
        Assert.Null(e.InnerException);
    }

    [Fact]
    public void RevisionIsExactlyFiveHexGroups()
    {
        foreach (var valid in new[] { Revision, Revision.ToUpperInvariant() })
        {
            var cp = MailCheckpointCodec.Decode(Bytes(valid));
            Assert.Equal(Guid.Parse(Revision), cp.Revision);
            Assert.Contains(Revision, Encoding.UTF8.GetString(MailCheckpointCodec.Encode(cp)));
        }
        foreach (var group in new[] { 0, 9, 14, 19, 24 })
            foreach (var prefix in new[] { "+", "0x", "g", " " })
                Invalid(Bytes(Revision.Remove(group, prefix.Length).Insert(group, prefix)));
        foreach (int separator in new[] { 8, 13, 18, 23 })
            Invalid(Bytes(Revision.Remove(separator, 1).Insert(separator + 1, "-")));
        foreach (var invalid in new[] { Guid.Empty.ToString(), Revision[1..], Revision + "0" })
            Invalid(Bytes(invalid));
    }

    [Theory]
    [InlineData(@"\Seen", 1)]
    [InlineData(@"\Answered", 2)]
    [InlineData(@"\Flagged", 4)]
    [InlineData(@"\Deleted", 8)]
    [InlineData(@"\Draft", 16)]
    [InlineData(@"\Recent", 0)]
    [InlineData(@"\*", 0)]
    public async Task StoredKeywordsRepresentOnlyDurableNonSystemTokens(string token, int bit)
    {
        foreach (string spelling in new[] { token, token.ToLowerInvariant(), token.ToUpperInvariant() })
        {
            Invalid(Bytes(Revision, 0, spelling));
            Invalid(Bytes(Revision, bit, "valid", spelling));
        }
        await using var server = new LoopbackInbox();
        server.Flags[1] = token + @" \Vendor seen Recent";
        using var client = await server.OpenAsync();
        var cp = (await new MailDeltaSession(client.Inbox, new("a", "INBOX")).PrepareAsync(null)).NextCheckpoint;
        var bytes = MailCheckpointCodec.Encode(cp);
        var decoded = MailCheckpointCodec.Decode(bytes);
        Assert.Equal(bytes, MailCheckpointCodec.Encode(decoded));
        Assert.Equal((MailFlags)bit, decoded.Messages[0].Flags);
        Assert.Equal(new[] { "RECENT", "SEEN", @"\VENDOR" }, decoded.Messages[0].Keywords);
    }

    [Fact]
    public async Task AllPublishedViewsResistCollectionWrites()
    {
        await using var server = new LoopbackInbox();
        server.Flags[2] = "old";
        server.Flags[9] = "";
        using var client = await server.OpenAsync();
        var binding = new MailboxBinding("a", "INBOX");
        var session = new MailDeltaSession(client.Inbox, binding);
        var initial = await session.PrepareAsync(null);
        var bytes = MailCheckpointCodec.Encode(initial.NextCheckpoint);
        var prior = MailCheckpointCodec.Decode(bytes);
        server.Flags.Remove(9);
        server.Flags[2] = "new";
        server.Flags[12] = "added";
        var delta = await session.PrepareAsync(prior);
        var unchanged = await session.PrepareAsync(delta.NextCheckpoint);
        server.Generation++;
        using var nextClient = await server.OpenAsync();
        var reset = await new MailDeltaSession(nextClient.Inbox, binding).PrepareAsync(prior);

        foreach (var batch in new[] { initial, delta, unchanged, reset })
        {
            var encoded = MailCheckpointCodec.Encode(batch.NextCheckpoint);
            var revision = batch.NextCheckpoint.Revision;
            Protect(batch.Current);
            Protect(batch.Added);
            Protect(batch.Removed);
            Protect(batch.FlagsChanged);
            Protect(batch.NextCheckpoint.Messages);
            foreach (var state in batch.Current.Concat(batch.Added).Concat(batch.NextCheckpoint.Messages))
                Protect(state.Keywords);
            foreach (var change in batch.FlagsChanged)
            {
                Protect(change.Before.Keywords);
                Protect(change.After.Keywords);
            }
            Assert.Equal(encoded, MailCheckpointCodec.Encode(batch.NextCheckpoint));
            Assert.Equal(revision, batch.NextCheckpoint.Revision);
        }
        Protect(prior.Messages);
        Assert.Equal(bytes, MailCheckpointCodec.Encode(prior));
        Assert.Equal(new uint[] { 9 }, delta.Removed);
        Assert.Equal(12U, Assert.Single(delta.Added).Uid);
        Assert.Equal("OLD", Assert.Single(delta.FlagsChanged).Before.Keywords.Single());
        Assert.Equal("NEW", Assert.Single(delta.FlagsChanged).After.Keywords.Single());
    }

    private static void Protect<T>(IReadOnlyList<T> view)
    {
        var expected = view.ToArray();
        if (view is IList<T> list)
        {
            Assert.Throws<NotSupportedException>(() => list.Add(default!));
            if (list.Count > 0) Assert.Throws<NotSupportedException>(() => list[0] = default!);
        }
        if (view is ICollection collection && collection.SyncRoot is IList storage)
        {
            Assert.Throws<NotSupportedException>(() => storage.Add(default(T)));
            if (storage.Count > 0) Assert.Throws<NotSupportedException>(() => storage[0] = default(T));
        }
        Assert.Equal(expected, view.ToArray());
    }
}
