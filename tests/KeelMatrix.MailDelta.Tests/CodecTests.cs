using System.Text;
using Xunit;

namespace KeelMatrix.MailDelta.Tests;

public sealed class CodecTests
{
    private const string Json = """{"schema":1,"mailbox":{"account":"a","folder":"INBOX"},"uidValidity":7,"revision":"11111111-1111-4111-8111-111111111111","messages":[{"uid":2,"flags":1,"keywords":["FLAG"]}]}""";
    private static MailCheckpoint Read(string json) => MailCheckpointCodec.Decode(Encoding.UTF8.GetBytes(json));

    [Fact]
    public void CanonicalizesWhitespaceOrderAndCaseAndOwnsItsData()
    {
        var bytes = Encoding.UTF8.GetBytes("""  {"messages":[{"keywords":["flag"],"flags":1,"uid":2}],"revision":"11111111-1111-4111-8111-111111111111","uidValidity":7,"mailbox":{"folder":"iNbOx","account":"a"},"schema":1}  """);
        var value = MailCheckpointCodec.Decode(bytes);
        Array.Clear(bytes);
        Assert.Equal(Json, Encoding.UTF8.GetString(MailCheckpointCodec.Encode(value)));
        var uidList = (IList<MailMessageState>)value.Messages;
        Assert.Throws<NotSupportedException>(() => uidList.Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<string>)value.Messages[0].Keywords)[0] = "MUTATE");
        Assert.Equal(Json, Encoding.UTF8.GetString(MailCheckpointCodec.Encode(value)));
        var shuffled = Read(Json.Replace("\"uid\":2", "\"uid\":4294967295").Replace("{\"uid\":4294967295",
            "{\"uid\":4294967295,\"flags\":0,\"keywords\":[]},{\"uid\":1"));
        Assert.Equal(new uint[] { 1, uint.MaxValue }, shuffled.Messages.Select(m => m.Uid));
    }

    [Theory]
    [InlineData("\"schema\":1", "\"schema\":1,\"schema\":1")]
    [InlineData("\"account\":\"a\"", "\"account\":\"a\",\"\\u0061ccount\":\"a\"")]
    [InlineData("\"flags\":1", "\"flags\":1,\"flags\":1")]
    [InlineData("\"folder\"", "\"different\"")]
    [InlineData("\"messages\"", "\"unknown\"")]
    [InlineData("\"schema\":1,", "")]
    [InlineData("\"uid\":2,", "")]
    [InlineData("\"flags\":1", "\"flags\":32")]
    [InlineData("\"flags\":1", "\"flags\":-1")]
    [InlineData("\"flags\":1", "\"flags\":1e0")]
    [InlineData("\"uid\":2", "\"uid\":2.0")]
    [InlineData("\"uid\":2", "\"uid\":4294967296")]
    [InlineData("\"uid\":2", "\"uid\":0")]
    [InlineData("\"uidValidity\":7", "\"uidValidity\":0")]
    [InlineData("\"keywords\":[\"FLAG\"]", "\"keywords\":null")]
    [InlineData("\"FLAG\"", "\"flag\",\"FLAG\"")]
    [InlineData("\"FLAG\"", "\"white space\"")]
    [InlineData("\"FLAG\"", "\"\\u0000\"")]
    [InlineData("\"FLAG\"", "\"é\"")]
    [InlineData("\"FLAG\"", "null")]
    [InlineData("\"FLAG\"", "\"\"")]
    [InlineData("\"a\"", "\"a\\u0001\"")]
    [InlineData("\"a\"", "\"\\uD800\"")]
    [InlineData("\"INBOX\"", "\"x\\u0000y\"")]
    [InlineData("\"INBOX\"", "null")]
    [InlineData("11111111-1111-4111-8111-111111111111", "00000000-0000-0000-0000-000000000000")]
    [InlineData("11111111-1111-4111-8111-111111111111", "invalid-secret-value")]
    [InlineData("\"messages\":[", "\"messages\":[{\"uid\":2,\"flags\":0,\"keywords\":[]},")]
    [InlineData("\"schema\":1", "/*comment*/\"schema\":1")]
    [InlineData("\"FLAG\"]", "\"FLAG\",]")]
    [InlineData("\"FLAG\"", "[[[[[[[0]]]]]]]")]
    public void RejectsInvalidShapeOrValue(string original, string replacement)
    {
        AssertInvalid(Encoding.UTF8.GetBytes(Json.Replace(original, replacement)));
    }

    [Fact]
    public void HandlesFixedCapsAndEncodingBeforePublishingAValue()
    {
        var normal = Encoding.UTF8.GetBytes(Json);
        AssertInvalid(new byte[] { 0xef, 0xbb, 0xbf }.Concat(normal).ToArray());
        normal[Array.IndexOf(normal, (byte)'a')] = 0xff;
        AssertInvalid(normal);
        AssertInvalid([]);
        byte[] padded = new byte[16_777_216];
        Array.Fill(padded, (byte)' ');
        Encoding.UTF8.GetBytes(Json).CopyTo(padded, 0);
        Assert.Single(MailCheckpointCodec.Decode(padded).Messages);
        Array.Resize(ref padded, padded.Length + 1);
        AssertInvalid(padded);
        Assert.Throws<ArgumentNullException>(() => MailCheckpointCodec.Decode(null!));
        Assert.Throws<ArgumentNullException>(() => MailCheckpointCodec.Encode(null!));
        Assert.Equal(MailDeltaErrorCode.UnsupportedCheckpointVersion, Assert.Throws<MailDeltaException>(() => Read("{\"schema\":2}")).Code);
    }

    [Fact]
    public void ValidatesUnicodeByteLengthsAndExactInboxIdentity()
    {
        Assert.Equal("InBox/Sub", new MailboxBinding(new string('é', 128), "InBox/Sub").FolderName);
        Assert.Equal("INBOX", new MailboxBinding("a", "inBox").FolderName);
        Assert.Equal(512, new MailboxBinding("a", new string('é', 512)).FolderName.Length);
        Assert.Throws<ArgumentException>(() => new MailboxBinding(new string('é', 129), "INBOX"));
        Assert.Throws<ArgumentException>(() => new MailboxBinding("a", new string('é', 513)));
        Assert.Throws<ArgumentException>(() => new MailboxBinding("a\u0085b", "folder"));
        Assert.Throws<ArgumentException>(() => new MailboxBinding("a", "\ud800"));
        Assert.Throws<ArgumentException>(() => new MailboxBinding("", "INBOX"));
        Assert.Throws<ArgumentException>(() => new MailboxBinding("a", ""));
        Assert.Throws<ArgumentNullException>(() => new MailboxBinding(null!, "INBOX"));
    }

    private static void AssertInvalid(byte[] bytes)
    {
        var error = Assert.Throws<MailDeltaException>(() => MailCheckpointCodec.Decode(bytes));
        Assert.Equal(MailDeltaErrorCode.InvalidCheckpoint, error.Code);
        Assert.Equal(MailDeltaPhase.Codec, error.Phase);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain("secret", error.Message);
    }
}
