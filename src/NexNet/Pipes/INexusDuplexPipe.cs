using System.IO.Pipelines;
using System.Threading.Tasks;

namespace NexNet.Pipes;

/// <summary>
/// Main interface for duplex pipe interaction with the Nexus system.
/// </summary>
public interface INexusDuplexPipe : IDuplexPipe
{
    /// <summary>
    /// Id of the pipe.
    /// </summary>
    ushort Id { get; }

    /// <summary>
    /// Task which completes when the pipe is ready for usage on the invoking side.
    /// </summary>
    /// <remarks>
    /// Fails with <see cref="NexusBusyException"/> if the remote side refuses the pipe, and is canceled if the pipe is
    /// disposed or the session ends before the pipe is ready. Completing the pipe early does not cancel it.
    /// </remarks>
    Task ReadyTask { get; }

    /// <summary>
    /// Task which completes when the pipe has been completed on the invoking side.
    /// </summary>
    /// <remarks>Canceled if the pipe is disposed or the session ends before the pipe is ready.</remarks>
    Task CompleteTask { get; }

    /// <summary>
    /// Sets the pipe to the complete state and closes the other end of the connection.
    /// Do not use the pipe after calling this method.
    /// </summary>
    /// <remarks>
    /// Can be called before the pipe is ready: the other end is then closed as soon as it has opened the pipe. A rented
    /// pipe keeps its slot (<c>ConfigBase.MaxPipes</c>) until it is disposed.
    /// </remarks>
    /// <returns>
    /// Task which completes when the close has been sent, or at once if the pipe is not ready yet.
    /// </returns>
    ValueTask CompleteAsync();

    internal NexusPipeWriter WriterCore { get; }
    internal NexusPipeReader ReaderCore { get; }
}
