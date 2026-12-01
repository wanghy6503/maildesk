import { describe, expect, it } from 'vitest';
import { hasOnlyKeys, readEnvelope } from './envelope';

const session = '0123456789abcdef';
const types = new Set(['ping']);

describe('readEnvelope', () => {
  it('accepts a known message for the current session', () => {
    expect(readEnvelope({ type: 'ping', session, revision: 0 }, session, types)).toEqual({
      ok: true,
      value: { type: 'ping', session, revision: 0 },
    });
  });

  it.each([
    ['a string', 'ping', 'malformed'],
    ['an array', [], 'malformed'],
    ['null', null, 'malformed'],
    ['a message without a type', { session, revision: 0 }, 'malformed'],
    ['an unknown type', { type: 'eval', session, revision: 0 }, 'unknown-type'],
    ['a negative revision', { type: 'ping', session, revision: -1 }, 'malformed'],
    ['a fractional revision', { type: 'ping', session, revision: 1.5 }, 'malformed'],
    ['a revision given as text', { type: 'ping', session, revision: '1' }, 'malformed'],
    ['a session id with forbidden characters', { type: 'ping', session: '../../etc', revision: 0 }, 'malformed'],
    ['another session', { type: 'ping', session: 'fedcba9876543210', revision: 0 }, 'wrong-session'],
  ])('rejects %s', (_, value, reason) => {
    const result = readEnvelope(value, session, types);
    expect(result.ok).toBe(false);
    expect(result.ok ? undefined : result.reason).toBe(reason);
  });
});

describe('hasOnlyKeys', () => {
  it('rejects unexpected fields', () => {
    expect(hasOnlyKeys({ a: 1 }, ['a'])).toBe(true);
    expect(hasOnlyKeys({ a: 1, b: 2 }, ['a'])).toBe(false);
  });
});
