using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using NexNet.Collections.Lists;
using NexNet.Internals;
using NexNet.Logging;
using NexNet.Messages;
using NexNet.Pipes;
using NexNet.Serialization;

namespace NexNet.Invocation;

/// <summary>
/// Interface for invocations on remote hubs.
/// </summary>
public interface IProxyInvoker
{
    /// <summary>
    /// Configures the proxy invoker with the specified parameters.
    /// </summary>
    /// <param name="session">The session to be used by the proxy invoker. Null on the server.</param>
    /// <param name="sessionManager">The session manager to be used by the proxy invoker. Null on the client</param>
    /// <param name="mode">The invocation mode to be used by the proxy invoker.</param>
    /// <param name="modeArguments">The arguments for the invocation mode. Can be null.</param>
    internal void Configure(
        INexusSession? session,
        IServerSessionManager? sessionManager,
        ProxyInvocationMode mode,
        object? modeArguments);

    /// <summary>
    /// Logger for the current session.
    /// </summary>
    INexusLogger? Logger { get; }

    /// <summary>
    /// Invokes the specified method on the connected session and waits until the message has been completely sent.
    /// Will not wait for results on invocations and will instruct the proxy to dismiss any results.
    /// </summary>
    /// <param name="methodId">Method ID to invoke.</param>
    /// <param name="serializedArguments">Pre-serialized argument bytes.</param>
    /// <param name="flags">Special flags for the invocation of this method.</param>
    /// <returns>Task which returns when the invocations messages have been issued.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if the invocation mode is set in an invalid mode.</exception>
    ValueTask ProxyInvokeMethodCore(ushort methodId, Memory<byte> serializedArguments, InvocationFlags flags);

    /// <summary>
    /// Invokes a method ID on the connection with the optionally passed arguments and optional cancellation token
    /// and waits the completion of the invocation.
    /// </summary>
    /// <param name="methodId">Method ID to invoke.</param>
    /// <param name="serializedArguments">Pre-serialized argument bytes.</param>
    /// <param name="cancellationToken">Optional cancellation token to allow cancellation of remote invocation.</param>
    /// <returns>ValueTask which completes upon remote invocation completion.</returns>
    /// <exception cref="ProxyRemoteInvocationException">Throws this exception if the remote invocation threw an exception.</exception>
    /// <exception cref="InvalidOperationException">Invocation returned invalid state data upon completion.</exception>
    ValueTask ProxyInvokeAndWaitForResultCore(ushort methodId, Memory<byte> serializedArguments, CancellationToken? cancellationToken = null);

    /// <summary>
    /// Invokes a method ID on the connection with the optionally passed arguments and optional cancellation token,
    /// waits the completion of the invocation and returns the value of the invocation.
    /// </summary>
    /// <typeparam name="TReturn">Expected type to be returned by the remote invocation proxy.</typeparam>
    /// <param name="methodId">Method ID to invoke.</param>
    /// <param name="serializedArguments">Pre-serialized argument bytes.</param>
    /// <param name="cancellationToken">Optional cancellation token to allow cancellation of remote invocation.</param>
    /// <returns>ValueTask with the containing return result which completes upon remote invocation completion.</returns>
    /// <exception cref="ProxyRemoteInvocationException">Throws this exception if the remote invocation threw an exception.</exception>
    /// <exception cref="InvalidOperationException">Invocation returned invalid state data upon completion.</exception>
    ValueTask<TReturn> ProxyInvokeAndWaitForResultCore<TReturn>(ushort methodId, Memory<byte> serializedArguments, CancellationToken? cancellationToken = null);

    /// <summary>
    /// Invokes the specified method with arguments written into a pooled buffer. The buffer is returned to its pool
    /// once the invocation message has been sent.
    /// </summary>
    async ValueTask ProxyInvokeMethodCore(ushort methodId, PooledArrayBufferWriter serializedArguments, InvocationFlags flags)
    {
        try
        {
            await ProxyInvokeMethodCore(methodId, serializedArguments.WrittenMemory, flags).ConfigureAwait(false);
        }
        finally
        {
            serializedArguments.Return();
        }
    }

    /// <summary>
    /// Invokes a pipe or channel method with arguments written into a pooled buffer. The buffer is returned to its pool
    /// once the invocation message has been sent.
    /// </summary>
    /// <param name="methodId">Method ID to invoke.</param>
    /// <param name="serializedArguments">Arguments, with the pipe as its <see cref="ProxyGetDuplexPipeInitialId"/>.</param>
    /// <param name="flags">Special flags for the invocation of this method.</param>
    /// <param name="pipe">
    /// The pipe named in the arguments. It is marked as sent, so closing it before the other side has answered closes
    /// it there too.
    /// </param>
    /// <returns>Task which returns when the invocations messages have been issued.</returns>
    /// <exception cref="InvalidOperationException">The pipe was disposed or already sent with another invocation.</exception>
    ValueTask ProxyInvokeMethodCore(ushort methodId, PooledArrayBufferWriter serializedArguments, InvocationFlags flags, INexusDuplexPipe? pipe);

    /// <summary>
    /// Invokes a method with arguments written into a pooled buffer and waits for completion.
    /// The buffer is returned to its pool when the invocation completes.
    /// </summary>
    async ValueTask ProxyInvokeAndWaitForResultCore(ushort methodId, PooledArrayBufferWriter serializedArguments, CancellationToken? cancellationToken = null)
    {
        try
        {
            await ProxyInvokeAndWaitForResultCore(methodId, serializedArguments.WrittenMemory, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            serializedArguments.Return();
        }
    }

    /// <summary>
    /// Invokes a method with arguments written into a pooled buffer, waits for completion and returns the result.
    /// The buffer is returned to its pool when the invocation completes.
    /// </summary>
    async ValueTask<TReturn> ProxyInvokeAndWaitForResultCore<TReturn>(ushort methodId, PooledArrayBufferWriter serializedArguments, CancellationToken? cancellationToken = null)
    {
        try
        {
            return await ProxyInvokeAndWaitForResultCore<TReturn>(methodId, serializedArguments.WrittenMemory, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            serializedArguments.Return();
        }
    }

    /// <summary>
    /// Gets the Initial Id of the duplex pipe.
    /// </summary>
    /// <param name="pipe">Pipe to retrieve the Id of.</param>
    /// <returns>Initial id of the pipe.</returns>
    byte ProxyGetDuplexPipeInitialId(INexusDuplexPipe? pipe);


    /// <summary>
    /// Provides client side access to a configured list.
    /// </summary>
    /// <param name="id">
    ///     A unique identifier for the list collection to configure.
    ///     This must match the identifier used when retrieving or starting the collection.
    /// </param>
    /// <typeparam name="T">The element type stored in the list.</typeparam>
    /// <returns>List ready for use.</returns>
    INexusList<T> ProxyGetConfiguredNexusList<T>(ushort id);

}
