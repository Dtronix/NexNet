/**
 * The non-throwing results of the Try surface (runtime contract §3.11) and the one mapping from a call's outcome to
 * what each surface reports. The invocation manager settles every outbound call with either a value or a failure
 * result built here; a Try call resolves with the result, a throwing call rejects with {@link failureError} of it.
 * {@link getValueOrThrow} and {@link throwIfFailed} use the same function, so they throw what the throwing surface
 * rejects with in the same situation.
 * @module
 */
import { NexusMessageTooLargeError, NexusRemoteInvocationError } from '../contract/errors.js';
/**
 * The state of a {@link NexusResult}. Mirrors C# `NexusResultState`; the codes are shared with C# and Java.
 */
export declare const NexusResultState: Readonly<{
    Success: 0;
    RemoteError: 1;
    Unauthorized: 2;
    Canceled: 3;
    Disconnected: 4;
    NotConnected: 5;
    TooLarge: 6;
    LocalFailure: 7;
}>;
export type NexusResultStateValue = typeof NexusResultState[keyof typeof NexusResultState];
/** @typedef {typeof NexusResultState[keyof typeof NexusResultState]} NexusResultStateValue */
/**
 * The state of a {@link NexusSendResult} (fire-and-forget methods). Mirrors C# `NexusSendState`.
 */
export declare const NexusSendState: Readonly<{
    Sent: 0;
    Disconnected: 4;
    NotConnected: 5;
    TooLarge: 6;
    LocalFailure: 7;
}>;
export type NexusSendStateValue = typeof NexusSendState[keyof typeof NexusSendState];
export type NexusCallError = {
    /**
     * `RemoteError`: the remote error code; null when the server sent none.
     */
    code: number | null;
    /**
     * `RemoteError`: the remote exception type; null when not sent.
     */
    remoteType: string | null;
    /**
     * `RemoteError`: the remote message; null when not sent.
     */
    remoteMessage: string | null;
    /**
     * `Canceled`: the `signal.reason` (undefined when the server canceled the call and the
     * signal is not aborted); `LocalFailure`: the error; otherwise undefined.
     */
    cause: unknown;
    /**
     * `Disconnected`: the reason the session ended with; `NotConnected`: the reason
     * the client's last session ended with (0 when none); 0 for every other state.
     */
    disconnectReason: number;
    /**
     * `TooLarge`: the size of the message in bytes; null when the peer refused it.
     */
    size: number | null;
    /**
     * `TooLarge`: the negotiated maximum in bytes; null when the peer refused it.
     */
    limit: number | null;
};
export type NexusFailure = {
    readonly ok: false;
    readonly state: 1 | 2 | 3 | 4 | 5 | 6 | 7;
    readonly error: Readonly<NexusCallError>;
};
export type NexusResult<T> = {
    readonly ok: true;
    readonly state: 0;
    readonly value: T;
} | NexusFailure;
export type NexusSendResult = {
    readonly ok: true;
    readonly state: 0;
} | {
    readonly ok: false;
    readonly state: 4 | 5 | 6 | 7;
    readonly error: Readonly<NexusCallError>;
};
/** @typedef {typeof NexusSendState[keyof typeof NexusSendState]} NexusSendStateValue */
/**
 * Why a call did not succeed. A plain object: the Try surface constructs no `Error` for it, except the error a
 * `LocalFailure` carries in `cause`.
 *
 * @typedef {object} NexusCallError
 * @property {number | null} code `RemoteError`: the remote error code; null when the server sent none.
 * @property {string | null} remoteType `RemoteError`: the remote exception type; null when not sent.
 * @property {string | null} remoteMessage `RemoteError`: the remote message; null when not sent.
 * @property {unknown} cause `Canceled`: the `signal.reason` (undefined when the server canceled the call and the
 *   signal is not aborted); `LocalFailure`: the error; otherwise undefined.
 * @property {number} disconnectReason `Disconnected`: the reason the session ended with; `NotConnected`: the reason
 *   the client's last session ended with (0 when none); 0 for every other state.
 * @property {number | null} size `TooLarge`: the size of the message in bytes; null when the peer refused it.
 * @property {number | null} limit `TooLarge`: the negotiated maximum in bytes; null when the peer refused it.
 */
/**
 * A failed call: the state and why.
 *
 * @typedef {{ readonly ok: false, readonly state: 1 | 2 | 3 | 4 | 5 | 6 | 7, readonly error: Readonly<NexusCallError> }} NexusFailure
 */
/**
 * The outcome of a Try call of a `ValueTask` or `ValueTask<T>` method (C# `NexusResult<T>`). `ok` is true exactly
 * when `state` is 0 (`Success`); narrow on either. For `ValueTask`, `value` is undefined.
 *
 * @template T
 * @typedef {{ readonly ok: true, readonly state: 0, readonly value: T } | NexusFailure} NexusResult
 */
/**
 * The outcome of a Try call of a fire-and-forget (`void`) method (C# `NexusSendResult`). `Sent` means the invocation
 * was handed to the session's write queue, not that the method ran.
 *
 * @typedef {{ readonly ok: true, readonly state: 0 } | { readonly ok: false, readonly state: 4 | 5 | 6 | 7, readonly error: Readonly<NexusCallError> }} NexusSendResult
 */
/** The result of a fire-and-forget call that was sent. @type {NexusSendResult} */
export declare const SENT: NexusSendResult;
/**
 * @template T
 * @param {T} value
 * @returns {NexusResult<T>}
 */
export declare function succeeded<T>(value: T): NexusResult<T>;
/**
 * `RemoteError`: the server method threw.
 * @param {import('./messages.js').RemoteErrorDetail | null} detail The detail the server sent, or null.
 * @returns {NexusFailure}
 */
export declare function remoteErrorResult(detail: import('./messages.js').RemoteErrorDetail | null): NexusFailure;
/** `Unauthorized`: the server refused the call. */
export declare const UNAUTHORIZED: NexusFailure;
/**
 * `Canceled`.
 * @param {AbortSignal | undefined} signal The aborted signal (its reason becomes the cause), or undefined when the
 *   server canceled the call and the signal is not aborted.
 * @returns {NexusFailure}
 */
export declare function canceledResult(signal: AbortSignal | undefined): NexusFailure;
/**
 * `Disconnected`: the session ended before the call completed.
 * @param {number} reason
 * @returns {NexusFailure}
 */
export declare function disconnectedResult(reason: number): NexusFailure;
/**
 * `NotConnected`: the client was not connected when the call was made.
 * @param {number} reason The reason the client's last session ended with (0 when none).
 * @returns {NexusFailure}
 */
export declare function notConnectedResult(reason: number): NexusFailure;
/**
 * `TooLarge`.
 * @param {number | null} size Null when the peer refused a streamed argument.
 * @param {number | null} limit
 * @returns {NexusFailure}
 */
export declare function tooLargeResult(size: number | null, limit: number | null): NexusFailure;
/**
 * `LocalFailure`: an error on this side.
 * @param {unknown} cause
 * @returns {NexusFailure}
 */
export declare function localFailureResult(cause: unknown): NexusFailure;
/**
 * The error the throwing surface reports for a failure: what `_invoke` rejects with, or `_invokeVoid` logs, in the
 * same situation. A new error on each call (except a `LocalFailure`'s and a `Canceled` call's cause, returned as is).
 * @param {NexusFailure | { readonly ok: false, readonly state: number, readonly error: Readonly<NexusCallError> }} result
 * @returns {unknown}
 */
export declare function failureError(result: NexusFailure | {
    readonly ok: false;
    readonly state: number;
    readonly error: Readonly<NexusCallError>;
}): unknown;
/**
 * Returns the value of a successful result, or throws what the throwing surface rejects with for the same outcome
 * (same class, name, message, fields and `cause`). Builds a new error on each call.
 * @template T
 * @param {NexusResult<T>} result
 * @returns {T}
 */
export declare function getValueOrThrow<T>(result: NexusResult<T>): T;
/**
 * Returns when the result is `Success` or `Sent`; otherwise throws what the throwing surface rejects with (for a
 * send result: what the fire-and-forget method logs) for the same outcome. Builds a new error on each call.
 * @param {NexusResult<unknown> | NexusSendResult} result
 * @returns {void}
 */
export declare function throwIfFailed(result: NexusResult<unknown> | NexusSendResult): void;
/**
 * An `AbortError` whose `cause` is a `NexusTransportError` with the disconnect reason: the rejection of a call still
 * pending when the session ends. `cause` is set as an own property: not every platform's `DOMException` constructor
 * accepts it.
 * @param {number} reason
 * @returns {DOMException}
 */
export declare function sessionEndedError(reason: number): DOMException;
/**
 * @param {number} size
 * @param {number} limit
 * @returns {NexusMessageTooLargeError}
 */
export declare function tooLargeError(size: number, limit: number): NexusMessageTooLargeError;
/**
 * The error of an Exception result. The message mirrors C# `ProxyRemoteInvocationException`.
 * @param {import('./messages.js').RemoteErrorDetail | null} detail
 * @returns {NexusRemoteInvocationError}
 */
export declare function remoteInvocationError(detail: import('./messages.js').RemoteErrorDetail | null): NexusRemoteInvocationError;
