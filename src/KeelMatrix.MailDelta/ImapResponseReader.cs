namespace KeelMatrix.MailDelta;

// Follows logical response boundaries even between searches. A socket read can end
// inside an unsolicited FETCH literal or include bytes beyond a tagged completion.
// Only protocol words, length counters and equality with the active tag survive a read.
internal sealed class ImapResponseReader
{
    private enum Part
    {
        Start, Untagged, Tagged, HostTag, StatusText, Completion, HostCompletion, Ignore, BasicIds, ExtendedStart,
        CorrelatorName, CorrelatorTag, CorrelatorClose, UidMarker, ExtendedItems, UidSet, End, Invalid
    }

    private enum Lex { Normal, Quoted, Escape, LiteralSize, LiteralEnd, LiteralCr, LiteralLf, LiteralBytes }
    private enum Word { Star, Ok, No, Bad, Bye, Preauth, Search, Esearch, Tag, Uid, All, CommandTag, MailKitTag, Number, Set, Open, Close, Other }
    private static readonly (string Text, Word Kind)[] Words =
    [
        ("*", Word.Star), ("OK", Word.Ok), ("NO", Word.No), ("BAD", Word.Bad), ("BYE", Word.Bye),
        ("PREAUTH", Word.Preauth), ("SEARCH", Word.Search), ("ESEARCH", Word.Esearch),
        ("TAG", Word.Tag), ("UID", Word.Uid), ("ALL", Word.All)
    ];

    private SearchEvidence? current;
    private Part part;
    private Lex lex;
    private bool poisoned;
    private bool cr;
    private bool started;
    private bool resultLine;
    private bool unclaimedResult;
    private bool hostCommandPending;
    private long remaining;
    private bool hasSize;

    // Streaming exact comparisons. The matcher drops every byte, including unknown words.
    private int length;
    private int candidates;
    private bool sameTag;
    private bool mailKitTag;
    private bool numeric;
    private bool sequenceSet;

    internal void Write(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return;
        if (current == null)
        {
            // A host write opens one ordinary exchange. Never inspect its contents.
            hostCommandPending = true;
            return;
        }
        current.ReadCommand(bytes);
        if (current.Sent && started) current.Invalid = true;
    }

    internal SearchEvidence Begin()
    {
        current = new SearchEvidence { Invalid = poisoned || started || unclaimedResult };
        hostCommandPending = false;
        return current;
    }

    internal void End()
    {
        if (current is { Sent: true, Completed: false }) unclaimedResult = true;
        current = null;
    }

    internal void Reset()
    {
        if (current != null) current.Invalid = true;
        current = null;
        poisoned = unclaimedResult = hostCommandPending = false;
        NextLine();
    }

    private void NextLine()
    {
        part = Part.Start;
        lex = Lex.Normal;
        length = 0;
        remaining = 0;
        cr = started = resultLine = false;
    }

    internal void Read(ReadOnlySpan<byte> bytes)
    {
        for (int i = 0; i < bytes.Length && !poisoned; i++)
        {
            byte b = bytes[i];
            started = true;
            if (lex == Lex.LiteralBytes)
            {
                int skip = (int)Math.Min(remaining, bytes.Length - i);
                remaining -= skip;
                i += skip - 1;
                if (remaining == 0) lex = Lex.Normal;
                continue;
            }
            if (lex is Lex.LiteralSize or Lex.LiteralEnd or Lex.LiteralCr or Lex.LiteralLf)
            {
                ReadLiteralSize(b);
                continue;
            }
            if (cr)
            {
                if (b != '\n') { LoseFraming(); continue; }
                if (part == Part.Completion && current != null)
                {
                    current.Completed = true;
                    unclaimedResult = false;
                }
                if (part == Part.HostCompletion) hostCommandPending = unclaimedResult = false;
                if (resultLine && current is { Sent: true, Completed: false })
                {
                    current.Invalid |= current.SawResult || part is not (Part.BasicIds or Part.ExtendedItems or Part.End);
                    current.SawResult = true;
                }
                NextLine();
                continue;
            }
            if (b == '\n') { LoseFraming(); continue; }
            if (lex is Lex.Quoted or Lex.Escape)
            {
                if (b == '\r') { LoseFraming(); continue; }
                if (lex == Lex.Escape) { Append(b); lex = Lex.Quoted; }
                else if (b == '\\') lex = Lex.Escape;
                else if (b == '"')
                {
                    Accept(Finish() == Word.CommandTag ? Word.CommandTag : Word.Other);
                    lex = Lex.Normal;
                }
                else Append(b);
                continue;
            }
            if (b == '\r')
            {
                FlushAtom();
                cr = true;
                continue;
            }
            // A greeting, continuation or status has free text. Quotes and braces
            // there have no framing meaning.
            if (part is Part.StatusText or Part.Completion or Part.HostCompletion) continue;
            switch (b)
            {
                case (byte)' ':
                case (byte)'\t':
                    FlushAtom();
                    break;
                case (byte)'(':
                case (byte)')':
                    FlushAtom();
                    Accept(b == '(' ? Word.Open : Word.Close);
                    break;
                case (byte)'"':
                    FlushAtom();
                    lex = Lex.Quoted;
                    break;
                case (byte)'{':
                    FlushAtom();
                    Accept(Word.Other);
                    remaining = 0;
                    hasSize = false;
                    lex = Lex.LiteralSize;
                    break;
                default:
                    Append(b);
                    break;
            }
        }
    }

    private void ReadLiteralSize(byte b)
    {
        if (lex == Lex.LiteralSize && b is >= (byte)'0' and <= (byte)'9')
        {
            int digit = b - '0';
            if (remaining > (long.MaxValue - digit) / 10) { LoseFraming(); return; }
            remaining = remaining * 10 + digit;
            hasSize = true;
        }
        else if (lex == Lex.LiteralSize && hasSize && b == '+') lex = Lex.LiteralEnd;
        else if (lex is Lex.LiteralSize or Lex.LiteralEnd && hasSize && b == '}') lex = Lex.LiteralCr;
        else if (lex == Lex.LiteralCr && b == '\r') lex = Lex.LiteralLf;
        else if (lex == Lex.LiteralLf && b == '\n') lex = remaining == 0 ? Lex.Normal : Lex.LiteralBytes;
        else LoseFraming();
    }

    private void LoseFraming()
    {
        poisoned = true;
        if (current is { Completed: false }) current.Invalid = true;
    }

    private void Append(byte b)
    {
        var tag = current?.Tag;
        if (length == 0)
        {
            candidates = part is Part.Ignore or Part.BasicIds or Part.UidSet ? 0 : (1 << Words.Length) - 1;
            sameTag = tag != null && part is Part.Start or Part.CorrelatorTag;
            mailKitTag = hostCommandPending && part == Part.Start;
            numeric = sequenceSet = true;
        }
        sameTag &= tag != null && length < tag.Length && b == tag[length];
        bool digit = b is >= (byte)'0' and <= (byte)'9';
        mailKitTag &= length == 0 ? b is >= (byte)'A' and <= (byte)'Z' : digit;
        numeric &= digit;
        sequenceSet &= digit || b is (byte)':' or (byte)',';
        if (candidates != 0)
        {
            int upper = b is >= (byte)'a' and <= (byte)'z' ? b - 32 : b;
            for (int i = 0; i < Words.Length; i++)
                if (length >= Words[i].Text.Length || upper != Words[i].Text[length]) candidates &= ~(1 << i);
        }
        if (length < int.MaxValue) length++;
    }

    private Word Finish()
    {
        int size = length;
        length = 0;
        if (size == 0) return Word.Other;
        if (sameTag && current?.Tag?.Length == size) return Word.CommandTag;
        if (mailKitTag && size >= 2) return Word.MailKitTag;
        if (candidates != 0)
            for (int i = 0; i < Words.Length; i++)
                if ((candidates & (1 << i)) != 0 && size == Words[i].Text.Length) return Words[i].Kind;
        return numeric ? Word.Number : sequenceSet ? Word.Set : Word.Other;
    }

    private void FlushAtom()
    {
        if (length > 0) Accept(Finish());
    }

    private void Accept(Word word)
    {
        switch (part)
        {
            case Part.Start:
                part = word switch { Word.Star => Part.Untagged, Word.CommandTag => Part.Tagged, Word.MailKitTag => Part.HostTag, _ => Part.StatusText };
                break;
            case Part.HostTag:
                part = word is Word.Ok or Word.No or Word.Bad ? Part.HostCompletion : Part.StatusText;
                break;
            case Part.Tagged:
                if (current is { Sent: true, Completed: false } && word is Word.Ok or Word.No or Word.Bad)
                {
                    current.Invalid |= word != Word.Ok;
                    part = Part.Completion;
                }
                else part = Part.StatusText;
                break;
            case Part.Untagged:
                if (word is Word.Search or Word.Esearch)
                {
                    resultLine = true;
                    if (current is not { Sent: true, Completed: false })
                    {
                        unclaimedResult = true;
                        if (current is { Completed: false }) current.Invalid = true;
                        part = Part.Ignore;
                        break;
                    }
                    part = (word, current.Extended) switch
                    {
                        (Word.Search, false) => Part.BasicIds,
                        (Word.Esearch, true) => Part.ExtendedStart,
                        _ => Part.Invalid
                    };
                }
                else part = word is Word.Ok or Word.No or Word.Bad or Word.Bye or Word.Preauth ? Part.StatusText : Part.Ignore;
                break;
            case Part.BasicIds:
                if (word != Word.Number) part = Part.Invalid;
                break;
            case Part.ExtendedStart:
                part = word == Word.Open ? Part.CorrelatorName : Part.Invalid;
                break;
            case Part.CorrelatorName: part = word == Word.Tag ? Part.CorrelatorTag : Part.Invalid; break;
            case Part.CorrelatorTag: part = word == Word.CommandTag ? Part.CorrelatorClose : Part.Invalid; break;
            case Part.CorrelatorClose: part = word == Word.Close ? Part.UidMarker : Part.Invalid; break;
            case Part.UidMarker: part = word == Word.Uid ? Part.ExtendedItems : Part.Invalid; break;
            case Part.ExtendedItems: part = word == Word.All ? Part.UidSet : Part.Invalid; break;
            case Part.UidSet: part = word is Word.Set or Word.Number ? Part.End : Part.Invalid; break;
            case Part.End: part = Part.Invalid; break;
        }
    }
}
