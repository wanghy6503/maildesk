import { describe, expect, it } from 'vitest';
import { readPageMessage, type PageMessage } from '../protocol';
import { findChannel, readPageToAgent, type FindColors, type MatchRect, type PageToAgent } from './agent-protocol';
import { FindCoordinator, readyPatience, type MessageFrame } from './coordinator';

const token = '0123456789abcdef';
const rect: MatchRect = { top: 100, bottom: 120, left: 10, right: 60 };
const colors: FindColors = { match: '#A86400', matchText: '#FFFFFF', current: '#2257D6', currentText: '#FFFFFF' };

type FindResult = Extract<PageMessage, { type: 'findResult' }>;

function setup(messageIds: readonly string[]) {
  let frames: MessageFrame[] = messageIds.map((messageId) => ({ messageId, frame: { contentWindow: { messageId } } as unknown as HTMLIFrameElement }));
  const toFrames: { messageId: string; message: PageToAgent }[] = [];
  const results: FindResult[] = [];
  const revealed: { messageId: string; rect: MatchRect }[] = [];
  const timers: { task: () => void; delay: number }[] = [];
  const idOf = (frame: HTMLIFrameElement): string => (frame.contentWindow as unknown as { messageId: string }).messageId;
  const find = new FindCoordinator(
    {
      frames: () => frames,
      postToFrame: (frame, message) => {
        // 送給代理的每一則訊息都必須通過代理的檢查
        expect(readPageToAgent(message)).not.toBeNull();
        toFrames.push({ messageId: idOf(frame), message });
      },
      post: (message) => {
        // 送給主機的每一則結果都必須符合主機端的規則
        const checked = readPageMessage({ ...message, session: token, revision: 0 }, token, 0);
        expect(checked.ok ? undefined : checked.reason).toBeUndefined();
        results.push(message as FindResult);
      },
      reveal: (frame, at) => revealed.push({ messageId: idOf(frame), rect: at }),
      schedule: (task, delay) => timers.push({ task, delay }),
      colors: () => colors,
    },
    token,
  );
  const frameOf = (messageId: string): MessageFrame => {
    const found = frames.find((item) => item.messageId === messageId);
    if (found === undefined) {
      throw new Error(`No frame for ${messageId}.`);
    }
    return found;
  };
  const fromAgent = (messageId: string, message: Record<string, unknown>): boolean =>
    find.receive(frameOf(messageId).frame.contentWindow, { channel: findChannel, token, ...message });
  const ready = (...ids: string[]) => {
    for (const id of ids) {
      fromAgent(id, { type: 'ready' });
    }
  };
  const found = (messageId: string, generation: number, count: number, truncated = false) =>
    fromAgent(messageId, { type: 'found', generation, count, truncated });
  /** 最後一則送給這封郵件的指定型別的訊息。 */
  const lastTo = (messageId: string, type: PageToAgent['type']) =>
    toFrames.filter((item) => item.messageId === messageId && item.message.type === type).at(-1)?.message;
  return {
    find,
    toFrames,
    results,
    revealed,
    frameOf,
    fromAgent,
    ready,
    found,
    lastTo,
    setFrames: (ids: readonly string[]) => {
      const old = frames;
      frames = ids.map((messageId) => old.find((item) => item.messageId === messageId) ?? { messageId, frame: { contentWindow: { messageId } } as unknown as HTMLIFrameElement });
    },
    last: () => results.at(-1),
    /** 等候還沒就緒的框架的時間到了。 */
    expirePatience: () => {
      for (const timer of timers.splice(0)) {
        expect(timer.delay).toBe(readyPatience);
        timer.task();
      }
    },
  };
}

describe('FindCoordinator', () => {
  it('sends the query to every ready frame and totals the matches in display order', () => {
    const t = setup(['m1', 'm2', 'm3']);
    t.ready('m1', 'm2', 'm3');
    t.find.find(1, ['report'], true);
    expect(t.toFrames.filter((item) => item.message.type === 'find').map((item) => item.messageId)).toEqual(['m1', 'm2', 'm3']);
    expect(t.lastTo('m1', 'find')).toEqual({ channel: findChannel, type: 'find', generation: 1, values: ['report'], colors });
    t.found('m1', 1, 2);
    t.found('m2', 1, 0);
    expect(t.results).toEqual([]);
    t.found('m3', 1, 3);
    expect(t.last()).toEqual({ type: 'findResult', generation: 1, total: 5, current: 1, limitReached: false });
    expect(t.lastTo('m1', 'current')).toEqual({ channel: findChannel, type: 'current', generation: 1, index: 0 });
  });

  it('reveals the first match once the frame reports where it is', () => {
    const t = setup(['m1']);
    t.ready('m1');
    t.find.find(1, ['x'], true);
    t.found('m1', 1, 1);
    t.fromAgent('m1', { type: 'current', generation: 1, index: 0, rect });
    expect(t.revealed).toEqual([{ messageId: 'm1', rect }]);
  });

  it('moves to the next and previous match across messages and wraps around', () => {
    const t = setup(['m1', 'm2']);
    t.ready('m1', 'm2');
    t.find.find(1, ['x'], true);
    t.found('m1', 1, 2);
    t.found('m2', 1, 1);
    expect(t.last()?.current).toBe(1);
    t.find.next();
    expect(t.last()?.current).toBe(2);
    expect(t.lastTo('m1', 'current')).toMatchObject({ index: 1 });
    t.find.next();
    expect(t.last()?.current).toBe(3);
    expect(t.lastTo('m1', 'current')).toMatchObject({ index: null });
    expect(t.lastTo('m2', 'current')).toMatchObject({ index: 0 });
    t.find.next();
    expect(t.last()?.current).toBe(1);
    t.find.previous();
    expect(t.last()).toMatchObject({ total: 3, current: 3 });
  });

  it('reveals the match each time the current match moves', () => {
    const t = setup(['m1', 'm2']);
    t.ready('m1', 'm2');
    t.find.find(1, ['x'], true);
    t.found('m1', 1, 1);
    t.found('m2', 1, 1);
    t.fromAgent('m1', { type: 'current', generation: 1, index: 0, rect });
    t.find.next();
    t.fromAgent('m2', { type: 'current', generation: 1, index: 0, rect });
    expect(t.revealed.map((item) => item.messageId)).toEqual(['m1', 'm2']);
  });

  it('only highlights matches without a current one for search results', () => {
    const t = setup(['m1']);
    t.ready('m1');
    t.find.find(1, ['x'], false);
    t.found('m1', 1, 4);
    expect(t.last()).toEqual({ type: 'findResult', generation: 1, total: 4, current: null, limitReached: false });
    expect(t.lastTo('m1', 'current')).toBeUndefined();
  });

  it('shares the 999 highlights between messages in display order and reports the limit', () => {
    const t = setup(['m1', 'm2', 'm3']);
    t.ready('m1', 'm2', 'm3');
    t.find.find(1, ['x'], true);
    t.found('m1', 1, 600);
    t.found('m2', 1, 600);
    t.found('m3', 1, 5);
    expect(t.lastTo('m1', 'limit')).toBeUndefined();
    expect(t.lastTo('m2', 'limit')).toMatchObject({ count: 399 });
    expect(t.lastTo('m3', 'limit')).toMatchObject({ count: 0 });
    expect(t.last()).toMatchObject({ total: 999, limitReached: true });
    t.find.previous();
    expect(t.last()?.current).toBe(999);
    expect(t.lastTo('m2', 'current')).toMatchObject({ index: 398 });
  });

  it('reports the limit when one message alone has more matches than it can show', () => {
    const t = setup(['m1']);
    t.ready('m1');
    t.find.find(1, ['x'], true);
    t.found('m1', 1, 999, true);
    expect(t.last()).toMatchObject({ total: 999, limitReached: true });
  });

  it('waits for a message whose agent is not ready yet before reporting or choosing the first match', () => {
    const t = setup(['m1', 'm2']);
    t.ready('m2');
    t.find.find(1, ['x'], true);
    t.found('m2', 1, 2);
    expect(t.results).toEqual([]);
    t.ready('m1');
    t.found('m1', 1, 1);
    expect(t.last()).toMatchObject({ total: 3, current: 1 });
    expect(t.lastTo('m1', 'current')).toMatchObject({ index: 0 });
  });

  it('reports what the ready messages found once it stops waiting for a message that never becomes ready', () => {
    const t = setup(['m1', 'm2']);
    t.ready('m1');
    t.find.find(1, ['x'], true);
    t.found('m1', 1, 1);
    expect(t.results).toEqual([]);
    t.expirePatience();
    expect(t.last()).toMatchObject({ total: 1, current: 1 });
  });

  it('sends the query to a frame whose agent becomes ready later and updates the total', () => {
    const t = setup(['m1', 'm2']);
    t.ready('m1');
    t.find.find(1, ['x'], true);
    t.found('m1', 1, 1);
    t.expirePatience();
    expect(t.last()).toMatchObject({ total: 1, current: 1 });
    t.ready('m2');
    expect(t.lastTo('m2', 'find')).toMatchObject({ generation: 1, values: ['x'] });
    t.found('m2', 1, 2);
    expect(t.last()).toMatchObject({ total: 3, current: 1 });
  });

  it('keeps the current match on the same message when an earlier message loads later', () => {
    const t = setup(['m1', 'm2']);
    t.ready('m2');
    t.find.find(1, ['x'], true);
    t.found('m2', 1, 1);
    t.expirePatience();
    expect(t.last()).toMatchObject({ total: 1, current: 1 });
    t.ready('m1');
    t.found('m1', 1, 2);
    expect(t.last()).toMatchObject({ total: 3, current: 3 });
  });

  it('keeps the counts while a frame reloads and restores the current match without scrolling', () => {
    const t = setup(['m1']);
    t.ready('m1');
    t.find.find(1, ['x'], true);
    t.found('m1', 1, 2);
    t.fromAgent('m1', { type: 'current', generation: 1, index: 0, rect });
    t.find.next();
    t.fromAgent('m1', { type: 'current', generation: 1, index: 1, rect });
    const revealed = t.revealed.length;
    t.find.frameAssigned(t.frameOf('m1').frame);
    t.ready('m1');
    t.found('m1', 1, 2);
    expect(t.last()).toMatchObject({ total: 2, current: 2 });
    expect(t.lastTo('m1', 'current')).toMatchObject({ index: 1 });
    t.fromAgent('m1', { type: 'current', generation: 1, index: 1, rect });
    expect(t.revealed).toHaveLength(revealed);
  });

  it('drops the matches of a removed frame', () => {
    const t = setup(['m1', 'm2']);
    t.ready('m1', 'm2');
    t.find.find(1, ['x'], true);
    t.found('m1', 1, 1);
    t.found('m2', 1, 2);
    const removed = t.frameOf('m1').frame;
    t.setFrames(['m2']);
    t.find.frameRemoved(removed);
    expect(t.last()).toMatchObject({ total: 2 });
  });

  it('picks another current match without scrolling when the message holding the current match goes away', () => {
    const t = setup(['m1', 'm2']);
    t.ready('m1', 'm2');
    t.find.find(1, ['x'], true);
    t.found('m1', 1, 1);
    t.found('m2', 1, 1);
    t.fromAgent('m1', { type: 'current', generation: 1, index: 0, rect });
    t.find.next();
    t.fromAgent('m2', { type: 'current', generation: 1, index: 0, rect });
    const revealed = t.revealed.length;
    const removed = t.frameOf('m2').frame;
    t.setFrames(['m1']);
    t.find.frameRemoved(removed);
    expect(t.last()).toMatchObject({ total: 1, current: 1 });
    t.fromAgent('m1', { type: 'current', generation: 1, index: 0, rect });
    expect(t.revealed).toHaveLength(revealed);
  });

  it('ignores results for an older query', () => {
    const t = setup(['m1']);
    t.ready('m1');
    t.find.find(1, ['x'], true);
    t.find.find(2, ['xy'], true);
    t.found('m1', 1, 5);
    expect(t.results).toEqual([]);
    t.found('m1', 2, 1);
    expect(t.last()).toMatchObject({ generation: 2, total: 1 });
  });

  it('reports no matches when nothing is found', () => {
    const t = setup(['m1']);
    t.ready('m1');
    t.find.find(3, ['absent'], true);
    t.found('m1', 3, 0);
    expect(t.last()).toEqual({ type: 'findResult', generation: 3, total: 0, current: null, limitReached: false });
    t.find.next();
    expect(t.last()).toMatchObject({ total: 0, current: null });
  });

  it('clears every ready frame and stops answering until the next query', () => {
    const t = setup(['m1', 'm2']);
    t.ready('m1', 'm2');
    t.find.find(1, ['x'], true);
    t.found('m1', 1, 1);
    t.found('m2', 1, 1);
    const reported = t.results.length;
    t.find.clear();
    expect(t.lastTo('m1', 'clear')).toEqual({ channel: findChannel, type: 'clear' });
    expect(t.lastTo('m2', 'clear')).toEqual({ channel: findChannel, type: 'clear' });
    t.found('m1', 1, 1);
    t.find.next();
    expect(t.results).toHaveLength(reported);
  });

  it('rejects messages that do not come from an agent in one of its frames', () => {
    const t = setup(['m1']);
    expect(t.find.receive({ messageId: 'elsewhere' }, { channel: findChannel, token, type: 'ready' })).toBe(false);
    expect(t.find.receive(null, { channel: findChannel, token, type: 'ready' })).toBe(false);
    expect(t.fromAgent('m1', { type: 'ready', token: 'fedcba9876543210' })).toBe(false);
    expect(t.find.receive(t.frameOf('m1').frame.contentWindow, 'hello')).toBe(false);
    expect(t.fromAgent('m1', { type: 'ready' })).toBe(true);
  });
});
