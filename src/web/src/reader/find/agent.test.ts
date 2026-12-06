// @vitest-environment jsdom
import { describe, expect, it } from 'vitest';
import { findChannel, readAgentToPage, readPageToAgent, type AgentToPage, type FindColors, type MatchRect, type PageToAgent } from './agent-protocol';
import { FindAgent, highlightStyle, install, type HighlightTarget } from './agent';
import { domAccess } from './text-index';

const token = '0123456789abcdef';
const colors: FindColors = { match: '#FFC857', matchText: '#0D1626', current: '#8BB5FF', currentText: '#0D1626' };

function setup(html: string) {
  const document = new DOMParser().parseFromString(`<!doctype html><html><body>${html}</body></html>`, 'text/html');
  const posted: AgentToPage[] = [];
  const highlights = { all: [] as string[], current: null as string | null, style: null as FindColors | null };
  const target: HighlightTarget = {
    show: (ranges) => {
      highlights.all = ranges.map((range) => range.toString());
    },
    current: (range) => {
      highlights.current = range === null ? null : range.toString();
    },
    style: (value) => {
      highlights.style = value;
    },
  };
  const measured: string[] = [];
  const agent = new FindAgent(
    {
      dom: domAccess(globalThis, document),
      highlights: target,
      post: (message) => {
        // 代理送出的每一則訊息都必須通過受信任頁面的檢查
        expect(readAgentToPage(message, token)).not.toBeNull();
        posted.push(message);
      },
      measure: (range): MatchRect => {
        measured.push(range.toString());
        return { top: 10, bottom: 30, left: 5, right: 50 };
      },
    },
    token,
  );
  const send = (message: Record<string, unknown>) => {
    const read = readPageToAgent({ channel: findChannel, ...(message.type === 'find' ? { colors } : {}), ...message });
    expect(read).not.toBeNull();
    agent.handle(read as PageToAgent);
  };
  return { document, agent, posted, highlights, measured, send };
}

describe('FindAgent', () => {
  it('reports readiness with the token', () => {
    const { agent, posted } = setup('<p>x</p>');
    agent.ready();
    expect(posted).toEqual([{ channel: findChannel, token, type: 'ready' }]);
  });

  it('highlights every match and reports the count for the generation', () => {
    const { send, posted, highlights } = setup('<p>Apple, apple and ＡＰＰＬＥ</p>');
    send({ type: 'find', generation: 4, values: ['apple'] });
    expect(highlights.all).toEqual(['Apple', 'apple', 'ＡＰＰＬＥ']);
    expect(highlights.current).toBeNull();
    expect(highlights.style).toEqual(colors);
    expect(posted).toEqual([{ channel: findChannel, token, type: 'found', generation: 4, count: 3, truncated: false }]);
  });

  it('shows only the allotted number of matches when asked', () => {
    const { send, highlights } = setup('<p>a a a a</p>');
    send({ type: 'find', generation: 1, values: ['a'] });
    send({ type: 'limit', generation: 1, count: 2 });
    expect(highlights.all).toEqual(['a', 'a']);
  });

  it('marks the current match and reports where it is', () => {
    const { send, posted, highlights, measured } = setup('<p>one two one</p>');
    send({ type: 'find', generation: 2, values: ['one'] });
    send({ type: 'current', generation: 2, index: 1 });
    expect(highlights.current).toBe('one');
    expect(measured).toEqual(['one']);
    expect(posted.at(-1)).toEqual({ channel: findChannel, token, type: 'current', generation: 2, index: 1, rect: { top: 10, bottom: 30, left: 5, right: 50 } });
    send({ type: 'current', generation: 2, index: null });
    expect(highlights.current).toBeNull();
    expect(posted.at(-1)).toMatchObject({ type: 'current', index: null, rect: null });
  });

  it('does not mark a match beyond the allotted number as current', () => {
    const { send, highlights, posted } = setup('<p>a a a</p>');
    send({ type: 'find', generation: 1, values: ['a'] });
    send({ type: 'limit', generation: 1, count: 1 });
    send({ type: 'current', generation: 1, index: 2 });
    expect(highlights.current).toBeNull();
    expect(posted.at(-1)).toMatchObject({ type: 'current', index: null });
  });

  it('ignores limits and current matches for an older generation', () => {
    const { send, highlights } = setup('<p>a a</p>');
    send({ type: 'find', generation: 5, values: ['a'] });
    send({ type: 'limit', generation: 4, count: 0 });
    send({ type: 'current', generation: 4, index: 0 });
    expect(highlights.all).toEqual(['a', 'a']);
    expect(highlights.current).toBeNull();
  });

  it('removes every highlight when cleared', () => {
    const { send, highlights } = setup('<p>a a</p>');
    send({ type: 'find', generation: 1, values: ['a'] });
    send({ type: 'current', generation: 1, index: 0 });
    send({ type: 'clear' });
    expect(highlights.all).toEqual([]);
    expect(highlights.current).toBeNull();
    expect(highlights.style).toBeNull();
  });

  it('reports no matches for an empty result and leaves the document unchanged', () => {
    const { send, posted, document, highlights } = setup('<p>Hello <i>world</i></p>');
    const before = document.documentElement.outerHTML;
    send({ type: 'find', generation: 1, values: ['world'] });
    send({ type: 'current', generation: 1, index: 0 });
    send({ type: 'find', generation: 2, values: ['absent'] });
    expect(posted.at(-1)).toMatchObject({ type: 'found', generation: 2, count: 0 });
    // 沒有任何標示時不留下樣式
    expect(highlights.style).toBeNull();
    expect(document.documentElement.outerHTML).toBe(before);
  });
});

describe('highlightStyle', () => {
  it('colors every match and the current match with the theme values and uses system colors under forced colors', () => {
    expect(highlightStyle(colors)).toBe(
      '::highlight(maildesk-find){background-color:#FFC857;color:#0D1626}' +
        '::highlight(maildesk-find-current){background-color:#8BB5FF;color:#0D1626}' +
        '@media (forced-colors:active){::highlight(maildesk-find){background-color:Mark;color:MarkText}' +
        '::highlight(maildesk-find-current){background-color:Highlight;color:HighlightText}}',
    );
  });
});

describe('install', () => {
  it('does nothing in the top-level document', () => {
    expect(install({ token, origin: 'https://reader.maildesk.invalid' })).toBe('top');
  });

  it.each([
    ['no configuration', undefined],
    ['a token that is not a session', { token: 'x', origin: 'https://reader.maildesk.invalid' }],
    ['no origin', { token, origin: '' }],
  ])('refuses %s', (_, config) => {
    expect(install(config)).toBe('invalid');
  });
});

describe('agent messages', () => {
  it.each([
    ['a find without values', { channel: findChannel, type: 'find', generation: 1, values: [] }],
    ['a find with an extra field', { channel: findChannel, type: 'find', generation: 1, values: ['a'], colors, token }],
    ['a find without colors', { channel: findChannel, type: 'find', generation: 1, values: ['a'] }],
    ['a find whose color could add a rule', { channel: findChannel, type: 'find', generation: 1, values: ['a'], colors: { ...colors, match: 'red}body{display:none' } }],
    ['a find whose color could end the style', { channel: findChannel, type: 'find', generation: 1, values: ['a'], colors: { ...colors, currentText: '</style>' } }],
    ['a limit over the match limit', { channel: findChannel, type: 'limit', generation: 1, count: 1000 }],
    ['a current match past the limit', { channel: findChannel, type: 'current', generation: 1, index: 999 }],
    ['another channel', { channel: 'other', type: 'clear' }],
    ['an unknown type', { channel: findChannel, type: 'eval' }],
  ])('the agent ignores %s', (_, message) => {
    expect(readPageToAgent(message)).toBeNull();
  });

  it.each([
    ['another token', { channel: findChannel, token: 'fedcba9876543210', type: 'ready' }],
    ['no token', { channel: findChannel, type: 'ready' }],
    ['a count over the limit', { channel: findChannel, token, type: 'found', generation: 1, count: 1000, truncated: true }],
    ['a rect with a missing side', { channel: findChannel, token, type: 'current', generation: 1, index: 0, rect: { top: 1, bottom: 2, left: 3 } }],
    ['a rect that is not finite', { channel: findChannel, token, type: 'current', generation: 1, index: 0, rect: { top: 1, bottom: Infinity, left: 3, right: 4 } }],
    ['an extra field', { channel: findChannel, token, type: 'ready', text: 'mail body' }],
  ])('the trusted page ignores %s', (_, message) => {
    expect(readAgentToPage(message, token)).toBeNull();
  });
});
