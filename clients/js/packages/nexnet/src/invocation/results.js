/**
 * The non-throwing results of the Try surface (runtime contract §3.11) and the one mapping from a call's outcome to
 * what each surface reports. The invocation manager settles every outbound call with either a value or a failure
 * result built here; a Try call resolves with the result, a throwing call rejects with {@link failureError} of it.
 * {@link getValueOrThrow} and {@link throwIfFailed} use the same function, so they throw what the throwing surface
 * rejects with in the same situation.
 * @module
 */

import {
  NexusError,
  NexusMessageTooLargeError,
  NexusRemoteInvocationError,
  NexusTransportError,
  NexusUnauthorizedError,
} from '../contract/errors.js';

/**
 * The state of a {@link NexusResult}. Mirrors C# `NexusResultState`; the codes are shared with C# and Java.
 */
export const NexusResultState = Object.freeze({
  Success: 0,
  RemoteError: 1,
  Unauthorized: 2,
  Canceled: 3,
  Disconnected: 4,
  NotConnected: 5,
  TooLarge: 6,
  LocalFailure: 7,
});

/** @typedef {typeof NexusResultState[keyof typeof NexusResultState]} NexusResultStateValue */

/**
 * The state of a {@link NexusSendResult} (fire-and-forget methods). Mirrors C# `NexusSendState`.
 */
export const NexusSendState = Object.freeze({
  Sent: 0,
  Disconnected: 4,
  NotConnected: 5,
  TooLarge: 6,
  LocalFailure: 7,
});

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
export const SENT = Object.freeze({ ok: /** @type {const} */ (true), state: /** @type {const} */ (0) });

/**
 * @template T
 * @param {T} value
 * @returns {NexusResult<T>}
 */
export function succeeded(value) {
  return Object.freeze({ ok: /** @type {const} */ (true), state: /** @type {const} */ (0), value });
}

/**
 * @param {1 | 2 | 3 | 4 | 5 | 6 | 7} state
 * @param {number | null} code
 * @param {string | null} remoteType
 * @param {string | null} remoteMessage
 * @param {unknown} cause
 * @param {number} disconnectReason
 * @param {number | null} size
 * @param {number | null} limit
 * @returns {NexusFailure}
 */
function failure(state, code, remoteType, remoteMessage, cause, disconnectReason, size, limit) {
  return Object.freeze({
    ok: /** @type {const} */ (false),
    state,
    error: Object.freeze({ code, remoteType, remoteMessage, cause, disconnectReason, size, limit }),
  });
}

/**
 * `RemoteError`: the server method threw.
 * @param {import('./messages.js').RemoteErrorDetail | null} detail The detail the server sent, or null.
 * @returns {NexusFailure}
 */
export function remoteErrorResult(detail) {
  return failure(1, detail?.code ?? null, detail?.type ?? null, detail?.message ?? null, undefined, 0, null, null);
}

/** `Unauthorized`: the server refused the call. */
export const UNAUTHORIZED = failure(2, null, null, null, undefined, 0, null, null);

/**
 * `Canceled`.
 * @param {AbortSignal | undefined} signal The aborted signal (its reason becomes the cause), or undefined when the
 *   server canceled the call and the signal is not aborted.
 * @returns {NexusFailure}
 */
export function canceledResult(signal) {
  return failure(3, null, null, null, signal?.reason, 0, null, null);
}

/**
 * `Disconnected`: the session ended before the call completed.
 * @param {number} reason
 * @returns {NexusFailure}
 */
export function disconnectedResult(reason) {
  return failure(4, null, null, null, undefined, reason, null, null);
}

/**
 * `NotConnected`: the client was not connected when the call was made.
 * @param {number} reason The reason the client's last session ended with (0 when none).
 * @returns {NexusFailure}
 */
export function notConnectedResult(reason) {
  return failure(5, null, null, null, undefined, reason, null, null);
}

/**
 * `TooLarge`.
 * @param {number | null} size Null when the peer refused a streamed argument.
 * @param {number | null} limit
 * @returns {NexusFailure}
 */
export function tooLargeResult(size, limit) {
  return failure(6, null, null, null, undefined, 0, size, limit);
}

/**
 * `LocalFailure`: an error on this side.
 * @param {unknown} cause
 * @returns {NexusFailure}
 */
export function localFailureResult(cause) {
  return failure(7, null, null, null, cause, 0, null, null);
}

/**
 * The error the throwing surface reports for a failure: what `_invoke` rejects with, or `_invokeVoid` logs, in the
 * same situation. A new error on each call (except a `LocalFailure`'s and a `Canceled` call's cause, returned as is).
 * @param {NexusFailure | { readonly ok: false, readonly state: number, readonly error: Readonly<NexusCallError> }} result
 * @returns {unknown}
 */
export function failureError(result) {
  const error = result.error;
  switch (result.state) {
    case 1:
      return remoteInvocationError({ code: error.code, type: error.remoteType, message: error.remoteMessage });
    case 2:
      return new NexusUnauthorizedError('The server refused the invocation: unauthorized.');
    case 3:
      return error.cause !== undefined ? error.cause : new DOMException('The operation was aborted.', 'AbortError');
    case 4:
      return sessionEndedError(error.disconnectReason);
    case 5:
      return new NexusTransportError('Session is not connected.', { reason: error.disconnectReason });
    case 6:
      return error.size === null || error.limit === null
        ? new NexusMessageTooLargeError('The peer refused the argument as too large.')
        : tooLargeError(error.size, error.limit);
    case 7:
      return error.cause;
    default:
      return new NexusError(`Invalid result state ${result.state}.`);
  }
}

/**
 * Returns the value of a successful result, or throws what the throwing surface rejects with for the same outcome
 * (same class, name, message, fields and `cause`). Builds a new error on each call.
 * @template T
 * @param {NexusResult<T>} result
 * @returns {T}
 */
export function getValueOrThrow(result) {
  if (result.ok) return result.value;
  throw failureError(result);
}

/**
 * Returns when the result is `Success` or `Sent`; otherwise throws what the throwing surface rejects with (for a
 * send result: what the fire-and-forget method logs) for the same outcome. Builds a new error on each call.
 * @param {NexusResult<unknown> | NexusSendResult} result
 * @returns {void}
 */
export function throwIfFailed(result) {
  if (!result.ok) throw failureError(result);
}

/**
 * An `AbortError` whose `cause` is a `NexusTransportError` with the disconnect reason: the rejection of a call still
 * pending when the session ends. `cause` is set as an own property: not every platform's `DOMException` constructor
 * accepts it.
 * @param {number} reason
 * @returns {DOMException}
 */
export function sessionEndedError(reason) {
  const error = new DOMException('The session ended before the invocation completed.', 'AbortError');
  const cause = new NexusTransportError('The session ended before the invocation completed.', { reason });
  Object.defineProperty(error, 'cause', { value: cause, writable: true, configurable: true, enumerable: false });
  return error;
}

/**
 * @param {number} size
 * @param {number} limit
 * @returns {NexusMessageTooLargeError}
 */
export function tooLargeError(size, limit) {
  return new NexusMessageTooLargeError(`The message of ${size} bytes exceeds the negotiated maximum of ${limit} bytes.`);
}

/**
 * The error of an Exception result. The message mirrors C# `ProxyRemoteInvocationException`.
 * @param {import('./messages.js').RemoteErrorDetail | null} detail
 * @returns {NexusRemoteInvocationError}
 */
export function remoteInvocationError(detail) {
  let text = 'Exception occurred while executing method on proxy.';
  if (detail === null) return new NexusRemoteInvocationError(text);
  if (detail.message !== null) text += ` ${detail.type !== null ? `${detail.type}: ` : ''}${detail.message}`;
  if (detail.code !== null) text += ` (code ${detail.code})`;
  return new NexusRemoteInvocationError(text, { code: detail.code ?? undefined, remoteType: detail.type, remoteMessage: detail.message });
}
