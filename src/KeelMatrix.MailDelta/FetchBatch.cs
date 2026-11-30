using MailKit;

namespace KeelMatrix.MailDelta;

internal static class FetchBatch
{
    private const MessageSummaryItems Required = MessageSummaryItems.UniqueId | MessageSummaryItems.Flags;

    // MailKit 5.0 reuses one mutable summary for repeated responses at the same
    // sequence index. Its parser appends keywords to that object's existing set.
    // Capture each command-local response and give the parser fresh fields for
    // the next one. Otherwise split UID/FLAGS or removed keywords look complete.
    internal static async Task<Dictionary<uint, IMessageSummary>> ReadAsync(
        IMailFolder folder, IList<UniqueId> batch, CancellationToken token)
    {
        var requested = new HashSet<uint>(batch.Select(id => id.Id));
        var complete = new Dictionary<uint, IMessageSummary>();
        var observed = new Dictionary<MessageSummary, MessageSummary>();

        void OnFetched(object? sender, MessageSummaryFetchedEventArgs args)
        {
            if (args.Message is not MessageSummary raw) return;
            var received = new MessageSummary(raw.Index)
            {
                UniqueId = raw.UniqueId,
                Flags = raw.Flags,
                Keywords = raw.Keywords
            };
            if ((raw.Fields & Required) == Required && received.Flags.HasValue && requested.Contains(received.UniqueId.Id))
                complete[received.UniqueId.Id] = received;
            observed[raw] = received;
            raw.UniqueId = UniqueId.Invalid;
            raw.Flags = null;
            raw.Keywords = null!;
        }

        folder.MessageSummaryFetched += OnFetched;
        try
        {
            var summaries = await folder.FetchAsync(batch, new FetchRequest(Required), token).ConfigureAwait(false);
            foreach (var summary in summaries)
            {
                if (summary is MessageSummary raw && observed.ContainsKey(raw)) continue;
                if ((summary.Fields & Required) == Required && summary.Flags.HasValue && requested.Contains(summary.UniqueId.Id))
                    complete[summary.UniqueId.Id] = summary;
            }
            return complete;
        }
        finally
        {
            folder.MessageSummaryFetched -= OnFetched;
            foreach (var pair in observed)
            {
                pair.Key.UniqueId = pair.Value.UniqueId;
                pair.Key.Flags = pair.Value.Flags;
                pair.Key.Keywords = pair.Value.Keywords;
            }
        }
    }
}
