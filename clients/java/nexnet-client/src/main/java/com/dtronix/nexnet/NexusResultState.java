package com.dtronix.nexnet;

/**
 * How a call through the Try surface ({@code proxy.tryCall()}) of a method with a result ended. The numeric codes
 * are part of the contract and equal the C# {@code NexusResultState} values and the JavaScript state codes.
 */
public enum NexusResultState {
    /** The server method returned. */
    SUCCESS(0),
    /** The server method threw; the error carries the remote code, exception type and message the server sent. */
    REMOTE_ERROR(1),
    /** The server refused the call: the session is not authorized for the method. */
    UNAUTHORIZED(2),
    /** The call was canceled: by its token or {@code cancel}, before or after it was sent, or by the server. */
    CANCELED(3),
    /** The session ended while the call waited for credit, was being sent or awaited its result. */
    DISCONNECTED(4),
    /** The client was not connected when the call was made. */
    NOT_CONNECTED(5),
    /** The arguments are larger than the server accepts. */
    TOO_LARGE(6),
    /** A local failure: the error's {@link NexusCallError#cause()} says what failed. */
    LOCAL_FAILURE(7);

    private final int code;

    NexusResultState(int code) {
        this.code = code;
    }

    /**
     * The numeric code, shared with C# and JavaScript.
     *
     * @return the code
     */
    public int code() {
        return code;
    }

    /**
     * The state of a numeric code.
     *
     * @param code the code
     * @return the state
     * @throws IllegalArgumentException for a code that names no state
     */
    public static NexusResultState fromCode(int code) {
        for (NexusResultState state : values()) {
            if (state.code == code) {
                return state;
            }
        }
        throw new IllegalArgumentException("Unknown NexusResultState code " + code + ".");
    }
}
