package com.dtronix.nexnet;

import org.jspecify.annotations.Nullable;

/**
 * The error of a failed call through the Try surface: the fields of the failure, as values. Which fields are set
 * depends on the state of the result; the others are null (or -1 for the sizes).
 */
public final class NexusCallError {
    private final @Nullable Integer code;
    private final @Nullable String remoteType;
    private final @Nullable String remoteMessage;
    private final long size;
    private final long limit;
    private final @Nullable Throwable cause;

    NexusCallError(@Nullable Integer code, @Nullable String remoteType, @Nullable String remoteMessage, long size,
                   long limit, @Nullable Throwable cause) {
        this.code = code;
        this.remoteType = remoteType;
        this.remoteMessage = remoteMessage;
        this.size = size;
        this.limit = limit;
        this.cause = cause;
    }

    /**
     * The application error code of a {@code REMOTE_ERROR}.
     *
     * @return the code, or null when the server sent none or for another state
     */
    public @Nullable Integer code() {
        return code;
    }

    /**
     * The remote exception type name of a {@code REMOTE_ERROR}.
     *
     * @return the type, or null when the server sent none or for another state
     */
    public @Nullable String remoteType() {
        return remoteType;
    }

    /**
     * The remote exception message of a {@code REMOTE_ERROR}.
     *
     * @return the message, or null when the server sent none or for another state
     */
    public @Nullable String remoteMessage() {
        return remoteMessage;
    }

    /**
     * The message size of a {@code TOO_LARGE}, as the throwing surface reports it.
     *
     * @return the size in bytes, or -1 for another state
     */
    public long size() {
        return size;
    }

    /**
     * The maximum message size of a {@code TOO_LARGE}, as the throwing surface reports it.
     *
     * @return the limit in bytes, or -1 for another state
     */
    public long limit() {
        return limit;
    }

    /**
     * The exception of a {@code LOCAL_FAILURE}: the argument writer's or result formatter's exception, or the one the
     * runtime created for the failure. {@code getValueOrThrow()} and {@code throwIfFailed()} rethrow it as is.
     *
     * @return the exception, or null for another state
     */
    public @Nullable Throwable cause() {
        return cause;
    }

    @Override
    public String toString() {
        StringBuilder sb = new StringBuilder("NexusCallError{");
        String separator = "";
        if (code != null) {
            sb.append("code=").append(code);
            separator = ", ";
        }
        if (remoteType != null) {
            sb.append(separator).append("remoteType=").append(remoteType);
            separator = ", ";
        }
        if (remoteMessage != null) {
            sb.append(separator).append("remoteMessage=").append(remoteMessage);
            separator = ", ";
        }
        if (size >= 0 || limit >= 0) {
            sb.append(separator).append("size=").append(size).append(", limit=").append(limit);
            separator = ", ";
        }
        if (cause != null) {
            sb.append(separator).append("cause=").append(cause);
        }
        return sb.append('}').toString();
    }
}
