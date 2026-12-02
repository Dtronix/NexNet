/**
 * The try result object of the control protocol's `tryInvoke` (interop-control-protocol.md §6.5.1): the runtime's
 * `NexusResult`/`NexusSendResult` (runtime contract §3.11) as JSON, with what `getValueOrThrow`/`throwIfFailed` throw
 * for it.
 * @module
 */

import { NexusResultState, NexusSendState, throwIfFailed } from '@dtronix/nexnet';
import { toWireError } from './errors.js';
import { reasonName } from './names.js';

/**
 * @param {Readonly<Record<string, number>>} values
 * @returns {Map<number, string>}
 */
function invert(values) {
  return new Map(Object.entries(values).map(([name, value]) => [value, name]));
}

const resultStateNames = invert(NexusResultState);
const sendStateNames = invert(NexusSendState);

/**
 * The C# name of a state code: `NexusResultState`, or `NexusSendState` for a send result (its 0 is `Sent`).
 * @param {number} state
 * @param {boolean} send
 * @returns {string}
 */
export function tryStateName(state, send) {
  return (send ? sendStateNames : resultStateNames).get(state) ?? String(state);
}

/**
 * @typedef {object} TryResultJson
 * @property {number} state
 * @property {string} name
 * @property {unknown} result
 * @property {{ code: number | null, remoteType: string | null, remoteMessage: string | null, size: number | null, limit: number | null, cause: import('./errors.js').WireError | null } | null} error
 * @property {string | null} disconnectReason
 * @property {import('./errors.js').WireError | null} thrown
 */

/**
 * The try result object of an outcome.
 * @param {import('@dtronix/nexnet').NexusResult<unknown> | import('@dtronix/nexnet').NexusSendResult} result
 * @param {unknown} value The typed JSON of a `Success` value (null otherwise).
 * @param {boolean} send True for a fire-and-forget method's send result.
 * @returns {TryResultJson}
 */
export function tryResultJson(result, value, send) {
  const name = tryStateName(result.state, send);
  if (result.ok) return { state: 0, name, result: value ?? null, error: null, disconnectReason: null, thrown: null };
  const e = result.error;
  const state = result.state;
  /** @type {unknown} */
  let thrown = null;
  try {
    throwIfFailed(result);
  } catch (error) {
    thrown = error;
  }
  return {
    state,
    name,
    result: null,
    error: {
      code: state === NexusResultState.RemoteError ? e.code : null,
      remoteType: state === NexusResultState.RemoteError ? e.remoteType : null,
      remoteMessage: state === NexusResultState.RemoteError ? e.remoteMessage : null,
      size: state === NexusResultState.TooLarge ? e.size : null,
      limit: state === NexusResultState.TooLarge ? e.limit : null,
      cause: state === NexusResultState.LocalFailure ? toWireError(e.cause) : null,
    },
    disconnectReason: state === NexusResultState.Disconnected ? reasonName(e.disconnectReason) : null,
    thrown: toWireError(thrown),
  };
}
