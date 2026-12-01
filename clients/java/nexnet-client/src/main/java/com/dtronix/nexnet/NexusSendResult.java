package com.dtronix.nexnet;

import org.jspecify.annotations.Nullable;

/**
 * The outcome of a fire-and-forget call (C# {@code void}) through the Try surface ({@code proxy.tryCall()}). The
 * future completes once the outcome is known and never exceptionally; {@code SENT} means the invocation was written
 * to the session, not that the method ran. Only the runtime creates results.
 *
 * <p>{@link #throwIfFailed()} throws what the fire-and-forget method throws in the same situation ({@code NOT_CONNECTED},
 * {@code TOO_LARGE}, an argument writer failure), and for {@code DISCONNECTED} the {@code CancellationException}
 * whose cause is a {@code SessionClosedException}.
 */
public final class NexusSendResult {
    private final NexusSendState state;
    private final @Nullable NexusCallError error;
    private final DisconnectReason disconnectReason;

    NexusSendResult(NexusSendState state, @Nullable NexusCallError error, DisconnectReason disconnectReason) {
        this.state = state;
        this.error = error;
        this.disconnectReason = disconnectReason;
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
