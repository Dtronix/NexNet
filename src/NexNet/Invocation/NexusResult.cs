using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using NexNet.Messages;

namespace NexNet.Invocation;

/// <summary>
/// Outcome of a call to a method returning <typeparamref name="T"/>, made through a proxy's non-throwing
/// <c>Try</c> surface. The call never throws for a network, remote or send failure: the failure is a
/// <see cref="State"/> instead.
/// </summary>
/// <typeparam name="T">Return type of the remote method.</typeparam>
/// <remarks>
/// <see cref="GetValueOrThrow"/> throws exactly what the throwing proxy method throws for the same outcome. The
/// default value of this struct is a <see cref="NexusResultState.Success"/> carrying the default value of
/// <typeparamref name="T"/>.
/// </remarks>
public readonly struct NexusResult<T>
{
    private readonly T _value;
    private readonly Exception? _error;
    private readonly NexusResultState _state;
    private readonly DisconnectReason _disconnectReason;

    internal NexusResult(T value)
    {
        _value = value;
        _error = null;
        _state = NexusResultState.Success;
        _disconnectReason = DisconnectReason.None;
    }

    internal NexusResult(NexusResultState state, Exception? error, DisconnectReason disconnectReason)
    {
        _value = default!;
        _error = error;
        _state = state;
        _disconnectReason = disconnectReason;
    }

    /// <summary>
    /// Creates a <see cref="NexusResultState.Success"/> result carrying <paramref name="value"/>.
    /// </summary>
    /// <param name="value">Value the remote method returned.</param>
    /// <returns>A result whose <see cref="Value"/> is <paramref name="value"/>.</returns>
    public static NexusResult<T> Success(T value) => new(value);

    /// <summary>
    /// Creates a <see cref="NexusResultState.RemoteError"/> result: the remote method threw.
    /// </summary>
    /// <param name="exception">The remote failure. Its <see cref="ProxyRemoteInvocationException.RemoteErrorCode"/>,
    /// <see cref="ProxyRemoteInvocationException.RemoteExceptionType"/> and
    /// <see cref="ProxyRemoteInvocationException.RemoteMessage"/> are the result's remote details.</param>
    /// <returns>A result whose <see cref="Error"/> is <paramref name="exception"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="exception"/> is null.</exception>
    public static NexusResult<T> RemoteError(ProxyRemoteInvocationException exception)
        => new(NexusResultState.RemoteError, NexusResult.ThrowIfNull(exception), DisconnectReason.None);

    /// <summary>
    /// Creates a <see cref="NexusResultState.Unauthorized"/> result: the server refused the call.
    /// </summary>
    /// <returns>A result without an <see cref="Error"/>.</returns>
    public static NexusResult<T> Unauthorized() => new(NexusResultState.Unauthorized, null, DisconnectReason.None);

    /// <summary>
    /// Creates a <see cref="NexusResultState.Canceled"/> result: the call was canceled.
    /// </summary>
    /// <returns>A result without an <see cref="Error"/>.</returns>
    public static NexusResult<T> Canceled() => new(NexusResultState.Canceled, null, DisconnectReason.None);

    /// <summary>
    /// Creates a <see cref="NexusResultState.Disconnected"/> result: the session ended before the call completed.
    /// </summary>
    /// <param name="reason">Why the session ended.</param>
    /// <param name="exception">The exception of a send that failed because the session closed, or null when the
    /// session ended while the call was pending.</param>
    /// <returns>A result whose <see cref="DisconnectReason"/> is <paramref name="reason"/>.</returns>
    public static NexusResult<T> Disconnected(DisconnectReason reason, Exception? exception = null)
        => new(NexusResultState.Disconnected, exception, reason);

    /// <summary>
    /// Creates a <see cref="NexusResultState.NotConnected"/> result: the call was made while not connected.
    /// </summary>
    /// <returns>A result without an <see cref="Error"/>.</returns>
    public static NexusResult<T> NotConnected() => new(NexusResultState.NotConnected, null, DisconnectReason.None);

    /// <summary>
    /// Creates a <see cref="NexusResultState.TooLarge"/> result: the arguments exceed the peer's maximum message size.
    /// </summary>
    /// <param name="exception">The size failure.</param>
    /// <returns>A result whose <see cref="Error"/> is <paramref name="exception"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="exception"/> is null.</exception>
    public static NexusResult<T> TooLarge(NexusMessageTooLargeException exception)
        => new(NexusResultState.TooLarge, NexusResult.ThrowIfNull(exception), DisconnectReason.None);

    /// <summary>
    /// Creates a <see cref="NexusResultState.LocalFailure"/> result: the call failed locally.
    /// </summary>
    /// <param name="exception">The local failure.</param>
    /// <returns>A result whose <see cref="Error"/> is <paramref name="exception"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="exception"/> is null.</exception>
    public static NexusResult<T> LocalFailure(Exception exception)
        => new(NexusResultState.LocalFailure, NexusResult.ThrowIfNull(exception), DisconnectReason.None);

    /// <summary>
    /// Outcome of the call.
    /// </summary>
    public NexusResultState State => _state;

    /// <summary>
    /// Value the remote method returned when <see cref="State"/> is <see cref="NexusResultState.Success"/>;
    /// otherwise the default value of <typeparamref name="T"/>.
    /// </summary>
    public T Value => _value;

    /// <summary>
    /// The failure, when one exists as an exception: the <see cref="ProxyRemoteInvocationException"/> of a
    /// <see cref="NexusResultState.RemoteError"/>, or the exception of a <see cref="NexusResultState.TooLarge"/>,
    /// <see cref="NexusResultState.LocalFailure"/> or a <see cref="NexusResultState.Disconnected"/> that failed a
    /// send. Null for the other states.
    /// </summary>
    public Exception? Error => _error;

    /// <summary>
    /// Why the session ended when <see cref="State"/> is <see cref="NexusResultState.Disconnected"/>; otherwise
    /// <see cref="NexNet.Messages.DisconnectReason.None"/>.
    /// </summary>
    public DisconnectReason DisconnectReason => _disconnectReason;

    /// <summary>
    /// True when the call completed and <see cref="Value"/> is set.
    /// </summary>
    public bool IsSuccess => _state == NexusResultState.Success;

    /// <summary>
    /// Application error code the remote side returned, when <see cref="State"/> is
    /// <see cref="NexusResultState.RemoteError"/>; otherwise null.
    /// </summary>
    public int? RemoteErrorCode => (_error as ProxyRemoteInvocationException)?.RemoteErrorCode;

    /// <summary>
    /// Full type name of the remote exception, when <see cref="State"/> is
    /// <see cref="NexusResultState.RemoteError"/> and the remote side sent it; otherwise null.
    /// </summary>
    public string? RemoteExceptionType => (_error as ProxyRemoteInvocationException)?.RemoteExceptionType;

    /// <summary>
    /// Remote message, when <see cref="State"/> is <see cref="NexusResultState.RemoteError"/> and the remote side
    /// sent it; otherwise null.
    /// </summary>
    public string? RemoteMessage => (_error as ProxyRemoteInvocationException)?.RemoteMessage;

    /// <summary>
    /// Gets the value when the call completed.
    /// </summary>
    /// <param name="value">The value the remote method returned, or the default value on failure.</param>
    /// <returns>True when <see cref="State"/> is <see cref="NexusResultState.Success"/>.</returns>
    public bool TryGetValue([MaybeNullWhen(false)] out T value)
    {
        value = _value;
        return _state == NexusResultState.Success;
    }

    /// <summary>
    /// Returns the value, or throws what the throwing proxy method throws for the same outcome.
    /// </summary>
    /// <returns>The value the remote method returned.</returns>
    /// <exception cref="ProxyRemoteInvocationException">The remote method threw.</exception>
    /// <exception cref="ProxyUnauthorizedException">The server refused the call as unauthorized.</exception>
    /// <exception cref="System.Threading.Tasks.TaskCanceledException">The call was canceled, or the session ended
    /// while it was pending.</exception>
    /// <exception cref="InvalidOperationException">The call was made while not connected, or failed locally.</exception>
    /// <exception cref="NexusMessageTooLargeException">The arguments exceed the peer's maximum message size.</exception>
    [StackTraceHidden]
    public T GetValueOrThrow()
    {
        if (_state == NexusResultState.Success)
            return _value;

        ThrowFailure();
        return default!;
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    [StackTraceHidden]
    private void ThrowFailure() => NexusOutcome.Throw(_state, _error);
}

/// <summary>
/// Outcome of a call to a method without a return value, made through a proxy's non-throwing <c>Try</c>
/// surface. The call never throws for a network, remote or send failure: the failure is a <see cref="State"/>
/// instead.
/// </summary>
/// <remarks>
/// <see cref="ThrowIfFailed"/> throws exactly what the throwing proxy method throws for the same outcome. The default
/// value of this struct is a <see cref="NexusResultState.Success"/>.
/// </remarks>
public readonly struct NexusResult
{
    private readonly Exception? _error;
    private readonly NexusResultState _state;
    private readonly DisconnectReason _disconnectReason;

    internal NexusResult(NexusResultState state, Exception? error, DisconnectReason disconnectReason)
    {
        _error = error;
        _state = state;
        _disconnectReason = disconnectReason;
    }

    /// <summary>
    /// Creates a <see cref="NexusResultState.Success"/> result.
    /// </summary>
    /// <returns>A completed result.</returns>
    public static NexusResult Success() => default;

    /// <summary>
    /// Creates a <see cref="NexusResultState.RemoteError"/> result: the remote method threw.
    /// </summary>
    /// <param name="exception">The remote failure. Its <see cref="ProxyRemoteInvocationException.RemoteErrorCode"/>,
    /// <see cref="ProxyRemoteInvocationException.RemoteExceptionType"/> and
    /// <see cref="ProxyRemoteInvocationException.RemoteMessage"/> are the result's remote details.</param>
    /// <returns>A result whose <see cref="Error"/> is <paramref name="exception"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="exception"/> is null.</exception>
    public static NexusResult RemoteError(ProxyRemoteInvocationException exception)
        => new(NexusResultState.RemoteError, ThrowIfNull(exception), DisconnectReason.None);

    /// <summary>
    /// Creates a <see cref="NexusResultState.Unauthorized"/> result: the server refused the call.
    /// </summary>
    /// <returns>A result without an <see cref="Error"/>.</returns>
    public static NexusResult Unauthorized() => new(NexusResultState.Unauthorized, null, DisconnectReason.None);

    /// <summary>
    /// Creates a <see cref="NexusResultState.Canceled"/> result: the call was canceled.
    /// </summary>
    /// <returns>A result without an <see cref="Error"/>.</returns>
    public static NexusResult Canceled() => new(NexusResultState.Canceled, null, DisconnectReason.None);

    /// <summary>
    /// Creates a <see cref="NexusResultState.Disconnected"/> result: the session ended before the call completed.
    /// </summary>
    /// <param name="reason">Why the session ended.</param>
    /// <param name="exception">The exception of a send that failed because the session closed, or null when the
    /// session ended while the call was pending.</param>
    /// <returns>A result whose <see cref="DisconnectReason"/> is <paramref name="reason"/>.</returns>
    public static NexusResult Disconnected(DisconnectReason reason, Exception? exception = null)
        => new(NexusResultState.Disconnected, exception, reason);

    /// <summary>
    /// Creates a <see cref="NexusResultState.NotConnected"/> result: the call was made while not connected.
    /// </summary>
    /// <returns>A result without an <see cref="Error"/>.</returns>
    public static NexusResult NotConnected() => new(NexusResultState.NotConnected, null, DisconnectReason.None);

    /// <summary>
    /// Creates a <see cref="NexusResultState.TooLarge"/> result: the arguments exceed the peer's maximum message size.
    /// </summary>
    /// <param name="exception">The size failure.</param>
    /// <returns>A result whose <see cref="Error"/> is <paramref name="exception"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="exception"/> is null.</exception>
    public static NexusResult TooLarge(NexusMessageTooLargeException exception)
        => new(NexusResultState.TooLarge, ThrowIfNull(exception), DisconnectReason.None);

    /// <summary>
    /// Creates a <see cref="NexusResultState.LocalFailure"/> result: the call failed locally.
    /// </summary>
    /// <param name="exception">The local failure.</param>
    /// <returns>A result whose <see cref="Error"/> is <paramref name="exception"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="exception"/> is null.</exception>
    public static NexusResult LocalFailure(Exception exception)
        => new(NexusResultState.LocalFailure, ThrowIfNull(exception), DisconnectReason.None);

    /// <summary>
    /// Outcome of the call.
    /// </summary>
    public NexusResultState State => _state;

    /// <summary>
    /// The failure, when one exists as an exception: the <see cref="ProxyRemoteInvocationException"/> of a
    /// <see cref="NexusResultState.RemoteError"/>, or the exception of a <see cref="NexusResultState.TooLarge"/>,
    /// <see cref="NexusResultState.LocalFailure"/> or a <see cref="NexusResultState.Disconnected"/> that failed a
    /// send. Null for the other states.
    /// </summary>
    public Exception? Error => _error;

    /// <summary>
    /// Why the session ended when <see cref="State"/> is <see cref="NexusResultState.Disconnected"/>; otherwise
    /// <see cref="NexNet.Messages.DisconnectReason.None"/>.
    /// </summary>
    public DisconnectReason DisconnectReason => _disconnectReason;

    /// <summary>
    /// True when the call completed.
    /// </summary>
    public bool IsSuccess => _state == NexusResultState.Success;

    /// <summary>
    /// Application error code the remote side returned, when <see cref="State"/> is
    /// <see cref="NexusResultState.RemoteError"/>; otherwise null.
    /// </summary>
    public int? RemoteErrorCode => (_error as ProxyRemoteInvocationException)?.RemoteErrorCode;

    /// <summary>
    /// Full type name of the remote exception, when <see cref="State"/> is
    /// <see cref="NexusResultState.RemoteError"/> and the remote side sent it; otherwise null.
    /// </summary>
    public string? RemoteExceptionType => (_error as ProxyRemoteInvocationException)?.RemoteExceptionType;

    /// <summary>
    /// Remote message, when <see cref="State"/> is <see cref="NexusResultState.RemoteError"/> and the remote side
    /// sent it; otherwise null.
    /// </summary>
    public string? RemoteMessage => (_error as ProxyRemoteInvocationException)?.RemoteMessage;

    /// <summary>
    /// Returns when the call completed; otherwise throws what the throwing proxy method throws for the same outcome.
    /// </summary>
    /// <exception cref="ProxyRemoteInvocationException">The remote method threw.</exception>
    /// <exception cref="ProxyUnauthorizedException">The server refused the call as unauthorized.</exception>
    /// <exception cref="System.Threading.Tasks.TaskCanceledException">The call was canceled, or the session ended
    /// while it was pending.</exception>
    /// <exception cref="InvalidOperationException">The call was made while not connected, or failed locally.</exception>
    /// <exception cref="NexusMessageTooLargeException">The arguments exceed the peer's maximum message size.</exception>
    [StackTraceHidden]
    public void ThrowIfFailed()
    {
        if (_state == NexusResultState.Success)
            return;

        ThrowFailure();
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    [StackTraceHidden]
    private void ThrowFailure() => NexusOutcome.Throw(_state, _error);

    internal static TException ThrowIfNull<TException>(TException exception)
        where TException : Exception
        => exception ?? throw new ArgumentNullException(nameof(exception));
}

/// <summary>
/// Outcome of a fire-and-forget call made through a proxy's non-throwing <c>Try</c> surface. The call never throws
/// for a network or send failure: the failure is a <see cref="State"/> instead.
/// </summary>
/// <remarks>
/// <see cref="NexusSendState.Sent"/> means the invocation was written to the session, not that the remote method ran.
/// The default value of this struct is <see cref="NexusSendState.Sent"/>.
/// </remarks>
public readonly struct NexusSendResult
{
    private readonly Exception? _error;
    private readonly NexusSendState _state;
    private readonly DisconnectReason _disconnectReason;

    internal NexusSendResult(NexusSendState state, Exception? error, DisconnectReason disconnectReason)
    {
        _error = error;
        _state = state;
        _disconnectReason = disconnectReason;
    }

    /// <summary>
    /// Creates a <see cref="NexusSendState.Sent"/> result: the invocation was written to the session.
    /// </summary>
    /// <returns>A sent result.</returns>
    public static NexusSendResult Sent() => default;

    /// <summary>
    /// Creates a <see cref="NexusSendState.Disconnected"/> result: the session ended before the invocation was sent.
    /// </summary>
    /// <param name="reason">Why the session ended.</param>
    /// <param name="exception">The exception of a send that failed because the session closed, or null when the
    /// session ended while the invocation waited for credit.</param>
    /// <returns>A result whose <see cref="DisconnectReason"/> is <paramref name="reason"/>.</returns>
    public static NexusSendResult Disconnected(DisconnectReason reason, Exception? exception = null)
        => new(NexusSendState.Disconnected, exception, reason);

    /// <summary>
    /// Creates a <see cref="NexusSendState.NotConnected"/> result: the call was made while not connected.
    /// </summary>
    /// <returns>A result without an <see cref="Error"/>.</returns>
    public static NexusSendResult NotConnected() => new(NexusSendState.NotConnected, null, DisconnectReason.None);

    /// <summary>
    /// Creates a <see cref="NexusSendState.TooLarge"/> result: the arguments exceed the peer's maximum message size.
    /// </summary>
    /// <param name="exception">The size failure.</param>
    /// <returns>A result whose <see cref="Error"/> is <paramref name="exception"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="exception"/> is null.</exception>
    public static NexusSendResult TooLarge(NexusMessageTooLargeException exception)
        => new(NexusSendState.TooLarge, NexusResult.ThrowIfNull(exception), DisconnectReason.None);

    /// <summary>
    /// Creates a <see cref="NexusSendState.LocalFailure"/> result: the send failed locally.
    /// </summary>
    /// <param name="exception">The local failure.</param>
    /// <returns>A result whose <see cref="Error"/> is <paramref name="exception"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="exception"/> is null.</exception>
    public static NexusSendResult LocalFailure(Exception exception)
        => new(NexusSendState.LocalFailure, NexusResult.ThrowIfNull(exception), DisconnectReason.None);

    /// <summary>
    /// Outcome of the send.
    /// </summary>
    public NexusSendState State => _state;

    /// <summary>
    /// The failure, when one exists as an exception: the exception of a <see cref="NexusSendState.TooLarge"/>,
    /// <see cref="NexusSendState.LocalFailure"/> or a <see cref="NexusSendState.Disconnected"/> that failed the send.
    /// Null for the other states.
    /// </summary>
    public Exception? Error => _error;

    /// <summary>
    /// Why the session ended when <see cref="State"/> is <see cref="NexusSendState.Disconnected"/>; otherwise
    /// <see cref="NexNet.Messages.DisconnectReason.None"/>.
    /// </summary>
    public DisconnectReason DisconnectReason => _disconnectReason;

    /// <summary>
    /// True when the invocation was written to the session.
    /// </summary>
    public bool IsSent => _state == NexusSendState.Sent;

    /// <summary>
    /// Returns when the invocation was sent; otherwise throws. A <see cref="NexusSendState.Disconnected"/> without
    /// an <see cref="Error"/> throws <see cref="System.Threading.Tasks.TaskCanceledException"/>; the other states
    /// throw what the throwing proxy method throws for the same outcome.
    /// </summary>
    /// <exception cref="System.Threading.Tasks.TaskCanceledException">The session ended before the invocation was
    /// sent.</exception>
    /// <exception cref="InvalidOperationException">The call was made while not connected, or failed locally.</exception>
    /// <exception cref="NexusMessageTooLargeException">The arguments exceed the peer's maximum message size.</exception>
    [StackTraceHidden]
    public void ThrowIfFailed()
    {
        if (_state == NexusSendState.Sent)
            return;

        ThrowFailure();
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    [StackTraceHidden]
    private void ThrowFailure() => NexusOutcome.Throw((NexusResultState)_state, _error);
}
