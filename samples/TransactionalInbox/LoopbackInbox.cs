using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using KeelMatrix.MailDelta;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;

namespace TransactionalInbox;

// Synthetic PREAUTH server for the sample and tests. It binds only to loopback.
internal sealed class LoopbackInbox : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stopping = new();
    private readonly Task acceptLoop;
    internal uint Generation { get; set; } = 7;
    internal SortedDictionary<uint, string> Flags { get; } = new();
    internal bool ExtendedSearch { get; init; }
    private string Capabilities => ExtendedSearch ? "IMAP4rev1 ESEARCH" : "IMAP4rev1";
    internal int? AdvertisedCount { get; set; }
    internal ConcurrentQueue<string> Commands { get; } = new();
    internal Func<string, Task<string[]?>>? Override { get; set; }

    internal LoopbackInbox(Func<TcpListener, CancellationToken, ValueTask<TcpClient>>? accept = null)
    {
        listener.Start();
        acceptLoop = AcceptAsync(accept ?? ((server, token) => server.AcceptTcpClientAsync(token)));
    }

    internal Task<ImapClient> OpenAsync(FolderAccess access = FolderAccess.ReadOnly) =>
        OpenAsync(MailDeltaSession.CreateImapClient(), access);

    internal async Task<ImapClient> OpenAsync(ImapClient client, FolderAccess access = FolderAccess.ReadOnly)
    {
        try
        {
            await client.ConnectAsync("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port, SecureSocketOptions.None);
            await client.Inbox.OpenAsync(access);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private async Task AcceptAsync(Func<TcpListener, CancellationToken, ValueTask<TcpClient>> accept)
    {
        var connections = new List<Task>();
        var token = stopping.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var socket = await accept(listener, token);
                connections.Add(ServeAsync(socket));
            }
        }
        catch (OperationCanceledException ex) when (token.IsCancellationRequested && ex.CancellationToken == token) { }
        finally
        {
            listener.Stop();
            await Task.WhenAll(connections);
        }
    }

    private async Task ServeAsync(TcpClient socket)
    {
        using (socket)
        using (var stream = socket.GetStream())
        using (var reader = new StreamReader(stream, Encoding.UTF8))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\r\n", AutoFlush = true })
        {
            try
            {
                await writer.WriteLineAsync($"* PREAUTH [CAPABILITY {Capabilities}] synthetic inbox");
                string? previousSearchTag = null;
                while (await reader.ReadLineAsync(stopping.Token) is { } line)
                {
                    int space = line.IndexOf(' ');
                    string tag = line[..space];
                    string command = line[(space + 1)..];
                    Commands.Enqueue(command);
                    string[]? reply = Override == null ? null : await Override(command);
                    reply ??= DefaultReply(command);
                    foreach (var part in reply)
                    {
                        if (part == "{disconnect}") return;
                        await writer.WriteLineAsync(part.Replace("{tag}", tag, StringComparison.Ordinal)
                            .Replace("{previous-search-tag}", previousSearchTag, StringComparison.Ordinal));
                    }
                    if (command.StartsWith("UID SEARCH ", StringComparison.Ordinal)) previousSearchTag = tag;
                }
            }
            catch (IOException) { } // Cancellation can close a MailKit socket mid-command.
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        }
    }

    private string[] DefaultReply(string command)
    {
        if (command == "LIST \"\" \"\"")
            return ["* LIST (\\Noselect) \"/\" \"\"", "{tag} OK namespace"];
        if (command.StartsWith("LIST ", StringComparison.Ordinal) || command.StartsWith("XLIST ", StringComparison.Ordinal))
            return ["* LIST (\\HasNoChildren) \"/\" \"INBOX\"", "{tag} OK listed"];
        if (command == "CAPABILITY") return [$"* CAPABILITY {Capabilities}", "{tag} OK capabilities"];
        if (command.StartsWith("EXAMINE ") || command.StartsWith("SELECT "))
        {
            string access = command.StartsWith("SELECT ") ? "READ-WRITE" : "READ-ONLY";
            return [$"* {AdvertisedCount ?? Flags.Count} EXISTS", "* FLAGS (\\Seen \\Answered \\Flagged \\Deleted \\Draft)",
                $"* OK [UIDVALIDITY {Generation}] generation", $"{{tag}} OK [{access}] selected"];
        }
        if (command.StartsWith("UID SEARCH RETURN ", StringComparison.Ordinal) && ExtendedSearch)
            return ["* ESEARCH (TAG \"{tag}\") UID" + (Flags.Count == 0 ? "" : " ALL " + string.Join(",", Flags.Keys)), "{tag} OK searched"];
        if (command == "UID SEARCH ALL")
            return ["* SEARCH" + string.Concat(Flags.Keys.Select(uid => " " + uid)), "{tag} OK searched"];
        if (command.StartsWith("UID FETCH ", StringComparison.Ordinal))
        {
            var set = command.Split(' ')[2].Split(',').Select(range =>
            {
                var bounds = range.Split(':');
                return (First: uint.Parse(bounds[0]), Last: bounds[^1] == "*" ? uint.MaxValue : uint.Parse(bounds[^1]));
            }).ToArray();
            return Flags.Select((pair, index) => (pair, index))
                .Where(x => set.Any(r => x.pair.Key >= r.First && x.pair.Key <= r.Last))
                .Select(x => $"* {x.index + 1} FETCH (UID {x.pair.Key} FLAGS ({x.pair.Value}))")
                .Append("{tag} OK fetched").ToArray();
        }
        if (command == "LOGOUT") return ["* BYE closing", "{tag} OK logged out"];
        return ["{tag} BAD unexpected command"];
    }

    public async ValueTask DisposeAsync()
    {
        using (stopping)
        {
            await stopping.CancelAsync();
            await acceptLoop;
        }
    }
}
