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
        try
        {
            Assert.False(shutdown.IsCompleted);
        }
        finally
        {
            reply.SetResult(["{tag} OK"]);
            await shutdown.WaitAsync(Timeout);
        }
        await command.WaitAsync(Timeout);
    }

    [Fact]
    public async Task DisposeReportsAnEarlierConnectionFailure()
    {
        var server = new LoopbackInbox();
        using var client = await server.OpenAsync().WaitAsync(Timeout);
        var failure = new ObjectDisposedException("command handler");
        server.Override = _ => throw failure;

        await Assert.ThrowsAsync<ImapProtocolException>(() => client.NoOpAsync().WaitAsync(Timeout));
        var error = await Assert.ThrowsAsync<ObjectDisposedException>(() => server.DisposeAsync().AsTask().WaitAsync(Timeout));
        Assert.Same(failure, error);
    }
}
