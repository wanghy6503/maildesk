import { describe, expect, it } from 'vitest';
import { frameDocument, readHostMessage } from './protocol';

const session = '0123456789abcdef';
const csp = "default-src 'none'";

describe('readHostMessage', () => {
  it('accepts a message to show with a newer revision', () => {
    const result = readHostMessage({ type: 'showMessage', session, revision: 3, id: 'm-1', html: '<p>x</p>', csp }, session, 2);
    expect(result).toEqual({ ok: true, value: { type: 'showMessage', session, revision: 3, id: 'm-1', html: '<p>x</p>', csp } });
  });

  it.each([
    ['the same revision again', { type: 'showMessage', session, revision: 2, id: 'm', html: '', csp }, 'stale-revision'],
    ['an older revision', { type: 'clear', session, revision: 1 }, 'stale-revision'],
    ['a message without a policy', { type: 'showMessage', session, revision: 3, id: 'm', html: '' }, 'invalid-payload'],
    ['an empty policy', { type: 'showMessage', session, revision: 3, id: 'm', html: '', csp: '  ' }, 'invalid-payload'],
    ['an extra field', { type: 'showMessage', session, revision: 3, id: 'm', html: '', csp, sandbox: 'allow-scripts' }, 'invalid-payload'],
    ['an id with markup', { type: 'showMessage', session, revision: 3, id: '"><script>', html: '', csp }, 'invalid-payload'],
    ['an unknown type', { type: 'runScript', session, revision: 3 }, 'unknown-type'],
  ])('rejects %s', (_, value, reason) => {
    const result = readHostMessage(value, session, 2);
    expect(result.ok ? undefined : result.reason).toBe(reason);
  });
});

describe('frameDocument', () => {
  it('puts the policy first and escapes it so message markup cannot close the attribute', () => {
    const html = frameDocument('<p>body</p>', 'img-src "x"><script>', 'https://reader.maildesk.example');
    expect(html.startsWith('<!doctype html><html><head><meta http-equiv="Content-Security-Policy" content="img-src &quot;x&quot;&gt;&lt;script&gt;">')).toBe(true);
    expect(html).toContain('<meta name="responsive-embedded-sizing" content="allow-origins=https://reader.maildesk.example">');
    expect(html.endsWith('<body><p>body</p></body></html>')).toBe(true);
  });
});
