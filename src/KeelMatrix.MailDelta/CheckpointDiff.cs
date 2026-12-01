namespace KeelMatrix.MailDelta;

internal static class CheckpointDiff
{
    internal static MailDeltaBatch Prepare(MailCheckpoint? previous, MailboxBinding binding, uint generation,
        IReadOnlyList<MailMessageState> current)
    {
        var added = new List<MailMessageState>();
        var removed = new List<uint>();
        var changes = new List<MailFlagChange>();
        MailDeltaKind kind;
        if (previous == null) kind = MailDeltaKind.Initial;
        else if (previous.UidValidity != generation) kind = MailDeltaKind.Reset;
        else
        {
            int prior = 0;
            foreach (var message in current)
            {
                while (prior < previous.Messages.Count && previous.Messages[prior].Uid < message.Uid)
                    removed.Add(previous.Messages[prior++].Uid);
                if (prior == previous.Messages.Count || previous.Messages[prior].Uid != message.Uid)
                    added.Add(message);
                else
                {
                    var before = previous.Messages[prior++];
                    if (before.Flags != message.Flags || !before.Keywords.SequenceEqual(message.Keywords, StringComparer.Ordinal))
                        changes.Add(new MailFlagChange(before, message));
                }
            }
            while (prior < previous.Messages.Count) removed.Add(previous.Messages[prior++].Uid);
            kind = added.Count + removed.Count + changes.Count == 0 ? MailDeltaKind.Unchanged : MailDeltaKind.Delta;
        }

        var next = kind == MailDeltaKind.Unchanged ? previous! : new MailCheckpoint(binding, generation, Guid.NewGuid(), current);
        return new MailDeltaBatch(kind, previous?.Revision, next,
            kind is MailDeltaKind.Initial or MailDeltaKind.Reset ? current : Array.Empty<MailMessageState>(),
            new Snapshot<MailMessageState>(added), new Snapshot<MailFlagChange>(changes), new Snapshot<uint>(removed));
    }
}
