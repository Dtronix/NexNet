package com.dtronix.nexnet;

import org.jspecify.annotations.Nullable;

/**
 * The outcome of a fire-and-forget call (C# {@code void}) through the Try surface ({@code proxy.tryCall()}). The
 * future completes once the outcome is known and never exceptionally; {@code SENT} means the invocation was written
 * to the session, not that the method ran. Only the runtime creates results.
 *
 * <p>{@link #throwIfFailed()} throws what the fire-and-forget method throws in the same situation ({@code NOT_CONNECTED},
 * {@code TOO_LARGE}, an argument writer failure), and for {@code DISCONNECTED} the {@code CancellationException}
 * whose cause is a {@code SessionClosedException}. A streamed argument the server refused is {@code TOO_LARGE} (size 0)
 * for the abort reason {@code TooLarge} and {@code LOCAL_FAILURE} for {@code Busy}; for both, as the fire-and-forget
 * method, it throws a {@code NexusBusyException}.
 */
public final class NexusSendResult {
    private final NexusSendState state;
    private final @Nullable NexusCallError error;
    private final DisconnectReason disconnectReason;
    // A TOO_LARGE for a streamed argument the server refused: the fire-and-forget method throws NexusBusyException.
    private final boolean refusedTooLarge;

    NexusSendResult(NexusSendState state, @Nullable NexusCallError error, DisconnectReason disconnectReason,
                    boolean refusedTooLarge) {
        this.state = state;
        this.error = error;
        this.disconnectReason = disconnectReason;
        this.refusedTooLarge = refusedTooLarge;
    }

    /**
     * How the call ended.
     *
     * @return the state
     */
    public NexusSendState state() {
        return state;
    }

    /**
     * Whether the invocation was written to the session.
     *
     * @return true for {@code SENT}
     */
    public boolean isSent() {
        return state == NexusSendState.SENT;
    }

    /**
     * The error of a failed send.
     *
     * @return the error; null on {@code SENT}, non-null otherwise
     */
    public @Nullable NexusCallError error() {
        return error;
    }

    /**
     * Why the session ended, for a {@code DISCONNECTED} result.
     *
     * @return the reason; {@link DisconnectReason#NONE} for another state
     */
    public DisconnectReason disconnectReason() {
        return disconnectReason;
    }

    /**
     * Throws, unless the invocation was sent, the exception of the failure.
     *
     * @throws RuntimeException for every state but {@code SENT}
     */
    public void throwIfFailed() {
        NexusCallError e = error;
        if (state == NexusSendState.SENT || e == null) {
            return;
        }
        if (refusedTooLarge) {
            throw NexusResultHooks.refusedArgument();
        }
        throw NexusResultHooks.exception(state.code(), null, null, null, e.size(), e.limit(), e.cause(),
            disconnectReason, NexusResultHooks.CANCELED_AFTER_START);
    }

    @Override
    public String toString() {
        switch (state) {
            case SENT:
                return "NexusSendResult{SENT}";
            case DISCONNECTED:
                return "NexusSendResult{DISCONNECTED, reason=" + disconnectReason + "}";
            default:
                return "NexusSendResult{" + state + ", error=" + error + "}";
        }
    }
}
