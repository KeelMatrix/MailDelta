using System.Net;
using System.Net.Sockets;
using MailKit.Net.Imap;
using TransactionalInbox;
using Xunit;

namespace KeelMatrix.MailDelta.Tests;

public sealed class LoopbackInboxTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task DisposeCompletesWithAnOutstandingAccept()
    {
        var server = new LoopbackInbox();
        await server.DisposeAsync().AsTask().WaitAsync(Timeout);
        await server.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    [Fact]
    public async Task DisposeKeepsListenerOpenUntilTheLastAcceptReturns()
    {
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = new LoopbackInbox(async (listener, token) =>
        {
            await resume.Task;
            return await listener.AcceptTcpClientAsync(token);
        });

        var shutdown = server.DisposeAsync().AsTask();
        resume.SetResult();
        await shutdown.WaitAsync(Timeout);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposeReportsAnEarlierAcceptFailure(bool cancellation)
    {
        Exception failure = cancellation ? new OperationCanceledException() : new ObjectDisposedException("listener");
        var server = new LoopbackInbox((_, _) => throw failure);
        var error = await Record.ExceptionAsync(() => server.DisposeAsync().AsTask().WaitAsync(Timeout));
        Assert.Same(failure, error);
    }

    [Fact]
    public async Task DisposeWaitsForAnActiveCommand()
    {
        var server = new LoopbackInbox();
        using var client = await server.OpenAsync().WaitAsync(Timeout);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = new TaskCompletionSource<string[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.Override = _ =>
        {
            entered.SetResult();
            return reply.Task;
        };

        var command = client.NoOpAsync();
        await entered.Task.WaitAsync(Timeout);
        var shutdown = server.DisposeAsync().AsTask();
        var secondShutdown = server.DisposeAsync().AsTask();
        try
        {
            Assert.False(shutdown.IsCompleted);
            Assert.False(secondShutdown.IsCompleted);
        }
        finally
        {
            reply.SetResult(["{tag} OK"]);
            await Task.WhenAll(shutdown, secondShutdown).WaitAsync(Timeout);
        }
        await command.WaitAsync(Timeout);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposeReportsAnEarlierConnectionFailure(bool socketError)
    {
        var server = new LoopbackInbox();
        using var client = await server.OpenAsync().WaitAsync(Timeout);
        Exception failure = socketError
            ? new IOException("command handler", new SocketException((int)SocketError.ConnectionReset))
            : new ObjectDisposedException("command handler");
        server.Override = _ => throw failure;

        await Assert.ThrowsAsync<ImapProtocolException>(() => client.NoOpAsync().WaitAsync(Timeout));
        var error = await Record.ExceptionAsync(() => server.DisposeAsync().AsTask().WaitAsync(Timeout));
        Assert.Same(failure, error);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task PeerCloseDrainsTheConnection(bool reset, bool replyPending)
    {
        var endpoint = new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new LoopbackInbox((listener, token) =>
        {
            endpoint.TrySetResult((IPEndPoint)listener.LocalEndpoint);
            return listener.AcceptTcpClientAsync(token);
        });
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = new TaskCompletionSource<string[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.Override = _ =>
        {
            entered.SetResult();
            return reply.Task;
        };
        try
        {
            using var peer = new TcpClient();
            await peer.ConnectAsync(await endpoint.Task.WaitAsync(Timeout)).WaitAsync(Timeout);
            var stream = peer.GetStream();
            using var reader = new StreamReader(stream, leaveOpen: true);
            Assert.StartsWith("* PREAUTH", await reader.ReadLineAsync().WaitAsync(Timeout));
            if (replyPending)
            {
                await stream.WriteAsync("A NOOP\r\n"u8.ToArray());
                await entered.Task.WaitAsync(Timeout);
            }
            if (reset) peer.Client.LingerState = new LingerOption(true, 0);
        }
        finally
        {
            reply.SetResult(["{tag} OK"]);
        }
        await server.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    public static TheoryData<bool, bool, bool> CallbackFailures
    {
        get
        {
            var cases = new TheoryData<bool, bool, bool>();
            foreach (bool cancellation in new[] { false, true })
                foreach (bool asynchronous in new[] { false, true })
                    foreach (bool duringShutdown in new[] { false, true })
                        cases.Add(cancellation, asynchronous, duringShutdown);
            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(CallbackFailures))]
    public async Task CallbackFailureSurvivesClientDisconnect(bool cancellation, bool asynchronous, bool duringShutdown)
    {
        var server = new LoopbackInbox();
        using var client = await server.OpenAsync().WaitAsync(Timeout);
        var session = new MailDeltaSession(client.Inbox, new MailboxBinding("test", "INBOX"));
        var prior = (await session.PrepareAsync(null).WaitAsync(Timeout)).NextCheckpoint;
        using var other = new CancellationTokenSource();
        other.Cancel();
        Exception failure = cancellation ? new OperationCanceledException(other.Token) : new IOException("reply failed");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? shutdown = null;

        async Task<string[]?> FailAfterResumeAsync()
        {
            entered.SetResult();
            await resume.Task;
            throw failure;
        }

        server.Override = _ =>
        {
            if (asynchronous) return FailAfterResumeAsync();
            if (duringShutdown) shutdown = server.DisposeAsync().AsTask();
            throw failure;
        };
        var poll = session.PrepareAsync(prior);
        if (asynchronous)
        {
            await entered.Task.WaitAsync(Timeout);
            if (duringShutdown) shutdown = server.DisposeAsync().AsTask();
            resume.SetResult();
        }
        var transport = await Assert.ThrowsAsync<MailDeltaException>(() => poll.WaitAsync(Timeout));
        Assert.Equal(MailDeltaErrorCode.TransportError, transport.Code);
        Assert.Equal(MailDeltaPhase.Search, transport.Phase);

        shutdown ??= server.DisposeAsync().AsTask();
        Assert.Same(failure, await Record.ExceptionAsync(() => shutdown.WaitAsync(Timeout)));
        Assert.Same(failure, await Record.ExceptionAsync(() => server.DisposeAsync().AsTask().WaitAsync(Timeout)));
    }
}
