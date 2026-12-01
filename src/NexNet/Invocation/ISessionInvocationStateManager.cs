using System;
using System.Threading;
using System.Threading.Tasks;
using NexNet.Internals;
using NexNet.Messages;

namespace NexNet.Invocation;

/// <summary>
/// Interface for managing invocation state for a session.
/// </summary>
internal interface ISessionInvocationStateManager
{
    /// <summary>
    /// Generates a unique invocation ID for the current session.
    /// </summary>
    /// <remarks>
    /// This method is thread-safe and ensures that the returned ID is not currently in use by any other invocation in the same session.
    /// </remarks>
    /// <param name="addToCurrentInvocations">If true, the invocation ID will be added to the current invocations list. If false, it will not.</param>
    /// <returns>A unique ushort value representing the invocation ID.</returns>
    ushort GetNextId(bool addToCurrentInvocations);

    /// <summary>
    /// Updates the invocation state with the result message.
    /// </summary>
    /// <param name="message">The result message to process.</param>
    void UpdateInvocationResult(InvocationResultMessage message);

    /// <summary>
    /// True if a call with this ID is waiting for its result.
    /// </summary>
    bool IsOutstanding(ushort invocationId);

    /// <summary>
    /// Calls waiting for their result: from the moment a call has invocation credit and its ID until it completes. A
    /// call still waiting for credit is not counted, nor is a call canceled after send (it is completed, though its ID
    /// stays reserved until the late reply, see <see cref="ReservedIdCount"/>). For snapshots: may take internal locks.
    /// </summary>
    int OutstandingCount => 0;

    /// <summary>
    /// Outbound invocation IDs this session holds: calls awaiting their result, calls canceled after send whose late
    /// reply has not arrived yet, and streamed IgnoreReturn arguments still being sent. A call waiting for invocation
    /// credit holds no ID. An ID is reusable only once it leaves this count. Takes the ID lock.
    /// </summary>
    int ReservedIdCount => 0;

    /// <summary>
    /// Fails a call that is waiting for its result, e.g. because the peer refused its large argument.
    /// </summary>
    void FailInvocation(ushort invocationId, Exception exception);

    /// <summary>
    /// Frees a tracked ID taken with <c>GetNextId(true)</c> for an invocation that expects no result.
    /// </summary>
    void ReleaseId(ushort invocationId);

    /// <summary>
    /// Sends an invocation that expects a result, which completes <paramref name="state"/>.
    /// </summary>
    /// <param name="state">State the result completes; it stays owned by the caller. A call canceled before it is
    /// sent completes it as canceled, and a failed send completes it with the failure.</param>
    /// <param name="methodId">The method ID to invoke.</param>
    /// <param name="serializedArguments">Pre-serialized argument bytes.</param>
    /// <param name="session">The session to invoke on.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <param name="argumentsOwner">Optional pooled buffer backing the arguments; returned once the message is sent.</param>
    /// <returns>Completes when the send has finished. Never fails: failures are set on <paramref name="state"/>.
    /// Pooled: read it exactly once.</returns>
    ValueTask InvokeMethodWithResultCore(
        RegisteredInvocationState state,
        ushort methodId,
        Memory<byte> serializedArguments,
        INexusSession session,
        CancellationToken? cancellationToken = null,
        NexNet.Serialization.PooledArrayBufferWriter? argumentsOwner = null);

    /// <summary>
    /// Cancels all pending invocations because the session is closing, without a disconnect reason.
    /// </summary>
    void CancelAll();

    /// <summary>
    /// Completes all pending invocations because the session is closing: the <c>Try</c> surface reports them as
    /// <see cref="NexusResultState.Disconnected"/> with <paramref name="reason"/>, the throwing surface as canceled.
    /// A call registered from then on completes the same way without being sent.
    /// </summary>
    /// <param name="reason">Why the session is closing.</param>
    void CancelAll(DisconnectReason reason) => CancelAll();
}
