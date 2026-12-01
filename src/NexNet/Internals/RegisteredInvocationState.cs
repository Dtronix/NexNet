﻿using System;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Tasks.Sources;
using NexNet.Invocation;
using NexNet.Messages;
using NexNet.Pools;

namespace NexNet.Internals;

/// <summary>
/// A pending invocation that expects a result. It backs the <see cref="ValueTask"/> the proxy returns, so a call
/// allocates nothing while it waits: reading the result maps the outcome and returns the state to its pool.
/// </summary>
/// <remarks>
/// The returned <see cref="ValueTask"/> may be consumed once: awaited, blocked on, or converted with
/// <see cref="ValueTask.AsTask"/>. A second consumption fails with <see cref="InvalidOperationException"/> instead of
/// observing another call. Blocking on a call that has not completed waits for it.
/// </remarks>
internal class RegisteredInvocationState : IValueTaskSource, IValueTaskSource<NexusResult>, IResettable
{
    private static readonly ResettablePool<RegisteredInvocationState> _pool = new(128);

    /// <summary>
    /// Rents a state for a call without a return value.
    /// </summary>
    public static RegisteredInvocationState Rent() => _pool.Rent();

    /// <summary>
    /// Returns the state to its pool.
    /// </summary>
    public virtual void Return() => _pool.Return(this);

    /// <summary>
    /// Id used for invocation management.
    /// </summary>
    public ushort InvocationId { get; set; }

    /// <summary>
    /// Manager the invocation is registered with. Its cancellation callback removes the invocation through it.
    /// </summary>
    public SessionInvocationStateManager? Owner { get; set; }

    // Mutable struct.
    private ManualResetValueTaskSourceCore<bool> _source;

    // 1 once a result, cancellation or exception has been set. Claimed atomically: the cancellation callback can
    // race with the sending task.
    private int _complete;

    // SendPhase value. Decides who sends the cancellation frame when the call is canceled during its send.
    private int _sendPhase;

    // Created the first time a caller blocks on an unfinished call; kept with the pooled state.
    private ManualResetEventSlim? _blocking;

    // Holders of the state: the caller until it reads the result, and the send while it is still running. The
    // state returns to its pool when both have let go.
    private int _holds = 1;

    // 1 once the caller has read the result.
    private int _consumed;

    // The send still running (ObserveSend), and its continuation, created once per pooled state.
    private ValueTask _send;
    private readonly Action _onSendCompleted;

    /// <summary>
    /// Sending: the invocation is being sent. Sent: the peer has the invocation. CanceledWhileSending: canceled
    /// before the send finished; the sender sends the cancellation frame once the invocation is out.
    /// </summary>
    public enum SendPhase
    {
        Sending = 0,
        Sent = 1,
        CanceledWhileSending = 2
    }

    public bool IsComplete => Volatile.Read(ref _complete) != 0;

    public bool IsCanceled { get; private set; }

    // Set with IsCanceled when the session ending completed the call; the reason it ended.
    private bool _disconnected;
    private DisconnectReason _disconnectReason;

    /// <summary>
    /// True when the session ending completed the call (it then also reports <see cref="IsCanceled"/>).
    /// </summary>
    public bool IsDisconnected => _disconnected;

    public Exception? Exception { get; set; }

    public InvocationResultMessage? Result { get; set; } = null;

    /// <summary>
    /// Registration on the caller's cancellation token. Unregistered when the invocation completes, so a call whose
    /// result is never read does not keep it; disposed when the state returns to its pool.
    /// </summary>
    public CancellationTokenRegistration CancellationRegistration { get; set; }

    public RegisteredInvocationState()
    {
        // Continuations never run on the session's read loop.
        _source.RunContinuationsAsynchronously = true;
        _onSendCompleted = OnSendCompleted;
    }


    public void Reset()
    {
        // Dispose rather than only Unregister: waits for a callback already running, which could otherwise cancel
        // the invocation that reuses this state. The callback never runs the awaiting continuation inline, so this
        // can not wait on itself.
        CancellationRegistration.Dispose();
        CancellationRegistration = default;
        _source.Reset();
        _blocking?.Reset();
        Volatile.Write(ref _complete, 0);
        Volatile.Write(ref _sendPhase, (int)SendPhase.Sending);
        Volatile.Write(ref _holds, 1);
        Volatile.Write(ref _consumed, 0);
        _send = default;
        IsCanceled = false;
        _disconnected = false;
        _disconnectReason = DisconnectReason.None;
        Exception = null;
        Owner = null;
        Result?.Dispose();
        Result = null;
    }

    /// <summary>
    /// Marks the invocation as sent. Returns false if it was canceled while sending; the caller then sends the
    /// cancellation frame.
    /// </summary>
    public bool MarkSent()
        => Interlocked.CompareExchange(ref _sendPhase, (int)SendPhase.Sent, (int)SendPhase.Sending)
           == (int)SendPhase.Sending;

    /// <summary>
    /// Records a cancellation. Returns true if the invocation was already sent; the caller then sends the
    /// cancellation frame. Otherwise the sender sends it once the send finishes.
    /// </summary>
    public bool MarkCanceled()
        => Interlocked.CompareExchange(ref _sendPhase, (int)SendPhase.CanceledWhileSending, (int)SendPhase.Sending)
           == (int)SendPhase.Sent;

    public short Version => _source.Version;

    public bool TrySetResult()
    {
        if (!TryClaim())
            return false;

        _source.SetResult(true);
        return true;
    }

    /// <summary>
    /// Cancels the current pending invocation.
    /// </summary>
    /// <returns>True if the call succeeded.  False if the state has already been set.</returns>
    public bool TrySetCanceled()
    {
        if (!TryClaim())
            return false;

        IsCanceled = true;
        _source.SetResult(false);
        return true;
    }

    /// <summary>
    /// Completes the pending invocation because the session ended while it was pending. The throwing surface
    /// reports it as canceled, or rethrows <paramref name="sendFailure"/> when the send failed because of it.
    /// </summary>
    /// <param name="reason">Why the session ended.</param>
    /// <param name="sendFailure">The exception the send failed with, if the session ending failed the send.</param>
    /// <returns>True if the call succeeded.  False if the state has already been set.</returns>
    public bool TrySetDisconnected(DisconnectReason reason, Exception? sendFailure = null)
    {
        if (!TryClaim())
            return false;

        IsCanceled = sendFailure == null;
        _disconnected = true;
        _disconnectReason = reason;
        Exception = sendFailure;
        _source.SetResult(false);
        return true;
    }

    public bool TrySetException(Exception exception)
    {
        if (!TryClaim())
            return false;

        Exception = exception;
        _source.SetResult(false);
        return true;
    }

    /// <summary>
    /// Holds the state until <paramref name="send"/>, the invocation's send, has finished, and consumes it then. The
    /// send completes the state when it fails, so the caller reads the state alone and never the send.
    /// </summary>
    public void ObserveSend(ValueTask send)
    {
        Interlocked.Increment(ref _holds);
        _send = send;
        send.ConfigureAwait(false).GetAwaiter().UnsafeOnCompleted(_onSendCompleted);
    }

    private void OnSendCompleted()
    {
        var send = _send;
        _send = default;
        try
        {
            // Consumes it, which returns a pooled send to its pool. It completes the state itself on failure.
            send.GetAwaiter().GetResult();
        }
        catch
        {
            // Not expected: the send reports its failures on the state.
        }

        Release();
    }

    /// <summary>
    /// Lets go of one hold; the last returns the state to its pool.
    /// </summary>
    protected void Release()
    {
        if (Interlocked.Decrement(ref _holds) == 0)
            Return();
    }

    private bool TryClaim()
    {
        if (Interlocked.Exchange(ref _complete, 1) != 0)
            return false;

        // Does not wait: this may run inside the callback itself.
        CancellationRegistration.Unregister();
        return true;
    }

    /// <summary>
    /// Waits until the call completes when a caller blocks on it (<c>.Result</c>,
    /// <c>.GetAwaiter().GetResult()</c>) before it has. Throws if <paramref name="token"/> is not the current call's.
    /// </summary>
    protected void WaitIfPending(short token)
    {
        if (_source.GetStatus(token) != ValueTaskSourceStatus.Pending)
            return;

        var blocking = _blocking ??= new ManualResetEventSlim();
        _source.OnCompleted(static state => ((ManualResetEventSlim)state!).Set(), blocking, token,
            ValueTaskSourceOnCompletedFlags.None);
        blocking.Wait();
    }

    /// <summary>
    /// Consumes the completed call: throws if <paramref name="token"/> is not the current call's. Called before
    /// anything that returns the state, so a second consumption never returns a state another call is using.
    /// </summary>
    protected void Consume(short token)
    {
        _source.GetResult(token);

        // The state may outlive the read while its send finishes: a second read is refused here, not by the version.
        if (Interlocked.Exchange(ref _consumed, 1) != 0)
            throw new InvalidOperationException("The result of this invocation has already been read.");
    }

    /// <summary>
    /// Maps the completed call to its outcome without reading a value. Never throws. A remote error creates its
    /// <see cref="ProxyRemoteInvocationException"/> here; exceptions the throwing surface creates at throw time are
    /// not created.
    /// </summary>
    protected NexusResultState ReadState(out Exception? error, out DisconnectReason disconnectReason)
    {
        error = null;
        disconnectReason = DisconnectReason.None;

        if (_disconnected)
        {
            // A send that failed because the session closed keeps its exception.
            error = Exception;
            disconnectReason = _disconnectReason;
            return NexusResultState.Disconnected;
        }

        if (IsCanceled)
            return NexusResultState.Canceled;

        var result = Result;

        // Failed before any result arrived (e.g. the peer refused a large argument, or the send failed).
        if (result == null)
        {
            error = Exception ?? new InvalidOperationException("Invocation completed without a result.");
            return error is NexusMessageTooLargeException ? NexusResultState.TooLarge : NexusResultState.LocalFailure;
        }

        switch (result.State)
        {
            case InvocationResultMessage.StateType.CompletedResult:
                return NexusResultState.Success;

            case InvocationResultMessage.StateType.Exception:
                error = result.TryGetRemoteError(out var code, out var type, out var message)
                    ? new ProxyRemoteInvocationException(code, type, message)
                    : new ProxyRemoteInvocationException();
                return NexusResultState.RemoteError;

            case InvocationResultMessage.StateType.Unauthorized:
                return NexusResultState.Unauthorized;

            default:
                error = new InvalidOperationException($"Unknown state {result.State}");
                return NexusResultState.LocalFailure;
        }
    }

    /// <summary>
    /// Maps the completed call without a return value to its outcome. Never throws.
    /// </summary>
    private NexusResult ReadOutcome()
    {
        var state = ReadState(out var error, out var reason);
        return new NexusResult(state, error, reason);
    }

    public ValueTaskSourceStatus GetStatus(short token) => _source.GetStatus(token);

    // The awaiter's flags are kept: an await without ConfigureAwait(false) resumes on its context.
    public void OnCompleted(Action<object?> continuation, object? state, short token,
        ValueTaskSourceOnCompletedFlags flags)
        => _source.OnCompleted(continuation, state, token, flags);

    // The state is released before anything throws: Consume first, so a second read throws without releasing.
    void IValueTaskSource.GetResult(short token)
    {
        WaitIfPending(token);
        Consume(token);
        var outcome = ReadOutcome();
        Release();
        outcome.ThrowIfFailed();
    }

    NexusResult IValueTaskSource<NexusResult>.GetResult(short token)
    {
        WaitIfPending(token);
        Consume(token);
        var outcome = ReadOutcome();
        Release();
        return outcome;
    }
}

/// <summary>
/// A pending invocation whose method returns <typeparamref name="T"/>. Pooled per result type.
/// </summary>
internal sealed class RegisteredInvocationState<T> : RegisteredInvocationState, IValueTaskSource<T>, IValueTaskSource<NexusResult<T>>
{
    private static readonly ResettablePool<RegisteredInvocationState<T>> _typedPool = new(128);

    /// <summary>
    /// Rents a state for a call returning <typeparamref name="T"/>.
    /// </summary>
    public new static RegisteredInvocationState<T> Rent() => _typedPool.Rent();

    /// <inheritdoc />
    public override void Return() => _typedPool.Return(this);

    /// <summary>
    /// Maps the completed call to its outcome, reading the value of a successful call. Never throws: a value that
    /// can not be read is a <see cref="NexusResultState.LocalFailure"/> carrying the exception.
    /// </summary>
    private NexusResult<T> ReadOutcome()
    {
        var state = ReadState(out var error, out var reason);
        if (state != NexusResultState.Success)
            return new NexusResult<T>(state, error, reason);

        try
        {
            if (!Result!.TryGetResult<T>(out var value))
                return new NexusResult<T>(NexusResultState.LocalFailure,
                    new InvalidOperationException($"Could not get result of type {typeof(T)} from invocation result."),
                    DisconnectReason.None);

            return new NexusResult<T>(value!);
        }
        catch (Exception e)
        {
            return new NexusResult<T>(NexusResultState.LocalFailure, e, DisconnectReason.None);
        }
    }

    T IValueTaskSource<T>.GetResult(short token)
    {
        WaitIfPending(token);
        Consume(token);
        var outcome = ReadOutcome();
        Release();
        return outcome.GetValueOrThrow();
    }

    NexusResult<T> IValueTaskSource<NexusResult<T>>.GetResult(short token)
    {
        WaitIfPending(token);
        Consume(token);
        var outcome = ReadOutcome();
        Release();
        return outcome;
    }
}
