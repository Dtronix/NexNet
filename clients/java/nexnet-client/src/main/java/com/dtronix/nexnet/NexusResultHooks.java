package com.dtronix.nexnet;

import com.dtronix.nexnet.session.SessionClosedException;
import java.util.concurrent.CancellationException;
import org.jspecify.annotations.Nullable;

/**
 * Runtime access to the call results of the Try surface ({@link NexusResult}, {@link NexusSendResult}), which have no
 * public constructors, and the one function that builds the exception of a failed call for both surfaces. For the
 * NexNet runtime only; neither user code nor generated code calls it.
 */
public final class NexusResultHooks {
    /** A {@code CANCELED} call canceled by its token or {@code cancel} after it started: no message. */
    public static final int CANCELED_AFTER_START = 0;
    /** A {@code CANCELED} call whose token was canceled before the call: nothing was sent. */
    public static final int CANCELED_BEFORE_SEND = 1;
    /** A {@code CANCELED} call the server answered with {@code Canceled}. */
    public static final int CANCELED_BY_SERVER = 2;
    /** The message of a streamed argument the server refused ({@link NexusBusyException}). */
    public static final String REFUSED_ARGUMENT_MESSAGE = "The server has no room for the argument right now.";

    private NexusResultHooks() {
    }

    /**
     * Creates the result of a call with a result.
     *
     * @param state the {@link NexusResultState} code
     * @param value the value of a {@code SUCCESS}
     * @param code the remote error code of a {@code REMOTE_ERROR}
     * @param remoteType the remote exception type of a {@code REMOTE_ERROR}
     * @param remoteMessage the remote message of a {@code REMOTE_ERROR}
     * @param size the size of a {@code TOO_LARGE}, else -1
     * @param limit the limit of a {@code TOO_LARGE}, else -1
     * @param cause the exception of a {@code LOCAL_FAILURE}
     * @param reason the disconnect reason of a {@code DISCONNECTED}
     * @param cancelKind which cancellation a {@code CANCELED} is ({@link #CANCELED_AFTER_START} and so on)
     * @param <T> the value type
     * @return the result
     */
    public static <T> NexusResult<T> result(int state, @Nullable T value, @Nullable Integer code,
                                            @Nullable String remoteType, @Nullable String remoteMessage, long size,
                                            long limit, @Nullable Throwable cause, DisconnectReason reason,
                                            int cancelKind) {
        NexusResultState resultState = NexusResultState.fromCode(state);
        if (resultState == NexusResultState.SUCCESS) {
            return new NexusResult<>(resultState, value, null, DisconnectReason.NONE, 0);
        }
        return new NexusResult<>(resultState, null, error(state, code, remoteType, remoteMessage, size, limit, cause),
            resultState == NexusResultState.DISCONNECTED ? reason : DisconnectReason.NONE, cancelKind);
    }

    /**
     * Creates the result of a fire-and-forget call.
     *
     * @param state the {@link NexusSendState} code
     * @param size the size of a {@code TOO_LARGE}, else -1
     * @param limit the limit of a {@code TOO_LARGE}, else -1
     * @param cause the exception of a {@code LOCAL_FAILURE}
     * @param reason the disconnect reason of a {@code DISCONNECTED}
     * @return the result
     */
    public static NexusSendResult sendResult(int state, long size, long limit, @Nullable Throwable cause,
                                             DisconnectReason reason) {
        return sendResult(state, size, limit, cause, reason, false);
    }

    /**
     * Creates the result of a fire-and-forget call.
     *
     * @param state the {@link NexusSendState} code
     * @param size the size of a {@code TOO_LARGE}, else -1
     * @param limit the limit of a {@code TOO_LARGE}, else -1
     * @param cause the exception of a {@code LOCAL_FAILURE}
     * @param reason the disconnect reason of a {@code DISCONNECTED}
     * @param refusedTooLarge a {@code TOO_LARGE} for a streamed argument the server refused with {@code MessageAbort}
     *        {@code TooLarge}: {@link NexusSendResult#throwIfFailed()} throws {@link #refusedArgument()}
     * @return the result
     */
    public static NexusSendResult sendResult(int state, long size, long limit, @Nullable Throwable cause,
                                             DisconnectReason reason, boolean refusedTooLarge) {
        NexusSendState sendState = NexusSendState.fromCode(state);
        if (sendState == NexusSendState.SENT) {
            return new NexusSendResult(sendState, null, DisconnectReason.NONE, false);
        }
        return new NexusSendResult(sendState, error(state, null, null, null, size, limit, cause),
            sendState == NexusSendState.DISCONNECTED ? reason : DisconnectReason.NONE,
            refusedTooLarge && sendState == NexusSendState.TOO_LARGE);
    }

    /**
     * The exception of a streamed fire-and-forget argument the server refused with {@code MessageAbort}
     * {@code TooLarge}: the fire-and-forget surface reports every refusal as busy. A new exception per call.
     *
     * @return the exception
     */
    public static NexusBusyException refusedArgument() {
        return new NexusBusyException(REFUSED_ARGUMENT_MESSAGE);
    }

    private static NexusCallError error(int state, @Nullable Integer code, @Nullable String remoteType,
                                        @Nullable String remoteMessage, long size, long limit,
                                        @Nullable Throwable cause) {
        boolean remote = state == NexusResultState.REMOTE_ERROR.code();
        boolean tooLarge = state == NexusResultState.TOO_LARGE.code();
        return new NexusCallError(remote ? code : null, remote ? remoteType : null, remote ? remoteMessage : null,
            tooLarge ? size : -1, tooLarge ? limit : -1,
            state == NexusResultState.LOCAL_FAILURE.code() ? cause : null);
    }

    /**
     * The exception of a failed call: what the throwing surface completes with, and what {@code getValueOrThrow()} and
     * {@code throwIfFailed()} throw. A new exception per call, except for {@code LOCAL_FAILURE}, which is its cause.
     *
     * @param state the {@link NexusResultState} or {@link NexusSendState} code, not 0
     * @param code the remote error code of a {@code REMOTE_ERROR}
     * @param remoteType the remote exception type of a {@code REMOTE_ERROR}
     * @param remoteMessage the remote message of a {@code REMOTE_ERROR}
     * @param size the size of a {@code TOO_LARGE}
     * @param limit the limit of a {@code TOO_LARGE}
     * @param cause the exception of a {@code LOCAL_FAILURE}
     * @param reason the disconnect reason of a {@code DISCONNECTED}
     * @param cancelKind which cancellation a {@code CANCELED} is
     * @return the exception
     */
    public static RuntimeException exception(int state, @Nullable Integer code, @Nullable String remoteType,
                                             @Nullable String remoteMessage, long size, long limit,
                                             @Nullable Throwable cause, DisconnectReason reason, int cancelKind) {
        switch (state) {
            case 1:
                return new NexusRemoteInvocationException(code, remoteType, remoteMessage);
            case 2:
                return new NexusUnauthorizedException();
            case 3:
                switch (cancelKind) {
                    case CANCELED_BEFORE_SEND:
                        return new CancellationException("The invocation was canceled before it was sent.");
                    case CANCELED_BY_SERVER:
                        return new CancellationException("The server canceled the invocation.");
                    default:
                        return new CancellationException();
                }
            case 4: {
                CancellationException canceled = new CancellationException("The session closed.");
                canceled.initCause(new SessionClosedException(reason));
                return canceled;
            }
            case 5:
                return new IllegalStateException("The client is not connected.");
            case 6:
                return new NexusMessageTooLargeException(size, limit);
            case 7:
                if (cause instanceof RuntimeException) {
                    return (RuntimeException) cause;
                }
                // The runtime records unchecked exceptions only; anything else is wrapped rather than lost.
                return new NexusException("The call failed locally.", cause);
            default:
                throw new IllegalArgumentException("The state " + state + " is not a failure.");
        }
    }
}
