using System.Buffers;
using NexNet.IntegrationTests.Metrics;
using NexNet.IntegrationTests.TestInterfaces;
using NexNet.Invocation;
using NexNet.Messages;
using NexNet.Pipes;
using NexNet.Serialization;

#pragma warning disable VSTHRD200

namespace NexNet.IntegrationTests.Pipes;

/// <summary>
/// A pipe closed after the call that names it, but before the peer's Ready arrived, ends only that pipe: the peer sees
/// it complete, its slot is freed and the session stays connected (issue 426).
/// </summary>
internal class PipeCloseBeforeReadyTests : BaseTests
{
    /// <summary>
    /// A connected session whose only execution slot on the server is taken until <see cref="ReleaseServer"/>, so the
    /// server can't answer a pipe method with Ready before that.
    /// </summary>
    private sealed record BlockedSession(
        NexusClient<ClientNexus, ClientNexus.ServerProxy> Client,
        TaskCompletionSource Release,
        Task<int> BlockingCall)
    {
        public async Task ReleaseServer()
        {
            Release.TrySetResult();
            await BlockingCall.Timeout(5);
        }

        public int OpenPipes => Client.Session!.PipeManager.OpenPipes;
    }

    private async Task<BlockedSession> ConnectBlockedAsync(Type type, Func<INexusDuplexPipe, ValueTask> onPipe)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var config = CreateServerConfig(type);
        config.MaxConcurrentConnectionInvocations = 1;
        var server = CreateServer(config, nexus =>
        {
            nexus.ServerTaskValueEvent = async _ =>
            {
                running.TrySetResult();
                await release.Task;
                return 1;
            };
            nexus.ServerTaskValueWithDuplexPipeEvent = (_, pipe) => onPipe(pipe);
        });
        await server.StartAsync().Timeout(5);
        var (client, _) = CreateClient(CreateClientConfig(type));
        await client.ConnectAsync().Timeout(5);

        var blocking = client.Proxy.ServerTaskValue().AsTask();
        await running.Task.Timeout(5);
        return new BlockedSession(client, release, blocking);
    }

    private static async Task WaitUntil(Func<bool> condition, string because)
    {
        for (var i = 0; i < 500 && !condition(); i++)
            await Task.Delay(10);

        await Assert.That(condition()).IsTrue().Because(because);
    }

    [Test]
    [Transports(Type.Uds, Type.Tcp)]
    public async Task Dispose_EndsOnlyThatPipe(Type type)
    {
        var serverDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = await ConnectBlockedAsync(type, async pipe =>
        {
            await pipe.CompleteTask;
            serverDone.TrySetResult();
        });

        var pipe = session.Client.CreatePipe();
        await session.Client.Proxy.ServerTaskValueWithDuplexPipe(pipe).Timeout(5);
        await pipe.DisposeAsync().AsTask().Timeout(5);
        await Assert.That(pipe.ReadyTask.IsCanceled).IsTrue();

        await session.ReleaseServer();

        await serverDone.Task.Timeout(5);
        await WaitUntil(() => session.OpenPipes == 0, "the closed pipe must free its slot");
        await Assert.That(await session.Client.Proxy.ServerTaskValue().Timeout(5)).IsEqualTo(1);
        await Assert.That(session.Client.State).IsEqualTo(ConnectionState.Connected);
    }

    [Test]
    [Transports(Type.Uds, Type.Tcp)]
    public async Task Complete_IsSentOnceReady(Type type)
    {
        var serverDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = await ConnectBlockedAsync(type, async pipe =>
        {
            await pipe.CompleteTask;
            serverDone.TrySetResult();
        });

        await using (var pipe = session.Client.CreatePipe())
        {
            await session.Client.Proxy.ServerTaskValueWithDuplexPipe(pipe).Timeout(5);
            await pipe.CompleteAsync().AsTask().Timeout(5);
            await session.ReleaseServer();

            await serverDone.Task.Timeout(5);
            await pipe.CompleteTask.Timeout(5);
        }

        await WaitUntil(() => session.OpenPipes == 0, "the closed pipe must free its slot");
        await Assert.That(session.Client.State).IsEqualTo(ConnectionState.Connected);
    }

    [Test]
    [Transports(Type.Uds, Type.Tcp)]
    public async Task OutputComplete_ClosesOnlyThatDirection(Type type)
    {
        var session = await ConnectBlockedAsync(type, async pipe =>
        {
            // Ends when the client's completed output arrives; the other direction is still open.
            var read = await pipe.Input.ReadAsync();
            await pipe.Output.WriteAsync(new[] { read.IsCompleted ? (byte)1 : (byte)0 });
            await pipe.CompleteTask;
        });

        await using (var pipe = session.Client.CreatePipe())
        {
            await session.Client.Proxy.ServerTaskValueWithDuplexPipe(pipe).Timeout(5);
            await pipe.Output.CompleteAsync().AsTask().Timeout(5);
            await Assert.That(pipe.ReadyTask.IsCompleted).IsFalse();
            await session.ReleaseServer();

            await pipe.ReadyTask.Timeout(5);
            var result = await pipe.Input.ReadAsync().AsTask().Timeout(5);
            await Assert.That(result.Buffer.ToArray()).IsEquivalentTo(new byte[] { 1 });
            pipe.Input.AdvanceTo(result.Buffer.End);
        }

        await WaitUntil(() => session.OpenPipes == 0, "the closed pipe must free its slot");
        await Assert.That(session.Client.State).IsEqualTo(ConnectionState.Connected);
    }

    [Test]
    [Transports(Type.Uds, Type.Tcp)]
    public async Task CloseRacingReady_NeverLeaksOrDisconnects(Type type)
    {
        const int iterations = 300;
        var opened = 0;
        var closed = 0;
        var server = CreateServer(CreateServerConfig(type), nexus =>
        {
            nexus.ServerTaskValueWithDuplexPipeEvent = async (_, pipe) =>
            {
                Interlocked.Increment(ref opened);
                await pipe.CompleteTask;
                Interlocked.Increment(ref closed);
            };
        });
        await server.StartAsync().Timeout(5);
        var (client, _) = CreateClient(CreateClientConfig(type));
        await client.ConnectAsync().Timeout(5);
        var pipes = client.Session!.PipeManager;

        for (var i = 0; i < iterations; i++)
        {
            var pipe = client.CreatePipe();
            await client.Proxy.ServerTaskValueWithDuplexPipe(pipe).Timeout(5);

            // Spread the close over the time the Ready takes to arrive.
            Thread.SpinWait(i % 50 * 100);
            if (i % 2 == 0)
                await pipe.CompleteAsync().AsTask().Timeout(5);
            await pipe.DisposeAsync().AsTask().Timeout(5);

            await WaitUntil(() => pipes.OpenPipes == 0, $"iteration {i}: the pipe must be freed");
            await Assert.That(client.State).IsEqualTo(ConnectionState.Connected).Because($"iteration {i}");
        }

        await WaitUntil(() => Volatile.Read(ref closed) == iterations, "every server method must see its pipe complete");
        await Assert.That(opened).IsEqualTo(iterations);
    }

    [Test]
    [Transports(Type.Uds, Type.Tcp)]
    public async Task RefusedLargeArgument_RefusesThePipeAndFreesItsSlot(Type type)
    {
        AuthPipeServerNexus? serverNexus = null;
        var ran = 0;
        var server = CreateServer<AuthPipeServerNexus, AuthPipeServerNexus.ClientProxy>(CreateServerConfig(type), nexus =>
        {
            serverNexus = nexus;
            nexus.ProtectedPipeHandler = (_, _) =>
            {
                Interlocked.Increment(ref ran);
                return default;
            };
        });
        await server.StartAsync().Timeout(5);
        var (client, _) = CreateClient<AuthPipeClientNexus, AuthPipeClientNexus.ServerProxy>(CreateClientConfig(type));
        await client.ConnectAsync().Timeout(5);
        await client.Proxy.Ping(1).Timeout(5);

        // The server has no room for a large argument until this is released.
        var budget = serverNexus!.Context.Session.Budget;
        var taken = budget.Limit - budget.Reserved;
        await Assert.That(budget.TryReserve(taken)).IsTrue();
        var argument = new string('a', 200 * 1024);

        for (var i = 0; i < 10; i++)
        {
            await using var pipe = client.CreatePipe();
            await client.Proxy.ProtectedPipe(argument, pipe).Timeout(5);
            if (i % 2 == 0)
                await Assert.ThrowsExactlyAsync<NexusBusyException>(async () => await pipe.ReadyTask.Timeout(5));
        }

        await WaitUntil(() => client.Session!.PipeManager.OpenPipes == 0, "refused pipes must free their slots");
        await WaitUntil(() => client.Session!.SessionInvocationStateManager.ReservedIdCount == 0, "refused opens must release their IDs");

        // The same call works once there is room.
        budget.Release(taken);
        await using (var pipe = client.CreatePipe())
        {
            await client.Proxy.ProtectedPipe(argument, pipe).Timeout(5);
            await pipe.ReadyTask.Timeout(5);
        }

        await WaitUntil(() => client.Session!.PipeManager.OpenPipes == 0, "the closed pipe must free its slot");
        await Assert.That(client.Session!.SessionInvocationStateManager.ReservedIdCount).IsEqualTo(0);
        await WaitUntil(() => Volatile.Read(ref ran) == 1, "the call must run once there is room");
        await Assert.That(client.State).IsEqualTo(ConnectionState.Connected);
    }

    [Test]
    [Transports(Type.Uds, Type.Tcp)]
    public async Task PipeSentToAnUnknownClient_IsFreedWhenDisposed(Type type)
    {
        var open = -1;
        var server = CreateServer(CreateServerConfig(type), nexus =>
        {
            nexus.ServerTaskEvent = async n =>
            {
                var pipe = n.Context.CreatePipe();
                await n.Context.Clients.Client(long.MaxValue).ClientTaskValueWithDuplexPipe(pipe);
                await pipe.DisposeAsync();
                open = n.Context.Session.PipeManager.OpenPipes;
            };
        });
        await server.StartAsync().Timeout(5);
        var (client, _) = CreateClient(CreateClientConfig(type));
        await client.ConnectAsync().Timeout(5);

        await client.Proxy.ServerTask().Timeout(5);

        await Assert.That(open).IsEqualTo(0);
    }

    [Test]
    [Transports(Type.Uds)]
    public async Task ProxyFromAnOlderGenerator_LogsOneWarning(Type type)
    {
        var server = CreateServer(CreateServerConfig(type), nexus => nexus.ServerTaskValueWithDuplexPipeEvent = (_, _) => default);
        await server.StartAsync().Timeout(5);
        var logger = new CapturingLogger();
        var (client, _) = CreateClient(CreateClientConfigWithLog(type, logger));
        await client.ConnectAsync().Timeout(5);
        IProxyInvoker invoker = client.Proxy;

        // What the 0.21 generator emitted for ServerTaskValueWithDuplexPipe: the pipe's ID, but not the pipe.
        const ushort pipeMethodId = 10;
        for (var i = 0; i < 2; i++)
        {
            await using var pipe = client.CreatePipe();
            var arguments = PooledArrayBufferWriter.Rent();
            var writer = new MsgPackWriter(arguments);
            writer.WriteArrayHeader(1);
            writer.Write(invoker.ProxyGetDuplexPipeInitialId(pipe));
            writer.Flush();
            await invoker.ProxyInvokeMethodCore(pipeMethodId, arguments, InvocationFlags.DuplexPipe).Timeout(5);
            await pipe.ReadyTask.Timeout(5);
        }

        await Assert.That(logger.Warnings.Count(w => w.Contains("older NexNet.Generator"))).IsEqualTo(1);
    }
}