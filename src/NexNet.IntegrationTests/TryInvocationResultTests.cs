using System.Buffers;
using NexNet.IntegrationTests.TestInterfaces;
using NexNet.Internals;
using NexNet.Invocation;
using NexNet.Messages;
using NexNet.Serialization;

#pragma warning disable VSTHRD200

namespace NexNet.IntegrationTests;

/// <summary>
/// The non-throwing Try surface of the C# runtime: the outcome mapping of a pooled invocation state, read through its
/// Try view (<see cref="NexusResult{T}"/>, <see cref="NexusResult"/>) and its throwing view, the generated
/// <c>Proxy.Try</c> surface on a real client and server, and the Try entry points of <see cref="IProxyInvoker"/>.
/// </summary>
internal class TryInvocationResultTests : BaseTests
{
    private const string DefaultRemoteMessage = "Exception occurred while executing method on proxy.";

    // ----- Outcome mapping of the invocation state (both views of the same completion) -----

    private static RegisteredInvocationState<int> State(Action<RegisteredInvocationState<int>> complete)
    {
        var state = RegisteredInvocationState<int>.Rent();
        complete(state);
        return state;
    }

    private static ValueTask<NexusResult<int>> TryView(RegisteredInvocationState<int> state)
        => new(state, state.Version);

    private static ValueTask<int> ThrowingView(RegisteredInvocationState<int> state)
        => new(state, state.Version);

    private static Action<RegisteredInvocationState<int>> WithResult(InvocationResultMessage.StateType type, byte[]? body = null)
        => state =>
        {
            state.Result = new InvocationResultMessage
            {
                State = type,
                Result = body == null ? null : new ReadOnlySequence<byte>(body)
            };
            state.TrySetResult();
        };

    private static byte[] IntValue(int value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new MsgPackWriter(buffer);
        writer.Write(value);
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    private static byte[] RemoteDetail(int? code, string? type, string? message)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new MsgPackWriter(buffer);
        writer.WriteArrayHeader(3);
        if (code == null)
            writer.WriteNil();
        else
            writer.Write(code.Value);
        if (type == null)
            writer.WriteNil();
        else
            writer.Write(type);
        if (message == null)
            writer.WriteNil();
        else
            writer.Write(message);
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    [Test]
    public async Task Success_TryReturnsValue_ThrowingReturnsValue()
    {
        var result = await TryView(State(WithResult(InvocationResultMessage.StateType.CompletedResult, IntValue(42))));
        await Assert.That(result.State).IsEqualTo(NexusResultState.Success);
        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value).IsEqualTo(42);
        await Assert.That(result.Error).IsNull();
        await Assert.That(result.TryGetValue(out var value)).IsTrue();
        await Assert.That(value).IsEqualTo(42);
        await Assert.That(result.GetValueOrThrow()).IsEqualTo(42);

        var thrown = await ThrowingView(State(WithResult(InvocationResultMessage.StateType.CompletedResult, IntValue(42))));
        await Assert.That(thrown).IsEqualTo(42);
    }

    [Test]
    public async Task RemoteError_TryCarriesDetail_ThrowingThrowsRemoteException()
    {
        var body = RemoteDetail(42, "System.InvalidOperationException", "boom");
        var result = await TryView(State(WithResult(InvocationResultMessage.StateType.Exception, body)));

        await Assert.That(result.State).IsEqualTo(NexusResultState.RemoteError);
        await Assert.That(result.Value).IsEqualTo(0);
        await Assert.That(result.RemoteErrorCode).IsEqualTo(42);
        await Assert.That(result.RemoteExceptionType).IsEqualTo("System.InvalidOperationException");
        await Assert.That(result.RemoteMessage).IsEqualTo("boom");
        await Assert.That(result.Error!.GetType()).IsEqualTo(typeof(ProxyRemoteInvocationException));

        var fromResult = Assert.Throws<ProxyRemoteInvocationException>(() => result.GetValueOrThrow());
        await Assert.That(fromResult).IsSameReferenceAs(result.Error);

        var thrown = await Assert.ThrowsExactlyAsync<ProxyRemoteInvocationException>(async () =>
            await ThrowingView(State(WithResult(InvocationResultMessage.StateType.Exception, body))));
        await Assert.That(thrown!.Message)
            .IsEqualTo(DefaultRemoteMessage + " System.InvalidOperationException: boom (code 42)");
        await Assert.That(thrown.Message).IsEqualTo(result.Error.Message);
    }

    [Test]
    public async Task RemoteErrorWithoutDetail_TryHasNoDetail_ThrowingThrowsDefaultMessage()
    {
        var result = await TryView(State(WithResult(InvocationResultMessage.StateType.Exception)));
        await Assert.That(result.State).IsEqualTo(NexusResultState.RemoteError);
        await Assert.That(result.RemoteErrorCode).IsNull();
        await Assert.That(result.RemoteMessage).IsNull();

        var thrown = await Assert.ThrowsExactlyAsync<ProxyRemoteInvocationException>(async () =>
            await ThrowingView(State(WithResult(InvocationResultMessage.StateType.Exception))));
        await Assert.That(thrown!.Message).IsEqualTo(DefaultRemoteMessage);
    }

    [Test]
    public async Task Unauthorized_TryReportsUnauthorized_ThrowingThrowsUnauthorized()
    {
        var result = await TryView(State(WithResult(InvocationResultMessage.StateType.Unauthorized)));
        await Assert.That(result.State).IsEqualTo(NexusResultState.Unauthorized);
        await Assert.That(result.Error).IsNull();

        var thrown = await Assert.ThrowsExactlyAsync<ProxyUnauthorizedException>(async () =>
            await ThrowingView(State(WithResult(InvocationResultMessage.StateType.Unauthorized))));
        await Assert.That(thrown!.Message).IsEqualTo("Method invocation was unauthorized by the server.");

        // A new exception for every throw: none is cached on the result.
        var first = Assert.Throws<ProxyUnauthorizedException>(() => result.GetValueOrThrow());
        var second = Assert.Throws<ProxyUnauthorizedException>(() => result.GetValueOrThrow());
        await Assert.That(first).IsNotSameReferenceAs(second);
    }

    [Test]
    public async Task Canceled_TryReportsCanceled_ThrowingThrowsTaskCanceled()
    {
        var result = await TryView(State(s => s.TrySetCanceled()));
        await Assert.That(result.State).IsEqualTo(NexusResultState.Canceled);
        await Assert.That(result.DisconnectReason).IsEqualTo(DisconnectReason.None);
        await Assert.That(result.Error).IsNull();

        await Assert.ThrowsExactlyAsync<TaskCanceledException>(async () => await ThrowingView(State(s => s.TrySetCanceled())));
        Assert.Throws<TaskCanceledException>(() => result.GetValueOrThrow());
    }

    [Test]
    public async Task RemoteCanceledResult_TryReportsCanceled()
    {
        // The peer reports the call as canceled: the manager completes the state as canceled.
        var result = await TryView(State(s =>
        {
            s.Result = new InvocationResultMessage { State = InvocationResultMessage.StateType.Canceled };
            s.TrySetCanceled();
        }));
        await Assert.That(result.State).IsEqualTo(NexusResultState.Canceled);
    }

    [Test]
    public async Task Disconnected_TryCarriesReason_ThrowingThrowsTaskCanceled()
    {
        var result = await TryView(State(s => s.TrySetDisconnected(DisconnectReason.ServerShutdown)));
        await Assert.That(result.State).IsEqualTo(NexusResultState.Disconnected);
        await Assert.That(result.DisconnectReason).IsEqualTo(DisconnectReason.ServerShutdown);
        await Assert.That(result.Error).IsNull();

        await Assert.ThrowsExactlyAsync<TaskCanceledException>(async () =>
            await ThrowingView(State(s => s.TrySetDisconnected(DisconnectReason.ServerShutdown))));
        Assert.Throws<TaskCanceledException>(() => result.GetValueOrThrow());
    }

    [Test]
    public async Task DisconnectedSendFailure_TryKeepsException_ThrowingRethrowsIt()
    {
        var failure = new IOException("pipe closed");
        var result = await TryView(State(s => s.TrySetDisconnected(DisconnectReason.SocketError, failure)));
        await Assert.That(result.State).IsEqualTo(NexusResultState.Disconnected);
        await Assert.That(result.DisconnectReason).IsEqualTo(DisconnectReason.SocketError);
        await Assert.That(result.Error).IsSameReferenceAs(failure);

        var failure2 = new IOException("pipe closed");
        var thrown = await Assert.ThrowsExactlyAsync<IOException>(async () =>
            await ThrowingView(State(s => s.TrySetDisconnected(DisconnectReason.SocketError, failure2))));
        await Assert.That(thrown).IsSameReferenceAs(failure2);
    }

    [Test]
    public async Task CancelAll_ReportsDisconnected_CallerTokenReportsCanceled()
    {
        var session = new SessionManagement.MockNexusSession();
        var manager = new SessionInvocationStateManager(new NexNet.Pools.PoolManager(), null, session);

        using var cts = new CancellationTokenSource();
        var disconnected = RegisteredInvocationState<int>.Rent();
        var canceled = RegisteredInvocationState<int>.Rent();
        var disconnectedVersion = disconnected.Version;
        var canceledVersion = canceled.Version;
        await manager.InvokeMethodWithResultCore(disconnected, 0, Memory<byte>.Empty, session);
        await manager.InvokeMethodWithResultCore(canceled, 0, Memory<byte>.Empty, session, cts.Token);

        cts.Cancel();
        manager.CancelAll(DisconnectReason.Timeout);

        var canceledResult = await new ValueTask<NexusResult<int>>(canceled, canceledVersion);
        await Assert.That(canceledResult.State).IsEqualTo(NexusResultState.Canceled);

        var disconnectedResult = await new ValueTask<NexusResult<int>>(disconnected, disconnectedVersion);
        await Assert.That(disconnectedResult.State).IsEqualTo(NexusResultState.Disconnected);
        await Assert.That(disconnectedResult.DisconnectReason).IsEqualTo(DisconnectReason.Timeout);

        // A call made once the session is closing is not sent and reports the same reason.
        var late = RegisteredInvocationState<int>.Rent();
        var lateVersion = late.Version;
        await manager.InvokeMethodWithResultCore(late, 0, Memory<byte>.Empty, session);
        var lateResult = await new ValueTask<NexusResult<int>>(late, lateVersion);
        await Assert.That(lateResult.State).IsEqualTo(NexusResultState.Disconnected);
        await Assert.That(lateResult.DisconnectReason).IsEqualTo(DisconnectReason.Timeout);
    }

    [Test]
    public async Task TooLarge_TryKeepsException_ThrowingRethrowsIt()
    {
        var failure = new NexusMessageTooLargeException(10, 5);
        var result = await TryView(State(s => s.TrySetException(failure)));
        await Assert.That(result.State).IsEqualTo(NexusResultState.TooLarge);
        await Assert.That(result.Error).IsSameReferenceAs(failure);

        var failure2 = new NexusMessageTooLargeException(10, 5);
        var thrown = await Assert.ThrowsExactlyAsync<NexusMessageTooLargeException>(async () =>
            await ThrowingView(State(s => s.TrySetException(failure2))));
        await Assert.That(thrown).IsSameReferenceAs(failure2);
    }

    [Test]
    public async Task LocalFailure_TryKeepsException_ThrowingRethrowsIt()
    {
        var failure = new NexusBusyException("busy");
        var result = await TryView(State(s => s.TrySetException(failure)));
        await Assert.That(result.State).IsEqualTo(NexusResultState.LocalFailure);
        await Assert.That(result.Error).IsSameReferenceAs(failure);
        var fromResult = Assert.Throws<NexusBusyException>(() => result.GetValueOrThrow());
        await Assert.That(fromResult).IsSameReferenceAs(failure);

        var failure2 = new NexusBusyException("busy");
        var thrown = await Assert.ThrowsExactlyAsync<NexusBusyException>(async () =>
            await ThrowingView(State(s => s.TrySetException(failure2))));
        await Assert.That(thrown).IsSameReferenceAs(failure2);
    }

    [Test]
    public async Task UnknownResultState_TryReportsLocalFailure_ThrowingThrowsInvalidOperation()
    {
        var result = await TryView(State(WithResult(InvocationResultMessage.StateType.Unset)));
        await Assert.That(result.State).IsEqualTo(NexusResultState.LocalFailure);
        await Assert.That(result.Error).IsTypeOf<InvalidOperationException>();

        var thrown = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await ThrowingView(State(WithResult(InvocationResultMessage.StateType.Unset))));
        await Assert.That(thrown!.Message).IsEqualTo("Unknown state Unset");
    }

    [Test]
    public async Task ThrowingFormatter_TryReportsLocalFailure_ThrowingRethrowsSameException()
    {
        NexusFormatterRegistry.Register(new ThrowingFormatter());

        var tryState = RegisteredInvocationState<ThrowingValue>.Rent();
        WithResult(tryState, IntValue(1));
        var result = await new ValueTask<NexusResult<ThrowingValue>>(tryState, tryState.Version);
        await Assert.That(result.State).IsEqualTo(NexusResultState.LocalFailure);
        await Assert.That(result.Error).IsTypeOf<FormatterFailureException>();
        await Assert.That(result.Value).IsNull();

        var throwingState = RegisteredInvocationState<ThrowingValue>.Rent();
        WithResult(throwingState, IntValue(1));
        var thrown = await Assert.ThrowsExactlyAsync<FormatterFailureException>(async () =>
            await new ValueTask<ThrowingValue>(throwingState, throwingState.Version));
        await Assert.That(thrown!.Message).IsEqualTo(FormatterFailureException.Text);

        static void WithResult(RegisteredInvocationState<ThrowingValue> state, byte[] body)
        {
            state.Result = new InvocationResultMessage
            {
                State = InvocationResultMessage.StateType.CompletedResult,
                Result = new ReadOnlySequence<byte>(body)
            };
            state.TrySetResult();
        }
    }

    [Test]
    public async Task VoidState_BothViews()
    {
        static RegisteredInvocationState VoidState(Action<RegisteredInvocationState> complete)
        {
            var state = RegisteredInvocationState.Rent();
            complete(state);
            return state;
        }

        static void Completed(RegisteredInvocationState s)
        {
            s.Result = new InvocationResultMessage { State = InvocationResultMessage.StateType.CompletedResult };
            s.TrySetResult();
        }

        static void Unauthorized(RegisteredInvocationState s)
        {
            s.Result = new InvocationResultMessage { State = InvocationResultMessage.StateType.Unauthorized };
            s.TrySetResult();
        }

        var success = VoidState(Completed);
        var successResult = await new ValueTask<NexusResult>(success, success.Version);
        await Assert.That(successResult.State).IsEqualTo(NexusResultState.Success);
        successResult.ThrowIfFailed();

        var successThrowing = VoidState(Completed);
        await new ValueTask(successThrowing, successThrowing.Version);

        var unauthorized = VoidState(Unauthorized);
        var unauthorizedResult = await new ValueTask<NexusResult>(unauthorized, unauthorized.Version);
        await Assert.That(unauthorizedResult.State).IsEqualTo(NexusResultState.Unauthorized);
        Assert.Throws<ProxyUnauthorizedException>(() => unauthorizedResult.ThrowIfFailed());

        var unauthorizedThrowing = VoidState(Unauthorized);
        await Assert.ThrowsExactlyAsync<ProxyUnauthorizedException>(async () =>
            await new ValueTask(unauthorizedThrowing, unauthorizedThrowing.Version));

        var disconnected = VoidState(s => s.TrySetDisconnected(DisconnectReason.Graceful));
        var disconnectedResult = await new ValueTask<NexusResult>(disconnected, disconnected.Version);
        await Assert.That(disconnectedResult.State).IsEqualTo(NexusResultState.Disconnected);
        await Assert.That(disconnectedResult.DisconnectReason).IsEqualTo(DisconnectReason.Graceful);

        var disconnectedThrowing = VoidState(s => s.TrySetDisconnected(DisconnectReason.Graceful));
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(async () =>
            await new ValueTask(disconnectedThrowing, disconnectedThrowing.Version));
    }

    [Test]
    public async Task TryView_SecondRead_Throws()
    {
        var state = State(WithResult(InvocationResultMessage.StateType.CompletedResult, IntValue(1)));
        var valueTask = TryView(state);
        await Assert.That((await valueTask).Value).IsEqualTo(1);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await valueTask);
    }

    [Test]
    public async Task NotConnectedResult_ThrowsTodaysException()
    {
        var result = new NexusResult<int>(NexusResultState.NotConnected, null, DisconnectReason.None);
        var thrown = Assert.Throws<InvalidOperationException>(() => result.GetValueOrThrow());
        await Assert.That(thrown!.Message).IsEqualTo("Session is not connected");

        var send = new NexusSendResult(NexusSendState.NotConnected, null, DisconnectReason.None);
        var sendThrown = Assert.Throws<InvalidOperationException>(() => send.ThrowIfFailed());
        await Assert.That(sendThrown!.Message).IsEqualTo("Session is not connected");
    }

    [Test]
    public async Task StateValues_AreTheContract()
    {
        var results = Enum.GetValues<NexusResultState>().Select(s => ((byte)s, s.ToString())).ToArray();
        await Assert.That(results).IsEquivalentTo(new[]
        {
            ((byte)0, "Success"), ((byte)1, "RemoteError"), ((byte)2, "Unauthorized"), ((byte)3, "Canceled"),
            ((byte)4, "Disconnected"), ((byte)5, "NotConnected"), ((byte)6, "TooLarge"), ((byte)7, "LocalFailure")
        });

        var sends = Enum.GetValues<NexusSendState>().Select(s => ((byte)s, s.ToString())).ToArray();
        await Assert.That(sends).IsEquivalentTo(new[]
        {
            ((byte)0, "Sent"), ((byte)4, "Disconnected"), ((byte)5, "NotConnected"), ((byte)6, "TooLarge"),
            ((byte)7, "LocalFailure")
        });
    }

    [Test]
    [Arguments(null, null, null, DefaultRemoteMessage)]
    [Arguments(7, null, null, DefaultRemoteMessage + " (code 7)")]
    [Arguments(null, null, "boom", DefaultRemoteMessage + " boom")]
    [Arguments(null, "System.Exception", "boom", DefaultRemoteMessage + " System.Exception: boom")]
    [Arguments(-3, "System.Exception", "boom", DefaultRemoteMessage + " System.Exception: boom (code -3)")]
    [Arguments(5, "System.Exception", null, DefaultRemoteMessage + " (code 5)")]
    public async Task RemoteExceptionMessage_IsUnchanged(int? code, string? type, string? message, string expected)
    {
        var exception = new ProxyRemoteInvocationException(code, type, message);
        await Assert.That(exception.Message).IsEqualTo(expected);
        await Assert.That(exception.Message).IsSameReferenceAs(exception.Message);
        await Assert.That(exception.ToString()).Contains(expected);

        await Assert.That(new ProxyRemoteInvocationException().Message).IsEqualTo(DefaultRemoteMessage);
        await Assert.That(new ProxyUnauthorizedException().Message)
            .IsEqualTo("Method invocation was unauthorized by the server.");
    }

    // ----- Generated Try surface on a real client and server -----

    [Test]
    public async Task GeneratedTrySurface_HasResultSendAndNoPipeMembers()
    {
        var methods = typeof(ClientNexus.ServerProxy.TryMethods).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly);
        System.Type ReturnOf(string name) => methods.Single(m => m.Name == name).ReturnType;

        await Assert.That(ReturnOf(nameof(IServerNexus.ServerTaskValueWithParam))).IsEqualTo(typeof(ValueTask<NexusResult<int>>));
        await Assert.That(ReturnOf(nameof(IServerNexus.ServerEcho))).IsEqualTo(typeof(ValueTask<NexusResult<byte[]>>));
        await Assert.That(ReturnOf(nameof(IServerNexus.ServerTask))).IsEqualTo(typeof(ValueTask<NexusResult>));
        await Assert.That(ReturnOf(nameof(IServerNexus.ServerVoidWithParam))).IsEqualTo(typeof(ValueTask<NexusSendResult>));

        // Same parameters as the interface method, cancellation token included.
        var withToken = methods.Single(m => m.Name == nameof(IServerNexus.ServerTaskValueWithValueAndCancellation));
        await Assert.That(withToken.GetParameters().Select(p => p.ParameterType).ToArray())
            .IsEquivalentTo(new[] { typeof(int), typeof(CancellationToken) });

        // Every interface method without a pipe or channel parameter, and nothing else.
        var expected = typeof(IServerNexus).GetMethods()
            .Where(m => !m.IsSpecialName && m.GetParameters().All(p => p.ParameterType != typeof(NexNet.Pipes.INexusDuplexPipe)))
            .Select(m => m.Name);
        await Assert.That(methods.Select(m => m.Name).ToArray()).IsEquivalentTo(expected);
        await Assert.That(methods.Any(m => m.Name == nameof(IServerNexus.ServerTaskValueWithDuplexPipe))).IsFalse();

        // Channel methods have no Try member either.
        var interopMethods = typeof(NexNet.TestNexus.Interop.InteropClientNexus.ServerProxy.TryMethods).GetMethods().Select(m => m.Name).ToArray();
        await Assert.That(interopMethods).DoesNotContain(nameof(NexNet.TestNexus.Interop.IInteropServerNexus.EchoItemChannel));
        await Assert.That(interopMethods).DoesNotContain(nameof(NexNet.TestNexus.Interop.IInteropServerNexus.EchoInt64Channel));

        // The accessor wraps the proxy in a struct: no allocation per access.
        await Assert.That(typeof(ClientNexus.ServerProxy.TryMethods).IsValueType).IsTrue();
        await Assert.That(typeof(ServerNexus.ClientProxy.TryMethods).GetMethod(nameof(IClientNexus.ClientTaskValueWithDuplexPipe))).IsNull();
    }

    [Test]
    [Transports(Type.Tcp, Type.WebSocket)]
    public async Task Try_Success_ReturnsValue(Type type)
    {
        var (server, client, _) = CreateServerClient(CreateServerConfig(type), CreateClientConfig(type));
        server.OnNexusCreated = nexus => nexus.ServerTaskValueWithParamEvent = (_, data) => new ValueTask<int>(data * 2);
        await server.StartAsync().Timeout(T(TestTimeouts.Connect));
        await client.ConnectAsync().Timeout(T(TestTimeouts.Connect));

        var result = await client.Proxy.Try.ServerTaskValueWithParam(21).AsTask().Timeout(T(1));
        await Assert.That(result.State).IsEqualTo(NexusResultState.Success);
        await Assert.That(result.Value).IsEqualTo(42);

        var echo = await client.Proxy.Try.ServerEcho(new byte[] { 1, 2, 3 }).AsTask().Timeout(T(1));
        await Assert.That(echo.State).IsEqualTo(NexusResultState.Success);
        await Assert.That(echo.Value).IsEquivalentTo(new byte[] { 1, 2, 3 });

        server.OnNexusCreated = null;
    }

    [Test]
    [Transports(Type.Tcp, Type.WebSocket)]
    public async Task Try_VoidMethod_Success(Type type)
    {
        var (server, client, _) = CreateServerClient(CreateServerConfig(type), CreateClientConfig(type));
        var ran = 0;
        server.OnNexusCreated = nexus => nexus.ServerTaskEvent = _ =>
        {
            Interlocked.Increment(ref ran);
            return ValueTask.CompletedTask;
        };
        await server.StartAsync().Timeout(T(TestTimeouts.Connect));
        await client.ConnectAsync().Timeout(T(TestTimeouts.Connect));

        var result = await client.Proxy.Try.ServerTask().AsTask().Timeout(T(1));
        await Assert.That(result.State).IsEqualTo(NexusResultState.Success);
        await Assert.That(ran).IsEqualTo(1);
    }

    [Test]
    [Transports(Type.Tcp, Type.WebSocket)]
    public async Task Try_RemoteError_ReportsRemoteError_ThrowingThrows(Type type)
    {
        var (server, client, _) = CreateServerClient(CreateServerConfig(type), CreateClientConfig(type));
        server.OnNexusCreated = nexus =>
        {
            nexus.ServerTaskValueWithParamEvent = (_, _) => throw new InvalidOperationException("server failure");
            nexus.ServerTaskEvent = _ => throw new InvalidOperationException("server failure");
        };
        await server.StartAsync().Timeout(T(TestTimeouts.Connect));
        await client.ConnectAsync().Timeout(T(TestTimeouts.Connect));

        var result = await client.Proxy.Try.ServerTaskValueWithParam(1).AsTask().Timeout(T(1));
        await Assert.That(result.State).IsEqualTo(NexusResultState.RemoteError);
        await Assert.That(result.Error).IsTypeOf<ProxyRemoteInvocationException>();

        var voidResult = await client.Proxy.Try.ServerTask().AsTask().Timeout(T(1));
        await Assert.That(voidResult.State).IsEqualTo(NexusResultState.RemoteError);
        Assert.Throws<ProxyRemoteInvocationException>(() => voidResult.ThrowIfFailed());

        await Assert.ThrowsExactlyAsync<ProxyRemoteInvocationException>(async () =>
            await client.Proxy.ServerTaskValueWithParam(1).AsTask().Timeout(T(1)));

        // The session is still usable.
        await Assert.That(client.State).IsEqualTo(ConnectionState.Connected);
    }

    [Test]
    [Transports(Type.Tcp, Type.WebSocket)]
    public async Task Try_CanceledAfterSend_ReportsCanceled(Type type)
    {
        var (server, client, _) = CreateServerClient(CreateServerConfig(type), CreateClientConfig(type));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.OnNexusCreated = nexus => nexus.ServerTaskValueWithValueAndCancellationEvent = async (_, value, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return value;
        };
        await server.StartAsync().Timeout(T(TestTimeouts.Connect));
        await client.ConnectAsync().Timeout(T(TestTimeouts.Connect));

        using var cts = new CancellationTokenSource();
        var call = client.Proxy.Try.ServerTaskValueWithValueAndCancellation(1, cts.Token).AsTask();
        await started.Task.Timeout(T(1));
        cts.Cancel();

        var result = await call.Timeout(T(1));
        await Assert.That(result.State).IsEqualTo(NexusResultState.Canceled);
        await Assert.That(result.DisconnectReason).IsEqualTo(DisconnectReason.None);
    }

    [Test]
    [Transports(Type.Tcp, Type.WebSocket)]
    public async Task Try_CanceledBeforeSend_ReportsCanceled(Type type)
    {
        var (server, client, _) = CreateServerClient(CreateServerConfig(type), CreateClientConfig(type));
        await server.StartAsync().Timeout(T(TestTimeouts.Connect));
        await client.ConnectAsync().Timeout(T(TestTimeouts.Connect));

        var result = await client.Proxy.Try.ServerTaskValueWithValueAndCancellation(1, new CancellationToken(true)).AsTask().Timeout(T(1));
        await Assert.That(result.State).IsEqualTo(NexusResultState.Canceled);

        var voidResult = await client.Proxy.Try.ServerTaskWithCancellation(new CancellationToken(true)).AsTask().Timeout(T(1));
        await Assert.That(voidResult.State).IsEqualTo(NexusResultState.Canceled);
    }

    [Test]
    [Transports(Type.Tcp, Type.WebSocket)]
    public async Task Try_SessionEndsWhileWaiting_ReportsDisconnected_ThrowingThrowsTaskCanceled(Type type)
    {
        var (server, client, _) = CreateServerClient(CreateServerConfig(type), CreateClientConfig(type));
        var started = 0;
        server.OnNexusCreated = nexus => nexus.ServerTaskValueEvent = async _ =>
        {
            Interlocked.Increment(ref started);
            await Task.Delay(Timeout.Infinite);
            return 0;
        };
        await server.StartAsync().Timeout(T(TestTimeouts.Connect));
        await client.ConnectAsync().Timeout(T(TestTimeouts.Connect));

        var tryCall = client.Proxy.Try.ServerTaskValue().AsTask();
        var throwingCall = client.Proxy.ServerTaskValue().AsTask();
        await WaitUntil(() => Volatile.Read(ref started) == 2, T(1));

        await client.DisconnectAsync().Timeout(T(1));

        var result = await tryCall.Timeout(T(1));
        await Assert.That(result.State).IsEqualTo(NexusResultState.Disconnected);
        await Assert.That(result.DisconnectReason).IsEqualTo(DisconnectReason.Graceful);
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(async () => await throwingCall.Timeout(T(1)));
    }

    [Test]
    [Transports(Type.Tcp)]
    public async Task Try_NotConnected_ReportsNotConnected_ThrowingThrows(Type type)
    {
        var (server, client, _) = CreateServerClient(CreateServerConfig(type), CreateClientConfig(type));
        await server.StartAsync().Timeout(T(TestTimeouts.Connect));
        await client.ConnectAsync().Timeout(T(TestTimeouts.Connect));

        // The proxy of the session that was connected: the client itself refuses Proxy once disconnected.
        var proxy = client.Proxy;
        await client.DisconnectAsync().Timeout(T(1));

        var result = await proxy.Try.ServerTaskValue().AsTask().Timeout(T(1));
        await Assert.That(result.State).IsEqualTo(NexusResultState.NotConnected);
        await Assert.That(result.Error).IsNull();

        var voidResult = await proxy.Try.ServerTask().AsTask().Timeout(T(1));
        await Assert.That(voidResult.State).IsEqualTo(NexusResultState.NotConnected);

        var send = await proxy.Try.ServerVoidWithParam(1).AsTask().Timeout(T(1));
        await Assert.That(send.State).IsEqualTo(NexusSendState.NotConnected);

        var thrown = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await proxy.ServerTaskValue().AsTask().Timeout(T(1)));
        await Assert.That(thrown!.Message).IsEqualTo("Session is not connected");

        var thrownSend = Assert.Throws<InvalidOperationException>(() => send.ThrowIfFailed());
        await Assert.That(thrownSend!.Message).IsEqualTo("Session is not connected");
    }

    [Test]
    [Transports(Type.Tcp, Type.WebSocket)]
    public async Task Try_TooLarge_ReportsTooLarge_NothingSent(Type type)
    {
        var (server, client, _) = CreateServerClient(CreateServerConfig(type), CreateClientConfig(type));
        var received = 0;
        server.OnNexusCreated = nexus => nexus.ServerDataEvent = (_, _) =>
        {
            Interlocked.Increment(ref received);
            return ValueTask.CompletedTask;
        };
        await server.StartAsync().Timeout(T(TestTimeouts.Connect));
        await client.ConnectAsync().Timeout(T(TestTimeouts.Connect));

        var data = new byte[client.Session!.SendMaxMessageSize + 1];
        var result = await client.Proxy.Try.ServerEcho(data).AsTask().Timeout(T(1));
        await Assert.That(result.State).IsEqualTo(NexusResultState.TooLarge);
        await Assert.That(result.Error).IsTypeOf<NexusMessageTooLargeException>();

        var voidResult = await client.Proxy.Try.ServerData(data).AsTask().Timeout(T(1));
        await Assert.That(voidResult.State).IsEqualTo(NexusResultState.TooLarge);

        await Assert.ThrowsExactlyAsync<NexusMessageTooLargeException>(async () =>
            await client.Proxy.ServerData(data).AsTask().Timeout(T(1)));

        // The session is still usable and nothing reached the server.
        await client.Proxy.ServerData(new byte[] { 1 }).AsTask().Timeout(T(1));
        await Assert.That(Volatile.Read(ref received)).IsEqualTo(1);
        await Assert.That(client.State).IsEqualTo(ConnectionState.Connected);
    }

    [Test]
    [Transports(Type.Tcp, Type.WebSocket)]
    public async Task Try_FireAndForget_ReportsSent(Type type)
    {
        var (server, client, _) = CreateServerClient(CreateServerConfig(type), CreateClientConfig(type));
        var received = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.OnNexusCreated = nexus => nexus.ServerVoidWithParamEvent = (_, id) => received.TrySetResult(id);
        await server.StartAsync().Timeout(T(TestTimeouts.Connect));
        await client.ConnectAsync().Timeout(T(TestTimeouts.Connect));

        var send = await client.Proxy.Try.ServerVoidWithParam(17).AsTask().Timeout(T(1));
        await Assert.That(send.State).IsEqualTo(NexusSendState.Sent);
        await Assert.That(send.IsSent).IsTrue();
        await Assert.That(await received.Task.Timeout(T(1))).IsEqualTo(17);
    }

    [Test]
    [Transports(Type.Tcp, Type.WebSocket)]
    public async Task Try_ServerProxyToCaller_ReturnsValue(Type type)
    {
        var (server, client, clientNexus) = CreateServerClient(CreateServerConfig(type), CreateClientConfig(type));
        var outcome = new TaskCompletionSource<NexusResult<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        clientNexus.ClientTaskValueWithParamEvent = (_, data) => new ValueTask<int>(data + 1);
        server.OnNexusCreated = nexus => nexus.ServerTaskEvent = async n =>
            outcome.TrySetResult(await n.Context.Clients.Caller.Try.ClientTaskValueWithParam(41));
        await server.StartAsync().Timeout(T(TestTimeouts.Connect));
        await client.ConnectAsync().Timeout(T(TestTimeouts.Connect));

        await client.Proxy.ServerTask().AsTask().Timeout(T(1));

        var result = await outcome.Task.Timeout(T(1));
        await Assert.That(result.State).IsEqualTo(NexusResultState.Success);
        await Assert.That(result.Value).IsEqualTo(42);
    }

    [Test]
    [Transports(Type.Tcp)]
    public async Task Try_ResultOnMultipleSessions_ReportsLocalFailure(Type type)
    {
        var (server, client, clientNexus) = CreateServerClient(CreateServerConfig(type), CreateClientConfig(type));
        var outcome = new TaskCompletionSource<NexusResult<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thrown = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        clientNexus.ClientTaskValueEvent = _ => new ValueTask<int>(1);
        server.OnNexusCreated = nexus => nexus.ServerTaskEvent = async n =>
        {
            var all = n.Context.Clients.All;

            // Sent to every session, but no single result can be returned.
            outcome.TrySetResult(await all.Try.ClientTaskValue());
            try
            {
                await all.ClientTaskValue();
                thrown.TrySetResult(null);
            }
            catch (Exception e)
            {
                thrown.TrySetResult(e);
            }
        };
        await server.StartAsync().Timeout(T(TestTimeouts.Connect));
        await client.ConnectAsync().Timeout(T(TestTimeouts.Connect));

        await client.Proxy.ServerTask().AsTask().Timeout(T(1));

        var result = await outcome.Task.Timeout(T(1));
        await Assert.That(result.State).IsEqualTo(NexusResultState.LocalFailure);
        await Assert.That(result.Error).IsTypeOf<InvalidOperationException>();

        var exception = await thrown.Task.Timeout(T(1));
        await Assert.That(exception).IsTypeOf<InvalidOperationException>();
        await Assert.That(exception!.Message).IsEqualTo(result.Error!.Message);
    }

    // ----- Every invocation id held -----

    private const string IdsExhaustedMessage = "All invocation IDs exhausted";

    private static void ReserveAllIds(ISessionInvocationStateManager manager)
    {
        for (var i = 0; i <= ushort.MaxValue; i++)
            manager.GetNextId(true);
    }

    private static void ReleaseAllIds(ISessionInvocationStateManager manager)
    {
        for (var i = 0; i <= ushort.MaxValue; i++)
            manager.ReleaseId((ushort)i);
    }

    /// <summary>Counts the credits the manager takes and gives back.</summary>
    private sealed class CreditCountingSession : SessionManagement.MockNexusSession, INexusSession
    {
        public int Taken;
        public int Returned;

        ValueTask<bool> INexusSession.TakeInvocationCredit(CancellationToken cancellationToken, TimeSpan? creditTimeout)
        {
            Interlocked.Increment(ref Taken);
            return new ValueTask<bool>(true);
        }

        void INexusSession.ReturnUnsentInvocationCredit() => Interlocked.Increment(ref Returned);
    }

    [Test]
    public async Task IdsExhausted_TryReportsLocalFailure_ThrowingThrows_CreditReturned()
    {
        var session = new CreditCountingSession();
        var manager = new SessionInvocationStateManager(new NexNet.Pools.PoolManager(), null, session);
        ReserveAllIds(manager);

        var tryState = RegisteredInvocationState<int>.Rent();
        var tryVersion = tryState.Version;
        await manager.InvokeMethodWithResultCore(tryState, 0, Memory<byte>.Empty, session);
        var result = await new ValueTask<NexusResult<int>>(tryState, tryVersion).AsTask().Timeout(T(1));
        await Assert.That(result.State).IsEqualTo(NexusResultState.LocalFailure);
        await Assert.That(result.Error).IsTypeOf<InvalidOperationException>();
        await Assert.That(result.Error!.Message).IsEqualTo(IdsExhaustedMessage);
        await Assert.That(Assert.Throws<InvalidOperationException>(() => result.GetValueOrThrow())).IsSameReferenceAs(result.Error);

        var voidState = RegisteredInvocationState.Rent();
        var voidVersion = voidState.Version;
        await manager.InvokeMethodWithResultCore(voidState, 0, Memory<byte>.Empty, session);
        var thrown = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await new ValueTask(voidState, voidVersion).AsTask().Timeout(T(1)));
        await Assert.That(thrown!.Message).IsEqualTo(IdsExhaustedMessage);

        // Both took a credit and gave it back; nothing was registered or sent.
        await Assert.That(session.Taken).IsEqualTo(2);
        await Assert.That(session.Returned).IsEqualTo(2);
        await Assert.That(manager.OutstandingCount).IsEqualTo(0);
        await Assert.That(session.SentMessages.Count).IsEqualTo(0);

        // Once an id is free again, the next call takes it.
        manager.ReleaseId(1);
        var next = RegisteredInvocationState<int>.Rent();
        await manager.InvokeMethodWithResultCore(next, 0, Memory<byte>.Empty, session);
        await Assert.That(next.InvocationId).IsEqualTo((ushort)1);
        await Assert.That(session.Returned).IsEqualTo(2);
        await Assert.That(session.SentMessages.Count).IsEqualTo(1);
    }

    [Test]
    [Transports(Type.Tcp)]
    public async Task Try_IdsExhausted_ReportsLocalFailure_ThrowingThrows_SessionUsable(Type type)
    {
        var serverConfig = CreateServerConfig(type);

        // One credit: a call after the failures completes only if the failed calls gave their credit back.
        serverConfig.InvocationCredits = 1;
        var (server, client, _) = CreateServerClient(serverConfig, CreateClientConfig(type));
        server.OnNexusCreated = nexus =>
        {
            nexus.ServerTaskValueWithParamEvent = (_, data) => new ValueTask<int>(data * 2);
            nexus.ServerTaskEvent = _ => ValueTask.CompletedTask;
        };
        await server.StartAsync().Timeout(T(TestTimeouts.Connect));
        await client.ConnectAsync().Timeout(T(TestTimeouts.Connect));

        var manager = client.Session!.SessionInvocationStateManager;
        ReserveAllIds(manager);

        var result = await client.Proxy.Try.ServerTaskValueWithParam(1).AsTask().Timeout(T(1));
        await Assert.That(result.State).IsEqualTo(NexusResultState.LocalFailure);
        await Assert.That(result.Error!.Message).IsEqualTo(IdsExhaustedMessage);

        var voidResult = await client.Proxy.Try.ServerTask().AsTask().Timeout(T(1));
        await Assert.That(voidResult.State).IsEqualTo(NexusResultState.LocalFailure);
        var fromResult = Assert.Throws<InvalidOperationException>(() => voidResult.ThrowIfFailed());
        await Assert.That(fromResult!.Message).IsEqualTo(IdsExhaustedMessage);

        var thrown = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await client.Proxy.ServerTaskValueWithParam(1).AsTask().Timeout(T(1)));
        await Assert.That(thrown!.Message).IsEqualTo(IdsExhaustedMessage);
        var thrownVoid = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await client.Proxy.ServerTask().AsTask().Timeout(T(1)));
        await Assert.That(thrownVoid!.Message).IsEqualTo(IdsExhaustedMessage);

        await Assert.That(client.Session!.GetSnapshot().Invocations.OutboundCredits).IsEqualTo(1);

        ReleaseAllIds(manager);
        await Assert.That(await client.Proxy.ServerTaskValueWithParam(21).AsTask().Timeout(T(1))).IsEqualTo(42);
        await Assert.That(client.State).IsEqualTo(ConnectionState.Connected);
    }

    // ----- Entry points the generated surface does not reach -----

    // Method IDs of IServerNexus (declaration order; no [NexusMethod] IDs).
    private const ushort ServerVoidWithParamId = 1;
    private const ushort ServerTaskValueWithParamId = 5;

    private static Memory<byte> IntArgs(params int[] values)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new MsgPackWriter(buffer);
        writer.WriteArrayHeader(values.Length);
        foreach (var value in values)
            writer.Write(value);
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    [Test]
    [Transports(Type.Tcp)]
    public async Task TryEntryPoints_MemoryOverloads(Type type)
    {
        // The generated surface passes pooled buffers; the Memory overloads are public API of IProxyInvoker too.
        var (server, client, _) = CreateServerClient(CreateServerConfig(type), CreateClientConfig(type));
        var received = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.OnNexusCreated = nexus =>
        {
            nexus.ServerTaskValueWithParamEvent = (_, data) => new ValueTask<int>(data * 2);
            nexus.ServerVoidWithParamEvent = (_, id) => received.TrySetResult(id);
        };
        await server.StartAsync().Timeout(T(TestTimeouts.Connect));
        await client.ConnectAsync().Timeout(T(TestTimeouts.Connect));

        IProxyInvoker invoker = client.Proxy;
        var result = await invoker.ProxyTryInvokeAndWaitForResultCore<int>(ServerTaskValueWithParamId, IntArgs(21)).AsTask().Timeout(T(1));
        await Assert.That(result.Value).IsEqualTo(42);

        var send = await invoker.ProxyTryInvokeMethodCore(ServerVoidWithParamId, IntArgs(3), InvocationFlags.None).AsTask().Timeout(T(1));
        await Assert.That(send.State).IsEqualTo(NexusSendState.Sent);
        await Assert.That(await received.Task.Timeout(T(1))).IsEqualTo(3);

        var arguments = new byte[client.Session!.SendMaxMessageSize + 1];
        var tooLarge = await invoker.ProxyTryInvokeMethodCore(ServerVoidWithParamId, arguments, InvocationFlags.None).AsTask().Timeout(T(1));
        await Assert.That(tooLarge.State).IsEqualTo(NexusSendState.TooLarge);
        await Assert.That(tooLarge.Error).IsTypeOf<NexusMessageTooLargeException>();
    }

    // IServerNexus.ServerData(byte[]), sent here as a fire-and-forget invocation: IServerNexus has no fire-and-forget
    // method with a byte[] argument.
    private const ushort ServerDataId = 11;

    private static Memory<byte> BytesArgs(byte[] value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new MsgPackWriter(buffer);
        writer.WriteArrayHeader(1);
        writer.WriteBinary(value);
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    [Test]
    [Transports(Type.Tcp)]
    public async Task Try_FireAndForgetStreamedArgumentRefusedBusy_ReportsLocalFailure_ThrowingReturns(Type type)
    {
        // Same budget as LargeValueTests: a held 900 KiB argument leaves no room for a second, so the server refuses
        // the next one with MessageAbort Busy.
        var serverConfig = CreateServerConfig(type);
        serverConfig.MaxMessageSize = 1024 * 1024;
        serverConfig.InvocationCredits = 4;
        serverConfig.MaxPipes = 1;
        serverConfig.PipeWindow = 64 * 1024;
        serverConfig.SessionBudget = 1536 * 1024;

        // While set, the client holds each argument chunk until the refusal released the call's id, so the refusal
        // always arrives while the stream is in progress.
        var holdChunks = 0;
        var clientConfig = CreateClientConfig(type);
        ISessionInvocationStateManager? manager = null;
        clientConfig.InternalOnSend = (_, frame) =>
        {
            if (Volatile.Read(ref holdChunks) == 0 || frame[0] != (byte)MessageType.MessageChunk)
                return;

            // One id stays reserved by the held echo call.
            var deadline = Environment.TickCount64 + 5000;
            while (manager!.ReservedIdCount > 1 && Environment.TickCount64 < deadline)
                Thread.Sleep(1);
        };

        var (server, client, _) = CreateServerClient(serverConfig, clientConfig);
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new System.Collections.Concurrent.ConcurrentQueue<int>();
        server.OnNexusCreated = nexus =>
        {
            nexus.ServerEchoEvent = async (_, data) =>
            {
                holding.TrySetResult();
                await hold.Task;
                return data;
            };
            nexus.ServerDataEvent = (_, data) =>
            {
                received.Enqueue(data.Length);
                return ValueTask.CompletedTask;
            };
        };
        await server.StartAsync().Timeout(T(TestTimeouts.Connect));
        await client.ConnectAsync().Timeout(T(TestTimeouts.Connect));
        manager = client.Session!.SessionInvocationStateManager;
        IProxyInvoker invoker = client.Proxy;

        // The method id is ServerData's: a small fire-and-forget call reaches it.
        var small = await invoker.ProxyTryInvokeMethodCore(ServerDataId, BytesArgs(new byte[3]), InvocationFlags.None).AsTask().Timeout(T(1));
        await Assert.That(small.State).IsEqualTo(NexusSendState.Sent);
        await WaitUntil(() => received.Count == 1, T(1));

        var first = client.Proxy.ServerEcho(new byte[900 * 1024]).AsTask();
        await holding.Task.Timeout(T(5));

        Volatile.Write(ref holdChunks, 1);
        var refused = await invoker.ProxyTryInvokeMethodCore(ServerDataId, BytesArgs(new byte[900 * 1024]), InvocationFlags.None).AsTask().Timeout(T(5));
        await Assert.That(refused.State).IsEqualTo(NexusSendState.LocalFailure);
        await Assert.That(refused.Error).IsTypeOf<NexusBusyException>();
        await Assert.That(Assert.Throws<NexusBusyException>(() => refused.ThrowIfFailed())).IsSameReferenceAs(refused.Error);

        // The throwing surface returns as it did before the Try surface: the invocation was written.
        await invoker.ProxyInvokeMethodCore(ServerDataId, BytesArgs(new byte[900 * 1024]), InvocationFlags.None).AsTask().Timeout(T(5));
        Volatile.Write(ref holdChunks, 0);

        // Neither refused argument ran; the session is fine.
        hold.SetResult();
        await Assert.That(await first.Timeout(T(5))).Count().IsEqualTo(900 * 1024);
        var after = await invoker.ProxyTryInvokeMethodCore(ServerDataId, BytesArgs(new byte[900 * 1024]), InvocationFlags.None).AsTask().Timeout(T(5));
        await Assert.That(after.State).IsEqualTo(NexusSendState.Sent);
        await WaitUntil(() => received.Count == 2, T(5));
        await Assert.That(received.ToArray()).IsEquivalentTo(new[] { 3, 900 * 1024 });
        await Assert.That(client.State).IsEqualTo(ConnectionState.Connected);
    }

    public sealed class ThrowingValue;

    private sealed class FormatterFailureException() : Exception(Text)
    {
        public const string Text = "Formatter failed on purpose.";
    }

    private sealed class ThrowingFormatter : NexusFormatter<ThrowingValue>
    {
        public override void Serialize(ref MsgPackWriter writer, ThrowingValue? value) => writer.WriteNil();

        public override void Deserialize(ref MsgPackReader reader, ref ThrowingValue? value)
            => throw new FormatterFailureException();
    }
}
