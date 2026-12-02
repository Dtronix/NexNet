using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;

namespace NexNet.Invocation;

/// <summary>
/// Maps a failed outcome of the <c>Try</c> surface to the exception the throwing surface throws for the same case.
/// </summary>
internal static class NexusOutcome
{
    /// <summary>
    /// Message of the exception a call made while not connected throws.
    /// </summary>
    internal const string NotConnectedMessage = "Session is not connected";

    /// <summary>
    /// Throws what the throwing surface throws for <paramref name="state"/>. Exceptions that existed when the call
    /// failed (<paramref name="error"/>) are rethrown with their stack trace; the others are created here, so no
    /// instance is ever shared between results.
    /// </summary>
    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    [StackTraceHidden]
    internal static void Throw(NexusResultState state, Exception? error)
    {
        switch (state)
        {
            case NexusResultState.Unauthorized:
                throw new ProxyUnauthorizedException();

            case NexusResultState.Canceled:
                throw new TaskCanceledException();

            case NexusResultState.Disconnected:
                // A send that failed because the session closed is rethrown as it is today.
                if (error != null)
                    ExceptionDispatchInfo.Throw(error);
                throw new TaskCanceledException();

            case NexusResultState.NotConnected:
                throw new InvalidOperationException(NotConnectedMessage);

            case NexusResultState.RemoteError:
                if (error != null)
                    ExceptionDispatchInfo.Throw(error);
                throw new ProxyRemoteInvocationException();

            default:
                if (error != null)
                    ExceptionDispatchInfo.Throw(error);
                throw new InvalidOperationException($"Invocation failed with state {state}.");
        }
    }
}
