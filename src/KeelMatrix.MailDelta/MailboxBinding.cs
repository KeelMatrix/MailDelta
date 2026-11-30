using System.Text;

namespace KeelMatrix.MailDelta;

/// <summary>Identifies one account and one selected folder across process restarts.</summary>
public sealed class MailboxBinding
{
    internal static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>Creates a binding from a unique opaque account key and the folder's full name.</summary>
    public MailboxBinding(string accountKey, string folderName)
    {
        Validate(accountKey, nameof(accountKey), 256, char.IsControl);
        Validate(folderName, nameof(folderName), 1024, c => c == '\0');
        AccountKey = accountKey;
        FolderName = CanonicalFolder(folderName);
    }

    /// <summary>Gets the caller-assigned account key.</summary>
    public string AccountKey { get; }

    /// <summary>Gets the ordinal folder name with the special INBOX name canonicalized.</summary>
    public string FolderName { get; }

    internal static string CanonicalFolder(string value) =>
        value.Length == 5 && value.All(c => c < 128) && value.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? "INBOX" : value;

    internal bool Matches(MailboxBinding other) => AccountKey == other.AccountKey && FolderName == other.FolderName;

    private static void Validate(string value, string parameter, int maxBytes, Func<char, bool> forbidden)
    {
        if (value is null) throw new ArgumentNullException(parameter);
        try
        {
            if (value.Length > 0 && value.Length <= maxBytes && !value.Any(forbidden) && Utf8.GetByteCount(value) <= maxBytes)
                return;
        }
        catch (EncoderFallbackException) { }
        throw new ArgumentException("Invalid mailbox binding field.", parameter);
    }
}
