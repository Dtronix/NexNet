using System.Threading.Tasks;

namespace NexNet.Pipes;

internal interface IPipeStateManager
{
    /// <summary>
    /// Id of the pipe.
    /// </summary>
    ushort Id { get; }

    /// <summary>
    /// Notifies the other end of the pipe that the state has changed.
    /// </summary>
    /// <returns>Task which completes when the change in state has been sent.</returns>
    ValueTask NotifyState();

    /// <summary>
    /// Updates the state of the NexusDuplexPipe .
    /// </summary>
    /// <param name="updatedState">The state to update to.</param>
    /// <param name="remove">Removes the state from the pipe. Otherwise it is added.</param>
    /// <returns>
    /// True if the state changed and the other end has to be notified. False if it did not change, or if the change is
    /// deferred until the pipe is ready.
    /// </returns>
    bool UpdateState(NexusDuplexPipe.State updatedState, bool remove = false);

    /// <summary>
    /// State of the pipe.
    /// </summary>
    NexusDuplexPipe.State CurrentState { get; }

    /// <summary>
    /// Grants the peer <paramref name="bytes"/> more credit to send on this pipe. Coalesced; never waits.
    /// </summary>
    void GrantCredit(int bytes)
    {
    }

    /// <summary>
    /// Reserves <paramref name="bytes"/> from the session budget for an item larger than the window, waiting in FIFO
    /// order until it fits. Returns false if canceled.
    /// </summary>
    ValueTask<bool> ReserveExtraAsync(int bytes, System.Threading.CancellationToken cancellationToken) => new(true);

    /// <summary>
    /// Returns budget reserved with <see cref="ReserveExtraAsync"/>.
    /// </summary>
    void ReleaseExtra(int bytes)
    {
    }

    /// <summary>
    /// Resets the pipe after the peer sent an item that breaks the channel framing; the session stays up.
    /// </summary>
    void Reset(PipeResetReason reason)
    {
    }
}
