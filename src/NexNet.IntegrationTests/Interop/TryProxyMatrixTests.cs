using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using System.Threading.Channels;
using NexNet.Interop;
using NexNet.Interop.Hosts;
using NexNet.Interop.Remote;
using NexNet.InteropServer;
using NexNet.Internals;
using NexNet.Invocation;
using NexNet.Messages;
using NexNet.Serialization;
using NexNet.TestNexus.Interop;
using NexNet.Transports;

#pragma warning disable VSTHRD200

namespace NexNet.IntegrationTests.Interop;

/// <summary>
/// The Try surface on every client language (control protocol op <c>tryInvoke</c>, section 6.5.1): the client under
/// test calls the C# interop server through its remote proxy's <c>Try</c> member, and each failure must report the
/// state, disconnect reason and <c>thrown</c> kind of the expected-results table. Where the table names a
/// <c>thrown</c> kind, the throwing surface (op <c>invoke</c>) is called for the same failure and must fail with that
/// kind too.
/// </summary>
[ClassDataSource<LanguageHostPool>(Shared = SharedType.PerTestSession)]
internal class TryProxyMatrixTests(LanguageHostPool hosts) : MatrixTestBase(hosts)
{
    private const int Success = 0;
    private const int RemoteError = 1;
    private const int Unauthorized = 2;
    private const int Canceled = 3;
    private const int Disconnected = 4;
    private const int NotConnected = 5;
    private const int TooLarge = 6;
    private const int LocalFailure = 7;

    /// <summary>The smallest <see cref="ConfigBase.MaxMessageSize"/>; the TooLarge test sets it on the server.</summary>
    private const int SmallMaxMessageSize = 64 * 1024;

    private sealed class Session(
        InteropServer<InteropServerNexus, InteropServerNexus.ClientProxy> server,
        IClientUnderTest client,
        ChannelReader<InteropServerNexus> nexuses,
        ChannelReader<ushort> invocations) : IAsyncDisposable
    {
        public InteropServer<InteropServerNexus, InteropServerNexus.ClientProxy> Server { get; } = server;

        public IClientUnderTest Client { get; } = client;

        public Remote_IInteropServerNexus Proxy => Client.Proxy<Remote_IInteropServerNexus>();

        /// <summary>The server nexus of each session, in connect order.</summary>
        public ChannelReader<InteropServerNexus> Nexuses { get; } = nexuses;

        /// <summary>The invocation id of each invocation the server receives.</summary>
        public ChannelReader<ushort> Invocations { get; } = invocations;

        /// <summary>Asserts the client's leak audit, then disposes the client and the server.</summary>
        public async Task EndAsync()
        {
            try
            {
                await MatrixTestBase.EndAsync(Client);
            }
            finally
            {
                await DisposeAsync();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await Client.DisposeAsync();
            await Server.DisposeAsync();
        }
    }

    /// <summary>Starts an interop server, then creates and connects the client of <paramref name="target"/>.</summary>
    private static async Task<Session> ConnectInteropAsync(
        ClientTarget target,
        Action<InteropServerOptions>? options = null,
        Action<ClientSpec>? configure = null)
    {
        target.SkipIfUnsupported();
        var nexuses = Channel.CreateUnbounded<InteropServerNexus>();
        var invocations = Channel.CreateUnbounded<ushort>();
        var serverOptions = new InteropServerOptions
        {
            ConfigureEndpoint = (_, config) => ServerTaps.OnReceive(config, (_, frame) =>
            {
                if (frame.Type == MessageType.Invocation)
                    invocations.Writer.TryWrite(TestSerialization.DeserializeMessage<InvocationMessage>(frame.Body).InvocationId);
            }),
        };
        options?.Invoke(serverOptions);

        var server = await InteropServerHost.StartAsync<InteropServerNexus, InteropServerNexus.ClientProxy>(() =>
        {
            var nexus = new InteropServerNexus();
            nexuses.Writer.TryWrite(nexus);
            return nexus;
        }, serverOptions).Timeout(T(TestTimeouts.Connect));

        try
        {
            var spec = ClientSpec.ForEndpoint(server.Endpoints, target.Transport);
            configure?.Invoke(spec);
            var client = await MatrixTestBase.ConnectAsync<InteropClientNexus, InteropClientNexus.ServerProxy>(target, spec);
            return new Session(server, client, nexuses.Reader, invocations.Reader);
        }
        catch
        {
            await server.DisposeAsync();
            throw;
        }
    }

    /// <summary>The error kind (control protocol section 8) of the exception <paramref name="call"/> fails with.</summary>
    private static async Task<string?> ThrownKindAsync(Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (Exception e)
        {
            return ControlErrors.FromException(e)["kind"]?.GetValue<string>();
        }

        Assert.Fail("The throwing surface did not throw.");
        return null;
    }

    /// <summary>Asserts a failed result's state, name and <c>thrown</c> kind, and the members that state leaves null.</summary>
    private static async Task AssertFailure(RemoteTryResult result, int state, string name, string thrownKind)
    {
        await Assert.That(result.State).IsEqualTo(state).Because(result.ToString());
        await Assert.That(result.Name).IsEqualTo(name);
        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Result).IsNull();
        await Assert.That(result.Error).IsNotNull();
        await Assert.That(result.ThrownKind).IsEqualTo(thrownKind);
        if (state != Disconnected)
            await Assert.That(result.DisconnectReason).IsNull();
        if (state != RemoteError)
        {
            await Assert.That(result.RemoteErrorCode).IsNull();
            await Assert.That(result.RemoteMessage).IsNull();
        }
    }

    /// <summary>Asserts a success: state 0 with <paramref name="name"/> and no error, reason or <c>thrown</c>.</summary>
    private static async Task AssertSuccess(RemoteTryResult result, string name)
    {
        await Assert.That(result.State).IsEqualTo(Success).Because(result.ToString());
        await Assert.That(result.Name).IsEqualTo(name);
        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Error).IsNull();
        await Assert.That(result.DisconnectReason).IsNull();
        await Assert.That(result.Thrown).IsNull();
    }

    [Test]
    [ClientMatrix(Transports = [ClientTransport.Tcp, ClientTransport.WebSocket])]
    public async Task Success_ReportsTheValue_AndSentForAFireAndForgetMethod(ClientTarget target)
    {
        var session = await ConnectInteropAsync(target);
        var proxy = session.Proxy;

        var echoed = await proxy.Try.EchoInt32(41).AsTask().Timeout(T(1));
        await AssertSuccess(echoed, "Success");
        await Assert.That(echoed.Value).IsEqualTo(41);

        var text = await proxy.Try.EchoString(null).AsTask().Timeout(T(1));
        await AssertSuccess(text, "Success");
        await Assert.That(text.Value).IsNull();

        await AssertSuccess(await proxy.Try.Ping().AsTask().Timeout(T(1)), "Success");

        var sent = await proxy.Try.Notify("one").AsTask().Timeout(T(1));
        await AssertSuccess(sent, "Sent");
        await Assert.That(await proxy.WaitNotificationsAsync(1, TimeSpan.FromSeconds(5))).IsEquivalentTo(new[] { "one" });

        await session.EndAsync();
    }

    [Test]
    [ClientMatrix(Transports = [ClientTransport.Tcp, ClientTransport.WebSocket])]
    public async Task RemoteError_CarriesCodeAndMessage_ThrowingFailsWithRemoteInvocation(ClientTarget target)
    {
        var session = await ConnectInteropAsync(target);
        var proxy = session.Proxy;

        var coded = await proxy.Try.ThrowWithCode(42, "boom").AsTask().Timeout(T(1));
        await AssertFailure(coded, RemoteError, "RemoteError", "RemoteInvocation");
        await Assert.That(coded.RemoteErrorCode).IsEqualTo(42);
        await Assert.That(coded.RemoteMessage).IsEqualTo("boom");
        await Assert.That(coded.Error!["size"]).IsNull();
        await Assert.That(coded.Error!["cause"]).IsNull();

        // Without an application error and with the default RemoteExceptionDetail, the server sends no detail.
        var plain = await proxy.Try.Throw("hidden").AsTask().Timeout(T(1));
        await AssertFailure(plain, RemoteError, "RemoteError", "RemoteInvocation");
        await Assert.That(plain.RemoteErrorCode).IsNull();

        await Assert.That(await ThrownKindAsync(() => proxy.ThrowWithCode(42, "boom").AsTask().Timeout(T(1))))
            .IsEqualTo("RemoteInvocation");
        await Assert.That(await ThrownKindAsync(() => proxy.Throw("hidden").AsTask().Timeout(T(1)))).IsEqualTo("RemoteInvocation");

        // The session is still usable.
        await AssertSuccess(await proxy.Try.EchoInt32(1).AsTask().Timeout(T(1)), "Success");
        await session.EndAsync();
    }

    [Test]
    [ClientMatrix(Transports = [ClientTransport.Tcp, ClientTransport.WebSocket])]
    public async Task Unauthorized_ForTheReaderIdentity_ThrowingFailsWithUnauthorized(ClientTarget target)
    {
        var session = await ConnectInteropAsync(
            target,
            options => options.TokenValidator = (token, _) => ValueTask.FromResult<IIdentity?>(
                new DefaultIdentity { DisplayName = token == null ? null : Encoding.UTF8.GetString(token.Value.Span) }),
            spec => spec.AuthToken = InteropServerNexus.ReaderIdentity);
        var proxy = session.Proxy;

        var secret = await proxy.Try.ReadSecret().AsTask().Timeout(T(1));
        await AssertSuccess(secret, "Success");
        await Assert.That(secret.Value).IsEqualTo(InteropServerNexus.Secret);

        await AssertFailure(await proxy.Try.AdminEcho(1).AsTask().Timeout(T(1)), Unauthorized, "Unauthorized", "Unauthorized");
        await Assert.That(await ThrownKindAsync(() => proxy.AdminEcho(1).AsTask().Timeout(T(1)))).IsEqualTo("Unauthorized");
        await session.EndAsync();
    }

    [Test]
    [ClientMatrix(Transports = [ClientTransport.Tcp, ClientTransport.WebSocket])]
    public async Task Canceled_BeforeSend_ReportsCanceled_AndNothingIsSent(ClientTarget target)
    {
        var session = await ConnectInteropAsync(target);
        var proxy = session.Proxy;

        using (var canceled = new CancellationTokenSource())
        {
            await canceled.CancelAsync();
            await AssertFailure(await proxy.Try.Delay(10, 1, canceled.Token).AsTask().Timeout(T(1)), Canceled, "Canceled", "Canceled");
            await Assert.That(await ThrownKindAsync(() => proxy.Delay(10, 1, canceled.Token).AsTask().Timeout(T(1)))).IsEqualTo("Canceled");
        }

        // Neither call reached the server; the next one does.
        await AssertSuccess(await proxy.Try.EchoInt32(1).AsTask().Timeout(T(1)), "Success");
        await Assert.That(session.Invocations.TryRead(out _)).IsTrue();
        await Assert.That(session.Invocations.TryRead(out _)).IsFalse();
        await session.EndAsync();
    }

    [Test]
    [ClientMatrix(Transports = [ClientTransport.Tcp, ClientTransport.WebSocket])]
    public async Task Canceled_AfterSend_ReportsCanceled(ClientTarget target)
    {
        var session = await ConnectInteropAsync(target);
        var proxy = session.Proxy;

        // A host-side timer, and a token the test cancels once the server has the call.
        await AssertFailure(await proxy.Try.Delay(60_000, 1, RemoteCancel.After(100)).AsTask().Timeout(T(5)), Canceled, "Canceled", "Canceled");
        await session.Invocations.ReadAsync().AsTask().Timeout(T(1));

        using (var cts = new CancellationTokenSource())
        {
            var call = proxy.Try.Delay(60_000, 2, cts.Token).AsTask();
            await session.Invocations.ReadAsync().AsTask().Timeout(T(1));
            await cts.CancelAsync();
            await AssertFailure(await call.Timeout(T(5)), Canceled, "Canceled", "Canceled");
        }

        await Assert.That(await ThrownKindAsync(() => proxy.Delay(60_000, 3, RemoteCancel.After(100)).AsTask().Timeout(T(5))))
            .IsEqualTo("Canceled");

        await AssertSuccess(await proxy.Try.EchoInt32(1).AsTask().Timeout(T(1)), "Success");
        await session.EndAsync();
    }

    [Test]
    [ClientMatrix(Transports = [ClientTransport.Tcp, ClientTransport.WebSocket])]
    public async Task Disconnected_ServerEndsTheSessionMidCall_ReportsTheReason(ClientTarget target)
    {
        // The Try surface.
        var session = await ConnectInteropAsync(target);
        var nexus = await session.Nexuses.ReadAsync().AsTask().Timeout(T(1));
        var call = session.Proxy.Try.Delay(60_000, 1, CancellationToken.None).AsTask();
        await session.Invocations.ReadAsync().AsTask().Timeout(T(1));
        await nexus.Context.DisconnectAsync().Timeout(T(1));

        var result = await call.Timeout(T(5));
        await AssertFailure(result, Disconnected, "Disconnected", "Canceled");
        await Assert.That(result.DisconnectReason).IsEqualTo(nameof(DisconnectReason.Graceful));
        await session.EndAsync();

        // The throwing surface, for the same failure.
        var throwing = await ConnectInteropAsync(target);
        var throwingNexus = await throwing.Nexuses.ReadAsync().AsTask().Timeout(T(1));
        var throwingCall = ThrownKindAsync(() => throwing.Proxy.Delay(60_000, 1, CancellationToken.None).AsTask().Timeout(T(5)));
        await throwing.Invocations.ReadAsync().AsTask().Timeout(T(1));
        await throwingNexus.Context.DisconnectAsync().Timeout(T(1));
        await Assert.That(await throwingCall).IsEqualTo("Canceled");
        await throwing.EndAsync();
    }

    [Test]
    [ClientMatrix(Transports = [ClientTransport.Tcp, ClientTransport.WebSocket])]
    public async Task NotConnected_AfterDisconnect_ReportsNotConnected_ThrowingFailsWithDisconnected(ClientTarget target)
    {
        var session = await ConnectInteropAsync(target);
        var proxy = session.Proxy;
        await session.Client.DisconnectAsync().Timeout(T(TestTimeouts.Connect));

        await AssertFailure(await proxy.Try.EchoInt32(1).AsTask().Timeout(T(1)), NotConnected, "NotConnected", "Disconnected");
        await AssertFailure(await proxy.Try.Ping().AsTask().Timeout(T(1)), NotConnected, "NotConnected", "Disconnected");
        await AssertFailure(await proxy.Try.Notify("lost").AsTask().Timeout(T(1)), NotConnected, "NotConnected", "Disconnected");
        await Assert.That(await ThrownKindAsync(() => proxy.EchoInt32(1).AsTask().Timeout(T(1)))).IsEqualTo("Disconnected");
        await session.EndAsync();
    }

    [Test]
    [ClientMatrix(Transports = [ClientTransport.Tcp, ClientTransport.WebSocket])]
    public async Task TooLarge_ArgumentsAboveTheServersMaxMessageSize_NothingIsSent(ClientTarget target)
    {
        var session = await ConnectInteropAsync(target, options =>
        {
            var tap = options.ConfigureEndpoint;
            options.ConfigureEndpoint = (kind, config) =>
            {
                tap?.Invoke(kind, config);
                config.MaxMessageSize = SmallMaxMessageSize;
            };
        });
        var proxy = session.Proxy;
        var data = new byte[SmallMaxMessageSize * 2];

        var result = await proxy.Try.EchoBytes(data).AsTask().Timeout(T(5));
        await AssertFailure(result, TooLarge, "TooLarge", "TooLarge");
        await Assert.That(result.Error!["code"]).IsNull();
        await AssertFailure(await proxy.Try.Notify(new string('x', SmallMaxMessageSize * 2)).AsTask().Timeout(T(5)), TooLarge, "TooLarge", "TooLarge");
        await Assert.That(await ThrownKindAsync(() => proxy.EchoBytes(data).AsTask().Timeout(T(5)))).IsEqualTo("TooLarge");

        // Nothing reached the server, and the session is still usable.
        await AssertSuccess(await proxy.Try.EchoInt32(1).AsTask().Timeout(T(1)), "Success");
        await Assert.That(session.Invocations.TryRead(out _)).IsTrue();
        await Assert.That(session.Invocations.TryRead(out _)).IsFalse();
        await session.EndAsync();
    }

    [Test]
    [ClientMatrix(Transports = [ClientTransport.Tcp, ClientTransport.WebSocket])]
    public async Task LocalFailure_InvalidResultState_ReportsLocalFailure_ThrowingFailsWithTheStoredErrorsKind(ClientTarget target)
    {
        var session = await ConnectInteropAsync(target);
        var nexus = await session.Nexuses.ReadAsync().AsTask().Timeout(T(1));
        var proxy = session.Proxy;
        var serverSession = (NexusSession<InteropServerNexus, InteropServerNexus.ClientProxy>)nexus.SessionContext.Session;

        // The server answers this call only after a minute; an injected result with state Unset completes it first.
        var call = proxy.Try.Delay(60_000, 1, CancellationToken.None).AsTask();
        var id = await session.Invocations.ReadAsync().AsTask().Timeout(T(1));
        await serverSession.InternalSendRawAsync(UnsetResultFrame(id)).AsTask().Timeout(T(1));

        var result = await call.Timeout(T(5));
        await AssertFailure(result, LocalFailure, "LocalFailure", result.Error?["cause"]?["kind"]?.GetValue<string>() ?? "<no cause>");
        await Assert.That(result.Error!["cause"]).IsNotNull();

        // The throwing surface fails with the kind of the stored error.
        var throwingCall = ThrownKindAsync(() => proxy.Delay(60_000, 2, CancellationToken.None).AsTask().Timeout(T(5)));
        var throwingId = await session.Invocations.ReadAsync().AsTask().Timeout(T(1));
        await serverSession.InternalSendRawAsync(UnsetResultFrame(throwingId)).AsTask().Timeout(T(1));
        await Assert.That(await throwingCall).IsEqualTo(result.ThrownKind);

        // No further call: the server still runs both Delay calls, which hold the session's concurrent invocations.
        await session.EndAsync();
    }

    /// <summary>An InvocationResult frame <c>[id, Unset]</c>: a result state no runtime completes a call with.</summary>
    private static byte[] UnsetResultFrame(ushort invocationId)
    {
        var body = new ArrayBufferWriter<byte>();
        var writer = new MsgPackWriter(body);
        writer.WriteArrayHeader(2);
        writer.Write(invocationId);
        writer.Write((byte)InvocationResultMessage.StateType.Unset);
        writer.Flush();
        var frame = new byte[3 + body.WrittenCount];
        frame[0] = (byte)MessageType.InvocationResult;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(1), (ushort)body.WrittenCount);
        body.WrittenSpan.CopyTo(frame.AsSpan(3));
        return frame;
    }
}
