using System.Text;
using Xunit;

namespace KeelMatrix.MailDelta.Tests;

public sealed class SearchEvidenceTests
{
    [Theory]
    [InlineData("* SEARCH", false)]
    [InlineData("* SEARCH 2 9", false)]
    [InlineData("* esearch uid", false)]
    [InlineData("* esearch (tag \"A00000001\") uid", true)]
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

    [Theory]
    [InlineData("OK")]
    [InlineData("NO")]
    [InlineData("BAD")]
    public void HostTerminalRetiresOnlyItsOwnExchange(string status)
    {
        string host = "* SEARCH 2 9\r\nA0001 " + status + " completed {8}\r\n";
        const string suffix = "* SEARCH 2\r\nA0000 OK delayed\r\n";
        for (int width = 1; width <= host.Length + suffix.Length; width++)
        {
            using var observer = new SearchObserver();
            Deliver("A0001 UID SEARCH ALL\r\n", width, observer.LogClient);
            Deliver(host, width, observer.LogServer);
            Assert.True(Poll(observer, "A0002", width));
            Deliver("A0003 UID SEARCH ALL\r\n", width, observer.LogClient);
            Deliver(host.Replace("A0001", "A0003") + suffix, width, observer.LogServer);
            Assert.False(Poll(observer, "A0004", width));
            Assert.True(Poll(observer, "A0005", width));
        }
    }

    [Fact]
    public void ReplyMustStartAfterTheWholeCommandAndEndBeforeItsOwnTerminal()
    {
        using var observer = new SearchObserver();
        var early = observer.Begin();
        Deliver("A0001 UID SEARCH ALL\r", 2, observer.LogClient);
        Deliver("* SE", 1, observer.LogServer);
        Deliver("\n", 1, observer.LogClient);
        Deliver("ARCH 2\r\n* SEARCH 9\r\nA0001 OK\r\n", 3, observer.LogServer);
        Assert.False(early.Accepted);
        observer.End();
        Assert.True(Poll(observer, "A0002", 5));

        var complete = observer.Begin();
        Deliver("A0003 UID SEARCH ALL\r\n", 2, observer.LogClient);
        Deliver("* SEARCH 2\r\nA0002 OK\r\n", 4, observer.LogServer);
        Assert.False(complete.Accepted);
        Deliver("A0003 OK\r\n* SEARCH 9\r\n", 100, observer.LogServer);
        Assert.True(complete.Accepted);
        observer.End();
        Assert.False(Poll(observer, "A0004", 1));
        Assert.True(Poll(observer, "A0005", 1));
    }

    [Fact]
    public void LiteralAndStatusTextCannotRetireHostMembership()
    {
        const string payload = "X\r\nA0001 OK\r\n* SEARCH 7\r\n";
        string reply = "* SEARCH 2\r\n* OK A0001 OK {not-a-literal}\r\n* LIST () \"/\" \"A0001 OK\"\r\n" +
            $"* 1 FETCH (BODY[] {{{payload.Length}}}\r\n{payload})\r\n";
        for (int width = 1; width <= reply.Length; width++)
        {
            using var observer = new SearchObserver();
            Deliver("A0001 UID SEARCH ALL\r\n", width, observer.LogClient);
            Deliver(reply, width, observer.LogServer);
            Assert.False(Poll(observer, "A0002", width));
            Assert.True(Poll(observer, "A0003", width));
        }
    }

    [Fact]
    public void AbandoningBeforeSendCannotConsumeBufferedMembership()
    {
        using var observer = new SearchObserver();
        Deliver("A0001 UID SEARCH ALL\r\n", 8, observer.LogClient);
        Deliver("* SEARCH 2\r\nA0001 OK\r\n* SEARCH 9\r\n", 100, observer.LogServer);
        observer.Begin();
        observer.End();
        Assert.False(Poll(observer, "A0002", 8));
        Assert.True(Poll(observer, "A0003", 8));
    }

    [Fact]
    public void LostFramingAfterCompletionAffectsLaterPollsUntilReconnect()
    {
        using var observer = new SearchObserver();
        var first = observer.Begin();
        Deliver("A0001 UID SEARCH ALL\r\n", 9, observer.LogClient);
        Deliver("* SEARCH\r\nA0001 OK\r\n* LIST () {bad\r\n", 100, observer.LogServer);
        Assert.True(first.Accepted);
        observer.End();
        Assert.False(Poll(observer, "A0002", 9));
        Assert.False(Poll(observer, "A0003", 9));
        observer.LogConnect(new Uri("imap://localhost"));
        Assert.True(Poll(observer, "B0001", 9));
    }

    private static bool Poll(SearchObserver observer, string tag, int width)
    {
        var evidence = observer.Begin();
        Deliver(tag + " UID SEARCH ALL\r\n", width, observer.LogClient);
        Deliver("* SEARCH 2 9\r\n" + tag + " OK complete\r\n", width, observer.LogServer);
        observer.End();
        return evidence.Accepted;
    }

    private static void Deliver(string text, int width, Action<byte[], int, int> callback)
    {
        var bytes = Encoding.ASCII.GetBytes("padding" + text + "padding");
        for (int offset = 0; offset < text.Length; offset += width)
            callback(bytes, 7 + offset, Math.Min(width, text.Length - offset));
    }
}
