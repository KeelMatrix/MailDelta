using System.Runtime.CompilerServices;
using MailKit;
using MailKit.Net.Imap;

namespace KeelMatrix.MailDelta;

internal sealed class ObservedImapClient : ImapClient
{
    private static readonly ConditionalWeakTable<IMailFolder, SearchObserver> Folders = new();

    internal ObservedImapClient() : base(new SearchObserver())
    {
        Disconnected += (_, _) => ((SearchObserver)ProtocolLogger).Reset();
    }

    protected override ImapFolder CreateImapFolder(ImapFolderConstructorArgs args)
    {
        var folder = base.CreateImapFolder(args);
        Folders.Add(folder, (SearchObserver)ProtocolLogger);
        return folder;
    }

    internal static SearchObserver ForFolder(IMailFolder folder) =>
        Folders.TryGetValue(folder, out var observer) ? observer :
            throw new ArgumentException("Select a folder on a client created by MailDeltaSession.CreateImapClient().", nameof(folder));
}

// MailKit calls this synchronously on the exclusively held connection. Only an armed
// UID search reads client bytes. No callback writes or retains its input buffer.
internal sealed class SearchObserver : IProtocolLogger
{
    private readonly ImapResponseReader reader = new();

    public IAuthenticationSecretDetector? AuthenticationSecretDetector { get; set; }

    internal SearchEvidence Begin() => reader.Begin();
    internal void End() => reader.End();
    internal void Reset() => reader.Reset();

    public void LogConnect(Uri uri) => Reset();
    public void Dispose() => Reset();
    public void LogClient(byte[] buffer, int offset, int count) => reader.Write(buffer.AsSpan(offset, count));
    public void LogServer(byte[] buffer, int offset, int count) => reader.Read(buffer.AsSpan(offset, count));
}
