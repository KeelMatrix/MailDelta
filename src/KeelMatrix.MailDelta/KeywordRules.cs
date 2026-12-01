namespace KeelMatrix.MailDelta;

internal static class KeywordRules
{
    internal static IReadOnlyList<string> Normalize(IEnumerable<string>? tokens, MailDeltaOptions limits,
        MailDeltaPhase phase, bool rejectDuplicates)
    {
        var unique = new SortedSet<string>(StringComparer.Ordinal);
        if (tokens != null)
        {
            foreach (var token in tokens)
            {
                if (string.IsNullOrEmpty(token) || token.Length > limits.MaxKeywordUtf8Bytes ||
                    token.Any(c => c < '!' || c > '~')) throw Invalid(phase);
                string normalized = token.ToUpperInvariant();
                if (normalized is @"\SEEN" or @"\ANSWERED" or @"\FLAGGED" or @"\DELETED" or @"\DRAFT" or @"\RECENT" or @"\*")
                    throw Invalid(phase);
                if (!unique.Add(normalized) && rejectDuplicates) throw Invalid(phase);
                if (unique.Count > limits.MaxKeywordsPerMessage) throw Invalid(phase);
            }
        }
        return new Snapshot<string>(unique);
    }

    internal static void Count(MailMessageState message, MailDeltaOptions limits, MailDeltaPhase phase, ref int total)
    {
        if (message.Keywords.Count > limits.MaxKeywordsPerMessage) throw Invalid(phase);
        foreach (string keyword in message.Keywords)
        {
            total += keyword.Length;
            if (keyword.Length > limits.MaxKeywordUtf8Bytes || total > limits.MaxTotalKeywordUtf8Bytes)
                throw Invalid(phase);
        }
    }

    private static MailDeltaException Invalid(MailDeltaPhase phase) => new(
        phase == MailDeltaPhase.Codec ? MailDeltaErrorCode.InvalidCheckpoint : MailDeltaErrorCode.MetadataLimitExceeded, phase);
}
