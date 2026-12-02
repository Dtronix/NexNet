using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using NexNet.Collections.Lists;
using NexNet.Pools;
using NexNet.Internals;
using NexNet.Logging;
using NexNet.Messages;
using NexNet.Serialization;
using NexNet.Pipes;
using NexNet.Transports;
using NexNet.Diagnostics;

namespace NexNet.Invocation;

/// <summary>
/// Base for proxy invocations and handling of return and cancellations.
/// </summary>
public abstract class ProxyInvocationBase : IProxyInvoker
{
    private const string CanNotInvokeDuplexPipeMessage = $"Can not invoke method with {nameof(INexusDuplexPipe)} on multiple connections";
    private const string SessionManagerNullMessage = "Session manager is null where it should not be.  Usually an indication that a server invocation is being attempted on the client.";

    private PoolManager _poolManager = null!;
    private ProxyInvocationMode _mode;
    private long[]? _modeClientArguments;
    private string[]? _modeGroupArguments;
    private INexusSession? _session;
    private IServerSessionManager? _sessionManager;
    private IInvocationRouter? _invocationRouter;

    internal PoolManager PoolManager
    {
        get => _poolManager;
        set => _poolManager = value;
    }

    /// <inheritdoc />
    INexusLogger? IProxyInvoker.Logger => _session?.Logger;

    void IProxyInvoker.Configure(
        INexusSession? session,
        IServerSessionManager? sessionManager,
        ProxyInvocationMode mode,
        object? modeArguments)
    {
        _session = session;

        // Sets all the proxy session required configurations for all clients.
        if(_session?.IsServer == false)
            session?.CollectionManager.SetClientProxySession(this, session);

        // If the sessionManager is null, this is a client session.
        _sessionManager = sessionManager;
        _invocationRouter = sessionManager?.Router;
        _mode = mode;

        switch (mode)
        {
            case ProxyInvocationMode.Client:
                _modeClientArguments = Unsafe.As<long[]>(modeArguments!);
                break;

            case ProxyInvocationMode.Clients:
                _modeClientArguments = Unsafe.As<long[]>(modeArguments!);
                break;

            case ProxyInvocationMode.AllExcept:
                _modeClientArguments = Unsafe.As<long[]>(modeArguments!);
                break;
            
            //case ProxyInvocationMode.Group:
            //    _modeGroupArguments = Unsafe.As<string[]>(modeArguments!);
            //    break;

            case ProxyInvocationMode.Groups:
            case ProxyInvocationMode.GroupsExceptCaller:
                _modeGroupArguments = Unsafe.As<string[]>(modeArguments!);
                break;

            case ProxyInvocationMode.Caller:
                // No arguments.
                break;

            case ProxyInvocationMode.Others:
                // No arguments.
                break;

            case ProxyInvocationMode.All:
                // No arguments.
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(mode), mode, null);
        }
    }

    /// <inheritdoc />
    ValueTask IProxyInvoker.ProxyInvokeMethodCore(ushort methodId, Memory<byte> serializedArguments, InvocationFlags flags)
        => ProxyInvokeMethodCoreInternal(methodId, serializedArguments, flags, null);

    /// <inheritdoc />
    ValueTask IProxyInvoker.ProxyInvokeMethodCore(ushort methodId, PooledArrayBufferWriter serializedArguments, InvocationFlags flags)
        => ProxyInvokeMethodCoreInternal(methodId, serializedArguments.WrittenMemory, flags, serializedArguments);

    /// <inheritdoc />
    ValueTask<NexusSendResult> IProxyInvoker.ProxyTryInvokeMethodCore(ushort methodId, Memory<byte> serializedArguments, InvocationFlags flags)
        => ProxyTryInvokeMethodCoreInternal(methodId, serializedArguments, flags, null);

    /// <inheritdoc />
    ValueTask<NexusSendResult> IProxyInvoker.ProxyTryInvokeMethodCore(ushort methodId, PooledArrayBufferWriter serializedArguments, InvocationFlags flags)
        => ProxyTryInvokeMethodCoreInternal(methodId, serializedArguments.WrittenMemory, flags, serializedArguments);

    // Throwing view of SendCore. When the send completes synchronously (the usual case) nothing is allocated; an
    // asynchronous send allocates one box, as the async method this replaced did.
    // A streamed argument the peer refuses is not reported here (as before the Try surface): the call has returned.
    private ValueTask ProxyInvokeMethodCoreInternal(ushort methodId, Memory<byte> serializedArguments, InvocationFlags flags, PooledArrayBufferWriter? argumentsOwner)
    {
        var send = SendCore(methodId, serializedArguments, flags, argumentsOwner, reportRefusal: false);
        if (!send.IsCompletedSuccessfully)
            return AwaitSend(send);

        var outcome = send.Result;
        if (IsSilentSendOutcome(outcome))
            return default;

        try
        {
            outcome.ThrowIfFailed();
            return default;
        }
        catch (Exception e)
        {
            return ValueTask.FromException(e);
        }
    }

    private static async ValueTask AwaitSend(ValueTask<NexusSendResult> send)
    {
        var outcome = await send.ConfigureAwait(false);
        if (!IsSilentSendOutcome(outcome))
            outcome.ThrowIfFailed();
    }

    // The throwing surface returns without an exception when the invocation was sent, and when the session ended
    // while it waited for credit (nothing was sent and nothing failed).
    private static bool IsSilentSendOutcome(in NexusSendResult outcome)
        => outcome.State == NexusSendState.Sent
           || (outcome.State == NexusSendState.Disconnected && outcome.Error == null);

    // Try view of SendCore. Never throws.
    private ValueTask<NexusSendResult> ProxyTryInvokeMethodCoreInternal(ushort methodId, Memory<byte> serializedArguments, InvocationFlags flags, PooledArrayBufferWriter? argumentsOwner)
    {
        var send = SendCore(methodId, serializedArguments, flags, argumentsOwner, reportRefusal: true);
        return send.IsCompletedSuccessfully
            ? new ValueTask<NexusSendResult>(send.Result)
            : AwaitTrySend(send);
    }

    // The pooled SendCore is read here once; the caller gets its own task.
    private static async ValueTask<NexusSendResult> AwaitTrySend(ValueTask<NexusSendResult> send)
        => await send.ConfigureAwait(false);

    /// <summary>
    /// Sends a fire-and-forget invocation and reports its outcome. Never throws: anything the throwing surface
    /// throws is the result's error.
    /// </summary>
    // reportRefusal: true (the Try view) reports a streamed argument the peer refused while it was being sent as
    // TooLarge or, for Busy, LocalFailure (the states Java and JavaScript report). False (the throwing view) reports it
    // as sent, as before the Try surface.
    // Pooled: read exactly once, by the throwing or the Try view.
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<NexusSendResult> SendCore(ushort methodId, Memory<byte> serializedArguments, InvocationFlags flags, PooledArrayBufferWriter? argumentsOwner, bool reportRefusal)
    {
        // Verify if we are on the server or client.  Server will use the _sessionManager and the client will use _session.
        if (_sessionManager == null && _session?.State != ConnectionState.Connected)
        {
            argumentsOwner?.Return();
            return new NexusSendResult(NexusSendState.NotConnected, null, DisconnectReason.None);
        }

        var message = _poolManager.Rent<InvocationMessage>();
        message.ArgumentsOwner = argumentsOwner;
        message.MethodId = methodId;
        message.Flags = InvocationFlags.IgnoreReturn | flags;
        message.InvocationId = 0;
        message.SetArguments(serializedArguments);

        try
        {
            switch (_mode)
            {
                case ProxyInvocationMode.Caller:
                {
                    var session = _session!;
                    if (serializedArguments.Length > session.SendMaxMessageSize)
                    {
                        message.Dispose();
                        return new NexusSendResult(NexusSendState.TooLarge,
                            new NexusMessageTooLargeException(serializedArguments.Length, session.SendMaxMessageSize),
                            DisconnectReason.None);
                    }

                    // An argument larger than one frame is streamed under its invocation ID, so it needs a tracked
                    // one even though no result comes back. Taken once the call has credit, so a call waiting for
                    // credit holds no ID (the same order as result calls).
                    var streamed = serializedArguments.Length > IInvocationMessage.MaxArgumentSize;
                    if (!streamed)
                    {
                        // False: the session ended while waiting for credit, and nothing was sent.
                        if (!await session.SendInvocation(message).ConfigureAwait(false))
                        {
                            message.Dispose();
                            return new NexusSendResult(NexusSendState.Disconnected, null, ReasonOf(session));
                        }

                        break;
                    }

                    // The session ended while waiting for credit: nothing is sent.
                    if (!await session.TakeInvocationCredit().ConfigureAwait(false))
                    {
                        message.Dispose();
                        return new NexusSendResult(NexusSendState.Disconnected, null, ReasonOf(session));
                    }

                    try
                    {
                        message.InvocationId = session.SessionInvocationStateManager.GetNextId(true);
                    }
                    catch (InvalidOperationException)
                    {
                        // Every id is held: nothing is sent, so the credit goes back. Reported as a local failure.
                        session.ReturnUnsentInvocationCredit();
                        throw;
                    }

                    try
                    {
                        await session.SendInvocationWithCredit(message).ConfigureAwait(false);
                    }
                    finally
                    {
                        session.SessionInvocationStateManager.ReleaseId(message.InvocationId);
                    }

                    // The peer refused the argument while it was streamed: the method will not run.
                    if (reportRefusal && message.ArgumentRefusal is { } refusal)
                    {
                        message.Dispose();
                        var refused = SessionInvocationStateManager.RefusedArgumentException(refusal, session.SendMaxMessageSize);
                        return refused is NexusMessageTooLargeException
                            ? new NexusSendResult(NexusSendState.TooLarge, refused, DisconnectReason.None)
                            : new NexusSendResult(NexusSendState.LocalFailure, refused, DisconnectReason.None);
                    }

                    break;
                }
                case ProxyInvocationMode.All:
                {
                    if ((flags & InvocationFlags.DuplexPipe) != 0)
                        throw new InvalidOperationException(CanNotInvokeDuplexPipeMessage);

                    if (_invocationRouter == null)
                        throw new InvalidOperationException(SessionManagerNullMessage);

                    await _invocationRouter.InvokeAllAsync(message).ConfigureAwait(false);
                    break;
                }
                case ProxyInvocationMode.Others:
                {
                    if ((flags & InvocationFlags.DuplexPipe) != 0)
                        throw new InvalidOperationException(CanNotInvokeDuplexPipeMessage);

                    if (_invocationRouter == null)
                        throw new InvalidOperationException(SessionManagerNullMessage);

                    await _invocationRouter.InvokeAllExceptAsync(message, _session!.Id).ConfigureAwait(false);
                    break;
                }

                case ProxyInvocationMode.Clients:
                {
                    if ((flags & InvocationFlags.DuplexPipe) != 0)
                        throw new InvalidOperationException(CanNotInvokeDuplexPipeMessage);

                    if (_invocationRouter == null)
                        throw new InvalidOperationException(SessionManagerNullMessage);

                    await _invocationRouter.InvokeClientsAsync(message, _modeClientArguments!).ConfigureAwait(false);
                    break;
                }
                case ProxyInvocationMode.Client:
                {
                    if (_invocationRouter == null)
                        throw new InvalidOperationException(SessionManagerNullMessage);

                    await _invocationRouter.InvokeClientAsync(message, _modeClientArguments![0]).ConfigureAwait(false);
                    break;
                }
                case ProxyInvocationMode.AllExcept:
                {
                    if ((flags & InvocationFlags.DuplexPipe) != 0)
                        throw new InvalidOperationException(CanNotInvokeDuplexPipeMessage);

                    if (_invocationRouter == null)
                        throw new InvalidOperationException(SessionManagerNullMessage);

                    await _invocationRouter.InvokeAllExceptAsync(message, _modeClientArguments![0]).ConfigureAwait(false);
                    break;
                }
                case ProxyInvocationMode.Groups:
                {
                    if ((flags & InvocationFlags.DuplexPipe) != 0)
                        throw new InvalidOperationException(CanNotInvokeDuplexPipeMessage);

                    if (_invocationRouter == null)
                        throw new InvalidOperationException(SessionManagerNullMessage);

                    await _invocationRouter.InvokeGroupsAsync(message, _modeGroupArguments!, null).ConfigureAwait(false);
                    break;
                }
                case ProxyInvocationMode.GroupsExceptCaller:
                {
                    if ((flags & InvocationFlags.DuplexPipe) != 0)
                        throw new InvalidOperationException(CanNotInvokeDuplexPipeMessage);

                    if (_invocationRouter == null)
                        throw new InvalidOperationException(SessionManagerNullMessage);

                    await _invocationRouter.InvokeGroupsAsync(message, _modeGroupArguments!, _session?.Id).ConfigureAwait(false);
                    break;
                }

                default:
                    throw new ArgumentOutOfRangeException();
            }
        }
        catch (Exception e)
        {
            // As before, the message is not returned to its pool after a failure.
            return SendFailure(e);
        }

        // Return the message to the cache
        message.Dispose();
        return default;
    }

    private NexusSendResult SendFailure(Exception exception)
    {
        if (exception is NexusMessageTooLargeException)
            return new NexusSendResult(NexusSendState.TooLarge, exception, DisconnectReason.None);

        // The proxy's own session ended under the send: the exception is kept, the throwing surface rethrows it.
        if (_mode == ProxyInvocationMode.Caller && _session is { } session && session.State != ConnectionState.Connected)
            return new NexusSendResult(NexusSendState.Disconnected, exception, ReasonOf(session));

        return new NexusSendResult(NexusSendState.LocalFailure, exception, DisconnectReason.None);
    }

    private static DisconnectReason ReasonOf(INexusSession session)
        => session is IMeteredSession metered ? metered.DisconnectReason : DisconnectReason.None;

    // A send outcome as the outcome of a call without a return value; the states share their values.
    private static NexusResult ToResult(in NexusSendResult send)
        => send.State == NexusSendState.Sent
            ? default
            : new NexusResult((NexusResultState)send.State, send.Error, send.DisconnectReason);

    /// <inheritdoc />
    ValueTask IProxyInvoker.ProxyInvokeAndWaitForResultCore(ushort methodId, Memory<byte> serializedArguments, CancellationToken? cancellationToken)
        => ProxyInvokeAndWaitForResultCoreInternal(methodId, serializedArguments, cancellationToken, null);

    /// <inheritdoc />
    ValueTask IProxyInvoker.ProxyInvokeAndWaitForResultCore(ushort methodId, PooledArrayBufferWriter serializedArguments, CancellationToken? cancellationToken)
        => ProxyInvokeAndWaitForResultCoreInternal(methodId, serializedArguments.WrittenMemory, cancellationToken, serializedArguments);

    /// <inheritdoc />
    ValueTask<NexusResult> IProxyInvoker.ProxyTryInvokeAndWaitForResultCore(ushort methodId, Memory<byte> serializedArguments, CancellationToken? cancellationToken)
        => ProxyTryInvokeAndWaitForResultCoreInternal(methodId, serializedArguments, cancellationToken, null);

    /// <inheritdoc />
    ValueTask<NexusResult> IProxyInvoker.ProxyTryInvokeAndWaitForResultCore(ushort methodId, PooledArrayBufferWriter serializedArguments, CancellationToken? cancellationToken)
        => ProxyTryInvokeAndWaitForResultCoreInternal(methodId, serializedArguments.WrittenMemory, cancellationToken, serializedArguments);

    /// <summary>
    /// Starts a call that waits for its result on <paramref name="session"/>, completing <paramref name="state"/>.
    /// Returns the state's version for the caller's <see cref="ValueTask"/>.
    /// </summary>
    private static short StartCall(RegisteredInvocationState state, INexusSession session, ushort methodId, Memory<byte> serializedArguments, CancellationToken? cancellationToken, PooledArrayBufferWriter? argumentsOwner)
    {
        var version = state.Version;
        var send = session.SessionInvocationStateManager.InvokeMethodWithResultCore(
            state, methodId, serializedArguments, session, cancellationToken, argumentsOwner);

        // The caller only ever gets the state: the send's own ValueTask is pooled, and a caller blocking on a pooled
        // box before it completes returns the box to its pool while it still runs. The send completes the state when
        // it fails or is canceled before it goes out.
        if (!send.IsCompletedSuccessfully)
            state.ObserveSend(send);

        return version;
    }

    // A call that waits for its result returns a ValueTask backed by the pooled invocation state: when the
    // session is known and the send completes synchronously (the usual case), nothing is allocated for the call.
    private ValueTask ProxyInvokeAndWaitForResultCoreInternal(ushort methodId, Memory<byte> serializedArguments, CancellationToken? cancellationToken, PooledArrayBufferWriter? argumentsOwner)
    {
        switch (GetResultTarget(argumentsOwner, out var session, out var lookup, out var failure))
        {
            case ResultTarget.NotConnected:
                return ValueTask.FromException(new InvalidOperationException(NexusOutcome.NotConnectedMessage));
            case ResultTarget.Failed:
                return ValueTask.FromException(failure!);
            case ResultTarget.Sessions:
                return ProxyInvokeMethodCoreInternal(methodId, serializedArguments, InvocationFlags.None, argumentsOwner);
            case ResultTarget.Lookup:
                return InvokeAfterLookup(lookup, methodId, serializedArguments, cancellationToken, argumentsOwner);
        }

        var state = RegisteredInvocationState.Rent();
        var version = StartCall(state, session!, methodId, serializedArguments, cancellationToken, argumentsOwner);
        return new ValueTask(state, version);
    }

    // The Try view of the same call: the same pooled state, read as its outcome.
    private ValueTask<NexusResult> ProxyTryInvokeAndWaitForResultCoreInternal(ushort methodId, Memory<byte> serializedArguments, CancellationToken? cancellationToken, PooledArrayBufferWriter? argumentsOwner)
    {
        switch (GetResultTarget(argumentsOwner, out var session, out var lookup, out var failure))
        {
            case ResultTarget.NotConnected:
                return new ValueTask<NexusResult>(new NexusResult(NexusResultState.NotConnected, null, DisconnectReason.None));
            case ResultTarget.Failed:
                return new ValueTask<NexusResult>(new NexusResult(NexusResultState.LocalFailure, failure, DisconnectReason.None));
            case ResultTarget.Sessions:
            {
                var send = SendCore(methodId, serializedArguments, InvocationFlags.None, argumentsOwner, reportRefusal: true);
                return send.IsCompletedSuccessfully
                    ? new ValueTask<NexusResult>(ToResult(send.Result))
                    : TryAwaitSessions(send);
            }
            case ResultTarget.Lookup:
                return TryInvokeAfterLookup(lookup, methodId, serializedArguments, cancellationToken, argumentsOwner);
        }

        var state = RegisteredInvocationState.Rent();
        var version = StartCall(state, session!, methodId, serializedArguments, cancellationToken, argumentsOwner);
        return new ValueTask<NexusResult>(state, version);
    }

    private static async ValueTask<NexusResult> TryAwaitSessions(ValueTask<NexusSendResult> send)
        => ToResult(await send.ConfigureAwait(false));

    private async ValueTask InvokeAfterLookup(ValueTask<INexusSession?> lookup, ushort methodId, Memory<byte> serializedArguments, CancellationToken? cancellationToken, PooledArrayBufferWriter? argumentsOwner)
    {
        var session = await lookup.ConfigureAwait(false) ?? throw ClientNotFound(argumentsOwner);
        var state = RegisteredInvocationState.Rent();
        await session.SessionInvocationStateManager.InvokeMethodWithResultCore(
            state, methodId, serializedArguments, session, cancellationToken, argumentsOwner).ConfigureAwait(false);
        await new ValueTask(state, state.Version).ConfigureAwait(false);
    }

    private async ValueTask<NexusResult> TryInvokeAfterLookup(ValueTask<INexusSession?> lookup, ushort methodId, Memory<byte> serializedArguments, CancellationToken? cancellationToken, PooledArrayBufferWriter? argumentsOwner)
    {
        INexusSession? session;
        try
        {
            session = await lookup.ConfigureAwait(false);
        }
        catch (Exception e)
        {
            argumentsOwner?.Return();
            return new NexusResult(NexusResultState.LocalFailure, e, DisconnectReason.None);
        }

        if (session == null)
            return new NexusResult(NexusResultState.LocalFailure, ClientNotFound(argumentsOwner), DisconnectReason.None);

        var state = RegisteredInvocationState.Rent();
        await session.SessionInvocationStateManager.InvokeMethodWithResultCore(
            state, methodId, serializedArguments, session, cancellationToken, argumentsOwner).ConfigureAwait(false);
        return await new ValueTask<NexusResult>(state, state.Version).ConfigureAwait(false);
    }

    /// <inheritdoc />
    ValueTask<TReturn> IProxyInvoker.ProxyInvokeAndWaitForResultCore<TReturn>(ushort methodId, Memory<byte> serializedArguments, CancellationToken? cancellationToken)
        => ProxyInvokeAndWaitForResultCoreInternal<TReturn>(methodId, serializedArguments, cancellationToken, null);

    /// <inheritdoc />
    ValueTask<TReturn> IProxyInvoker.ProxyInvokeAndWaitForResultCore<TReturn>(ushort methodId, PooledArrayBufferWriter serializedArguments, CancellationToken? cancellationToken)
        => ProxyInvokeAndWaitForResultCoreInternal<TReturn>(methodId, serializedArguments.WrittenMemory, cancellationToken, serializedArguments);

    /// <inheritdoc />
    ValueTask<NexusResult<TReturn>> IProxyInvoker.ProxyTryInvokeAndWaitForResultCore<TReturn>(ushort methodId, Memory<byte> serializedArguments, CancellationToken? cancellationToken)
        => ProxyTryInvokeAndWaitForResultCoreInternal<TReturn>(methodId, serializedArguments, cancellationToken, null);

    /// <inheritdoc />
    ValueTask<NexusResult<TReturn>> IProxyInvoker.ProxyTryInvokeAndWaitForResultCore<TReturn>(ushort methodId, PooledArrayBufferWriter serializedArguments, CancellationToken? cancellationToken)
        => ProxyTryInvokeAndWaitForResultCoreInternal<TReturn>(methodId, serializedArguments.WrittenMemory, cancellationToken, serializedArguments);

    private ValueTask<TReturn> ProxyInvokeAndWaitForResultCoreInternal<TReturn>(ushort methodId, Memory<byte> serializedArguments, CancellationToken? cancellationToken, PooledArrayBufferWriter? argumentsOwner)
    {
        switch (GetResultTarget(argumentsOwner, out var session, out var lookup, out var failure))
        {
            case ResultTarget.NotConnected:
                return ValueTask.FromException<TReturn>(new InvalidOperationException(NexusOutcome.NotConnectedMessage));
            case ResultTarget.Failed:
                return ValueTask.FromException<TReturn>(failure!);
            case ResultTarget.Sessions:
                return InvokeOnSessions<TReturn>(methodId, serializedArguments, argumentsOwner);
            case ResultTarget.Lookup:
                return InvokeAfterLookup<TReturn>(lookup, methodId, serializedArguments, cancellationToken, argumentsOwner);
        }

        var state = RegisteredInvocationState<TReturn>.Rent();
        var version = StartCall(state, session!, methodId, serializedArguments, cancellationToken, argumentsOwner);
        return new ValueTask<TReturn>(state, version);
    }

    // The Try view of the same call: the same pooled state, read as its outcome.
    private ValueTask<NexusResult<TReturn>> ProxyTryInvokeAndWaitForResultCoreInternal<TReturn>(ushort methodId, Memory<byte> serializedArguments, CancellationToken? cancellationToken, PooledArrayBufferWriter? argumentsOwner)
    {
        switch (GetResultTarget(argumentsOwner, out var session, out var lookup, out var failure))
        {
            case ResultTarget.NotConnected:
                return new ValueTask<NexusResult<TReturn>>(
                    new NexusResult<TReturn>(NexusResultState.NotConnected, null, DisconnectReason.None));
            case ResultTarget.Failed:
                return new ValueTask<NexusResult<TReturn>>(
                    new NexusResult<TReturn>(NexusResultState.LocalFailure, failure, DisconnectReason.None));
            case ResultTarget.Sessions:
                return TryInvokeOnSessions<TReturn>(methodId, serializedArguments, argumentsOwner);
            case ResultTarget.Lookup:
                return TryInvokeAfterLookup<TReturn>(lookup, methodId, serializedArguments, cancellationToken, argumentsOwner);
        }

        var state = RegisteredInvocationState<TReturn>.Rent();
        var version = StartCall(state, session!, methodId, serializedArguments, cancellationToken, argumentsOwner);
        return new ValueTask<NexusResult<TReturn>>(state, version);
    }

    private async ValueTask<TReturn> InvokeAfterLookup<TReturn>(ValueTask<INexusSession?> lookup, ushort methodId, Memory<byte> serializedArguments, CancellationToken? cancellationToken, PooledArrayBufferWriter? argumentsOwner)
    {
        var session = await lookup.ConfigureAwait(false) ?? throw ClientNotFound(argumentsOwner);
        var state = RegisteredInvocationState<TReturn>.Rent();
        await session.SessionInvocationStateManager.InvokeMethodWithResultCore(
            state, methodId, serializedArguments, session, cancellationToken, argumentsOwner).ConfigureAwait(false);
        return await new ValueTask<TReturn>(state, state.Version).ConfigureAwait(false);
    }

    private async ValueTask<NexusResult<TReturn>> TryInvokeAfterLookup<TReturn>(ValueTask<INexusSession?> lookup, ushort methodId, Memory<byte> serializedArguments, CancellationToken? cancellationToken, PooledArrayBufferWriter? argumentsOwner)
    {
        INexusSession? session;
        try
        {
            session = await lookup.ConfigureAwait(false);
        }
        catch (Exception e)
        {
            argumentsOwner?.Return();
            return new NexusResult<TReturn>(NexusResultState.LocalFailure, e, DisconnectReason.None);
        }

        if (session == null)
            return new NexusResult<TReturn>(NexusResultState.LocalFailure, ClientNotFound(argumentsOwner), DisconnectReason.None);

        var state = RegisteredInvocationState<TReturn>.Rent();
        await session.SessionInvocationStateManager.InvokeMethodWithResultCore(
            state, methodId, serializedArguments, session, cancellationToken, argumentsOwner).ConfigureAwait(false);
        return await new ValueTask<NexusResult<TReturn>>(state, state.Version).ConfigureAwait(false);
    }

    private const string ResultOnSessionsMessage = "A method that returns a value can not be invoked on several sessions.";

    private async ValueTask<TReturn> InvokeOnSessions<TReturn>(ushort methodId, Memory<byte> serializedArguments, PooledArrayBufferWriter? argumentsOwner)
    {
        await ProxyInvokeMethodCoreInternal(methodId, serializedArguments, InvocationFlags.None, argumentsOwner)
            .ConfigureAwait(false);

        // Sent to every session, but there is no single result to return.
        throw new InvalidOperationException(ResultOnSessionsMessage);
    }

    private async ValueTask<NexusResult<TReturn>> TryInvokeOnSessions<TReturn>(ushort methodId, Memory<byte> serializedArguments, PooledArrayBufferWriter? argumentsOwner)
    {
        var send = await SendCore(methodId, serializedArguments, InvocationFlags.None, argumentsOwner, reportRefusal: true)
            .ConfigureAwait(false);

        // A failed send reports its own outcome; one sent to every session has no single result to return.
        if (send.State != NexusSendState.Sent)
            return new NexusResult<TReturn>((NexusResultState)send.State, send.Error, send.DisconnectReason);

        return new NexusResult<TReturn>(NexusResultState.LocalFailure,
            new InvalidOperationException(ResultOnSessionsMessage), DisconnectReason.None);
    }

    /// <summary>
    /// Where a call that waits for its result goes.
    /// </summary>
    private enum ResultTarget
    {
        // The proxy's session, or a client session found at once.
        Session,

        // Several sessions: the call is sent without waiting for results.
        Sessions,

        // A client session that is still being looked up.
        Lookup,

        // The proxy's session is not connected: nothing is sent.
        NotConnected,

        // The call can not be made; the failure says why.
        Failed
    }

    // Never throws: a call that can not be made is NotConnected or Failed, and its pooled arguments are returned.
    private ResultTarget GetResultTarget(PooledArrayBufferWriter? argumentsOwner, out INexusSession? session, out ValueTask<INexusSession?> lookup, out Exception? failure)
    {
        session = null;
        lookup = default;
        failure = null;

        // Verify if we are on the server or client.  Server will use the _sessionManager and the client will use _session.
        if (_sessionManager == null && _session?.State != ConnectionState.Connected)
        {
            argumentsOwner?.Return();
            return ResultTarget.NotConnected;
        }

        // If we are invoking on multiple sessions, then we are not going to wait
        // on the results on this proxy invocation.
        if (_mode == ProxyInvocationMode.All
            || _mode == ProxyInvocationMode.Groups
            || _mode == ProxyInvocationMode.GroupsExceptCaller
            || _mode == ProxyInvocationMode.AllExcept
            || _mode == ProxyInvocationMode.Clients
            || _mode == ProxyInvocationMode.Others)
            return ResultTarget.Sessions;

        if (_mode != ProxyInvocationMode.Client)
        {
            session = _session!;
            return ResultTarget.Session;
        }

        // Get the specific client if we are invoking on it.
        if (_sessionManager == null)
        {
            argumentsOwner?.Return();
            failure = new ArgumentNullException(nameof(_sessionManager), SessionManagerNullMessage);
            return ResultTarget.Failed;
        }

        try
        {
            lookup = _sessionManager.Sessions.GetSessionAsync(_modeClientArguments![0]);
        }
        catch (Exception e)
        {
            failure = e;
            return ResultTarget.Failed;
        }

        if (!lookup.IsCompletedSuccessfully)
            return ResultTarget.Lookup;

        session = lookup.Result;
        if (session != null)
            return ResultTarget.Session;

        failure = ClientNotFound(argumentsOwner);
        return ResultTarget.Failed;
    }

    private InvalidOperationException ClientNotFound(PooledArrayBufferWriter? argumentsOwner)
    {
        argumentsOwner?.Return();
        return new InvalidOperationException($"Can't invoke on client {_modeClientArguments![0]} as it does not exist.");
    }

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
     byte IProxyInvoker.ProxyGetDuplexPipeInitialId(INexusDuplexPipe? pipe)
     {
         if (_session?.State != ConnectionState.Connected)
             throw new InvalidOperationException("Session is not connected");
         
         ArgumentNullException.ThrowIfNull(pipe);
         var nexusPipe = Unsafe.As<NexusDuplexPipe>(pipe);

         if(nexusPipe.InitiatingPipe == false)
             throw new InvalidOperationException(
                 "Pipe is not from initiating side of the invocation. Usually this means the proxy was passed a pipe which is already open on another invocation. Pipes can only be used once.");

         if(_session != nexusPipe.Session)
             throw new InvalidOperationException("Passed pipe from non-initiating side of duplex pipe.  Usually means that a server pipe was passed to a client proxy or vice versa.");

         if(nexusPipe.CurrentState != NexusDuplexPipe.State.Unset)
             throw new InvalidOperationException("Pipe is already open on another invocation. Pipes can only be used once.");

         return nexusPipe.LocalId;
     }


    /// <inheritdoc />
    public INexusList<T> ProxyGetConfiguredNexusList<T>(ushort id)
    {
        var session = _session;
        if (session == null)
            throw new InvalidOperationException("Method must be invoked on client only.");
            
        // Verify if we are on the server or client.  Client will use _session.
        if (session.State != ConnectionState.Connected)
            throw new InvalidOperationException("Session is not connected");
        
        var list = session.CollectionManager.GetList<T>(id);
        return list;
    }
}
