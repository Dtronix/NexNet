// The try result object of the control protocol's tryInvoke (interop-control-protocol.md §6.5.1).
import { describe, expect, it } from 'vitest';
import { DisconnectReason, NexusBusyError, NexusSerializationError } from '@dtronix/nexnet';
import { tryResultJson, tryStateName } from '../src/core/results.js';

/** @type {import('@dtronix/nexnet').NexusCallError} */
const none = { code: null, remoteType: null, remoteMessage: null, cause: undefined, disconnectReason: 0, size: null, limit: null };
const noJson = { code: null, remoteType: null, remoteMessage: null, size: null, limit: null, cause: null };

/**
 * A failed result as the runtime builds it.
 * @param {number} state
 * @param {Partial<typeof none>} [error]
 * @returns {any}
 */
const failed = (state, error = {}) => ({ ok: false, state, error: { ...none, ...error } });

describe('tryInvoke result object', () => {
  it('names the states as C# does; a send result names 0 Sent', () => {
    expect([0, 1, 2, 3, 4, 5, 6, 7].map((s) => tryStateName(s, false)))
      .toEqual(['Success', 'RemoteError', 'Unauthorized', 'Canceled', 'Disconnected', 'NotConnected', 'TooLarge', 'LocalFailure']);
    expect([0, 4, 5, 6, 7].map((s) => tryStateName(s, true))).toEqual(['Sent', 'Disconnected', 'NotConnected', 'TooLarge', 'LocalFailure']);
  });

  it('Success carries the typed-JSON value; Sent carries none', () => {
    expect(tryResultJson({ ok: true, state: 0, value: 5 }, 5, false))
      .toEqual({ state: 0, name: 'Success', result: 5, error: null, disconnectReason: null, thrown: null });
    expect(tryResultJson({ ok: true, state: 0, value: undefined }, null, false).result).toBeNull();
    expect(tryResultJson({ ok: true, state: 0 }, null, true))
      .toEqual({ state: 0, name: 'Sent', result: null, error: null, disconnectReason: null, thrown: null });
  });

  it('RemoteError: code, type and message, and thrown RemoteInvocation', () => {
    const json = tryResultJson(failed(1, { code: 3, remoteType: 'System.Exception', remoteMessage: 'x' }), null, false);
    expect(json.error).toEqual({ ...noJson, code: 3, remoteType: 'System.Exception', remoteMessage: 'x' });
    expect(json.thrown).toMatchObject({ kind: 'RemoteInvocation', message: 'x', detail: { type: 'System.Exception', code: 3 } });
    expect(tryResultJson(failed(1), null, false).error).toEqual(noJson);
  });

  it('maps the thrown kinds of the expected-results table', () => {
    const cases = [
      [failed(2), 'Unauthorized'],
      [failed(3, { cause: new DOMException('stop', 'AbortError') }), 'Canceled'],
      [failed(3), 'Canceled'],
      [failed(4, { disconnectReason: DisconnectReason.SocketError }), 'Canceled'],
      [failed(5), 'Disconnected'],
      [failed(6, { size: 10, limit: 5 }), 'TooLarge'],
      [failed(6), 'TooLarge'],
      [failed(7, { cause: new NexusBusyError('busy') }), 'Busy'],
      [failed(7, { cause: new NexusSerializationError('value', 'bad') }), 'Serialization'],
    ];
    for (const [result, kind] of cases) {
      const json = tryResultJson(result, null, false);
      expect(json.state).toBe(result.state);
      expect(json.result).toBeNull();
      expect(json.thrown?.kind).toBe(kind);
    }
  });

  it('only Disconnected reports the reason; only TooLarge the sizes; only LocalFailure the cause', () => {
    const disconnected = tryResultJson(failed(4, { disconnectReason: DisconnectReason.Timeout }), null, true);
    expect(disconnected).toMatchObject({ state: 4, name: 'Disconnected', disconnectReason: 'Timeout', error: noJson });
    expect(tryResultJson(failed(5, { disconnectReason: DisconnectReason.Graceful }), null, false).disconnectReason).toBeNull();
    expect(tryResultJson(failed(6, { size: 10, limit: 5 }), null, false).error).toEqual({ ...noJson, size: 10, limit: 5 });
    const local = tryResultJson(failed(7, { cause: new NexusBusyError('busy') }), null, false);
    expect(local.error?.cause).toEqual({ kind: 'Busy', message: 'busy' });
    expect(local.thrown).toEqual({ kind: 'Busy', message: 'busy' });
    expect(tryResultJson(failed(3, { cause: new Error('reason') }), null, false).error?.cause).toBeNull();
  });
});
