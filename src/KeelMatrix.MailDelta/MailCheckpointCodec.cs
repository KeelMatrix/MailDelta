using System.Text.Json;

namespace KeelMatrix.MailDelta;

/// <summary>Encodes and validates schema v1 checkpoints in memory. Protect the resulting bytes in storage.</summary>
public static class MailCheckpointCodec
{
    internal const int MaxBytes = 16_777_216;
    private static readonly MailDeltaOptions Limits = new();

    /// <summary>Returns canonical UTF-8 JSON for a checkpoint, with no BOM or indentation.</summary>
    public static byte[] Encode(MailCheckpoint checkpoint)
    {
        if (checkpoint is null) throw new ArgumentNullException(nameof(checkpoint));
        using var bytes = new MemoryStream();
        using (var writer = new Utf8JsonWriter(bytes))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schema", 1);
            writer.WriteStartObject("mailbox");
            writer.WriteString("account", checkpoint.Binding.AccountKey);
            writer.WriteString("folder", checkpoint.Binding.FolderName);
            writer.WriteEndObject();
            writer.WriteNumber("uidValidity", checkpoint.UidValidity);
            writer.WriteString("revision", checkpoint.Revision);
            writer.WriteStartArray("messages");
            foreach (var message in checkpoint.Messages)
            {
                writer.WriteStartObject();
                writer.WriteNumber("uid", message.Uid);
                writer.WriteNumber("flags", (int)message.Flags);
                writer.WriteStartArray("keywords");
                foreach (string token in message.Keywords) writer.WriteStringValue(token);
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return bytes.ToArray();
    }

    /// <summary>Reads a bounded schema v1 checkpoint with a nonzero hyphenated hexadecimal revision. Reserved flag names in keywords are invalid.</summary>
    public static MailCheckpoint Decode(byte[] utf8Json)
    {
        if (utf8Json is null) throw new ArgumentNullException(nameof(utf8Json));
        if (utf8Json.Length > MaxBytes) throw Invalid();
        try
        {
            MailboxBinding.Utf8.GetCharCount(utf8Json);
            using var document = JsonDocument.Parse(utf8Json, new JsonDocumentOptions { MaxDepth = 6 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw Invalid();
            uint? schema = null;
            foreach (var field in root.EnumerateObject())
            {
                if (!field.NameEquals("schema")) continue;
                if (schema.HasValue || !field.Value.TryGetUInt32(out var version)) throw Invalid();
                schema = version;
            }
            if (!schema.HasValue) throw Invalid();
            if (schema != 1) throw new MailDeltaException(MailDeltaErrorCode.UnsupportedCheckpointVersion, MailDeltaPhase.Codec);
            Fields(root, "schema", "mailbox", "uidValidity", "revision", "messages");
            var mailbox = root.GetProperty("mailbox");
            Fields(mailbox, "account", "folder");
            var binding = new MailboxBinding(String(mailbox.GetProperty("account")), String(mailbox.GetProperty("folder")));
            uint generation = Nonzero(root.GetProperty("uidValidity"));
            string revisionText = String(root.GetProperty("revision"));
            if (revisionText.Length != 36 || !Guid.TryParseExact(revisionText, "D", out var revision) || revision == Guid.Empty ||
                !string.Equals(revisionText, revision.ToString("D"), StringComparison.OrdinalIgnoreCase))
                throw Invalid();

            var array = root.GetProperty("messages");
            if (array.GetArrayLength() > Limits.MaxTrackedMessages) throw Invalid();
            var messages = new SortedDictionary<uint, MailMessageState>();
            int total = 0;
            foreach (var item in array.EnumerateArray())
            {
                Fields(item, "uid", "flags", "keywords");
                uint uid = Nonzero(item.GetProperty("uid"));
                if (!item.GetProperty("flags").TryGetUInt32(out var flags) || flags > 31 || messages.ContainsKey(uid)) throw Invalid();
                var keywords = KeywordRules.Normalize(item.GetProperty("keywords").EnumerateArray().Select(String),
                    Limits, MailDeltaPhase.Codec, rejectDuplicates: true);
                var message = new MailMessageState(uid, (MailFlags)flags, keywords);
                KeywordRules.Count(message, Limits, MailDeltaPhase.Codec, ref total);
                messages.Add(uid, message);
            }
            return new MailCheckpoint(binding, generation, revision, new Snapshot<MailMessageState>(messages.Values));
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException or FormatException)
        {
            throw Invalid();
        }
    }

    private static string String(JsonElement value) => value.GetString() ?? throw Invalid();
    private static uint Nonzero(JsonElement value) => value.TryGetUInt32(out uint n) && n != 0 ? n : throw Invalid();

    // Counting occurrences also detects duplicate and escaped-equivalent property names.
    private static void Fields(JsonElement obj, params string[] names)
    {
        int seen = 0;
        foreach (var property in obj.EnumerateObject())
        {
            int index = Array.IndexOf(names, property.Name);
            if (index < 0 || (seen & (1 << index)) != 0) throw Invalid();
            seen |= 1 << index;
        }
        if (seen != (1 << names.Length) - 1) throw Invalid();
    }

    private static MailDeltaException Invalid() => new(MailDeltaErrorCode.InvalidCheckpoint, MailDeltaPhase.Codec);
}
