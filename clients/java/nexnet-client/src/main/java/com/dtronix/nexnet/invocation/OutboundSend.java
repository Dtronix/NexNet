package com.dtronix.nexnet.invocation;

import com.dtronix.nexnet.DisconnectReason;
import com.dtronix.nexnet.NexusBusyException;
import com.dtronix.nexnet.NexusResultHooks;
import com.dtronix.nexnet.NexusSendResult;
import com.dtronix.nexnet.NexusSendState;
import java.util.concurrent.CompletableFuture;
import org.jspecify.annotations.Nullable;

/**
 * The completion of an invocation sent with {@code IgnoreReturn}: {@link Throwing} for
 * {@link InvocationRuntime#invokeIgnoreReturn} (fire-and-forget methods, pipes and channels), {@link Try} for the
 * Try surface's fire-and-forget methods (runtime contract section 3.7). As {@link OutboundCall}, every outcome goes
 * through one mapping, {@link #finish}, and the first one wins.
 *
 * @param <F> the type of the future
 */
abstract class OutboundSend<F> extends CompletableFuture<F> {
    /** The message of a streamed argument the server refused. */
    static final String BUSY_MESSAGE = NexusResultHooks.REFUSED_ARGUMENT_MESSAGE;

    private static final int SENT = NexusSendState.SENT.code();
    private static final int DISCONNECTED = NexusSendState.DISCONNECTED.code();
    private static final int NOT_CONNECTED = NexusSendState.NOT_CONNECTED.code();
    private static final int TOO_LARGE = NexusSendState.TOO_LARGE.code();
    private static final int LOCAL_FAILURE = NexusSendState.LOCAL_FAILURE.code();

    // The outcome, recorded once by finish (guarded by this).
    private int outcome = -1;
    long size = -1;
    long limit = -1;
    @Nullable Throwable cause;
    DisconnectReason reason = DisconnectReason.NONE;
    /** A streamed argument refused with {@code MessageAbort} {@code TooLarge}. */
    boolean refusedTooLarge;

    private boolean finish(int state, long size, long limit, @Nullable Throwable cause, DisconnectReason reason,
                           boolean refusedTooLarge) {
        synchronized (this) {
            if (outcome >= 0 || isDone()) {
                return false;
            }
            this.size = size;
            this.limit = limit;
            this.cause = cause;
            this.reason = reason;
            this.refusedTooLarge = refusedTooLarge;
            this.outcome = state;
        }
        deliver(state);
        return true;
    }

    /** Completes the future from the recorded outcome; called once, after {@link #finish}. */
    abstract void deliver(int state);

    final boolean sent() {
        return finish(SENT, -1, -1, null, DisconnectReason.NONE, false);
    }

    final boolean disconnected(DisconnectReason why) {
        return finish(DISCONNECTED, -1, -1, null, why, false);
    }

    final boolean notConnected() {
        return finish(NOT_CONNECTED, -1, -1, null, DisconnectReason.NONE, false);
    }

    final boolean tooLarge(long bytes, long max) {
        return finish(TOO_LARGE, bytes, max, null, DisconnectReason.NONE, false);
    }

    final boolean localFailure(Throwable error) {
        return finish(LOCAL_FAILURE, -1, -1, error, DisconnectReason.NONE, false);
    }

    /**
     * A streamed argument the server refused with {@code MessageAbort}: {@code TOO_LARGE} (size 0) for reason
     * {@code TooLarge}, {@code LOCAL_FAILURE} with a {@link NexusBusyException} for {@code Busy}.
     */
    final boolean refused(int abortReason, long max) {
        if (abortReason == InvocationRuntime.ABORT_TOO_LARGE) {
            return finish(TOO_LARGE, 0, max, null, DisconnectReason.NONE, true);
        }
        return localFailure(new NexusBusyException(BUSY_MESSAGE));
    }

    /** The future of {@link InvocationRuntime#invokeIgnoreReturn}: completes once sent, or exceptionally. */
    static final class Throwing extends OutboundSend<Void> {
        @Override
        void deliver(int state) {
            if (state == SENT) {
                super.complete(null);
            } else if (refusedTooLarge) {
                // The fire-and-forget surface reports a refused argument as busy, whatever the abort reason.
                super.completeExceptionally(NexusResultHooks.refusedArgument());
            } else {
                super.completeExceptionally(NexusResultHooks.exception(state, null, null, null, size, limit, cause,
                    reason, NexusResultHooks.CANCELED_AFTER_START));
            }
        }
    }

    /**
     * The future of a Try fire-and-forget call: completes normally with a {@link NexusSendResult}. It cannot be
     * canceled: {@link #cancel(boolean)} returns false and does nothing.
     */
    static final class Try extends OutboundSend<NexusSendResult> {
        @Override
        void deliver(int state) {
            super.complete(NexusResultHooks.sendResult(state, size, limit, cause, reason, refusedTooLarge));
        }

        /**
         * A fire-and-forget invocation has no cancellation.
         *
         * @return false
         */
        @Override
        public boolean cancel(boolean mayInterruptIfRunning) {
            return false;
        }
    }
}
