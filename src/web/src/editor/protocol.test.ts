import { describe, expect, it } from 'vitest';
import type { JsonNode } from './model';
import { readDocument, readHostMessage, type ProtocolState } from './protocol';

const session = '0123456789abcdef';
const strings = {
  quoteExpand: 'Show quoted text',
  quoteCollapse: 'Hide quoted text',
  quoteRemove: 'Remove',
  quoteMakeEditable: 'Edit quoted text',
  quoteUnavailable: 'The original message is not available',
  variablePlaceholder: 'Template field {name}',
  imageAlt: 'Image: {alt}',
};
const init = { type: 'init', session, format: 'html', spellcheck: true, language: 'en-US', strings, tokens: { '--md-text-primary': '#161D29', '--md-font-body-size': '14px' } };
const ready: ProtocolState = { locationSession: undefined, session, format: 'html', revision: 4 };

const paragraph = (text?: string): JsonNode => (text === undefined ? { type: 'paragraph' } : { type: 'paragraph', content: [{ type: 'text', text }] });
const signature = { type: 'signature', attrs: { id: '7', html: '<div>Ming</div>', text: 'Ming' } };
const quote = {
  type: 'quote',
  attrs: { sourceMessageId: 'm-1', kind: 'reply', attribution: 'On Monday, Lin wrote:', html: '<p>Hi<img src="cid:x"></p>', text: 'Hi', collapsed: true },
};
const forwardHeader = { type: 'forwardHeader', attrs: { title: '---------- Forwarded message ----------', rows: [{ label: 'From', value: 'lin@example.com' }] } };
const doc = (...content: unknown[]): unknown => ({ type: 'doc', content });

function read(value: unknown, state: ProtocolState = ready): string | undefined {
  const result = readHostMessage(value, state);
  return result.ok ? undefined : result.reason;
}

function message(type: string, fields: Record<string, unknown>): Record<string, unknown> {
  return { type, session, ...fields };
}

describe('init', () => {
  const fresh: ProtocolState = { locationSession: undefined, session: undefined, format: 'html', revision: 0 };

  it('is accepted first and fixes the session', () => {
    const result = readHostMessage(init, fresh);
    expect(result.ok && result.value.type === 'init' ? result.value.session : undefined).toBe(session);
  });

  it('must match the session in the page address when there is one', () => {
    expect(read(init, { ...fresh, locationSession: session })).toBeUndefined();
    expect(read(init, { ...fresh, locationSession: 'fedcba9876543210' })).toBe('wrong-session');
  });

  it('may be sent again to change the appearance but not the format or the session', () => {
    expect(read({ ...init, tokens: { '--md-text-primary': '#000000' } })).toBeUndefined();
    expect(read({ ...init, format: 'plain' })).toBe('invalid-payload');
    expect(read({ ...init, session: 'fedcba9876543210' })).toBe('wrong-session');
  });

  it.each([
    ['a missing string', { ...init, strings: { ...strings, imageAlt: undefined } }],
    ['an extra string', { ...init, strings: { ...strings, extra: 'x' } }],
    ['an extra field', { ...init, theme: 'dark' }],
    ['an unknown format', { ...init, format: 'markdown' }],
    ['a token outside the design namespace', { ...init, tokens: { color: '#000000' } }],
    ['a token value that is not a color, length or font', { ...init, tokens: { '--md-text-primary': 'url(https://example.com/x)' } }],
    ['a token value that tries to end the declaration', { ...init, tokens: { '--md-text-primary': 'red;background:url(x)' } }],
    ['a malformed language', { ...init, language: 'en_US!' }],
    ['a session that is not an identifier', { ...init, session: 'short' }],
  ])('rejects %s', (_, value) => {
    expect(read(value, fresh)).toBe('invalid-payload');
  });

  it('must come before every other message', () => {
    expect(read(message('requestContent', { revision: 0, requestId: 'r1' }), fresh)).toBe('not-initialized');
    expect(read(message('focus', { at: 'end' }), fresh)).toBe('not-initialized');
    expect(read(message('navigate', {}), fresh)).toBe('unknown-type');
  });
});

describe('envelope', () => {
  it.each([
    ['a value that is not an object', 'just a string', 'invalid-payload'],
    ['a message without a type', { session, revision: 4 }, 'invalid-payload'],
    ['an unknown type', message('executeScript', { revision: 4 }), 'unknown-type'],
    ['another session', { ...message('requestContent', { revision: 4, requestId: 'r1' }), session: 'fedcba9876543210' }, 'wrong-session'],
    ['a missing session', { type: 'requestContent', revision: 4, requestId: 'r1' }, 'invalid-payload'],
  ])('rejects %s', (_, value, expected) => {
    expect(read(value)).toBe(expected);
  });

  it('reports the rejected type, or null when there is none', () => {
    expect(readHostMessage(message('setLocked', { locked: 'yes' }), ready)).toEqual({ ok: false, reason: 'invalid-payload', type: 'setLocked' });
    expect(readHostMessage(42, ready)).toEqual({ ok: false, reason: 'invalid-payload', type: null });
  });
});

describe('revisions', () => {
  it('require setDocument and importHtml to declare a newer revision', () => {
    expect(read(message('setDocument', { revision: 5, doc: doc(paragraph('x')) }))).toBeUndefined();
    expect(read(message('setDocument', { revision: 4, doc: doc(paragraph('x')) }))).toBe('stale-revision');
    expect(read(message('importHtml', { revision: 9, html: '<p>x</p>' }))).toBeUndefined();
    expect(read(message('importHtml', { revision: 3, html: '<p>x</p>' }))).toBe('stale-revision');
  });

  it('require commands and content requests to carry the current revision', () => {
    expect(read(message('runCommand', { revision: 4, command: 'toggleBold' }))).toBeUndefined();
    expect(read(message('runCommand', { revision: 3, command: 'toggleBold' }))).toBe('stale-revision');
    expect(read(message('runCommand', { revision: 5, command: 'toggleBold' }))).toBe('invalid-payload');
    expect(read(message('requestContent', { revision: 4, requestId: 'r-1' }))).toBeUndefined();
    expect(read(message('requestContent', { revision: 2, requestId: 'r-1' }))).toBe('stale-revision');
    expect(read(message('requestContent', { revision: -1, requestId: 'r-1' }))).toBe('invalid-payload');
    expect(read(message('requestSelection', { revision: 4, requestId: 'r-2' }))).toBeUndefined();
    expect(read(message('requestSelection', { revision: 3, requestId: 'r-2' }))).toBe('stale-revision');
    expect(read(message('requestSelection', { revision: 5, requestId: 'r-2' }))).toBe('invalid-payload');
  });

  it('are not part of the messages that do not touch the document', () => {
    expect(read(message('setLocked', { locked: true }))).toBeUndefined();
    expect(read(message('setLocked', { locked: true, revision: 4 }))).toBe('invalid-payload');
    expect(read(message('focus', { at: 'restore' }))).toBeUndefined();
    expect(read(message('setQuoteDisplay', { sourceMessageId: 'm-1', html: '<p>x</p>' }))).toBeUndefined();
  });
});

describe('documents', () => {
  const set = (value: unknown): string | undefined => read(message('setDocument', { revision: 5, doc: value }));

  it('accept every node, mark and attribute of the schema', () => {
    const rich = doc(
      {
        type: 'paragraph',
        attrs: { align: 'center', indent: 2 },
        content: [
          { type: 'text', text: 'a', marks: [{ type: 'link', attrs: { href: 'mailto:a@example.com' } }, { type: 'bold' }, { type: 'italic' }] },
          { type: 'text', text: 'b', marks: [{ type: 'underline' }, { type: 'strike' }, { type: 'textColor', attrs: { color: 'c10' } }, { type: 'fontSize', attrs: { size: 'huge' } }] },
          { type: 'text', text: 'c', marks: [{ type: 'code' }] },
          { type: 'hardBreak', marks: [{ type: 'bold' }] },
          { type: 'templateVariable', attrs: { name: 'Recipient' } },
        ],
      },
      { type: 'bulletList', content: [{ type: 'listItem', content: [paragraph('x'), { type: 'orderedList', attrs: { start: 3 }, content: [{ type: 'listItem', content: [paragraph('y')] }] }] }] },
      { type: 'blockquote', content: [paragraph('q')] },
      { type: 'codeBlock', content: [{ type: 'text', text: 'let x = 1;\nx++;' }] },
      { type: 'horizontalRule' },
      {
        type: 'table',
        content: [
          { type: 'tableRow', content: [{ type: 'tableHeader', attrs: { colspan: 2, rowspan: 1 }, content: [paragraph('h')] }] },
          { type: 'tableRow', content: [{ type: 'tableCell', content: [paragraph('1')] }, { type: 'tableCell', content: [paragraph('2')] }] },
        ],
      },
      { type: 'image', attrs: { cid: 'logo@example.com', alt: 'Logo', width: 120, height: null } },
      signature,
      forwardHeader,
      quote,
    );
    expect(set(rich)).toBeUndefined();
  });

  it.each([
    ['an unknown node', doc({ type: 'heading', content: [{ type: 'text', text: 'x' }] })],
    ['an unknown mark', doc({ type: 'paragraph', content: [{ type: 'text', text: 'x', marks: [{ type: 'highlight' }] }] })],
    ['an unknown attribute', doc({ type: 'paragraph', attrs: { style: 'color:red' } })],
    ['an alignment outside the list', doc({ type: 'paragraph', attrs: { align: 'justify' } })],
    ['an indent deeper than four levels', doc({ type: 'paragraph', attrs: { indent: 5 } })],
    ['a color outside the palette', doc({ type: 'paragraph', content: [{ type: 'text', text: 'x', marks: [{ type: 'textColor', attrs: { color: '#ff0000' } }] }] })],
    ['a javascript link', doc({ type: 'paragraph', content: [{ type: 'text', text: 'x', marks: [{ type: 'link', attrs: { href: 'javascript:alert(1)' } }] }] })],
    ['a link with an extra attribute', doc({ type: 'paragraph', content: [{ type: 'text', text: 'x', marks: [{ type: 'link', attrs: { href: 'https://example.com', target: '_blank' } }] }] })],
    ['marks inside a code block', doc({ type: 'codeBlock', content: [{ type: 'text', text: 'x', marks: [{ type: 'bold' }] }] })],
    ['an empty text node', doc({ type: 'paragraph', content: [{ type: 'text', text: '' }] })],
    ['a loose text node', doc({ type: 'text', text: 'loose' })],
    [
      'a nested table',
      doc({
        type: 'table',
        content: [
          {
            type: 'tableRow',
            content: [{ type: 'tableCell', content: [{ type: 'table', content: [{ type: 'tableRow', content: [{ type: 'tableCell', content: [paragraph('x')] }] }] }] }],
          },
        ],
      }),
    ],
    ['a root that is not a document', paragraph('x')],
    ['an image without a content identifier', doc({ type: 'image', attrs: { alt: 'x' } })],
    ['a quote with a missing attribute', doc({ type: 'quote', attrs: { ...quote.attrs, collapsed: undefined } })],
    ['a signature with a non-numeric id', doc({ type: 'signature', attrs: { id: 'work', html: '', text: '' } })],
    ['a forward header row with an extra key', doc({ type: 'forwardHeader', attrs: { title: 't', rows: [{ label: 'a', value: 'b', extra: 'c' }] } }, quote)],
    ['an unknown key on a node', doc({ type: 'paragraph', id: 'x' })],
  ])('reject %s', (_, value) => {
    expect(set(value)).toBe('invalid-payload');
  });

  it.each([
    ['two signatures', doc(paragraph('x'), signature, signature)],
    ['two quotes', doc(paragraph('x'), quote, quote)],
    ['two forward headers', doc(forwardHeader, quote, forwardHeader)],
    ['a forward header that is not right before the quote', doc(forwardHeader, paragraph('x'), quote)],
    ['a forward header without a quote', doc(paragraph('x'), forwardHeader)],
    ['a signature inside a quote block', doc({ type: 'blockquote', content: [signature] })],
    ['a quote inside a list item', doc({ type: 'bulletList', content: [{ type: 'listItem', content: [paragraph('x'), quote] }] })],
  ])('reject %s', (_, value) => {
    expect(set(value)).toBe('invalid-payload');
  });

  it('accept a forward header right before its quote and a signature anywhere at the top level', () => {
    expect(set(doc(paragraph(), signature, forwardHeader, quote))).toBeUndefined();
    expect(set(doc(signature, paragraph('x')))).toBeUndefined();
  });

  it('only allow plain paragraphs, text and line breaks in the plain format', () => {
    const plain = { ...ready, format: 'plain' as const };
    expect(readDocument(doc(paragraph('a'), { type: 'paragraph', content: [{ type: 'text', text: 'b' }, { type: 'hardBreak' }] }), 'plain')).toBeDefined();
    expect(read(message('setDocument', { revision: 5, doc: doc({ type: 'paragraph', attrs: { align: 'left' } }) }), plain)).toBe('invalid-payload');
    expect(read(message('setDocument', { revision: 5, doc: doc({ type: 'paragraph', content: [{ type: 'text', text: 'x', marks: [{ type: 'bold' }] }] }) }), plain)).toBe('invalid-payload');
    expect(read(message('setDocument', { revision: 5, doc: doc(signature) }), plain)).toBe('invalid-payload');
  });
});

describe('commands', () => {
  const command = (name: string, args?: unknown, state: ProtocolState = ready): string | undefined =>
    read(message('runCommand', args === undefined ? { revision: 4, command: name } : { revision: 4, command: name, args }), state);

  it.each([
    ['toggleUnderline', undefined],
    ['setColor', { color: 'c3' }],
    ['setColor', { color: null }],
    ['setFontSize', { size: 'small' }],
    ['setFontSize', { size: null }],
    ['setAlign', { align: 'right' }],
    ['setLink', { href: 'https://example.com/a' }],
    ['insertImage', { cid: 'image001.png@01DA', alt: '', width: null, height: 40 }],
    ['setSignature', { id: '', html: '<div>Temp</div>', text: 'Temp' }],
    ['applyTemplate', { content: [paragraph('Hello '), { type: 'paragraph', content: [{ type: 'templateVariable', attrs: { name: 'Name' } }] }] }],
    ['applyTemplate', { content: [] }],
    ['convertToPlain', undefined],
    ['replaceRange', { range: 'r12', expected: '', text: 'Hello,\n\nThanks.\tOK' }],
    ['replaceRange', { range: 'r12', expected: 'old text', text: '新的文字' }],
    ['insertText', { text: 'Inserted\nlines' }],
  ])('accept %s with valid arguments', (name, args) => {
    expect(command(name, args)).toBeUndefined();
  });

  it.each([
    ['an unknown command', 'insertHTML', { html: '<script>' }],
    ['arguments for a command without arguments', 'undo', {}],
    ['a missing argument object', 'setColor', undefined],
    ['a color outside the palette', 'setColor', { color: 'red' }],
    ['a missing color', 'setColor', {}],
    ['an unknown size', 'setFontSize', { size: 'medium' }],
    ['an unknown alignment', 'setAlign', { align: 'justify' }],
    ['a javascript link', 'setLink', { href: 'javascript:alert(1)' }],
    ['an image without dimensions', 'insertImage', { cid: 'x', alt: '' }],
    ['an image with a quoted content identifier', 'insertImage', { cid: 'a"b', alt: '', width: null, height: null }],
    ['a signature id with markup', 'setSignature', { id: '<b>', html: '', text: '' }],
    ['a template with a signature', 'applyTemplate', { content: [signature] }],
    ['a template with a quote', 'applyTemplate', { content: [quote] }],
    ['a template that breaks the schema', 'applyTemplate', { content: [{ type: 'text', text: 'loose' }] }],
    ['a replacement without the expected text', 'replaceRange', { range: 'r1', text: 'x' }],
    ['a replacement of a range with spaces in its id', 'replaceRange', { range: 'r 1', expected: '', text: 'x' }],
    ['an empty replacement', 'replaceRange', { range: 'r1', expected: 'a', text: '' }],
    ['a replacement with a carriage return', 'replaceRange', { range: 'r1', expected: 'a', text: 'x\r\ny' }],
    ['a replacement with a control character', 'replaceRange', { range: 'r1', expected: 'a', text: 'x\u0000y' }],
    ['a replacement with an extra field', 'replaceRange', { range: 'r1', expected: 'a', text: 'x', html: '<b>x</b>' }],
    ['a replacement that is too long', 'replaceRange', { range: 'r1', expected: 'a', text: 'x'.repeat(1_000_001) }],
    ['an insertion that is not text', 'insertText', { text: 42 }],
    ['an empty insertion', 'insertText', { text: '' }],
  ])('reject %s', (_, name, args) => {
    expect(command(name, args)).toBe('invalid-payload');
  });

  it('only allow undo, redo, templates and conversion in the plain format', () => {
    const plain = { ...ready, format: 'plain' as const };
    expect(command('undo', undefined, plain)).toBeUndefined();
    expect(command('convertToHtml', undefined, plain)).toBeUndefined();
    expect(command('applyTemplate', { content: [paragraph('x')] }, plain)).toBeUndefined();
    expect(command('replaceRange', { range: 'r1', expected: 'a', text: 'b' }, plain)).toBeUndefined();
    expect(command('insertText', { text: 'b' }, plain)).toBeUndefined();
    expect(command('toggleBold', undefined, plain)).toBe('invalid-payload');
    expect(command('setSignature', { id: '1', html: '', text: '' }, plain)).toBe('invalid-payload');
  });
});

describe('other host messages', () => {
  it.each([
    ['image sources outside the image host', message('setImageSources', { sources: { x: 'https://remote.example.com/x.png' } })],
    ['an image source with a data address', message('setImageSources', { sources: { x: 'data:image/png;base64,AAAA' } })],
    ['an image source with a quote', message('setImageSources', { sources: { x: 'https://compose-images.maildesk.invalid/a"b' } })],
    ['a lock that is not a boolean', message('setLocked', { locked: 1 })],
    ['an unknown focus position', message('focus', { at: 'middle' })],
    ['a content request with an extra field', message('requestContent', { revision: 4, requestId: 'r', format: 'raw' })],
    ['a content request id with spaces', message('requestContent', { revision: 4, requestId: 'r 1' })],
    ['a selection request with an extra field', message('requestSelection', { revision: 4, requestId: 'r', from: 0 })],
    ['a selection request without an id', message('requestSelection', { revision: 4 })],
    ['an import that is not text', message('importHtml', { revision: 5, html: 42 })],
  ])('reject %s', (_, value) => {
    expect(read(value)).toBe('invalid-payload');
  });

  it('accept a quote display for a source without a message id', () => {
    const result = readHostMessage(message('setQuoteDisplay', { sourceMessageId: '', html: '<p>x</p>' }), ready);
    expect(result.ok && result.value.type === 'setQuoteDisplay' ? result.value.sourceMessageId : undefined).toBe('');
  });

  it('accept image sources on the image host', () => {
    const result = readHostMessage(message('setImageSources', { sources: { 'logo@example.com': 'https://compose-images.maildesk.invalid/d1/logo' } }), ready);
    expect(result.ok && result.value.type === 'setImageSources' ? [...result.value.sources] : undefined).toEqual([
      ['logo@example.com', 'https://compose-images.maildesk.invalid/d1/logo'],
    ]);
  });
});
