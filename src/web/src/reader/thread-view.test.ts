/// <reference types="vite/client" />
import { describe, expect, it } from 'vitest';
import { defaultFrameTokens, type FrameTokens } from './frame';
import { readHostMessage, readPageMessage, type HostMessage, type PageMessage, type ThreadItem } from './protocol';
import { stringKeys } from './string-keys';
import { FakeDocument, FakeElement, FakeEvent } from './testing/fake-dom';
import { fixture } from './testing/fixtures';
import { ThreadView, type FrameListener } from './thread-view';

const session = '0123456789abcdef';
const origin = 'https://reader.maildesk.example';
const markup = '<img src=x onerror="alert(1)">';

type ShowThread = Extract<HostMessage, { type: 'showThread' }>;

function read<T extends HostMessage['type']>(type: T, value: Record<string, unknown>): Extract<HostMessage, { type: T }> {
  const result = readHostMessage(value, session, (value.revision as number) - 1);
  if (!result.ok || result.value.type !== type) {
    throw new Error(`Fixture rejected as ${type}.`);
  }
  return result.value as Extract<HostMessage, { type: T }>;
}

function setup(frameListener?: FrameListener) {
  const document = new FakeDocument();
  const hiddenBar = document.createElement('div');
  const list = document.createElement('ul');
  document.body.append(hiddenBar, list);
  const posted: PageMessage[] = [];
  const tasks: { task: () => void; delay: number }[] = [];
  const observed = new Set<unknown>();
  let tokens: FrameTokens = defaultFrameTokens;
  const view = new ThreadView({
    document: document as unknown as Document,
    hiddenBar: hiddenBar as unknown as HTMLElement,
    list: list as unknown as HTMLElement,
    embedderOrigin: origin,
    post: (message) => {
      // 頁面送出的每一則訊息都必須符合主機端的規則
      const checked = readPageMessage({ ...message, session, revision: 0 }, session, 0);
      expect(checked.ok ? undefined : checked.reason).toBeUndefined();
      posted.push(message);
    },
    schedule: (task, delay) => {
      tasks.push({ task, delay });
    },
    readTokens: () => tokens,
    frameObserver: {
      observe: (target) => observed.add(target),
      unobserve: (target) => observed.delete(target),
    },
    ...(frameListener === undefined ? {} : { frameListener }),
  });
  view.setStrings(read('init', fixture('host.init')).strings);
  return {
    document,
    list,
    hiddenBar,
    view,
    posted,
    observed,
    tasks,
    setTokens: (next: FrameTokens) => {
      tokens = next;
    },
    /** 執行排定的工作（包含工作中再排定的），直到沒有剩下的。 */
    runTasks: () => {
      for (let next = tasks.shift(); next !== undefined; next = tasks.shift()) {
        next.task();
      }
    },
  };
}

function showFixture(view: ThreadView, edit?: (message: Record<string, unknown>) => void): ShowThread {
  const message = fixture('host.showThread');
  edit?.(message);
  const show = read('showThread', message);
  view.show(show);
  return show;
}

function cardElement(list: FakeElement, messageId: string): FakeElement {
  const card = list.children.find((child) => child.dataset.messageId === messageId);
  if (card === undefined) {
    throw new Error(`No card for message ${messageId}.`);
  }
  return card;
}

function byFocusKey(root: FakeElement, key: string): FakeElement {
  const element = root.descendants().find((child) => child.dataset.focusKey === key);
  if (element === undefined) {
    throw new Error(`No element with focus key ${key}.`);
  }
  return element;
}

function frames(root: FakeElement): FakeElement[] {
  return root.descendants().filter((element) => element.tagName === 'IFRAME');
}

function frameOf(list: FakeElement, messageId: string): FakeElement | undefined {
  return frames(cardElement(list, messageId))[0];
}

function rovingButtons(list: FakeElement): FakeElement[] {
  return list.children.map((child) => child.children[0]?.children[0] ?? child.children[0]).filter((button): button is FakeElement => button?.tagName === 'BUTTON');
}

describe('ThreadView text', () => {
  it('renders every host text as text nodes, never as markup', () => {
    const { list, hiddenBar, view, runTasks } = setup();
    showFixture(view, (message) => {
      message.hidden = { text: markup };
      const items = message.items as Record<string, unknown>[];
      const card = items[2] as Record<string, unknown>;
      Object.assign(card, { sender: markup, senderAddress: markup, recipients: markup, time: markup, fullTime: markup, avatar: { text: '<b>', color: 'identity-1' } });
      card.details = [{ label: markup, value: markup }];
      card.notices = [{ kind: 'suspicious', text: markup, details: [markup], actions: [{ id: 'a', label: markup }] }];
      card.attachments = [{ id: '9', name: `${markup}.pdf`, size: markup, state: 'notDownloaded', progress: null, icon: 'pdf' }];
      Object.assign(items[0] as Record<string, unknown>, { sender: markup, snippet: markup });
      (items[1] as Record<string, unknown>).label = markup;
    });
    runTasks();

    const everything = [...list.descendants(), ...hiddenBar.descendants()];
    expect(everything.filter((element) => ['IMG', 'B', 'SCRIPT'].includes(element.tagName))).toEqual([]);
    expect(everything.some((element) => element.hasAttribute('onerror'))).toBe(false);
    const card = cardElement(list, '1003');
    expect(card.textContent).toContain(markup);
    expect(card.textContent).toContain('<b>');
    expect(cardElement(list, '1001').textContent).toContain(markup);
    expect(hiddenBar.textContent).toContain(markup);
    expect(list.textContent).toContain(markup);
  });

  it('takes every fixed text from the host string table', () => {
    const { list, hiddenBar, view, runTasks } = setup();
    showFixture(view);
    runTasks();
    const strings = read('init', fixture('host.init')).strings;
    const card = cardElement(list, '1003');
    expect(list.getAttribute('aria-label')).toBe(strings.cardList);
    expect(hiddenBar.textContent).toContain(strings.showHidden);
    expect(byFocusKey(card, 'quote').getAttribute('aria-label')).toBe(strings.quotedText);
    expect(byFocusKey(card, 'save-all').textContent).toBe(strings.saveAllAttachments);
    expect(byFocusKey(card, 'attachment:3:cancel').getAttribute('aria-label')).toBe(strings.cancelDownload);
    expect(byFocusKey(card, 'attachment:2:save').getAttribute('aria-label')).toBe(strings.saveAttachment);
    expect(byFocusKey(card, 'attachment:2:preview').getAttribute('aria-label')).toBe(strings.previewAttachment);
    expect(byFocusKey(card, 'attachment:3:preview').getAttribute('aria-label')).toBe(strings.previewAttachment);
    expect(card.textContent).toContain(strings.downloadFailed);
    expect(card.textContent).toContain(strings.noticeWarning);
    expect(frameOf(list, '1003')?.title).toBe(strings.messageContent);
    expect(cardElement(list, '1008').textContent).toContain(strings.draft);
    expect(cardElement(list, '1006').textContent).not.toContain(strings.draft);
    expect(byFocusKey(card, 'action:reply').getAttribute('aria-label')).toBe(strings.reply);
    expect(byFocusKey(cardElement(list, '1008'), 'action:continueDraft').textContent).toBe(strings.continueDraft);
    expect(cardElement(list, '1001').textContent).not.toContain(strings.hasAttachments);
  });

  it('updates labels in place when the strings change, without rebuilding frames', () => {
    const { list, view, runTasks } = setup();
    showFixture(view);
    runTasks();
    const frame = frameOf(list, '1003');
    const assignments = frame?.srcdocAssignments.length;
    const english = Object.fromEntries(stringKeys.map((key) => [key, `en:${key}`])) as Record<(typeof stringKeys)[number], string>;
    view.setStrings(english);
    runTasks();
    expect(frameOf(list, '1003')).toBe(frame);
    expect(frame?.srcdocAssignments.length).toBe(assignments);
    expect(frame?.title).toBe('en:messageContent');
    expect(byFocusKey(cardElement(list, '1003'), 'quote').getAttribute('aria-label')).toBe('en:quotedText');
    expect(list.getAttribute('aria-label')).toBe('en:cardList');
  });
});

describe('ThreadView frames', () => {
  it('creates frames only for expanded cards with content, after inserting them and laying out the page', () => {
    const { list, view, runTasks, observed } = setup();
    showFixture(view);
    expect(frames(list)).toEqual([]);
    runTasks();

    expect(frames(list).map((frame) => frame.dataset.messageId)).toEqual(['1003', '1006']);
    expect(frameOf(list, '1001')).toBeUndefined();
    for (const frame of frames(list)) {
      expect(frame.connectedWith?.attributes.get('sandbox')).toBe('');
      expect(frame.connectedWith?.attributes.get('referrerpolicy')).toBe('no-referrer');
      const [assignment] = frame.srcdocAssignments;
      expect(assignment?.connected).toBe(true);
      expect(assignment?.layoutCount).toBeGreaterThan(frame.connectedWith?.layoutCount ?? Number.POSITIVE_INFINITY);
      expect(assignment?.value.startsWith(`<!doctype html><html><head><meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data:;`)).toBe(true);
      expect(observed.has(frame)).toBe(true);
    }
  });

  it('builds frames a few at a time and only while few frames are loading', () => {
    const { list, view, tasks } = setup();
    const card = (fixture('host.showThread').items as Record<string, unknown>[])[5] as Record<string, unknown>;
    view.show(read('showThread', { ...fixture('host.showThread'), items: Array.from({ length: 10 }, (_, i) => ({ ...card, messageId: `m${String(i)}`, collapsible: true })) }));
    const runImmediate = (): void => {
      for (let index = tasks.findIndex((task) => task.delay === 0); index >= 0; index = tasks.findIndex((task) => task.delay === 0)) {
        tasks.splice(index, 1)[0]?.task();
      }
    };
    runImmediate();
    expect(frames(list)).toHaveLength(4);
    // 四個框架都在載入中：沒有排定下一批，只有載入逾時的保險
    expect(tasks.map((task) => task.delay)).toEqual([5000, 5000, 5000, 5000]);

    frames(list)[0]?.dispatchEvent(new FakeEvent('load'));
    frames(list)[1]?.dispatchEvent(new FakeEvent('load'));
    runImmediate();
    expect(frames(list)).toHaveLength(6);
    expect(frames(list).filter((frame) => frame.dataset.frameState === 'loaded')).toHaveLength(2);

    // 遲遲沒有載入完成的框架在逾時後釋出名額
    for (const task of tasks.splice(0)) {
      task.task();
    }
    runImmediate();
    expect(frames(list)).toHaveLength(10);
  });

  it('marks a frame as loaded only after the load of its own document', () => {
    const { list, view, runTasks } = setup();
    showFixture(view);
    runTasks();
    const frame = frameOf(list, '1003');
    expect(frame?.dataset.frameState).toBe('loading');
    frame?.dispatchEvent(new FakeEvent('load'));
    expect(frame?.dataset.frameState).toBe('loaded');
  });

  it('keeps an unchanged frame when the same thread is shown again and rebuilds it when its content changes', () => {
    const { list, view, runTasks } = setup();
    showFixture(view);
    runTasks();
    const frame = frameOf(list, '1003');
    showFixture(view, (message) => {
      message.revision = 3;
    });
    runTasks();
    expect(frameOf(list, '1003')).toBe(frame);
    expect(frame?.srcdocAssignments).toHaveLength(1);

    const original = (read('showThread', fixture('host.showThread')).items[2] as Extract<ThreadItem, { kind: 'card' }>).body;
    if (original?.kind !== 'frame') {
      throw new Error('The fixture card has no frame.');
    }
    expect(view.update('1003', { body: { ...original, frameContent: '<p>新的內容</p>' } })).toBe(true);
    runTasks();
    expect(frameOf(list, '1003')).toBe(frame);
    expect(frame?.srcdocAssignments).toHaveLength(2);
    expect(frame?.srcdoc).toContain('<p>新的內容</p>');
  });

  it('lists the frames in display order and tells the listener when each frame gets a document or is removed', () => {
    const events: string[] = [];
    const idOf = (frame: HTMLIFrameElement): string => frame.dataset.messageId ?? '';
    const { view, runTasks } = setup({
      frameAssigned: (frame) => events.push(`assigned ${idOf(frame)}`),
      frameRemoved: (frame) => events.push(`removed ${idOf(frame)}`),
    });
    showFixture(view);
    runTasks();
    expect(view.messageFrames().map((item) => item.messageId)).toEqual(['1003', '1006']);
    expect(view.messageFrames().every((item) => idOf(item.frame) === item.messageId)).toBe(true);
    expect(events).toEqual(['assigned 1003', 'assigned 1006']);
    view.update('1003', { expanded: false });
    runTasks();
    expect(view.messageFrames().map((item) => item.messageId)).toEqual(['1006']);
    expect(events.at(-1)).toBe('removed 1003');
  });

  it('removes the frame when a card collapses and builds it again when the card expands', () => {
    const { list, view, runTasks } = setup();
    showFixture(view);
    runTasks();
    view.update('1003', { expanded: false });
    runTasks();
    expect(frameOf(list, '1003')).toBeUndefined();
    view.update('1003', { expanded: true });
    runTasks();
    expect(frameOf(list, '1003')?.srcdoc).toContain('附上本週的會議紀錄');
  });

  it('switches the trailing quote inside the page by rebuilding only that frame document and tells the host the new state', () => {
    const { list, view, runTasks, posted } = setup();
    showFixture(view);
    runTasks();
    const card = cardElement(list, '1003');
    const frame = frameOf(list, '1003');
    const toggle = byFocusKey(card, 'quote');
    expect(frame?.srcdoc).toContain('.md-quote{display:none!important}');
    expect(toggle.getAttribute('aria-expanded')).toBe('false');

    toggle.click();
    expect(frameOf(list, '1003')).toBe(frame);
    expect(frame?.srcdoc).not.toContain('.md-quote{display:none');
    expect(frame?.srcdoc.startsWith('<!doctype html><html><head><meta http-equiv="Content-Security-Policy"')).toBe(true);
    expect(byFocusKey(card, 'quote').getAttribute('aria-expanded')).toBe('true');

    byFocusKey(card, 'quote').click();
    expect(frame?.srcdoc).toContain('.md-quote{display:none!important}');
    expect(frame?.srcdoc.startsWith('<!doctype html><html><head><meta http-equiv="Content-Security-Policy"')).toBe(true);

    // 主機要知道畫面上的引文是展開還是摺疊，列印時才能與畫面相同
    expect(posted).toEqual([
      { type: 'quoteToggled', messageId: '1003', expanded: true },
      { type: 'quoteToggled', messageId: '1003', expanded: false },
    ]);
    expect(frameOf(list, '1006')?.srcdocAssignments).toHaveLength(1);
  });

  it('keeps the frame document when the host echoes the quote state the reader chose', () => {
    const { list, view, runTasks } = setup();
    const show = showFixture(view);
    runTasks();
    const shown = show.items.find((item) => item.kind === 'card' && item.messageId === '1003');
    if (shown?.kind !== 'card' || shown.body?.kind !== 'frame') {
      throw new Error('The fixture has no frame body for message 1003.');
    }
    const card = cardElement(list, '1003');
    byFocusKey(card, 'quote').click();
    const frame = frameOf(list, '1003');
    const assignments = frame?.srcdocAssignments.length;

    // 主機記下使用者的選擇後重送這張卡片：內文帶著同樣的引文狀態，頁面不重建框架
    view.update('1003', { body: { ...shown.body, quoteCollapsed: false } });
    runTasks();

    expect(frameOf(list, '1003')).toBe(frame);
    expect(frame?.srcdocAssignments).toHaveLength(assignments ?? -1);
    expect(frame?.srcdoc).not.toContain('.md-quote{display:none');
    expect(byFocusKey(cardElement(list, '1003'), 'quote').getAttribute('aria-expanded')).toBe('true');
  });

  it('rebuilds frames whose width changed once the width settles', () => {
    const { document, list, view, runTasks, tasks } = setup();
    showFixture(view);
    runTasks();
    const frame = frameOf(list, '1003');
    view.frameResized(frame as unknown as HTMLIFrameElement, document.width);
    expect(tasks).toHaveLength(0);
    document.width = 400;
    view.frameResized(frame as unknown as HTMLIFrameElement, 400);
    view.frameResized(frame as unknown as HTMLIFrameElement, 400);
    expect(tasks.map((task) => task.delay)).toEqual([200, 200]);
    runTasks();
    expect(frame?.srcdocAssignments).toHaveLength(2);
    expect(frameOf(list, '1006')?.srcdocAssignments).toHaveLength(2);
  });

  it('rebuilds frames with the new theme values when the tokens change', () => {
    const { list, view, runTasks, setTokens } = setup();
    showFixture(view);
    runTasks();
    setTokens({ ...defaultFrameTokens, theme: 'dark', text: '#F2F5F9', surface: '#1A1F27' });
    view.refreshTokens();
    runTasks();
    expect(frameOf(list, '1006')?.srcdoc).toContain('color-scheme:dark;background:#1A1F27;color:#F2F5F9');
    expect(frameOf(list, '1003')?.srcdoc).toContain('color-scheme:light;background:#ffffff');
  });

  it('draws the paper behind mail shown in its original colors', () => {
    const { list, view, runTasks } = setup();
    showFixture(view);
    runTasks();
    expect(frameOf(list, '1003')?.parentElement?.classList.contains('frame-paper')).toBe(true);
    expect(frameOf(list, '1006')?.parentElement?.classList.contains('frame-theme')).toBe(true);
  });
});

describe('ThreadView interaction', () => {
  it('asks the host to toggle a card and waits for the host to change it', () => {
    const { list, view, posted } = setup();
    showFixture(view);
    byFocusKey(cardElement(list, '1001'), 'toggle').click();
    byFocusKey(cardElement(list, '1003'), 'toggle').click();
    byFocusKey(cardElement(list, '1006'), 'toggle').click();
    expect(posted).toEqual([
      { type: 'toggleCard', messageId: '1001', expanded: true },
      { type: 'toggleCard', messageId: '1003', expanded: false },
    ]);
    expect(cardElement(list, '1001').classList.contains('expanded')).toBe(false);
    expect(byFocusKey(cardElement(list, '1006'), 'toggle').getAttribute('aria-disabled')).toBe('true');
  });

  it('reports notice, attachment, group, hidden and detail actions with the identifiers from the host', () => {
    const { list, hiddenBar, view, posted } = setup();
    showFixture(view);
    const card = cardElement(list, '1003');
    byFocusKey(card, 'notice:remoteContent:show-remote-always').click();
    byFocusKey(card, 'attachment:2:open').click();
    byFocusKey(card, 'attachment:2:save').click();
    byFocusKey(card, 'attachment:3:cancel').click();
    byFocusKey(card, 'attachment:2:preview').click();
    byFocusKey(card, 'save-all').click();
    byFocusKey(card, 'recipients').click();
    list.children[1]?.children[0]?.click();
    hiddenBar.children[1]?.click();
    expect(posted).toEqual([
      { type: 'noticeAction', messageId: '1003', kind: 'remoteContent', action: 'show-remote-always' },
      { type: 'attachmentAction', messageId: '1003', attachmentId: '2', action: 'open' },
      { type: 'attachmentAction', messageId: '1003', attachmentId: '2', action: 'save' },
      { type: 'attachmentAction', messageId: '1003', attachmentId: '3', action: 'cancel' },
      { type: 'attachmentAction', messageId: '1003', attachmentId: '2', action: 'preview' },
      { type: 'saveAllAttachments', messageId: '1003' },
      { type: 'detailsToggled', messageId: '1003', open: true },
      { type: 'expandGroup', threadId: '88', groupId: 'older-1' },
      { type: 'showHidden', threadId: '88' },
    ]);
  });

  it('shows the conversion notice as information and reports its actions to the host', () => {
    const { list, view, posted } = setup();
    showFixture(view);
    const update = read('updateCard', fixture('host.updateCard'));
    view.update(update.messageId, update.changes);
    const card = cardElement(list, '1004');
    const notice = card.descendants().find((child) => child.dataset.kind === 'converted');
    expect(notice?.classList.contains('notice-info')).toBe(true);
    byFocusKey(card, 'notice:converted:show-original').click();
    byFocusKey(card, 'notice:converted:read-plain').click();
    byFocusKey(card, 'notice:converted:copy-displayed').click();
    expect(posted).toEqual([
      { type: 'noticeAction', messageId: '1004', kind: 'converted', action: 'show-original' },
      { type: 'noticeAction', messageId: '1004', kind: 'converted', action: 'read-plain' },
      { type: 'noticeAction', messageId: '1004', kind: 'converted', action: 'copy-displayed' },
    ]);
  });

  it('shows the detailed header in the page and keeps it open when the same thread is shown again', () => {
    const { list, view } = setup();
    showFixture(view);
    const details = (): FakeElement | undefined => cardElement(list, '1003').descendants().find((element) => element.tagName === 'DL');
    expect(details()?.hidden).toBe(true);
    byFocusKey(cardElement(list, '1003'), 'recipients').click();
    expect(details()?.hidden).toBe(false);
    expect(byFocusKey(cardElement(list, '1003'), 'recipients').getAttribute('aria-expanded')).toBe('true');
    expect(details()?.textContent).toContain('team@example.net');
    showFixture(view, (message) => {
      message.revision = 3;
    });
    expect(details()?.hidden).toBe(false);
  });

  it('offers save all only when there are two or more attachments', () => {
    const { list, view } = setup();
    showFixture(view);
    expect(cardElement(list, '1004').descendants().some((element) => element.dataset.focusKey === 'save-all')).toBe(false);
    expect(cardElement(list, '1003').descendants().some((element) => element.dataset.focusKey === 'save-all')).toBe(true);
  });

  it('moves between cards with the arrow, Home and End keys and keeps a single tab stop', () => {
    const { document, list, view } = setup();
    showFixture(view);
    const buttons = rovingButtons(list);
    expect(buttons).toHaveLength(7);
    expect(buttons.map((button) => button.tabIndex)).toEqual([0, -1, -1, -1, -1, -1, -1]);

    const press = (key: string): boolean => (document.activeElement ?? document.body).dispatchEvent(new FakeEvent('keydown', { bubbles: true, key }));
    buttons[0]?.focus();
    expect(press('ArrowDown')).toBe(false);
    expect(document.activeElement).toBe(buttons[1]);
    press('End');
    expect(document.activeElement).toBe(buttons[6]);
    press('ArrowDown');
    expect(document.activeElement).toBe(buttons[6]);
    press('Home');
    expect(document.activeElement).toBe(buttons[0]);
    press('ArrowUp');
    expect(document.activeElement).toBe(buttons[0]);
    press('ArrowDown');
    press('ArrowDown');
    expect(buttons.map((button) => button.tabIndex)).toEqual([-1, -1, 0, -1, -1, -1, -1]);
    expect(press('a')).toBe(true);
  });

  it('gives focus to the card the host asks for and scrolls to a card on request', () => {
    const { document, list, view } = setup();
    showFixture(view);
    expect(view.focus('1004')).toBe(true);
    expect(document.activeElement).toBe(byFocusKey(cardElement(list, '1004'), 'toggle'));
    expect(view.scrollTo('1005')).toBe(true);
    expect(document.scrolledTo).toBe(cardElement(list, '1005'));
    expect(view.focus('9999')).toBe(false);
    expect(view.scrollTo('9999')).toBe(false);
  });

  it('keeps keyboard focus on the same control when the card is updated', () => {
    const { document, list, view } = setup();
    showFixture(view);
    byFocusKey(cardElement(list, '1003'), 'attachment:4:save').focus();
    view.update('1003', { attachments: [{ id: '4', name: '議程.docx', size: '36 KB', state: 'downloaded', progress: null, icon: 'document' }] });
    expect(document.activeElement).toBe(byFocusKey(cardElement(list, '1003'), 'attachment:4:save'));

    byFocusKey(cardElement(list, '1003'), 'toggle').focus();
    view.update('1003', { time: '下午 2:33' });
    expect(document.activeElement).toBe(byFocusKey(cardElement(list, '1003'), 'toggle'));
  });

  it('moves focus to the neighbouring card when the focused card is removed', () => {
    const { document, list, view } = setup();
    showFixture(view);
    view.focus('1004');
    expect(view.remove('1004')).toBe(true);
    expect(list.children.some((child) => child.dataset.messageId === '1004')).toBe(false);
    expect(document.activeElement).toBe(byFocusKey(cardElement(list, '1005'), 'toggle'));
    expect(view.remove('1004')).toBe(false);
  });

  it('keeps the hidden mail button and the group row in place when the same thread is shown again', () => {
    const { document, list, hiddenBar, view } = setup();
    showFixture(view);
    const button = hiddenBar.children[1];
    const group = list.children[1]?.children[0];
    button?.focus();
    showFixture(view, (message) => {
      message.revision = 3;
    });
    expect(hiddenBar.children[1]).toBe(button);
    expect(list.children[1]?.children[0]).toBe(group);
    expect(document.activeElement).toBe(button);
    showFixture(view, (message) => {
      message.revision = 4;
      message.hidden = { text: '已隱藏 2 封在垃圾桶或垃圾郵件中的郵件' };
    });
    expect(hiddenBar.textContent).toContain('已隱藏 2 封');
  });

  it('rejects updates for cards it does not show', () => {
    const { view } = setup();
    showFixture(view);
    expect(view.update('9999', { expanded: true })).toBe(false);
    expect(view.update('older-1', { expanded: true })).toBe(false);
  });

  it('adds, moves and removes cards in place when the same thread is shown again', () => {
    const { list, view, runTasks } = setup();
    showFixture(view);
    runTasks();
    const kept = cardElement(list, '1003');
    const frame = frameOf(list, '1003');
    showFixture(view, (message) => {
      message.revision = 3;
      const items = message.items as Record<string, unknown>[];
      const newCard = { ...(items[4] as Record<string, unknown>), messageId: '1007' };
      message.items = [items[0], items[2], newCard, items[5], items[3]];
      message.hidden = null;
    });
    runTasks();
    expect(list.children.map((child) => child.dataset.messageId ?? 'group')).toEqual(['1001', '1003', '1007', '1006', '1004']);
    expect(cardElement(list, '1003')).toBe(kept);
    expect(frameOf(list, '1003')).toBe(frame);
    // 移動過的卡片依正確的順序重建框架
    const moved = frameOf(list, '1006');
    const last = moved?.srcdocAssignments.at(-1);
    expect(last?.layoutCount).toBeGreaterThan(moved?.connectedWith?.layoutCount ?? Number.POSITIVE_INFINITY);
  });

  it('starts over when another thread is shown or the view is cleared', () => {
    const { list, hiddenBar, view, runTasks } = setup();
    showFixture(view);
    runTasks();
    view.focus('1003');
    byFocusKey(cardElement(list, '1003'), 'recipients').click();
    const old = cardElement(list, '1003');
    showFixture(view, (message) => {
      message.threadId = '89';
    });
    expect(cardElement(list, '1003')).not.toBe(old);
    expect(cardElement(list, '1003').descendants().find((element) => element.tagName === 'DL')?.hidden).toBe(true);
    view.clear();
    expect(list.children).toEqual([]);
    expect(hiddenBar.hidden).toBe(true);
  });
});

describe('ThreadView per-message actions and focus', () => {
  it('tells the host which card has the keyboard focus, once per card, and when focus leaves the cards', () => {
    const { list, hiddenBar, view, posted } = setup();
    showFixture(view);

    byFocusKey(cardElement(list, '1003'), 'toggle').focus();
    byFocusKey(cardElement(list, '1003'), 'recipients').focus();
    view.focus('1004');
    (list.children.find((child) => child.className === 'group')?.children[0] as FakeElement).focus();
    (hiddenBar.children.find((child) => child.tagName === 'BUTTON') as FakeElement).focus();

    expect(posted.filter((message) => message.type === 'cardFocused')).toEqual([
      { type: 'cardFocused', messageId: '1003' },
      { type: 'cardFocused', messageId: '1004' },
      { type: 'cardFocused', messageId: null },
    ]);
  });

  it('moves the focus to the next card when the focused card is removed, and reports it', () => {
    const { list, view, posted } = setup();
    showFixture(view);
    view.focus('1005');

    view.remove('1005');

    expect(posted.filter((message) => message.type === 'cardFocused').at(-1)).toEqual({ type: 'cardFocused', messageId: '1006' });
    expect(list.ownerDocument.activeElement).toBe(byFocusKey(cardElement(list, '1006'), 'toggle'));
  });

  it('shows reply, reply all, forward and more on expanded cards only, and sends the chosen action with the focus first', () => {
    const { list, view, posted } = setup();
    showFixture(view);
    const strings = read('init', fixture('host.init')).strings;

    const actions = cardElement(list, '1003').descendants().filter((element) => element.dataset.action !== undefined);
    expect(actions.map((element) => element.dataset.action)).toEqual(['reply', 'replyAll', 'forward', 'more']);
    expect(actions.map((element) => element.getAttribute('aria-label'))).toEqual([strings.reply, strings.replyAll, strings.forward, strings.moreActions]);
    expect(actions[3]?.getAttribute('aria-haspopup')).toBe('menu');
    expect(cardElement(list, '1001').descendants().filter((element) => element.dataset.action !== undefined)).toEqual([]);

    const forward = byFocusKey(cardElement(list, '1003'), 'action:forward');
    forward.focus();
    forward.click();

    expect(posted.slice(-2)).toEqual([
      { type: 'cardFocused', messageId: '1003' },
      { type: 'cardAction', messageId: '1003', action: 'forward' },
    ]);
  });

  it('keeps an unavailable action reachable and explains why, and still lets the host explain it when pressed', () => {
    const { list, view, posted } = setup();
    showFixture(view);

    const replyAll = byFocusKey(cardElement(list, '1004'), 'action:replyAll');

    expect(replyAll.getAttribute('aria-disabled')).toBe('true');
    expect(replyAll.title).toBe('這封郵件沒有其他收件者');
    expect(replyAll.getAttribute('aria-description')).toBe('這封郵件沒有其他收件者');
    expect(replyAll.hasAttribute('disabled')).toBe(false);
    replyAll.click();
    expect(posted.at(-1)).toEqual({ type: 'cardAction', messageId: '1004', action: 'replyAll' });
    expect(byFocusKey(cardElement(list, '1004'), 'action:reply').hasAttribute('aria-disabled')).toBe(false);
  });

  it('renders a draft as a draft card: recipients, snippet, conflict and its own actions, without any frame', () => {
    const { list, view, posted, runTasks } = setup();
    showFixture(view);
    runTasks();
    const draft = cardElement(list, '1008');

    expect(frameOf(list, '1008')).toBeUndefined();
    expect(draft.descendants().find((element) => element.className === 'draft-recipients')?.textContent).toBe('寄給 王小明');
    expect(draft.descendants().find((element) => element.className === 'draft-snippet')?.textContent).toBe('週五前會整理好意見。');
    expect(draft.descendants().find((element) => element.className === 'conflict-tag')?.textContent).toBe('衝突的版本（原本的草稿：Re: 本週會議紀錄）');
    expect(draft.descendants().filter((element) => element.dataset.action !== undefined).map((element) => element.dataset.action)).toEqual(['continueDraft', 'discardDraft']);
    expect(draft.descendants().some((element) => element.className.includes('skeleton'))).toBe(false);

    byFocusKey(draft, 'action:discardDraft').click();
    expect(posted.at(-1)).toEqual({ type: 'cardAction', messageId: '1008', action: 'discardDraft' });
  });

  it('shows a collapsed draft as one line with its draft and conflict tags', () => {
    const { list, view } = setup();
    showFixture(view, (message) => {
      const items = message.items as Record<string, unknown>[];
      Object.assign(items[6] as Record<string, unknown>, { expanded: false });
    });
    const draft = cardElement(list, '1008');

    expect(draft.descendants().filter((element) => element.dataset.action !== undefined)).toEqual([]);
    expect(byFocusKey(draft, 'toggle').textContent).toContain('衝突的版本');
    expect(byFocusKey(draft, 'toggle').textContent).toContain('週五前會整理好意見。');
  });

  it('offers unsubscribe as a text button and sends it to the host', () => {
    const { list, view, posted } = setup();
    showFixture(view);
    const strings = read('init', fixture('host.init')).strings;

    const unsubscribe = byFocusKey(cardElement(list, '1005'), 'action:unsubscribe');

    expect(unsubscribe.textContent).toBe(strings.unsubscribe);
    expect(unsubscribe.title).toBe(strings.unsubscribe);
    expect(unsubscribe.className).toContain('card-action-text');
    expect(unsubscribe.hasAttribute('aria-haspopup')).toBe(false);
    unsubscribe.click();
    expect(posted.at(-1)).toEqual({ type: 'cardAction', messageId: '1005', action: 'unsubscribe' });
  });

  it('shows the header warnings as lines when expanded and as one icon carrying their text when collapsed', () => {
    const { list, view } = setup();
    showFixture(view);
    const strings = read('init', fixture('host.init')).strings;
    const texts = ['回覆地址（team@example.net）與寄件者的網域不同', '含有文字與實際網址不符的連結'];

    const lines = cardElement(list, '1003').descendants().filter((element) => element.className === 'card-warning');
    expect(lines.map((element) => element.dataset.kind)).toEqual(['replyTo', 'deceptiveLinks']);
    expect(lines.map((element) => element.textContent)).toEqual(texts.map((text) => strings.noticeWarning + text));
    expect(cardElement(list, '1001').descendants().some((element) => element.className.includes('warning'))).toBe(false);

    view.update('1003', { expanded: false });

    const toggle = byFocusKey(cardElement(list, '1003'), 'toggle');
    expect(toggle.descendants().filter((element) => element.className === 'card-warning')).toEqual([]);
    const indicator = toggle.descendants().find((element) => element.className === 'warning-indicator');
    expect(indicator?.title).toBe(texts.join('\n'));
    expect(indicator?.textContent).toBe([strings.noticeWarning, ...texts].join(' '));
  });

  it('adds a warning in place when an update reports it', () => {
    const { list, view } = setup();
    showFixture(view);

    expect(view.update('1004', read('updateCard', fixture('host.updateCard')).changes)).toBe(true);

    const line = cardElement(list, '1004').descendants().find((element) => element.className === 'card-warning');
    expect(line?.dataset.kind).toBe('deceptiveLinks');
    expect(line?.textContent).toContain('含有文字與實際網址不符的連結');
  });

  it('updates the actions in place when their availability changes', () => {
    const { list, view } = setup();
    showFixture(view);
    const reply = byFocusKey(cardElement(list, '1003'), 'action:reply');
    reply.focus();

    view.update('1003', { actions: [{ id: 'reply', unavailableReason: '沒有帳號' }, { id: 'more', unavailableReason: null }] });

    const updated = byFocusKey(cardElement(list, '1003'), 'action:reply');
    expect(updated.getAttribute('aria-disabled')).toBe('true');
    expect(list.ownerDocument.activeElement).toBe(updated);
    expect(cardElement(list, '1003').descendants().filter((element) => element.dataset.action !== undefined).map((element) => element.dataset.action)).toEqual(['reply', 'more']);
  });
});

describe('ThreadView invites', () => {
  function inviteOf(card: FakeElement): FakeElement | undefined {
    return card.children.find((child) => child.classList.contains('invite'));
  }

  it('shows the invite between the notices and the body with its rows, notes, newer hint and current answer', () => {
    const { list, view } = setup();
    showFixture(view);
    const card = cardElement(list, '1005');
    const invite = inviteOf(card);
    expect(invite).toBeDefined();
    expect(card.children.indexOf(invite as FakeElement)).toBe(card.children.findIndex((child) => child.classList.contains('notices')) + 1);
    expect(invite?.getAttribute('role')).toBe('region');
    expect(invite?.getAttribute('aria-label')).toBe('會議邀請');
    expect(invite?.classList.contains('invite-update')).toBe(true);
    const text = invite?.textContent ?? '';
    for (const expected of ['邀請已更新', '產品週會', '時間', '2026年12月10日 週四 上午 9:00 – 上午 10:00', '原時區', '每週的星期四，共 10 次', '王主辦 <organizer@example.org>', '林雨晴、Bob（共 2 位）', '你的位址不在與會者名單中；回覆會以 me@example.com 寄出', '有較新的版本']) {
      expect(text).toContain(expected);
    }
    expect(byFocusKey(card, 'invite:accept').getAttribute('aria-pressed')).toBe('true');
    expect(byFocusKey(card, 'invite:decline').getAttribute('aria-pressed')).toBe('false');
    expect(byFocusKey(card, 'invite:openLocation').textContent).toBe('https://meet.example.com/weekly');
    expect(byFocusKey(card, 'invite:export').textContent).toBe('匯出為行事曆檔');
    expect(inviteOf(cardElement(list, '1003'))?.children).toEqual([]);
  });

  it('renders the invite text as text nodes and never turns the location into a page link', () => {
    const { list, view } = setup();
    showFixture(view, (message) => {
      const invite = ((message.items as Record<string, unknown>[])[4] as Record<string, unknown>).invite as Record<string, unknown>;
      Object.assign(invite, { title: markup, methodText: markup, notes: [markup], newer: { text: markup, actionLabel: markup } });
      (invite.rows as Record<string, unknown>[])[3] = { kind: 'location', label: markup, value: 'javascript:alert(1)', link: true };
    });
    const card = cardElement(list, '1005');
    const everything = card.descendants();
    expect(everything.filter((element) => ['IMG', 'A', 'SCRIPT'].includes(element.tagName))).toEqual([]);
    expect(everything.some((element) => element.hasAttribute('href') || element.hasAttribute('onerror'))).toBe(false);
    expect(card.textContent).toContain(markup);
  });

  it('reports the answers, export, location and newer actions to the host with only the action name', () => {
    const { list, view, posted } = setup();
    showFixture(view);
    const card = cardElement(list, '1005');
    for (const key of ['accept', 'tentative', 'decline', 'export', 'openLocation', 'showNewer']) {
      byFocusKey(card, `invite:${key}`).click();
    }
    expect(posted).toEqual(['accept', 'tentative', 'decline', 'export', 'openLocation', 'showNewer'].map((action) => ({ type: 'inviteAction', messageId: '1005', action })));
  });

  it('shows the calendar commands as named buttons that report only the action and wait while busy', () => {
    const { list, view, posted } = setup();
    showFixture(view, (message) => {
      const invite = ((message.items as Record<string, unknown>[])[4] as Record<string, unknown>).invite as Record<string, unknown>;
      invite.method = 'counter';
      invite.commands = [
        { id: 'acceptProposal', label: '接受提議' },
        { id: 'declineProposal', label: '拒絕提議' },
      ];
    });
    const card = cardElement(list, '1005');
    expect(inviteOf(card)?.classList.contains('invite-counter')).toBe(true);
    const accept = byFocusKey(card, 'invite:acceptProposal');
    expect(accept.tagName).toBe('BUTTON');
    expect(accept.textContent).toBe('接受提議');
    accept.click();
    byFocusKey(card, 'invite:declineProposal').click();
    expect(posted).toEqual(['acceptProposal', 'declineProposal'].map((action) => ({ type: 'inviteAction', messageId: '1005', action })));

    showFixture(view, (message) => {
      const invite = ((message.items as Record<string, unknown>[])[4] as Record<string, unknown>).invite as Record<string, unknown>;
      invite.busy = true;
      invite.commands = [{ id: 'removeFromCalendar', label: '從行事曆移除' }];
    });
    byFocusKey(cardElement(list, '1005'), 'invite:removeFromCalendar').click();
    expect(posted).toHaveLength(2);
  });

  it('keeps the answers reachable but does not send them while a reply is being sent', () => {
    const { list, view, posted } = setup();
    showFixture(view, (message) => {
      (((message.items as Record<string, unknown>[])[4] as Record<string, unknown>).invite as Record<string, unknown>).busy = true;
    });
    const card = cardElement(list, '1005');
    expect(byFocusKey(card, 'invite:accept').getAttribute('aria-disabled')).toBe('true');
    byFocusKey(card, 'invite:accept').click();
    byFocusKey(card, 'invite:export').click();
    expect(posted).toEqual([{ type: 'inviteAction', messageId: '1005', action: 'export' }]);
  });

  it('shows where the invite is in the calendar, its conflicts and the calendar to add it to', () => {
    const { list, view } = setup();
    showFixture(view);
    const card = cardElement(list, '1005');
    const text = inviteOf(card)?.textContent ?? '';
    for (const expected of ['已在「工作」中', '尚未同步', '行事曆中的副本較舊', '與 4 個事件的時間衝突，以下是前 3 個：', '設計審查', '面試', '上午 9:30 – 上午 10:30', '同時加入行事曆']) {
      expect(text).toContain(expected);
    }
    expect(byFocusKey(card, 'invite:showInCalendar').textContent).toBe('在行事曆中檢視');
    expect(byFocusKey(card, 'invite:conflict:0').textContent).toBe('設計審查');
    const check = byFocusKey(card, 'invite:add') as FakeElement & { checked: boolean };
    const select = byFocusKey(card, 'invite:calendar');
    expect(check.checked).toBe(true);
    expect(select.getAttribute('aria-label')).toBe('加入的行事曆');
    const options = select.children as (FakeElement & { selected: boolean })[];
    expect(options.map((option) => [option.textContent, option.selected])).toEqual([
      ['工作', false],
      ['家庭', true],
    ]);
    // 核取方塊與行事曆的選擇在回覆的按鈕旁邊
    const actions = inviteOf(card)?.children.find((child) => child.classList.contains('invite-actions'));
    expect(actions?.children.map((child) => child.className)).toEqual(['invite-answers', 'invite-add', 'button invite-command', 'button invite-export']);
  });

  it('reports the calendar view, a conflict and the calendar choice to the host without any calendar data', () => {
    const { list, view, posted } = setup();
    showFixture(view);
    const card = cardElement(list, '1005');
    byFocusKey(card, 'invite:showInCalendar').click();
    byFocusKey(card, 'invite:conflict:2').click();
    const check = byFocusKey(card, 'invite:add') as FakeElement & { checked: boolean };
    const select = byFocusKey(card, 'invite:calendar') as unknown as Omit<FakeElement, 'value'> & { value: string };
    select.value = '13';
    check.checked = false;
    check.dispatchEvent(new FakeEvent('change'));
    select.value = '12';
    select.dispatchEvent(new FakeEvent('change'));
    expect(posted).toEqual([
      { type: 'inviteAction', messageId: '1005', action: 'showInCalendar' },
      { type: 'inviteConflict', messageId: '1005', index: 2 },
      { type: 'inviteCalendar', messageId: '1005', add: false, calendarId: '13' },
      { type: 'inviteCalendar', messageId: '1005', add: false, calendarId: '12' },
    ]);
  });

  it('shows the invite as before when the host sends no calendar section', () => {
    const { list, view } = setup();
    showFixture(view, (message) => {
      (((message.items as Record<string, unknown>[])[4] as Record<string, unknown>).invite as Record<string, unknown>).calendar = null;
    });
    const card = cardElement(list, '1005');
    expect(card.descendants().filter((element) => ['invite-calendar', 'invite-conflicts', 'invite-add'].some((name) => element.classList.contains(name)))).toEqual([]);
    expect(card.descendants().some((element) => element.dataset.focusKey === 'invite:showInCalendar')).toBe(false);
  });

  it('removes the invite when the card collapses, and has no answers or go button when the host offers none', () => {
    const { list, view } = setup();
    showFixture(view, (message) => {
      const invite = ((message.items as Record<string, unknown>[])[4] as Record<string, unknown>).invite as Record<string, unknown>;
      Object.assign(invite, { answers: [], newer: { text: '這個邀請之後已取消', actionLabel: null }, cancelled: true });
    });
    const card = cardElement(list, '1005');
    expect(card.descendants().some((element) => element.dataset.focusKey === 'invite:accept')).toBe(false);
    expect(card.descendants().some((element) => element.dataset.focusKey === 'invite:showNewer')).toBe(false);
    expect(card.descendants().some((element) => element.classList.contains('invite-cancelled'))).toBe(true);
    view.update('1005', { expanded: false });
    expect(inviteOf(card)?.children).toEqual([]);
  });
});

describe('reader page sources', () => {
  const sources = import.meta.glob<string>(['./*.ts', './find/*.ts', '!./*.test.ts', '!./find/*.test.ts'], { eager: true, query: '?raw', import: 'default' });

  it('never parse host text as HTML', () => {
    expect(Object.keys(sources).length).toBeGreaterThan(3);
    for (const [path, source] of Object.entries(sources)) {
      expect(source, path).not.toMatch(/innerHTML|outerHTML|insertAdjacentHTML|document\.write|createContextualFragment|DOMParser/);
    }
  });

  it('contain no interface text of their own: no CJK text outside comments, an empty title and an empty body', () => {
    const pages = import.meta.glob<string>(['./index.html', './reader.css'], { eager: true, query: '?raw', import: 'default' });
    const cjk = /[⺀-鿿가-힯豈-﫿︰-﹏＀-￯]/u;
    for (const [path, source] of Object.entries({ ...sources, ...pages })) {
      const code = source.replace(/<!--[\s\S]*?-->/g, '').replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|[^:'"])\/\/.*$/gm, '$1');
      expect(code, path).not.toMatch(cjk);
    }
    const html = pages['./index.html'] ?? '';
    expect(html).toContain('<title></title>');
    expect(html.replace(/<!--[\s\S]*?-->/g, '').replace(/<[^>]*>/g, '').trim()).toBe('');
    expect(html).not.toMatch(/<html[^>]*lang=/);
  });

  it('assign srcdoc in a single place, after the frame has been inserted and measured', () => {
    const assignments = Object.entries(sources).flatMap(([path, source]) => (source.match(/\.srcdoc\s*=/g) ?? []).map(() => path));
    expect(assignments).toEqual(['./thread-view.ts']);
  });
});
