package com.dtronix.nexnet.invocation;

import com.dtronix.nexnet.DisconnectReason;
import com.dtronix.nexnet.NexusResult;
import com.dtronix.nexnet.NexusResultHooks;
import com.dtronix.nexnet.NexusResultState;
import com.dtronix.nexnet.serialization.Formatter;
import java.util.concurrent.CompletableFuture;
import org.jspecify.annotations.Nullable;

/**
 * One call to the server that expects a result, and its user-visible future: {@link Throwing} for the methods of the
 * proxy, {@link Try} for its Try surface (runtime contract section 3.7). {@link #cancel(boolean)} cancels the call:
 * before it is sent nothing is sent; after, {@code InvocationCancellation} is sent and the late result is consumed
 * (protocol specification section 4.5).
 *
 * <p>Every way a call ends goes through one mapping, {@link #finish}: it records the state and the value or error
 * fields on the call, once (the first outcome wins), and then the surface completes its future from them. The
 * throwing surface completes with the value or the exception {@link NexusResultHooks#exception} builds from the
 * fields; the Try surface completes normally with a {@code NexusResult} built from the same fields.
 *
 * @param <R> the result type
 * @param <F> the type of the future
 */
abstract class OutboundCall<R, F> extends CompletableFuture<F> {
    /** Waiting for invocation credit. */
    static final int WAITING = 0;
    /** Holding an invocation id; the invocation is being queued or streamed. */
    static final int SENDING = 1;
    /** Queued for the writer in full. */
    static final int SENT = 2;

    private static final int SUCCESS = NexusResultState.SUCCESS.code();
    private static final int REMOTE_ERROR = NexusResultState.REMOTE_ERROR.code();
    private static final int UNAUTHORIZED = NexusResultState.UNAUTHORIZED.code();
    private static final int CANCELED = NexusResultState.CANCELED.code();
    private static final int DISCONNECTED = NexusResultState.DISCONNECTED.code();
    private static final int NOT_CONNECTED = NexusResultState.NOT_CONNECTED.code();
    private static final int TOO_LARGE = NexusResultState.TOO_LARGE.code();
    private static final int LOCAL_FAILURE = NexusResultState.LOCAL_FAILURE.code();

    /** The runtime of the call; null for a call that failed before it reached one (not connected). */
    final @Nullable InvocationRuntime runtime;
    final int methodId;
    final @Nullable Formatter<R> formatter;
    byte[] arguments = new byte[0];
    volatile CreditGate.@Nullable Waiter waiter;

    // Guarded by this.
    int state = WAITING;
    int invocationId = -1;
    boolean cancellationSent;

    // The outcome, recorded once by finish (guarded by this; read by the surface after it was recorded).
    private volatile int outcome = -1;
    @Nullable R value;
    @Nullable Integer remoteCode;
    @Nullable String remoteType;
    @Nullable String remoteMessage;
    long size = -1;
    long limit = -1;
    @Nullable Throwable cause;
    DisconnectReason reason = DisconnectReason.NONE;
    int cancelKind;

    OutboundCall(@Nullable InvocationRuntime runtime, int methodId, @Nullable Formatter<R> formatter) {
        this.runtime = runtime;
        this.methodId = methodId;
        this.formatter = formatter;
    }

    // ------------------------------------------------------------------ the one mapping

    /**
     * Records how the call ended and completes its future. Only the first outcome is recorded; later ones (a cancel
     * racing the session's end, a late result) return false and change nothing.
     *
     * @return true when this outcome completed the call
     */
    private boolean finish(int state, @Nullable R value, @Nullable Integer code, @Nullable String type,
                           @Nullable String message, long size, long limit, @Nullable Throwable cause,
                           DisconnectReason reason, int cancelKind) {
        synchronized (this) {
            if (outcome >= 0 || isDone()) {
                return false;
            }
            this.value = value;
            this.remoteCode = code;
            this.remoteType = type;
            this.remoteMessage = message;
            this.size = size;
            this.limit = limit;
            this.cause = cause;
            this.reason = reason;
            this.cancelKind = cancelKind;
            this.outcome = state;
        }
        deliver(state);
        return true;
    }

    /** Completes the future from the recorded outcome; called once, after {@link #finish}. */
    abstract void deliver(int state);

    /** The exception of the recorded failure, for the throwing surface. */
    final RuntimeException failure(int state) {
        return NexusResultHooks.exception(state, remoteCode, remoteType, remoteMessage, size, limit, cause, reason,
            cancelKind);
    }

    final boolean succeed(@Nullable R result) {
        return finish(SUCCESS, result, null, null, null, -1, -1, null, DisconnectReason.NONE, 0);
    }

    final boolean remoteError(@Nullable Integer code, @Nullable String type, @Nullable String message) {
        return finish(REMOTE_ERROR, null, code, type, message, -1, -1, null, DisconnectReason.NONE, 0);
    }

    final boolean unauthorized() {
        return finish(UNAUTHORIZED, null, null, null, null, -1, -1, null, DisconnectReason.NONE, 0);
    }

    /**
     * Completes the call canceled.
     *
     * @param kind {@link NexusResultHooks#CANCELED_AFTER_START}, {@code CANCELED_BEFORE_SEND} or
     *     {@code CANCELED_BY_SERVER}
     */
    final boolean canceled(int kind) {
        return finish(CANCELED, null, null, null, null, -1, -1, null, DisconnectReason.NONE, kind);
    }

    final boolean disconnected(DisconnectReason why) {
        return finish(DISCONNECTED, null, null, null, null, -1, -1, null, why, 0);
    }

    final boolean notConnected() {
        return finish(NOT_CONNECTED, null, null, null, null, -1, -1, null, DisconnectReason.NONE, 0);
    }

    final boolean tooLarge(long bytes, long max) {
        return finish(TOO_LARGE, null, null, null, null, bytes, max, null, DisconnectReason.NONE, 0);
    }

    final boolean localFailure(Throwable error) {
        return finish(LOCAL_FAILURE, null, null, null, null, -1, -1, error, DisconnectReason.NONE, 0);
    }

    /** Whether an outcome was recorded (the call no longer needs its id or a result). */
    final boolean finished() {
        return outcome >= 0 || isDone();
    }

    /**
     * The recorded outcome. Its fields were written before it (under this), so they are visible after this read.
     *
     * @return the state code, or -1 when no outcome was recorded
     */
    final int recordedOutcome() {
        return outcome;
    }

    /** Whether the call ended canceled by its caller or the session (the stream of its argument stops). */
    final boolean canceledOrClosed() {
        int current = outcome;
        return current == CANCELED || current == DISCONNECTED;
    }

    /**
     * Cancels the call for its token or {@code cancel}, then tells the runtime, which removes the credit waiter or
     * sends {@code InvocationCancellation} if the invocation was already sent.
     *
     * @return true when this cancellation completed the call
     */
    final boolean cancelCall() {
        boolean won = canceled(NexusResultHooks.CANCELED_AFTER_START);
        InvocationRuntime current = runtime;
        if (won && current != null) {
            current.onCallCanceled(this);
        }
        return won;
    }

    /**
     * Records the transition to {@link #SENT}.
     *
     * @return true when the call was canceled meanwhile and the caller must send the cancellation
     */
    synchronized boolean markSent() {
        state = SENT;
        if (outcome == CANCELED && !cancellationSent) {
            cancellationSent = true;
            return true;
        }
        return false;
    }

    /**
     * The call of a proxy method: completes with the value, or exceptionally as the runtime contract describes. Not
     * final so that a test can hold {@link #deliver} between recording and delivering an outcome.
     */
    static class Throwing<R> extends OutboundCall<R, R> {
        Throwing(InvocationRuntime runtime, int methodId, @Nullable Formatter<R> formatter) {
            super(runtime, methodId, formatter);
        }

        @Override
        void deliver(int state) {
            if (state == SUCCESS) {
                super.complete(value);
            } else {
                super.completeExceptionally(failure(state));
            }
        }

        /**
         * Cancels the call. Completes this future canceled at once (on the calling thread), then tells the runtime,
         * which sends {@code InvocationCancellation} if the invocation was already sent.
         */
        @Override
        public boolean cancel(boolean mayInterruptIfRunning) {
            if (cancelCall()) {
                return true;
            }
            // Another outcome was recorded first. It counts as completed from the moment it was recorded: if it is
            // not delivered yet, deliver it here (the second delivery is a no-op), so that, as CompletableFuture.cancel
            // on master, the future is done on return and the result is true when it ended canceled.
            int recorded = recordedOutcome();
            if (recorded >= 0 && !isDone()) {
                deliver(recorded);
            }
            return isCancelled();
        }
    }

    /**
     * The call of a Try method: completes normally with a {@code NexusResult}. {@link #cancel(boolean)} cancels the
     * call as the throwing call does but completes the future normally with a {@code CANCELED} result, so
     * {@link #isCancelled()} and {@link #isCompletedExceptionally()} stay false.
     */
    static final class Try<R> extends OutboundCall<R, NexusResult<R>> {
        Try(@Nullable InvocationRuntime runtime, int methodId, @Nullable Formatter<R> formatter) {
            super(runtime, methodId, formatter);
        }

        @Override
        void deliver(int state) {
            super.complete(NexusResultHooks.result(state, value, remoteCode, remoteType, remoteMessage, size, limit,
                cause, reason, cancelKind));
        }

        /**
         * Cancels the call and completes the future normally with a {@code CANCELED} result.
         *
         * @return true when this completed the future, false when it was already done
         */
        @Override
        public boolean cancel(boolean mayInterruptIfRunning) {
            return cancelCall();
        }
    }
}
