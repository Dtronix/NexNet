package com.dtronix.nexnet;

/**
 * How a fire-and-forget call through the Try surface ({@code proxy.tryCall()}) ended. The numeric codes are part of
 * the contract and equal the C# {@code NexusSendState} values and the JavaScript state codes; each failure has the
 * code of the matching {@link NexusResultState}.
 */
public enum NexusSendState {
    /** The invocation was written to the session. It does not mean the method ran. */
    SENT(0),
    /** The session ended while the invocation waited for credit or was being sent. */
    DISCONNECTED(4),
    /** The client was not connected when the call was made. */
    NOT_CONNECTED(5),
    /** The arguments are larger than the server accepts. */
    TOO_LARGE(6),
    /** A local failure: the error's {@link NexusCallError#cause()} says what failed. */
    LOCAL_FAILURE(7);

    private final int code;

    NexusSendState(int code) {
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
     * @throws IllegalArgumentException for a code that names no send state
     */
    public static NexusSendState fromCode(int code) {
        for (NexusSendState state : values()) {
            if (state.code == code) {
                return state;
            }
        }
        throw new IllegalArgumentException("Unknown NexusSendState code " + code + ".");
    }
}
