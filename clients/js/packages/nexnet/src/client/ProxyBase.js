/**
 * Base class of generated server proxies. Contract: `src/contract/proxy.js`.
 * @module
 */

import { NexusTransportError, cancellationError } from '../contract/errors.js';
import { serialize } from '../invocation/codec.js';
import { getInvocationManager } from '../invocation/InvocationManager.js';
import { canceledResult, failureError, localFailureResult, notConnectedResult } from '../invocation/results.js';
import { invokePipe } from '../pipes/invoke.js';
import { proxyCollection } from '../collections/index.js';

/**
 * Opaque session handle the runtime passes to proxy constructors. Generated code never touches it.
 *
 * @typedef {object} ProxySession
 */

/**
 * Writes the invocation arguments: one MessagePack array with an element per C# parameter, in declaration order,
 * excluding the `CancellationToken`.
 *
 * @callback ArgumentsWriter
 * @param {import('../contract/codec.js').MsgPackWriter} writer
 * @returns {void}
 */

/**
 * Writes the arguments of a pipe or channel method. The pipe or channel parameter is written as `pipeId`
 * (a uint) at its position.
 *
 * @callback PipeArgumentsWriter
 * @param {import('../contract/codec.js').MsgPackWriter} writer
 * @param {number} pipeId
 * @returns {void}
 */

/**
 * @template T
 * @typedef {object} InvokeOptions
 * @property {AbortSignal} [signal] Cancels the call (`CancellationToken`). A cancel before send rejects with
 *   `AbortError`; after send the call rejects at once and the late result is consumed.
 * @property {import('../contract/codec.js').Formatter<T>} [returns] Result formatter; omit for `ValueTask` (no result).
 */

/**
 * The handle the client passes: it follows the client's current session.
 * @typedef {{ readonly client: { readonly config: import('../contract/config.js').ClientConfig }, readonly session: import('../session/NexusSession.js').NexusSession | null }} SessionHandle
 */

/**
 * Base class of a generated `<Server>Proxy`. Generated methods call the protected `_invoke*` members.
 */
export class ProxyBase {
  /**
   * @protected
   * @readonly
   * @type {ProxySession}
   */
  _session;

  /**
   * @param {ProxySession} session
   */
  constructor(session) {
    this._session = session;
  }

  /**
   * Invokes a method that returns `ValueTask` or `ValueTask<T>`.
   *
   * @template [T=void]
   * @protected
   * @param {number} methodId
   * @param {ArgumentsWriter | null} args Null when the method has no parameters.
   * @param {InvokeOptions<T>} [options]
   * @returns {Promise<T>}
   */
  _invoke(methodId, args, options) {
    const call = startCall(this._session, methodId, args, options?.signal, options?.returns, true, 'throw');
    return call instanceof Promise ? call : Promise.reject(failureError(call));
  }

  /**
   * Invokes a `void` (fire-and-forget) method. Waits for invocation credit internally; never drops the call.
   * Failures are logged, not thrown.
   *
   * @protected
   * @param {number} methodId
   * @param {ArgumentsWriter | null} args
   * @returns {void}
   */
  _invokeVoid(methodId, args) {
    const handle = /** @type {SessionHandle} */ (this._session);
    const call = startCall(handle, methodId, args, undefined, undefined, false, 'throw');
    if (call instanceof Promise) call.catch((error) => logFailure(handle, methodId, error));
    else logFailure(handle, methodId, failureError(call));
  }

  /**
   * Invokes a method that returns `ValueTask` or `ValueTask<T>` through the Try surface (runtime contract §3.11):
   * resolves with a {@link import('../invocation/results.js').NexusResult} and never rejects. Observes `signal` as
   * {@link ProxyBase#_invoke} does; a canceled call resolves with `Canceled`, keeping `signal.reason` as
   * `error.cause`.
   *
   * @template [T=void]
   * @protected
   * @param {number} methodId
   * @param {ArgumentsWriter | null} args Null when the method has no parameters.
   * @param {InvokeOptions<T>} [options]
   * @returns {Promise<import('../invocation/results.js').NexusResult<T>>}
   */
  _tryInvoke(methodId, args, options) {
    const call = startCall(this._session, methodId, args, options?.signal, options?.returns, true, 'try');
    return call instanceof Promise ? call : Promise.resolve(call);
  }

  /**
   * Invokes a `void` (fire-and-forget) method through the Try surface (runtime contract §3.11): resolves with a
   * {@link import('../invocation/results.js').NexusSendResult} once the invocation is handed to the session's write
   * queue (`Sent`) or fails to be, and never rejects.
   *
   * @protected
   * @param {number} methodId
   * @param {ArgumentsWriter | null} args
   * @returns {Promise<import('../invocation/results.js').NexusSendResult>}
   */
  _tryInvokeVoid(methodId, args) {
    const call = startCall(this._session, methodId, args, undefined, undefined, false, 'try');
    return call instanceof Promise ? call : Promise.resolve(/** @type {import('../invocation/results.js').NexusSendResult} */ (call));
  }

  /**
   * Invokes a method with a `INexusDuplexPipe` parameter (`IgnoreReturn | DuplexPipe`). Resolves once sent;
   * use `pipe.ready`/`pipe.completed` for the pipe lifetime.
   *
   * @protected
   * @param {number} methodId
   * @param {import('../contract/pipes.js').NexusDuplexPipe} pipe A pipe from `client.createPipe()`.
   * @param {PipeArgumentsWriter} args
   * @param {{ signal?: AbortSignal }} [options]
   * @returns {Promise<void>}
   */
  async _invokePipe(methodId, pipe, args, options) {
    const signal = options?.signal;
    if (signal?.aborted) throw cancellationError(signal);
    const manager = connectedManager(this._session);
    await invokePipe(manager, /** @type {SessionHandle} */ (this._session).session, methodId, pipe, args, signal);
  }

  /**
   * Invokes a method with a channel parameter (`INexusDuplexChannel<T>`, `INexusDuplexUnmanagedChannel<T>`).
   *
   * @protected
   * @param {number} methodId
   * @param {import('../contract/pipes.js').NexusDuplexChannel<any>} channel A channel from `client.createChannel(formatter)`.
   * @param {PipeArgumentsWriter} args
   * @param {{ signal?: AbortSignal }} [options]
   * @returns {Promise<void>}
   */
  async _invokeChannel(methodId, channel, args, options) {
    await this._invokePipe(methodId, channel.pipe, args, options);
  }

  /**
   * Returns the synchronized collection behind a server nexus collection property. The same instance is returned
   * for the lifetime of the client; it follows the client's current session.
   *
   * @template T
   * @protected
   * @param {number} methodId The collection's method ID.
   * @param {import('../contract/codec.js').Formatter<T>} formatter Item formatter.
   * @param {import('../collections/NexusList.js').NexusListOptions<T>} [options] `mode` (the `[NexusCollection]`
   *   mode, default ServerToClient), `equals` (item equality for `remove`/`indexOf`/`contains`; default: an
   *   item's own `equals` method, else SameValueZero) and `valuesFormatter` (the C# `T[]` formatter, for primitive
   *   arrays written as ext 78).
   * @returns {import('../contract/collections.js').NexusList<T>}
   */
  _collection(methodId, formatter, options) {
    return proxyCollection(this, /** @type {SessionHandle} */ (this._session), methodId, formatter, options);
  }
}

/**
 * The invocation manager of the handle's current session; throws `NexusTransportError` when not connected.
 * @param {ProxySession} handle
 * @returns {import('../invocation/InvocationManager.js').InvocationManager}
 */
function connectedManager(handle) {
  const session = /** @type {SessionHandle} */ (handle).session;
  const manager = getInvocationManager(session);
  if (manager === null || !manager.isConnected) {
    throw new NexusTransportError('Session is not connected.', { reason: session?.disconnectReason ?? 0 });
  }
  return manager;
}

/**
 * Starts a call: the early checks (aborted signal, not connected, argument serialization) and then the invocation
 * manager. Returns the manager's promise, or the failure result of an early check (never throws), which each surface
 * reports through the same mapping as the manager's outcomes.
 * @param {ProxySession} handle
 * @param {number} methodId
 * @param {ArgumentsWriter | null} args
 * @param {AbortSignal | undefined} signal
 * @param {import('../contract/codec.js').Formatter<any> | undefined} returns
 * @param {boolean} expectResult
 * @param {import('../invocation/InvocationManager.js').InvokeMode} mode
 * @returns {Promise<any> | import('../invocation/results.js').NexusFailure}
 */
function startCall(handle, methodId, args, signal, returns, expectResult, mode) {
  if (signal?.aborted) return canceledResult(signal);
  const session = /** @type {SessionHandle} */ (handle).session;
  const manager = getInvocationManager(session);
  if (manager === null || !manager.isConnected) return notConnectedResult(session?.disconnectReason ?? 0);
  let bytes = null;
  if (args) {
    try {
      bytes = serialize(args);
    } catch (error) {
      return localFailureResult(error);
    }
  }
  return manager.invoke(methodId, bytes, { signal, expectResult, returns, mode });
}

/**
 * @param {SessionHandle} handle
 * @param {number} methodId
 * @param {unknown} error
 */
function logFailure(handle, methodId, error) {
  const logger = handle.client.config.logger;
  if (!logger) return;
  try {
    logger.log('warning', `Fire-and-forget invocation of method ${methodId} failed.`, error);
  } catch {
    // A logger must never break the caller.
  }
}
