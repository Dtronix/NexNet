package com.dtronix.nexnet;

import org.jspecify.annotations.Nullable;

/**
 * The outcome of a call through the Try surface ({@code proxy.tryCall()}) of a method with a result: C#
 * {@code ValueTask<T>} ({@code NexusResult<T>}) or {@code ValueTask} ({@code NexusResult<Void>}, value null). The
 * future of a Try call never completes exceptionally for a network, remote, send or cancellation outcome; the
 * outcome is this value. Only the runtime creates results.
 *
 * <p>{@link #getValueOrThrow()} and {@link #throwIfFailed()} throw exactly what the throwing method completes with in
 * the same situation (class, message and cause), a new exception per call; a {@code LOCAL_FAILURE} rethrows its
 * {@link NexusCallError#cause()}.
 *
 * @param <T> the value type
 */
public final class NexusResult<T> {
    private final NexusResultState state;
    private final @Nullable T value;
    private final @Nullable NexusCallError error;
    private final DisconnectReason disconnectReason;
    /** Which cancellation a {@code CANCELED} result is (NexusResultHooks.CANCELED_*): it picks the message. */
    final int cancelKind;

    NexusResult(NexusResultState state, @Nullable T value, @Nullable NexusCallError error,
                DisconnectReason disconnectReason, int cancelKind) {
        this.state = state;
        this.value = value;
        this.error = error;
        this.disconnectReason = disconnectReason;
        this.cancelKind = cancelKind;
    }

    /**
     * How the call ended.
     *
     * @return the state
     */
    public NexusResultState state() {
        return state;
    }

    /**
     * Whether the server method returned.
     *
     * @return true for {@code SUCCESS}
     */
    public boolean isSuccess() {
        return state == NexusResultState.SUCCESS;
    }

    /**
     * The value of a {@code SUCCESS}.
     *
     * @return the value; null for another state and for a method without a value
     */
    public @Nullable T value() {
        return value;
    }

    /**
     * The error of a failed call.
     *
     * @return the error; null on {@code SUCCESS}, non-null otherwise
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
     * The application error code of a {@code REMOTE_ERROR}.
     *
     * @return the code, or null when the server sent none or for another state
     */
    public @Nullable Integer remoteErrorCode() {
        return error == null ? null : error.code();
    }

    /**
     * The remote exception type name of a {@code REMOTE_ERROR}.
     *
     * @return the type, or null when the server sent none or for another state
     */
    public @Nullable String remoteExceptionType() {
        return error == null ? null : error.remoteType();
    }

    /**
     * The remote exception message of a {@code REMOTE_ERROR}.
     *
     * @return the message, or null when the server sent none or for another state
     */
    public @Nullable String remoteMessage() {
        return error == null ? null : error.remoteMessage();
    }

    /**
     * The value of a {@code SUCCESS}, or the exception the throwing method completes with in the same situation.
     *
     * @return the value (null for a method without a value)
     * @throws RuntimeException for every state but {@code SUCCESS}
     */
    public @Nullable T getValueOrThrow() {
        throwIfFailed();
        return value;
    }

    /**
     * Throws, unless the call succeeded, the exception the throwing method completes with in the same situation.
     *
     * @throws RuntimeException for every state but {@code SUCCESS}
     */
    public void throwIfFailed() {
        NexusCallError e = error;
        if (state == NexusResultState.SUCCESS || e == null) {
            return;
        }
        throw NexusResultHooks.exception(state.code(), e.code(), e.remoteType(), e.remoteMessage(), e.size(),
            e.limit(), e.cause(), disconnectReason, cancelKind);
    }

    @Override
    public String toString() {
        switch (state) {
            case SUCCESS:
                return "NexusResult{SUCCESS, value=" + value + "}";
            case DISCONNECTED:
                return "NexusResult{DISCONNECTED, reason=" + disconnectReason + "}";
            default:
                return "NexusResult{" + state + ", error=" + error + "}";
        }
    }
}
