using TransactionalInbox;
using Xunit;

namespace KeelMatrix.MailDelta.Tests;

public sealed class LimitTests
{
    private static readonly MailboxBinding Binding = new("local", "INBOX");

    [Theory]
    [InlineData(10001, 1, 0)]
    [InlineData(1, 10001, 1)]
    public async Task RejectsExcessAdvertisedOrReturnedMembership(int advertised, int actual, int searches)
    {
        await using var server = new LoopbackInbox { AdvertisedCount = advertised };
        for (uint i = 1; i <= actual; i++) server.Flags[i] = "";
        using var client = await server.OpenAsync();
        var ex = await Assert.ThrowsAsync<MailDeltaException>(() => new MailDeltaSession(client.Inbox, Binding).PrepareAsync(null));
        Assert.Equal(MailDeltaErrorCode.CapacityExceeded, ex.Code);
        Assert.Equal(searches, server.Commands.Count(c => c == "UID SEARCH ALL"));
        Assert.DoesNotContain(server.Commands, c => c.StartsWith("UID FETCH"));
    }

    [Theory]
    [InlineData("A B", 1, 256, 10, false)]
    [InlineData("A a", 1, 1, 2, true)]
    [InlineData("AB", 1, 2, 4, true)]
    [InlineData("AB", 1, 1, 4, false)]
    [InlineData("AB", 1, 2, 3, false)]
    [InlineData("é", 2, 256, 1024, false)]
    public async Task LimitsApplyToAcceptedNormalizedTokens(string flags, int count, int bytes, int total, bool success)
    {
        await using var server = new LoopbackInbox();
        server.Flags[1] = flags;
        server.Flags[2] = flags;
        using var client = await server.OpenAsync();
        var limits = new MailDeltaOptions { MaxKeywordsPerMessage = count, MaxKeywordUtf8Bytes = bytes, MaxTotalKeywordUtf8Bytes = total };
        var session = new MailDeltaSession(client.Inbox, Binding, limits);
        if (success) Assert.Equal(2, (await session.PrepareAsync(null)).Current.Count);
        else Assert.Equal(MailDeltaErrorCode.MetadataLimitExceeded, (await Assert.ThrowsAsync<MailDeltaException>(() => session.PrepareAsync(null))).Code);
    }

    [Fact]
    public async Task StricterOptionsRejectPriorBeforeIoAndOptionsAreCopied()
    {
        await using var server = new LoopbackInbox();
        server.Flags[1] = "one two";
        server.Flags[2] = "three";
        using var client = await server.OpenAsync();
        var limits = new MailDeltaOptions { FetchBatchSize = 1 };
        var session = new MailDeltaSession(client.Inbox, Binding, limits);
        limits.MaxTrackedMessages = 1;
        limits.FetchBatchSize = 200;
        var prior = (await session.PrepareAsync(null)).NextCheckpoint;
        Assert.Equal(2, server.Commands.Count(c => c.StartsWith("UID FETCH ")));
        int commands = server.Commands.Count;
        foreach (var options in new[] { limits, new() { MaxKeywordsPerMessage = 1 }, new() { MaxKeywordUtf8Bytes = 4 }, new() { MaxTotalKeywordUtf8Bytes = 10 } })
        {
            var error = await Assert.ThrowsAsync<MailDeltaException>(() => new MailDeltaSession(client.Inbox, Binding, options).PrepareAsync(prior));
            Assert.Equal(options == limits ? MailDeltaErrorCode.CapacityExceeded : MailDeltaErrorCode.MetadataLimitExceeded, error.Code);
            Assert.Equal(MailDeltaPhase.Validation, error.Phase);
        }
        Assert.Equal(commands, server.Commands.Count);
    }

    [Fact]
    public async Task ConstructorValidatesEachInclusiveOptionRange()
    {
        await using var server = new LoopbackInbox();
        using var client = await server.OpenAsync();
        var properties = new (string Name, int Max)[] {
            (nameof(MailDeltaOptions.MaxTrackedMessages), 10000), (nameof(MailDeltaOptions.FetchBatchSize), 500),
            (nameof(MailDeltaOptions.MaxAttempts), 2), (nameof(MailDeltaOptions.MaxKeywordsPerMessage), 64),
            (nameof(MailDeltaOptions.MaxKeywordUtf8Bytes), 256), (nameof(MailDeltaOptions.MaxTotalKeywordUtf8Bytes), 1048576)
        };
        foreach (var (name, max) in properties)
        {
            var property = typeof(MailDeltaOptions).GetProperty(name)!;
            foreach (int value in new[] { 0, 1, max, max + 1 })
            {
                var options = new MailDeltaOptions();
                property.SetValue(options, value);
                if (value == 0 || value > max) Assert.Throws<ArgumentOutOfRangeException>(() => new MailDeltaSession(client.Inbox, Binding, options));
                else _ = new MailDeltaSession(client.Inbox, Binding, options);
            }
        }
        foreach (var time in new[] { TimeSpan.FromTicks(9999), TimeSpan.FromMilliseconds(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5).Add(TimeSpan.FromTicks(1)) })
        {
            var options = new MailDeltaOptions { OperationTimeout = time };
            if (time.TotalMilliseconds is < 1 or > 300000) Assert.Throws<ArgumentOutOfRangeException>(() => new MailDeltaSession(client.Inbox, Binding, options));
            else _ = new MailDeltaSession(client.Inbox, Binding, options);
        }
    }

    [Theory]
    [InlineData(256, 64, true)]
    [InlineData(257, 1, false)]
    [InlineData(1, 65, false)]
    public async Task HardKeywordBoundaries(int length, int count, bool success)
    {
        await using var server = new LoopbackInbox();
        server.Flags[1] = string.Join(" ", Enumerable.Range(0, count)
            .Select(i => i.ToString().PadRight(length, 'X')));
        using var client = await server.OpenAsync();
        var session = new MailDeltaSession(client.Inbox, Binding);
        if (success) Assert.Equal(count, Assert.Single((await session.PrepareAsync(null)).Current).Keywords.Count);
        else Assert.Equal(MailDeltaErrorCode.MetadataLimitExceeded,
            (await Assert.ThrowsAsync<MailDeltaException>(() => session.PrepareAsync(null))).Code);
    }

    [Fact]
    public async Task MissingGenerationFailsBeforeSearching()
    {
        await using var server = new LoopbackInbox();
        server.Override = cmd => Task.FromResult<string[]?>(cmd.StartsWith("EXAMINE ")
            ? ["* 0 EXISTS", "* FLAGS (\\\\Seen)", "{tag} OK [READ-ONLY] selected"] : null);
        using var client = await server.OpenAsync();
        var session = new MailDeltaSession(client.Inbox, Binding);
        Assert.Equal(MailDeltaErrorCode.ProtocolError, (await Assert.ThrowsAsync<MailDeltaException>(() => session.PrepareAsync(null))).Code);
        Assert.DoesNotContain("UID SEARCH ALL", server.Commands);
    }

    [Fact]
    public async Task SplitPartialResponsesCannotCombineFieldsAndOneAttemptIsHonored()
    {
        await using var server = new LoopbackInbox();
        server.Flags[4] = "";
        using var client = await server.OpenAsync();
        var session = new MailDeltaSession(client.Inbox, Binding, new() { MaxAttempts = 1 });
        server.Override = cmd => Task.FromResult<string[]?>(cmd.StartsWith("UID FETCH ")
            ? ["* 1 FETCH (UID 4)", "* 1 FETCH (FLAGS (x))", "{tag} OK fetched"] : null);
        Assert.Equal(MailDeltaErrorCode.IncompleteObservation, (await Assert.ThrowsAsync<MailDeltaException>(() => session.PrepareAsync(null))).Code);
        Assert.Equal(1, server.Commands.Count(c => c.StartsWith("UID FETCH ")));
    }
}
