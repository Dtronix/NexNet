/**
 * Non-throwing results of the Try surface (`proxy.results`, runtime contract §3.11). Implemented in
 * `src/invocation/results.js`; this file re-exports it.
 * @module
 */
export { NexusResultState, NexusSendState, getValueOrThrow, throwIfFailed } from '../invocation/results.js';
export type NexusResultStateValue = import('../invocation/results.js').NexusResultStateValue;
export type NexusSendStateValue = import('../invocation/results.js').NexusSendStateValue;
export type NexusCallError = import('../invocation/results.js').NexusCallError;
export type NexusSendResult = import('../invocation/results.js').NexusSendResult;
export type NexusResult<T> = import('../invocation/results.js').NexusResult<T>;
/** @typedef {import('../invocation/results.js').NexusResultStateValue} NexusResultStateValue */
/** @typedef {import('../invocation/results.js').NexusSendStateValue} NexusSendStateValue */
/** @typedef {import('../invocation/results.js').NexusCallError} NexusCallError */
/** @typedef {import('../invocation/results.js').NexusSendResult} NexusSendResult */
/**
 * @template T
 * @typedef {import('../invocation/results.js').NexusResult<T>} NexusResult
 */
