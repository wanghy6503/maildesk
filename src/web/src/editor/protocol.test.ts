import { describe, expect, it } from 'vitest';
import { readHostMessage } from './protocol';
import { editorSchema } from './schema';

const session = '0123456789abcdef';
const doc = { type: 'doc', content: [{ type: 'paragraph', content: [{ type: 'text', text: '你好', marks: [{ type: 'bold' }] }] }] };

function reason(value: unknown, current = 4): string | undefined {
  const result = readHostMessage(value, session, current, editorSchema);
  return result.ok ? undefined : result.reason;
}

describe('readHostMessage', () => {
  it('accepts a document with a newer revision', () => {
    const result = readHostMessage({ type: 'setDocument', session, revision: 5, doc }, session, 4, editorSchema);
    expect(result.ok).toBe(true);
    expect(result.ok && result.value.type === 'setDocument' ? result.value.doc.toJSON() : undefined).toEqual(doc);
  });

  it('accepts commands and content requests at the current revision', () => {
    expect(reason({ type: 'runCommand', session, revision: 4, command: 'toggleBold' })).toBeUndefined();
    expect(reason({ type: 'runCommand', session, revision: 4, command: 'setLink', args: { href: 'https://example.com' } })).toBeUndefined();
    expect(reason({ type: 'runCommand', session, revision: 4, command: 'setSignature', args: { id: 'work', text: '王小明' } })).toBeUndefined();
    expect(reason({ type: 'requestContent', session, revision: 4, requestId: 'r-1' })).toBeUndefined();
  });

  it.each([
    ['a document that is not newer', { type: 'setDocument', session, revision: 4, doc }, 'stale-revision'],
    ['a command based on an older revision', { type: 'runCommand', session, revision: 3, command: 'undo' }, 'stale-revision'],
    ['a command from the future', { type: 'runCommand', session, revision: 9, command: 'undo' }, 'invalid-payload'],
    ['an unknown node type', { type: 'setDocument', session, revision: 5, doc: { type: 'doc', content: [{ type: 'image' }] } }, 'invalid-payload'],
    ['an unknown mark', { type: 'setDocument', session, revision: 5, doc: { type: 'doc', content: [{ type: 'paragraph', content: [{ type: 'text', text: 'x', marks: [{ type: 'underline' }] }] }] } }, 'invalid-payload'],
    ['a document with invalid structure', { type: 'setDocument', session, revision: 5, doc: { type: 'doc', content: [{ type: 'text', text: 'loose' }] } }, 'invalid-payload'],
    ['a root that is not a document', { type: 'setDocument', session, revision: 5, doc: { type: 'paragraph' } }, 'invalid-payload'],
    ['a javascript link', { type: 'runCommand', session, revision: 4, command: 'setLink', args: { href: 'javascript:alert(1)' } }, 'invalid-payload'],
    ['an unknown command', { type: 'runCommand', session, revision: 4, command: 'insertHTML', args: { html: '<script>' } }, 'invalid-payload'],
    ['arguments for a command that takes none', { type: 'runCommand', session, revision: 4, command: 'undo', args: {} }, 'invalid-payload'],
    ['a signature id with markup', { type: 'runCommand', session, revision: 4, command: 'setSignature', args: { id: '<b>', text: 'x' } }, 'invalid-payload'],
    ['a content request with an extra field', { type: 'requestContent', session, revision: 4, requestId: 'r', format: 'raw' }, 'invalid-payload'],
    ['another session', { type: 'requestContent', session: 'fedcba9876543210', revision: 4, requestId: 'r' }, 'wrong-session'],
    ['an unknown message type', { type: 'navigate', session, revision: 4 }, 'unknown-type'],
  ])('rejects %s', (_, value, expected) => {
    expect(reason(value)).toBe(expected);
  });
});
