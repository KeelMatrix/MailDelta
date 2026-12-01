using TransactionalInbox;
using Xunit;

namespace KeelMatrix.MailDelta.Tests;

public sealed class SearchCapacityTests
{
    [Theory]
    [InlineData(false, "2 2 3 4", true)]
    [InlineData(false, "2 3 4 5", false)]
    [InlineData(true, "2,2,3,4", true)]
    [InlineData(true, "4,3,2,4", true)]
    [InlineData(true, "4:2,3:4", true)]
    [InlineData(true, "2:3,3:4", true)]
    [InlineData(true, "4,2:3", true)]
    [InlineData(true, "2:5", false)]
    [InlineData(true, "1:4294967295", false)]
    public async Task LimitAppliesToDistinctUidsOnEachSearch(bool extended, string spelling, bool fits)
    {
        foreach (int boundary in new[] { 1, 2 })
        {
            await using var server = new LoopbackInbox { ExtendedSearch = extended };
            foreach (uint uid in new uint[] { 2, 3, 4 }) server.Flags.Add(uid, "");
            using var client = await server.OpenAsync();
            int searches = 0;
            server.Override = command => Task.FromResult<string[]?>(command.StartsWith("UID SEARCH ") && ++searches == boundary
                ? [extended ? "* ESEARCH (TAG \"{tag}\") UID ALL " + spelling : "* SEARCH " + spelling, "{tag} OK"] : null);
            var session = new MailDeltaSession(client.Inbox, new("a", "INBOX"), new() { MaxTrackedMessages = 3 });
            if (fits)
                Assert.Equal(server.Flags.Keys, (await session.PrepareAsync(null)).Current.Select(m => m.Uid));
            else
            {
                var e = await Assert.ThrowsAsync<MailDeltaException>(() => session.PrepareAsync(null));
                Assert.Equal(MailDeltaErrorCode.CapacityExceeded, e.Code);
                Assert.Equal(boundary == 1 ? MailDeltaPhase.Search : MailDeltaPhase.Recheck, e.Phase);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LargestUidCanBeSparseOrAdjacent(bool extended)
    {
        await using var server = new LoopbackInbox { ExtendedSearch = extended };
        foreach (uint uid in new[] { 1U, uint.MaxValue - 1, uint.MaxValue }) server.Flags.Add(uid, "");
        using var client = await server.OpenAsync();
        var session = new MailDeltaSession(client.Inbox, new("a", "INBOX"), new() { MaxTrackedMessages = 3 });
        Assert.Equal(server.Flags.Keys, (await session.PrepareAsync(null)).Current.Select(m => m.Uid));
    }
}
