namespace KeelMatrix.MailDelta;

// MailKit generates a letter followed by a decimal counter. Retain only that tag.
// Match the complete command, including CRLF, across arbitrary callback boundaries.
internal sealed class SearchEvidence
{
    private const string BasicCommand = " UID SEARCH ALL\r\n";
    private const string ExtendedCommand = " UID SEARCH RETURN (ALL) ALL\r\n";
    private readonly char[] tag = new char[16];
    private int tagLength;
    private int commandOffset;
    private bool basic = true;
    private bool extended = true;

    internal string? Tag { get; private set; }
    internal bool Extended => extended && Sent;
    internal bool Sent { get; private set; }
    internal bool SawResult { get; set; }
    internal bool Completed { get; set; }
    internal bool Invalid { get; set; }
    internal bool Accepted => Sent && SawResult && Completed && !Invalid;

    internal void ReadCommand(ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes)
        {
            if (!basic && !extended) return;
            if (Tag == null)
            {
                if (b != ' ')
                {
                    if (tagLength == tag.Length || (tagLength == 0 ? b is < (byte)'A' or > (byte)'Z' : b is < (byte)'0' or > (byte)'9'))
                    {
                        Invalid = true;
                        basic = extended = false;
                        return;
                    }
                    tag[tagLength++] = (char)b;
                    continue;
                }
                if (tagLength < 2)
                {
                    Invalid = true;
                    basic = extended = false;
                    return;
                }
                Tag = new string(tag, 0, tagLength);
            }

            basic &= commandOffset < BasicCommand.Length && b == BasicCommand[commandOffset];
            extended &= commandOffset < ExtendedCommand.Length && b == ExtendedCommand[commandOffset];
            commandOffset++;
            Sent = basic && commandOffset == BasicCommand.Length || extended && commandOffset == ExtendedCommand.Length;
            Invalid |= !basic && !extended;
        }
    }
}
