namespace NexNet.Invocation;

/// <summary>
/// Outcome of a call made through a proxy's non-throwing <c>Try</c> surface. The numeric values are part of the
/// contract shared with the Java and JavaScript clients.
/// </summary>
public enum NexusResultState : byte
{
    /// <summary>
    /// The call completed. A method with a return value carries it.
    /// </summary>
    Success = 0,

    /// <summary>
    /// The remote method threw. The error is a <see cref="ProxyRemoteInvocationException"/> carrying the remote
    /// error code, exception type and message the remote side sent.
    /// </summary>
    RemoteError = 1,

    /// <summary>
    /// The server refused the call as unauthorized.
    /// </summary>
    Unauthorized = 2,

    /// <summary>
    /// The caller's cancellation token canceled the call, before or after it was sent, or the peer reported the
    /// call as canceled.
    /// </summary>
    Canceled = 3,

    /// <summary>
    /// The session ended while the call was pending: waiting for invocation credit, sending, or waiting for the
    /// result. The disconnect reason is carried with the result.
    /// </summary>
    Disconnected = 4,

    /// <summary>
    /// The call was made while the session was not connected. Nothing was sent.
    /// </summary>
    NotConnected = 5,

    /// <summary>
    /// The arguments exceed the largest message the peer accepts. Nothing was sent, or the peer refused the
    /// streamed argument.
    /// </summary>
    TooLarge = 6,

    /// <summary>
    /// Any other failure on this side: a send failure, a result that could not be deserialized, an invalid result
    /// state, or a proxy mode that can not return a result. The error is the exception the throwing surface throws.
    /// </summary>
    LocalFailure = 7,
}

/// <summary>
/// Outcome of a fire-and-forget call made through a proxy's non-throwing <c>Try</c> surface. The numeric values are
/// shared with <see cref="NexusResultState"/> and are part of the contract with the Java and JavaScript clients.
/// </summary>
public enum NexusSendState : byte
{
    /// <summary>
    /// The invocation was written to the session. It does not mean that the remote method ran.
    /// </summary>
    Sent = 0,

    /// <summary>
    /// The session ended before the invocation was written, for example while it waited for invocation credit.
    /// </summary>
    Disconnected = NexusResultState.Disconnected,

    /// <summary>
    /// The call was made while the session was not connected. Nothing was sent.
    /// </summary>
    NotConnected = NexusResultState.NotConnected,

    /// <summary>
    /// The arguments exceed the largest message the peer accepts. Nothing was sent.
    /// </summary>
    TooLarge = NexusResultState.TooLarge,

    /// <summary>
    /// Any other failure on this side, such as a send failure or a proxy mode that does not allow the call. The
    /// error is the exception the throwing surface throws.
    /// </summary>
    LocalFailure = NexusResultState.LocalFailure,
}
