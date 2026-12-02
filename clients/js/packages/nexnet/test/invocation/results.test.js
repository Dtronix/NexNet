// The Try surface (runtime contract §3.11): every state on both surfaces, the helpers, and that the throwing surface
// reports what getValueOrThrow/throwIfFailed throw for the same outcome.
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { DisconnectReason } from '../../src/contract/enums.js';
import {
  NexusBusyError,
  NexusError,
  NexusMessageTooLargeError,
  NexusRemoteInvocationError,
  NexusTransportError,
  NexusUnauthorizedError,
} from '../../src/contract/errors.js';
import { NexusResultState, NexusSendState, getValueOrThrow, throwIfFailed } from '../../src/contract/results.js';
import { setInvocationCodec } from '../../src/invocation/codec.js';
import { getInvocationCounters } from '../../src/invocation/diagnostics.js';
import { AbortReason, LargeMessageKind, ResultState, decodeInvocation, encodeRemoteErrorDetail } from '../../src/invocation/messages.js';
import { MessageType } from '../../src/session/protocol.js';
import { encodeFrame, encodeHeaderOnly } from '../../src/session/frames.js';
import { decodeInvocationCancellation, decodeMessageAbort, encodeInvocationCredit } from '../../src/session/wire.js';
import { concat } from '../session/support/LoopbackTransport.js';
import { connectedHarness, tick, until } from './support/harness.js';
import { intFormatter, pack, testCodec } from './support/testCodec.js';

/** @type {import('../../src/invocation/codec.js').InvocationCodec} */
let previousCodec;
beforeEach(() => {
  previousCodec = setInvocationCodec(testCodec);
});
afterEach(() => {
  setInvocationCodec(previousCodec);
});

const zeroCounters = () => ({ pendingInvocations: 0, reservedInvocationIds: 0, creditWaiters: 0, inboundInvocations: 0, largeMessages: 0 });

/** @param {Awaited<ReturnType<typeof connectedHarness>>} h */
async function finish(h) {
  await h.client.disconnect();
  await tick();
  expect(getInvocationCounters()).toEqual(zeroCounters());
}

/** @param {Awaited<ReturnType<typeof connectedHarness>>} h */
const invocations = (h) => h.framesOf(MessageType.Invocation).map((f) => decodeInvocation(f.body));

/** @param {number} n */
const blob = (n) => new Uint8Array(n).map((_, i) => i & 0xff);
/** @param {Uint8Array} payload */
const binArgs = (payload) => (/** @type {import('../../src/contract/codec.js').MsgPackWriter} */ w) => { w.writeArrayHeader(1); w.writeBin(payload); };

/** The error fields of a state that carries none (beyond the given ones). */
const noError = { code: null, remoteType: null, remoteMessage: null, cause: undefined, disconnectReason: 0, size: null, limit: null };

/**
 * What the throwing surface rejected with.
 * @param {Promise<unknown>} call
 * @returns {Promise<any>}
 */
const rejection = (call) => call.then(() => { throw new Error('resolved'); }, (e) => e);

/**
 * What a helper throws.
 * @param {() => unknown} fn
 * @returns {any}
 */
function thrown(fn) {
  try {
    fn();
  } catch (error) {
    return error;
  }
  throw new Error('did not throw');
}

/**
 * Asserts that the helpers of a failed result throw what the throwing surface reported: same class, name, message,
 * fields and cause.
 * @param {any} result
 * @param {any} expected The throwing surface's error for the same outcome.
 */
function expectSameError(result, expected) {
  for (const actual of [thrown(() => getValueOrThrow(result)), thrown(() => throwIfFailed(result))]) {
    if (typeof expected === 'object' && expected !== null && 'message' in expected) {
      expect(Object.getPrototypeOf(actual)).toBe(Object.getPrototypeOf(expected));
      expect(actual.name).toBe(expected.name);
      expect(actual.message).toBe(expected.message);
      for (const field of ['code', 'remoteType', 'remoteMessage', 'reason']) expect(actual[field]).toEqual(expected[field]);
      if (expected.cause === undefined) {
        expect(actual.cause).toBeUndefined();
      } else {
        expect(Object.getPrototypeOf(actual.cause)).toBe(Object.getPrototypeOf(expected.cause));
        expect(actual.cause.message).toBe(expected.cause.message);
        expect(actual.cause.reason).toBe(expected.cause.reason);
      }
    } else {
      expect(actual).toBe(expected);
    }
  }
}

describe('result values', () => {
  it('the state enums are frozen and carry the C# codes', () => {
    expect(Object.isFrozen(NexusResultState)).toBe(true);
    expect(Object.isFrozen(NexusSendState)).toBe(true);
    expect({ ...NexusResultState }).toEqual({ Success: 0, RemoteError: 1, Unauthorized: 2, Canceled: 3, Disconnected: 4, NotConnected: 5, TooLarge: 6, LocalFailure: 7 });
    expect({ ...NexusSendState }).toEqual({ Sent: 0, Disconnected: 4, NotConnected: 5, TooLarge: 6, LocalFailure: 7 });
  });
});

describe('Success and Sent', () => {
  it('a result call resolves with Success and the value read by returns; ValueTask has no value', async () => {
    const h = await connectedHarness();
    const valued = h.proxy.tryInvoke(5, (w) => { w.writeArrayHeader(1); w.writeInt(42); }, { returns: intFormatter });
    const plain = h.proxy.tryInvoke(6, null);
    await tick();
    expect(invocations(h).map((i) => [i.invocationId, i.methodId, i.flags])).toEqual([[1, 5, 0], [2, 6, 0]]);
    h.sendResult(1, ResultState.CompletedResult, pack((w) => w.writeInt(84)));
    h.sendResult(2, ResultState.CompletedResult);
    const a = await valued;
    expect(a).toEqual({ ok: true, state: NexusResultState.Success, value: 84 });
    expect(Object.isFrozen(a)).toBe(true);
    expect(getValueOrThrow(a)).toBe(84);
    expect(throwIfFailed(a)).toBeUndefined();
    const b = await plain;
    expect(b).toEqual({ ok: true, state: 0, value: undefined });
    expect(getValueOrThrow(b)).toBeUndefined();
    await finish(h);
  });

  it('a fire-and-forget call resolves with Sent once handed to the session, without a value', async () => {
    const h = await connectedHarness();
    const result = await h.proxy.tryInvokeVoid(3, (w) => { w.writeArrayHeader(1); w.writeInt(7); });
    expect(result).toEqual({ ok: true, state: NexusSendState.Sent });
    expect('value' in result).toBe(false);
    expect(throwIfFailed(result)).toBeUndefined();
    await tick();
    expect(invocations(h)).toEqual([{ invocationId: 0, methodId: 3, flags: 1, args: pack((w) => { w.writeArrayHeader(1); w.writeInt(7); }) }]);
    await finish(h);
  });

  it('a streamed fire-and-forget argument is Sent once fully streamed', async () => {
    const h = await connectedHarness();
    const result = await h.proxy.tryInvokeVoid(3, binArgs(blob(70_000)));
    expect(result).toEqual({ ok: true, state: 0 });
    expect(h.framesOf(MessageType.MessageChunk).length).toBe(2);
    await finish(h);
  });
});

describe('RemoteError and Unauthorized', () => {
  it('maps Exception results with and without detail, as the throwing surface does', async () => {
    const h = await connectedHarness();
    const detail = encodeRemoteErrorDetail({ code: 3, type: 'System.Exception', message: 'x' });
    const codeOnly = encodeRemoteErrorDetail({ code: 9, type: null, message: null });
    const tries = [h.proxy.tryInvoke(1, null), h.proxy.tryInvoke(1, null), h.proxy.tryInvoke(1, null)];
    const throws = [h.proxy.invoke(1, null), h.proxy.invoke(1, null), h.proxy.invoke(1, null)];
    await tick();
    for (const [i, value] of [null, detail, codeOnly].entries()) {
      h.sendResult(i + 1, ResultState.Exception, value);
      h.sendResult(i + 4, ResultState.Exception, value);
    }
    const results = await Promise.all(tries);
    expect(results[0]).toEqual({ ok: false, state: NexusResultState.RemoteError, error: noError });
    expect(results[1]).toEqual({ ok: false, state: 1, error: { ...noError, code: 3, remoteType: 'System.Exception', remoteMessage: 'x' } });
    expect(results[2]).toEqual({ ok: false, state: 1, error: { ...noError, code: 9 } });
    for (const [i, call] of throws.entries()) {
      const error = await rejection(call);
      expect(error).toBeInstanceOf(NexusRemoteInvocationError);
      expectSameError(results[i], error);
    }
    await finish(h);
  });

  it('maps Unauthorized', async () => {
    const h = await connectedHarness();
    const t = h.proxy.tryInvoke(1, null);
    const x = h.proxy.invoke(1, null);
    await tick();
    h.sendResult(1, ResultState.Unauthorized);
    h.sendResult(2, ResultState.Unauthorized);
    const result = await t;
    expect(result).toEqual({ ok: false, state: NexusResultState.Unauthorized, error: noError });
    const error = await rejection(x);
    expect(error).toBeInstanceOf(NexusUnauthorizedError);
    expectSameError(result, error);
    // A new error on each call.
    expect(thrown(() => throwIfFailed(result))).not.toBe(thrown(() => throwIfFailed(result)));
    await finish(h);
  });
});

describe('Canceled', () => {
  it('a signal aborted before the call: nothing is sent, cause is signal.reason', async () => {
    const h = await connectedHarness();
    const custom = new AbortController();
    const reason = new Error('mine');
    custom.abort(reason);
    const plain = new AbortController();
    plain.abort();
    const a = await h.proxy.tryInvoke(0, null, { signal: custom.signal });
    expect(a).toEqual({ ok: false, state: NexusResultState.Canceled, error: { ...noError, cause: reason } });
    expectSameError(a, await rejection(h.proxy.invoke(0, null, { signal: custom.signal })));
    const b = await h.proxy.tryInvoke(0, null, { signal: plain.signal });
    expect(b.ok === false && b.error.cause).toBe(plain.signal.reason);
    expect(thrown(() => getValueOrThrow(b))).toBe(plain.signal.reason);
    await tick();
    expect(invocations(h)).toEqual([]);
    await finish(h);
  });

  it('a cancel while waiting for credit: Canceled, nothing sent, no ID held', async () => {
    const h = await connectedHarness({ greeting: { invocationCredits: 1 } });
    const first = h.proxy.invoke(0, null);
    const controller = new AbortController();
    const t = h.proxy.tryInvoke(1, null, { signal: controller.signal });
    const x = h.proxy.invoke(2, null, { signal: controller.signal });
    await tick();
    controller.abort();
    const result = await t;
    expect(result).toEqual({ ok: false, state: 3, error: { ...noError, cause: controller.signal.reason } });
    expectSameError(result, await rejection(x));
    h.sendResult(1, ResultState.CompletedResult);
    await first;
    await tick();
    expect(invocations(h).map((i) => i.methodId)).toEqual([0]);
    expect(getInvocationCounters().creditWaiters).toBe(0);
    await finish(h);
  });

  it('a cancel after send: Canceled at once, InvocationCancellation sent, late result consumed', async () => {
    const h = await connectedHarness();
    const controller = new AbortController();
    const t = h.proxy.tryInvoke(0, null, { signal: controller.signal, returns: intFormatter });
    await tick();
    const reason = new Error('stop');
    controller.abort(reason);
    const result = await t;
    expect(result).toEqual({ ok: false, state: 3, error: { ...noError, cause: reason } });
    await tick();
    expect(h.framesOf(MessageType.InvocationCancellation).map((f) => decodeInvocationCancellation(f.body))).toEqual([{ invocationId: 1 }]);
    expect(getInvocationCounters()).toMatchObject({ pendingInvocations: 0, reservedInvocationIds: 1 });
    h.sendResult(1, ResultState.CompletedResult, Uint8Array.of(5));
    await tick();
    expect(h.session.isDisconnecting).toBe(false);
    await finish(h);
  });

  it('a Canceled result from the server: cause is undefined unless the signal aborted (decision 6)', async () => {
    const h = await connectedHarness();
    const t = h.proxy.tryInvoke(0, null);
    const x = h.proxy.invoke(0, null);
    await tick();
    h.sendResult(1, ResultState.Canceled);
    h.sendResult(2, ResultState.Canceled);
    const result = await t;
    expect(result).toEqual({ ok: false, state: NexusResultState.Canceled, error: noError });
    const error = await rejection(x);
    expect(error).toMatchObject({ name: 'AbortError' });
    expectSameError(result, error);
    await finish(h);
  });

  it('a cancel while the argument streams: Canceled, MessageAbort(Cancelled) sent', async () => {
    const h = await connectedHarness();
    h.transport.holdWrites = true;
    const controller = new AbortController();
    const t = h.proxy.tryInvoke(1, binArgs(blob(200_000)), { signal: controller.signal });
    await tick();
    controller.abort();
    h.transport.holdWrites = false;
    h.transport.releaseWrites();
    const result = await t;
    expect(result).toEqual({ ok: false, state: 3, error: { ...noError, cause: controller.signal.reason } });
    await until(() => h.framesOf(MessageType.MessageAbort).length === 1);
    expect(decodeMessageAbort(h.framesOf(MessageType.MessageAbort)[0].body)).toEqual({ invocationId: 1, kind: 0, reason: AbortReason.Cancelled });
    expect(getInvocationCounters()).toEqual(zeroCounters());
    await finish(h);
  });
});

describe('Disconnected and NotConnected', () => {
  it('the session ending while a call awaits its result or waits for credit: Disconnected with the reason', async () => {
    const h = await connectedHarness({ greeting: { invocationCredits: 1 } });
    const sent = h.proxy.tryInvoke(0, null);
    const waiting = h.proxy.tryInvoke(1, null);
    const waitingVoid = h.proxy.tryInvokeVoid(2, null);
    const thrownSent = h.proxy.invoke(3, null);
    await tick();
    h.transport.serverClose();
    const expected = { ok: false, state: NexusResultState.Disconnected, error: { ...noError, disconnectReason: DisconnectReason.SocketError } };
    expect(await sent).toEqual(expected);
    expect(await waiting).toEqual(expected);
    expect(await waitingVoid).toEqual({ ok: false, state: NexusSendState.Disconnected, error: { ...noError, disconnectReason: DisconnectReason.SocketError } });
    const error = await rejection(thrownSent);
    expect(error.name).toBe('AbortError');
    expect(error.cause).toBeInstanceOf(NexusTransportError);
    expectSameError(await sent, error);
    await tick();
    expect(getInvocationCounters()).toEqual(zeroCounters());
  });

  it('the session ending while an argument streams: Disconnected with the reason', async () => {
    const h = await connectedHarness();
    h.transport.holdWrites = true;
    const t = h.proxy.tryInvoke(1, binArgs(blob(200_000)));
    const v = h.proxy.tryInvokeVoid(2, binArgs(blob(200_000)));
    await tick();
    await h.session.abort(DisconnectReason.Timeout);
    expect(await t).toEqual({ ok: false, state: 4, error: { ...noError, disconnectReason: DisconnectReason.Timeout } });
    expect(await v).toEqual({ ok: false, state: 4, error: { ...noError, disconnectReason: DisconnectReason.Timeout } });
    await tick();
    expect(getInvocationCounters()).toEqual(zeroCounters());
  });

  it('a fire-and-forget call given credit as the session starts disconnecting: Disconnected, not Sent', async () => {
    const h = await connectedHarness({ greeting: { invocationCredits: 1 } });
    const first = h.proxy.tryInvoke(0, null);
    const waitingVoid = h.proxy.tryInvokeVoid(1, null);
    await tick();
    expect(getInvocationCounters().creditWaiters).toBe(1);
    // One chunk: the credit frees the waiting call, then the disconnect byte starts the disconnect before the call
    // sends (before #onClose), so the session refuses its frame.
    h.send(concat([encodeFrame(MessageType.InvocationCredit, encodeInvocationCredit(1)), encodeHeaderOnly(DisconnectReason.ServerShutdown)]));
    const expected = { ok: false, state: NexusSendState.Disconnected, error: { ...noError, disconnectReason: DisconnectReason.ServerShutdown } };
    expect(await waitingVoid).toEqual(expected);
    expect(await first).toEqual(expected);
    await h.client.disconnected;
    expect(invocations(h).map((i) => i.methodId)).toEqual([0]);
    await tick();
    expect(getInvocationCounters()).toEqual(zeroCounters());
  });

  it('a call made while not connected: NotConnected with the reason of the error; nothing is logged for a Try call', async () => {
    const h = await connectedHarness();
    const proxy = h.proxy;
    await h.client.disconnect();
    const error = await rejection(proxy.invoke(0, null));
    expect(error).toBeInstanceOf(NexusTransportError);
    const expected = { ok: false, state: NexusResultState.NotConnected, error: { ...noError, disconnectReason: error.reason } };
    const result = await proxy.tryInvoke(0, null);
    expect(result).toEqual(expected);
    expect(await proxy.tryInvokeVoid(0, null)).toEqual(expected);
    expect(h.logs.some(([, message]) => /Fire-and-forget/.test(message))).toBe(false);
    expectSameError(result, error);
    // The fire-and-forget surface logs the same error.
    proxy.invokeVoid(0, null);
    const logged = /** @type {[string, string, any]} */ (h.logs.find(([, message]) => /Fire-and-forget invocation of method 0 failed/.test(message)));
    expectSameError(result, logged[2]);
    expect(getInvocationCounters()).toEqual(zeroCounters());
  });
});

describe('TooLarge', () => {
  it('arguments larger than the negotiated maximum: TooLarge with size and limit, nothing sent', async () => {
    const h = await connectedHarness({ greeting: { maxMessageSize: 65526 } });
    const args = binArgs(new Uint8Array(70_000));
    const result = await h.proxy.tryInvoke(0, args);
    expect(result.state).toBe(NexusResultState.TooLarge);
    expect(result.ok === false && result.error).toEqual({ ...noError, size: 70_006, limit: 65526 });
    const error = await rejection(h.proxy.invoke(0, args));
    expect(error).toBeInstanceOf(NexusMessageTooLargeError);
    expectSameError(result, error);
    expect(await h.proxy.tryInvokeVoid(0, args)).toEqual(result);
    await tick();
    expect(invocations(h)).toEqual([]);
    await finish(h);
  });

  it('an argument refused as too large: TooLarge without sizes', async () => {
    const h = await connectedHarness();
    h.transport.holdWrites = true;
    const t = h.proxy.tryInvoke(1, binArgs(blob(200_000)));
    const x = h.proxy.invoke(1, binArgs(blob(200_000)));
    await tick();
    h.transport.releaseWrites();
    await tick();
    h.sendAbort(1, LargeMessageKind.Argument, AbortReason.TooLarge);
    h.sendAbort(2, LargeMessageKind.Argument, AbortReason.TooLarge);
    const result = await t;
    expect(result).toEqual({ ok: false, state: 6, error: noError });
    const error = await rejection(x);
    expect(error.message).toBe('The peer refused the argument as too large.');
    expectSameError(result, error);
    h.transport.holdWrites = false;
    h.transport.releaseWrites();
    await finish(h);
  });
});

describe('LocalFailure', () => {
  it('an argument writer that throws: LocalFailure carrying that error', async () => {
    const h = await connectedHarness();
    const bad = new TypeError('not a number');
    const args = () => { throw bad; };
    const result = await h.proxy.tryInvoke(0, args);
    expect(result).toEqual({ ok: false, state: NexusResultState.LocalFailure, error: { ...noError, cause: bad } });
    expect(await rejection(h.proxy.invoke(0, args))).toBe(bad);
    expectSameError(result, bad);
    expect(await h.proxy.tryInvokeVoid(0, args)).toEqual({ ok: false, state: NexusSendState.LocalFailure, error: { ...noError, cause: bad } });
    await finish(h);
  });

  it('an argument refused as Busy: LocalFailure carrying the NexusBusyError (decision 6)', async () => {
    const h = await connectedHarness();
    h.transport.holdWrites = true;
    const t = h.proxy.tryInvoke(1, binArgs(blob(200_000)));
    const x = h.proxy.invoke(1, binArgs(blob(200_000)));
    await tick();
    h.transport.releaseWrites();
    await tick();
    h.sendAbort(1, LargeMessageKind.Argument, AbortReason.Busy);
    h.sendAbort(2, LargeMessageKind.Argument, AbortReason.Busy);
    const result = await t;
    expect(result.state).toBe(NexusResultState.LocalFailure);
    expect(result.ok === false && result.error.cause).toBeInstanceOf(NexusBusyError);
    const error = await rejection(x);
    expect(error).toBeInstanceOf(NexusBusyError);
    expect(error.message).toBe(/** @type {any} */ (result).error.cause.message);
    h.transport.holdWrites = false;
    h.transport.releaseWrites();
    await finish(h);
  });

  it('an unknown result state, a missing value and a failing read: LocalFailure, read in the completion code', async () => {
    const h = await connectedHarness();
    const failing = new NexusError('cannot read');
    /** @type {import('../../src/contract/codec.js').Formatter<number>} */
    const throwing = { write: () => {}, read: () => { throw failing; } };
    const tries = [h.proxy.tryInvoke(1, null), h.proxy.tryInvoke(2, null, { returns: intFormatter }), h.proxy.tryInvoke(3, null, { returns: throwing })];
    const throws = [h.proxy.invoke(1, null), h.proxy.invoke(2, null, { returns: intFormatter }), h.proxy.invoke(3, null, { returns: throwing })];
    await tick();
    h.sendResult(1, 9);
    h.sendResult(2, ResultState.CompletedResult);
    h.sendResult(3, ResultState.CompletedResult, Uint8Array.of(1));
    h.sendResult(4, 9);
    h.sendResult(5, ResultState.CompletedResult);
    h.sendResult(6, ResultState.CompletedResult, Uint8Array.of(1));
    const results = await Promise.all(tries);
    const errors = await Promise.all(throws.map(rejection));
    expect(results.map((r) => r.state)).toEqual([7, 7, 7]);
    expect(/** @type {any} */ (results[0]).error.cause.message).toBe('Invalid invocation result state 9.');
    expect(errors[0].message).toBe('Invalid invocation result state 9.');
    expect(/** @type {any} */ (results[1]).error.cause.message).toBe('The result of method 2 carried no value.');
    expect(errors[1].message).toBe('The result of method 2 carried no value.');
    expect(/** @type {any} */ (results[2]).error.cause).toBe(failing);
    expect(errors[2]).toBe(failing);
    for (const result of results) expect(/** @type {any} */ (result).error.cause).toBeInstanceOf(NexusError);
    await finish(h);
  });
});

describe('helpers', () => {
  it('throw for every failure state and return for Success and Sent', () => {
    for (const state of [1, 2, 3, 4, 5, 6, 7]) {
      const result = /** @type {any} */ ({ ok: false, state, error: { ...noError, cause: state === 7 ? new Error('x') : undefined } });
      expect(() => throwIfFailed(result)).toThrow();
      expect(() => getValueOrThrow(result)).toThrow();
    }
    expect(throwIfFailed({ ok: true, state: 0 })).toBeUndefined();
    expect(getValueOrThrow({ ok: true, state: 0, value: 'v' })).toBe('v');
  });

  it('the Disconnected error carries the transport error and the reason as its cause', () => {
    const error = thrown(() => throwIfFailed({ ok: false, state: 4, error: { ...noError, disconnectReason: DisconnectReason.Timeout } }));
    expect(error).toBeInstanceOf(DOMException);
    expect(error.name).toBe('AbortError');
    expect(error.cause).toBeInstanceOf(NexusTransportError);
    expect(error.cause.reason).toBe(DisconnectReason.Timeout);
  });

  it('the TooLarge error has the message of the throwing surface', () => {
    const error = thrown(() => throwIfFailed({ ok: false, state: 6, error: { ...noError, size: 10, limit: 5 } }));
    expect(error).toBeInstanceOf(NexusMessageTooLargeError);
    expect(error.message).toBe('The message of 10 bytes exceeds the negotiated maximum of 5 bytes.');
  });
});
