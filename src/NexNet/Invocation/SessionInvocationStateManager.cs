using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using NexNet.Internals;
using NexNet.Pools;
using NexNet.Logging;
using NexNet.Messages;
using NexNet.Diagnostics;

namespace NexNet.Invocation;

internal class SessionInvocationStateManager : ISessionInvocationStateManager
{
    private readonly PoolManager _poolManager;
    private readonly INexusLogger? _logger;
    private readonly INexusSession _nexusSession;
    private ushort _invocationId = 0;
    private readonly HashSet<ushort> _currentInvocations = new HashSet<ushort>();
    private readonly Lock _currentInvocationsLock = new Lock();

    private static int _counter = 0;
    
    private int _id = Interlocked.Increment(ref _counter);

    private readonly ConcurrentDictionary<int, RegisteredInvocationState> _invocationStates;

    // 1 once CancelAll has run: the session is closing, and a call registered from then on is canceled at once.
    private int _closed;

    // Why the session is closing; written before _closed.
    private DisconnectReason _closedReason;

    /// <summary>
    /// Test hook: runs after a call has taken its id and right before it registers, so a test can run
    /// <see cref="CancelAll(DisconnectReason)"/> inside the window where a disconnect used to leave the call pending forever.
    /// </summary>
    internal Action? InternalBeforeRegister;
    //private readonly ConcurrentDictionary<int, RegisteredNexusPipe> _waitingPipes;

    public SessionInvocationStateManager(PoolManager poolManager, INexusLogger? logger, INexusSession nexusSession)
    {
        _invocationStates = new ConcurrentDictionary<int, RegisteredInvocationState>();
        //_waitingPipes = new ConcurrentDictionary<int, RegisteredNexusPipe>();
        _poolManager = poolManager;
        _logger = logger;
        _nexusSession = nexusSession;
    }


    /// <summary>
    /// Generates a unique invocation ID for the current session.
    /// </summary>
    /// <remarks>
    /// This method is thread-safe and ensures that the returned ID is not currently in use by any other invocation in the same session.
    /// </remarks>
    /// <param name="addToCurrentInvocations">If true, the invocation ID will be added to the current invocations list.  If false, it will not.</param>
    /// <returns>
    /// A unique ushort value representing the invocation ID.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ushort GetNextId(bool addToCurrentInvocations)
    {
        lock (_currentInvocationsLock)
        {
            // If we are not adding to the current invocations, then we can just return the next ID.
            _invocationId++;
            if(!addToCurrentInvocations)
                return _invocationId;

            // Handle wraparound - find next available ID with O(1) HashSet lookup
            int attempts = 0;
            while (_currentInvocations.Contains(_invocationId))
            {
                _invocationId++;
                if (++attempts > ushort.MaxValue)
                {
                    throw new InvalidOperationException("All invocation IDs exhausted");
                }
            }

            _currentInvocations.Add(_invocationId);

            return _invocationId;
        }
    }

    public void UpdateInvocationResult(InvocationResultMessage message)
    {
        // If we can not remove the state any longer, then it has already been handled (or the result is unsolicited).
        // Nothing else holds the message, so return it and its pooled result here.
        if (!_invocationStates.TryRemove(message.InvocationId, out var state))
        {
            // The reply to a call this side canceled after sending it: its id was kept until now.
            ReleaseId(message.InvocationId);
            message.Dispose();
            return;
        }

        ReleaseId(message.InvocationId);

        state.Result = message;

        // The state maps the result (value, remote error, unauthorized or an unknown state) when it is read.
        if (message.State == InvocationResultMessage.StateType.Canceled)
            state.TrySetCanceled();
        else
            state.TrySetResult();
    }

    // Pooled: read exactly once, by the proxy or by the state (ObserveSend), never by user code.
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    public async ValueTask InvokeMethodWithResultCore(
        RegisteredInvocationState state,
        ushort methodId,
        Memory<byte> serializedArguments,
        INexusSession session,
        CancellationToken? cancellationToken = null,
        NexNet.Serialization.PooledArrayBufferWriter? argumentsOwner = null)
    {
        // Canceled before it is sent: nothing is sent, no id is taken, and the call throws TaskCanceledException.
        if (cancellationToken?.IsCancellationRequested == true)
        {
            argumentsOwner?.Return();
            state.TrySetCanceled();
            return;
        }

        using var message = _poolManager.Rent<InvocationMessage>();
        message.ArgumentsOwner = argumentsOwner;

        message.MethodId = methodId;
        message.Flags = InvocationFlags.None;

        // Larger than one frame is streamed; larger than the peer accepts fails here, before taking an ID.
        if (serializedArguments.Length > session.SendMaxMessageSize)
        {
            state.TrySetException(new NexusMessageTooLargeException(serializedArguments.Length, session.SendMaxMessageSize));
            return;
        }

        message.SetArguments(serializedArguments);

        // Credit first, then the ID (the Java and JavaScript clients do the same): a call waiting for credit holds no
        // ID and is not counted in OutstandingCount. Canceled or ended while waiting, it was never sent, so it throws
        // TaskCanceledException like any call canceled before it is sent.
        bool credit;
        try
        {
            credit = await session.TakeInvocationCredit(cancellationToken ?? default).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            state.TrySetCanceled();
            return;
        }

        // No credit without a cancellation: the session ended while the call waited for credit.
        if (!credit)
        {
            state.TrySetDisconnected(ClosedReason(session));
            return;
        }

        // Every id is held by an outstanding call: nothing is sent, so the credit goes back. The Try surface
        // reports LocalFailure carrying the exception, the throwing surface throws it.
        try
        {
            message.InvocationId = GetNextId(true);
        }
        catch (InvalidOperationException e)
        {
            session.ReturnUnsentInvocationCredit();
            state.TrySetException(e);
            return;
        }

        // The credit is spent from here on, so the invocation is always written.

        state.InvocationId = message.InvocationId;
        state.Owner = this;

        InternalBeforeRegister?.Invoke();

        // Registered before the token so that the cancellation callback always finds it, even when the token is
        // already canceled and the callback runs inside Register.
        _invocationStates.TryAdd(message.InvocationId, state);

        // The session started closing before the call registered: CancelAll may already have run and not seen it,
        // and no result will come for it. Complete it as canceled now and send nothing. Read after the add with a
        // full fence, as CancelAll sets the flag before it reads the states: one of the two always sees the other,
        // and only the one that removes the state completes it.
        if (Interlocked.CompareExchange(ref _closed, 0, 0) != 0)
        {
            ForgetUnsent(state);
            state.TrySetDisconnected(ClosedReason(session));
            return;
        }

        if (cancellationToken != null)
        {
            static void Callback(object? arg)
            {
                var state = (RegisteredInvocationState)arg!;
                state.Owner?.CancelInvocation(state);
            }

            state.CancellationRegistration = cancellationToken.Value.Register(Callback, state);
        }

        try
        {
            await session.SendInvocationWithCredit(message, cancellationToken ?? default).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Canceled while streaming a large argument: never executed, so no reply comes. Like any call canceled
            // before it is sent, it throws TaskCanceledException.
            ForgetUnsent(state);
            if (cancellationToken?.IsCancellationRequested != true && IsClosing(session))
                state.TrySetDisconnected(ClosedReason(session));
            else
                state.TrySetCanceled();
            return;
        }
        catch (Exception e)
        {
            ForgetUnsent(state);

            // The session ending failed the send: reported as disconnected, rethrown as is by the throwing surface.
            if (IsClosing(session))
                state.TrySetDisconnected(ClosedReason(session), e);
            else
                state.TrySetException(e);
            return;
        }

        // Canceled while sending: the peer has the invocation now, so tell it. Its id stays reserved for the reply.
        if (!state.MarkSent())
        {
            _nexusSession.ControlSender.RequestInvocationCancellation(message.InvocationId);
            state.TrySetCanceled();
        }
    }

    /// <summary>
    /// Cancellation callback of a caller's token. Completes the invocation as canceled unless a result, failure or
    /// disconnect completed it first, and asks the peer to cancel it if it was already sent.
    /// </summary>
    /// <remarks>
    /// The id stays reserved: the peer replies to every invocation it received, and a reply for an id that is not
    /// outstanding is a protocol error. The reply finds no state, so it releases the id and is discarded.
    /// </remarks>
    internal void CancelInvocation(RegisteredInvocationState state)
    {
        // Read before the state can be completed and returned to its pool.
        var invocationId = state.InvocationId;
        if (!_invocationStates.TryRemove(new KeyValuePair<int, RegisteredInvocationState>(invocationId, state)))
            return;

        // Still sending: the sender completes the state as canceled once the send ends, and sends the cancellation
        // frame if the invocation went out.
        if (!state.MarkCanceled())
            return;

        state.TrySetCanceled();
        _nexusSession.ControlSender.RequestInvocationCancellation(invocationId);
    }

    /// <summary>
    /// True once the session is closing: <see cref="CancelAll(DisconnectReason)"/> has run or the session left the
    /// connected state.
    /// </summary>
    private bool IsClosing(INexusSession session)
        => Volatile.Read(ref _closed) != 0 || session.State != ConnectionState.Connected;

    /// <summary>
    /// Why the session is closing: the reason given to <see cref="CancelAll(DisconnectReason)"/>, else the session's
    /// own.
    /// </summary>
    private DisconnectReason ClosedReason(INexusSession session)
    {
        if (Volatile.Read(ref _closed) != 0 && _closedReason != DisconnectReason.None)
            return _closedReason;

        return session is IMeteredSession metered ? metered.DisconnectReason : DisconnectReason.None;
    }

    /// <summary>
    /// Removes an invocation that was never sent and releases its id, whether or not the cancellation callback
    /// removed it first. No reply will come for it.
    /// </summary>
    private void ForgetUnsent(RegisteredInvocationState state)
    {
        _invocationStates.TryRemove(new KeyValuePair<int, RegisteredInvocationState>(state.InvocationId, state));
        ReleaseId(state.InvocationId);
    }

    public int OutstandingCount => _invocationStates.Count;

    public int ReservedIdCount
    {
        get
        {
            lock (_currentInvocationsLock)
            {
                return _currentInvocations.Count;
            }
        }
    }

    public bool IsOutstanding(ushort invocationId)
    {
        lock (_currentInvocationsLock)
        {
            return _currentInvocations.Contains(invocationId);
        }
    }

    public void FailInvocation(ushort invocationId, Exception exception)
    {
        // The peer refused the invocation, so no reply comes: release the id even if a cancellation already
        // removed the state.
        ReleaseId(invocationId);
        if (!_invocationStates.TryRemove(invocationId, out var state))
            return;

        state.TrySetException(exception);
    }

    /// <summary>
    /// The failure of an argument the peer refused with a <c>MessageAbort</c>: <see cref="NexusBusyException"/> for
    /// <see cref="LargeMessageAbortReason.Busy"/>, otherwise <see cref="NexusMessageTooLargeException"/> (the peer does
    /// not say the size).
    /// </summary>
    internal static Exception RefusedArgumentException(LargeMessageAbortReason reason, int sendMaxMessageSize)
        => reason == LargeMessageAbortReason.Busy
            ? new NexusBusyException("The peer has no room for the argument right now.")
            : new NexusMessageTooLargeException(0, sendMaxMessageSize);

    public void ReleaseId(ushort invocationId)
    {
        lock (_currentInvocationsLock)
        {
            _currentInvocations.Remove(invocationId);
        }
    }

    public void CancelAll() => CancelAll(DisconnectReason.None);

    public void CancelAll(DisconnectReason reason)
    {
        _closedReason = reason;

        // Set before reading the states, so a call registering concurrently either is seen here or sees the flag.
        Interlocked.Exchange(ref _closed, 1);

        // Each state is completed only by the path that removes it, so a result racing the disconnect can not
        // complete a state this has already completed.
        foreach (var invocationState in _invocationStates)
        {
            if (_invocationStates.TryRemove(invocationState))
                invocationState.Value.TrySetDisconnected(reason);
        }

        lock (_currentInvocationsLock)
        {
            _currentInvocations.Clear();
        }

        //foreach (var invocationState in _waitingPipes)
        //    invocationState.Value.Pipe.UpstreamComplete(PipeCompleteMessage.Flags.Canceled);
    }
}
