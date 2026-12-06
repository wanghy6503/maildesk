// @vitest-environment jsdom
/// <reference types="vite/client" />
import { NodeSelection, TextSelection } from '@tiptap/pm/state';
import { Slice } from '@tiptap/pm/model';
import { beforeAll, describe, expect, it } from 'vitest';
import { createEditorApp, type EditorApp } from './app';
import type { JsonNode } from './model';

const session = '0123456789abcdef';
const strings = {
  quoteExpand: '顯示引文',
  quoteCollapse: '隱藏引文',
  quoteRemove: '移除引文',
  quoteMakeEditable: '編輯引文',
  quoteUnavailable: '無法取得原始內容',
  variablePlaceholder: '範本欄位 {name}',
  imageAlt: '圖片：{alt}',
};
const init = (format: 'html' | 'plain' = 'html') => ({
  type: 'init',
  session,
  format,
  spellcheck: true,
  language: 'zh-Hant-TW',
  strings,
  tokens: { '--md-surface-content': '#1A1F27', '--md-text-primary': '#F2F5F9' },
});

type Message = Record<string, unknown>;

const text = (value: string, marks?: JsonNode['marks']): JsonNode => (marks === undefined ? { type: 'text', text: value } : { type: 'text', text: value, marks });
const p = (...content: JsonNode[]): JsonNode =>
  content.length === 0 ? { type: 'paragraph', attrs: { align: 'left', indent: 0 } } : { type: 'paragraph', attrs: { align: 'left', indent: 0 }, content };
const doc = (...content: JsonNode[]): JsonNode => ({ type: 'doc', content });
const signature = (id: string, value: string): JsonNode => ({ type: 'signature', attrs: { id, html: `<div>${value}</div>`, text: value } });
const quote = (kind: 'reply' | 'forward', collapsed: boolean): JsonNode => ({
  type: 'quote',
  attrs: {
    sourceMessageId: 'm-1',
    kind,
    attribution: kind === 'reply' ? '林大華 寫道：' : '',
    html: '<p>原信<img src="cid:logo@example.com" alt="標誌"></p>',
    text: '原信',
    collapsed,
  },
});
const forwardHeader: JsonNode = { type: 'forwardHeader', attrs: { title: '---------- 轉寄的郵件 ----------', rows: [{ label: '寄件者', value: 'lin@example.com' }] } };
const variable = (name: string): JsonNode => ({ type: 'templateVariable', attrs: { name } });

const settle = (milliseconds = 60): Promise<void> => new Promise((resolve) => setTimeout(resolve, milliseconds));

beforeAll(() => {
  // jsdom 沒有排版：捲動與座標的 API 以空值代替
  const empty = (): DOMRect => ({ x: 0, y: 0, width: 0, height: 0, top: 0, left: 0, right: 0, bottom: 0, toJSON: () => ({}) });
  Range.prototype.getBoundingClientRect = empty;
  Range.prototype.getClientRects = () => ({ length: 0, item: () => null, [Symbol.iterator]: [][Symbol.iterator] });
  Element.prototype.scrollIntoView = () => undefined;
  document.elementFromPoint = () => null;
});

class Harness {
  readonly sent: Message[] = [];
  readonly element: HTMLElement;
  readonly app: EditorApp;
  private requests = 0;

  constructor(locationSession?: string) {
    document.body.replaceChildren();
    this.element = document.createElement('div');
    document.body.append(this.element);
    this.app = createEditorApp({
      element: this.element,
      channel: { postMessage: (message) => this.sent.push(structuredClone(message) as Message) },
      locationSession,
      origin: 'https://editor.maildesk.example',
    });
  }

  get editor() {
    const editor = this.app.editor;
    if (editor === undefined) {
      throw new Error('The editor has not been created.');
    }
    return editor;
  }

  of(type: string): Message[] {
    return this.sent.filter((message) => message.type === type);
  }

  last(type: string): Message | undefined {
    return this.of(type).at(-1);
  }

  get revision(): number {
    return (this.last('changed')?.revision as number | undefined) ?? 0;
  }

  send(message: unknown): void {
    this.app.handleHostMessage(message);
  }

  start(format: 'html' | 'plain' = 'html'): this {
    this.send(init(format));
    return this;
  }

  setDocument(value: JsonNode): void {
    this.send({ type: 'setDocument', session, revision: this.revision + 1, doc: value });
  }

  command(command: string, args?: unknown): void {
    this.send(args === undefined ? { type: 'runCommand', session, revision: this.revision, command } : { type: 'runCommand', session, revision: this.revision, command, args });
  }

  content(): Message {
    const requestId = `r-${String(++this.requests)}`;
    this.send({ type: 'requestContent', session, revision: this.revision, requestId });
    const reply = this.sent.find((message) => message.type === 'content' && message.requestId === requestId);
    if (reply === undefined) {
      throw new Error(`No content for ${requestId}: ${JSON.stringify(this.sent.slice(-3))}`);
    }
    return reply;
  }

  doc(): JsonNode {
    return this.content().doc as JsonNode;
  }

  /** 讀出選取的範圍與文字；編輯器拒絕時傳回 undefined。 */
  selection(): Message | undefined {
    const requestId = `s-${String(++this.requests)}`;
    this.send({ type: 'requestSelection', session, revision: this.revision, requestId });
    return this.sent.find((message) => message.type === 'selectedText' && message.requestId === requestId);
  }

  rejections(): string[] {
    return this.of('rejected').map((message) => String(message.reason));
  }

  /** 模擬使用者的編輯：不經過主機訊息的交易。 */
  type(value: string): void {
    const { view } = this.editor;
    view.dispatch(view.state.tr.insertText(value));
  }

  compositionStart(): void {
    this.editor.view.dom.dispatchEvent(new CompositionEvent('compositionstart', { bubbles: true, data: '' }));
  }

  compositionEnd(data: string): void {
    this.editor.view.dom.dispatchEvent(new CompositionEvent('compositionend', { bubbles: true, data }));
  }

  key(key: string, shiftKey = false): void {
    this.editor.view.dom.dispatchEvent(new KeyboardEvent('keydown', { key, shiftKey, bubbles: true, cancelable: true }));
  }

  paste(html: string, plain: string): void {
    const event = { clipboardData: { getData: (type: string) => (type === 'text/html' ? html : type === 'text/plain' ? plain : ''), files: [] } } as unknown as ClipboardEvent;
    this.editor.view.someProp('handlePaste', (handler) => handler(this.editor.view, event, Slice.empty));
  }
}

describe('handshake and envelope', () => {
  it('announces readiness and accepts nothing but init before init', async () => {
    const page = new Harness();
    expect(page.sent).toEqual([{ type: 'ready' }]);
    page.send({ type: 'requestContent', session, revision: 0, requestId: 'r1' });
    expect(page.sent.at(-1)).toEqual({ type: 'rejected', reason: 'not-initialized', rejectedType: 'requestContent' });
    page.start();
    expect(page.app.editor).toBeDefined();
    expect(page.rejections()).toEqual(['not-initialized']);
    await settle();
    // 建立編輯器不是文件的變更：修訂維持 0，直到主機設定第一份文件
    expect(page.of('changed')).toEqual([]);
    expect(page.content().revision).toBe(0);
  });

  it('uses the session from the page address before init and requires init to match it', () => {
    const page = new Harness(session);
    expect(page.sent).toEqual([{ type: 'ready', session }]);
    page.send({ ...init(), session: 'fedcba9876543210' });
    expect(page.sent.at(-1)).toEqual({ type: 'rejected', reason: 'wrong-session', rejectedType: 'init', session });
    page.start();
    expect(page.app.editor).toBeDefined();
  });

  it('applies the appearance tokens, language and spell checking from init', () => {
    const page = new Harness().start();
    expect(document.documentElement.style.getPropertyValue('--md-surface-content')).toBe('#1A1F27');
    expect(document.documentElement.dataset.theme).toBe('dark');
    expect(document.documentElement.lang).toBe('zh-Hant-TW');
    expect(page.editor.view.dom.getAttribute('spellcheck')).toBe('true');
    page.send({ ...init(), tokens: { '--md-surface-content': '#FFFFFF' }, spellcheck: false });
    expect(document.documentElement.style.getPropertyValue('--md-text-primary')).toBe('');
    expect(document.documentElement.dataset.theme).toBe('light');
    expect(page.editor.view.dom.getAttribute('spellcheck')).toBe('false');
  });

  it('stamps every message with the session after init', () => {
    const page = new Harness().start();
    page.setDocument(doc(p(text('x'))));
    page.content();
    expect(page.sent.slice(1).every((message) => message.session === session)).toBe(true);
  });
});

describe('revisions and change reports', () => {
  it('takes the revision of a document set by the host and reads the document back unchanged', () => {
    const page = new Harness().start();
    const value = doc(p(text('你好，'), text('粗體', [{ type: 'bold' }])), signature('7', '王小明'), forwardHeader, quote('forward', false));
    page.send({ type: 'setDocument', session, revision: 5, doc: value });
    expect(page.last('changed')).toEqual({ type: 'changed', revision: 5, origin: 'host', session });
    const content = page.content();
    expect(content.revision).toBe(5);
    expect(content.doc).toEqual(value);
  });

  it('reports a user edit with the next revision and rejects host messages based on the older revision', async () => {
    const page = new Harness().start();
    page.setDocument(doc(p(text('開頭'))));
    const before = page.revision;
    page.type('x');
    await settle();
    expect(page.last('changed')).toEqual({ type: 'changed', revision: before + 1, origin: 'user', session });
    page.send({ type: 'runCommand', session, revision: before, command: 'toggleBold' });
    expect(page.last('rejected')).toMatchObject({ reason: 'stale-revision', rejectedType: 'runCommand' });
  });

  it('counts a change made by a host command as a host change', () => {
    const page = new Harness().start();
    page.setDocument(doc(p(text('文字'))));
    page.editor.commands.selectAll();
    page.command('toggleBold');
    expect(page.last('changed')).toMatchObject({ revision: 2, origin: 'host' });
    expect(page.doc()).toEqual(doc(p(text('文字', [{ type: 'bold' }]))));
  });

  it('rejects a command that cannot be carried out without changing the document', () => {
    const page = new Harness().start();
    page.setDocument(doc(p(text('沒有引文'))));
    const changes = page.of('changed').length;
    page.command('expandQuote');
    page.command('removeSignature');
    page.command('nextVariable');
    page.command('undo');
    expect(page.rejections()).toEqual(['invalid-payload', 'invalid-payload', 'invalid-payload', 'invalid-payload']);
    expect(page.of('changed')).toHaveLength(changes);
  });
});

describe('composition', () => {
  it('reports nothing while composing, refuses to change or read the document, and reports once afterwards', async () => {
    const page = new Harness().start();
    page.setDocument(doc(p(text('前'))));
    const changes = page.of('changed').length;
    const revision = page.revision;
    page.editor.commands.setTextSelection(2);

    page.compositionStart();
    expect(page.editor.view.composing).toBe(true);
    page.type('ㄓ');
    page.type('ㄨ');
    await settle();
    expect(page.of('changed')).toHaveLength(changes);

    page.send({ type: 'requestContent', session, revision, requestId: 'during' });
    page.send({ type: 'runCommand', session, revision, command: 'toggleBold' });
    page.send({ type: 'setDocument', session, revision: revision + 1, doc: doc(p(text('覆寫'))) });
    page.send({ type: 'importHtml', session, revision: revision + 1, html: '<p>覆寫</p>' });
    expect(page.of('rejected').map((message) => [message.reason, message.rejectedType])).toEqual([
      ['composing', 'requestContent'],
      ['composing', 'runCommand'],
      ['composing', 'setDocument'],
      ['composing', 'importHtml'],
    ]);
    // 不碰文件的訊息照常接受
    page.send({ type: 'setQuoteDisplay', session, sourceMessageId: 'm-1', html: '<p>x</p>' });
    expect(page.of('rejected')).toHaveLength(4);
    expect(page.of('content')).toHaveLength(0);

    page.compositionEnd('中');
    await settle();
    expect(page.of('changed')).toHaveLength(changes + 1);
    expect(page.last('changed')).toMatchObject({ revision: revision + 1, origin: 'user' });
    // 測試直接以交易模擬組字期間的 DOM 變更，所以內容是模擬插入的文字
    expect((page.content().doc as JsonNode).content?.[0]?.content).toEqual([text('前ㄓㄨ')]);
  });

  it('reports once when a host message arrives right after the composition ends', async () => {
    const page = new Harness().start();
    page.setDocument(doc(p(text('前'))));
    const changes = page.of('changed').length;
    const revision = page.revision;
    page.compositionStart();
    page.type('中');
    page.compositionEnd('中');
    page.send({ type: 'requestContent', session, revision, requestId: 'right-after' });
    await settle();
    expect(page.of('changed')).toHaveLength(changes + 1);
    expect(page.last('rejected')).toMatchObject({ reason: 'stale-revision', rejectedType: 'requestContent' });
  });

  it('reports once after a cancelled composition even when nothing changed', async () => {
    const page = new Harness().start();
    const original = doc(p(text('原文')));
    page.setDocument(original);
    const changes = page.of('changed').length;
    page.compositionStart();
    page.compositionEnd('');
    await settle();
    expect(page.of('changed')).toHaveLength(changes + 1);
    expect(page.doc()).toEqual(original);
  });

  it('sends no selection state while composing', async () => {
    const page = new Harness().start();
    page.setDocument(doc(p(text('前'))));
    await settle(150);
    const selections = page.of('selection').length;
    page.compositionStart();
    page.type('ㄓ');
    await settle(150);
    expect(page.of('selection')).toHaveLength(selections);
    page.compositionEnd('中');
    await settle(150);
    expect(page.of('selection').length).toBeGreaterThan(selections);
  });
});

describe('selection state', () => {
  it('reports the marks, color, size, alignment, blocks and history of the selection', async () => {
    const page = new Harness().start();
    page.setDocument(
      doc({
        type: 'bulletList',
        content: [{ type: 'listItem', content: [{ type: 'paragraph', attrs: { align: 'center', indent: 0 }, content: [text('x', [{ type: 'link', attrs: { href: 'https://example.com' } }, { type: 'bold' }, { type: 'textColor', attrs: { color: 'c3' } }, { type: 'fontSize', attrs: { size: 'large' } }])] }] }],
      }),
    );
    const { view } = page.editor;
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 3, 4)));
    await settle(150);
    expect(page.last('selection')).toEqual({
      type: 'selection',
      session,
      focused: false,
      marks: ['bold', 'link', 'textColor', 'fontSize'],
      color: 'c3',
      size: 'large',
      align: 'center',
      blocks: ['paragraph', 'listItem', 'bulletList'],
      link: 'https://example.com',
      canUndo: false,
      canRedo: false,
      inVariable: false,
    });
  });

  it('sends at most one selection state per 100 milliseconds', async () => {
    const page = new Harness().start();
    page.setDocument(doc(p(text('abcdef'))));
    await settle(150);
    const before = page.of('selection').length;
    const { view } = page.editor;
    for (let position = 1; position <= 6; position++) {
      view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, position)));
    }
    await settle(20);
    expect(page.of('selection').length - before).toBeLessThanOrEqual(1);
    await settle(150);
    expect(page.of('selection').length - before).toBeLessThanOrEqual(2);
  });
});

describe('typed nodes', () => {
  it('inserts a signature before the forward header with an empty paragraph, replaces it by type and removes it', () => {
    const page = new Harness().start();
    const body = p(text('-- '), { type: 'hardBreak' }, text('王小明'));
    page.setDocument(doc(body, forwardHeader, quote('forward', false)));
    page.command('setSignature', { id: '7', html: '<div>王小明</div>', text: '王小明' });
    expect(page.doc()).toEqual(doc(body, p(), signature('7', '王小明'), forwardHeader, quote('forward', false)));
    page.command('setSignature', { id: '', html: '<div>臨時</div>', text: '臨時' });
    expect(page.doc()).toEqual(doc(body, p(), signature('', '臨時'), forwardHeader, quote('forward', false)));
    page.command('removeSignature');
    expect(page.doc()).toEqual(doc(body, p(), forwardHeader, quote('forward', false)));
    page.command('setSignature', { id: '7', html: '<div>王小明</div>', text: '王小明' });
    expect(page.doc()).toEqual(doc(body, p(), signature('7', '王小明'), forwardHeader, quote('forward', false)));
  });

  it('appends a signature at the end when there is no quote', () => {
    const page = new Harness().start();
    page.setDocument(doc(p(text('內文'))));
    page.command('setSignature', { id: '3', html: '<div>簽名</div>', text: '簽名' });
    expect(page.doc()).toEqual(doc(p(text('內文')), p(), signature('3', '簽名')));
  });

  it('expands and collapses the quote without counting it as a user edit or adding it to the history', async () => {
    const page = new Harness().start();
    page.setDocument(doc(p(), quote('reply', true)));
    const dom = page.element.querySelector('.md-quote');
    expect(dom?.querySelectorAll('button')).toHaveLength(1);
    (dom?.querySelector('button') as HTMLButtonElement).click();
    await settle();
    expect(page.last('changed')).toMatchObject({ revision: 2, origin: 'host' });
    expect(page.doc()).toEqual(doc(p(), quote('reply', false)));
    expect(page.element.querySelectorAll('.md-quote button')).toHaveLength(3);
    page.command('undo');
    expect(page.last('rejected')).toMatchObject({ reason: 'invalid-payload', rejectedType: 'runCommand' });
    page.command('collapseQuote');
    expect(page.doc()).toEqual(doc(p(), quote('reply', true)));
  });

  it('shows the quote text until the host provides the display HTML, then shows it in a sandboxed frame', () => {
    const page = new Harness().start();
    page.setDocument(doc(p(), quote('reply', false)));
    expect(page.element.querySelector('.md-quote-text')?.textContent).toBe('原信');
    expect(page.element.querySelector('iframe')).toBeNull();
    page.send({ type: 'setQuoteDisplay', session, sourceMessageId: 'm-1', html: '<p>原信<img src="data:image/png;base64,AAAA"></p>' });
    const frame = page.element.querySelector('iframe');
    expect(frame?.getAttribute('sandbox')).toBe('');
    expect(frame?.getAttribute('srcdoc')).toContain(`<meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data:">`);
    expect(frame?.getAttribute('srcdoc')).toContain('allow-origins=https://editor.maildesk.example');
    // 顯示用的 HTML 不改變文件與序列化
    expect(String(page.content().html)).toContain('<img src="cid:logo@example.com" alt="標誌">');
  });

  it('asks the host to confirm before making the quote editable, and keeps inline images when it does', () => {
    const page = new Harness().start();
    page.setDocument(doc(p(text('回覆')), quote('reply', false)));
    (page.element.querySelector('.md-quote-make-editable') as HTMLButtonElement).click();
    expect(page.last('requestConfirm')).toEqual({ type: 'requestConfirm', action: 'makeQuoteEditable', session });
    page.command('makeQuoteEditable');
    expect(page.doc()).toEqual(
      doc(
        p(text('回覆')),
        p(text('林大華 寫道：')),
        { type: 'blockquote', content: [p(text('原信')), { type: 'image', attrs: { cid: 'logo@example.com', alt: '標誌', width: null, height: null } }] },
      ),
    );
    expect(String(page.content().html)).toContain('<img src="cid:logo@example.com" alt="標誌">');
  });

  it('removes the quote together with the forward header from the button', async () => {
    const page = new Harness().start();
    page.setDocument(doc(p(text('轉寄')), forwardHeader, quote('forward', false)));
    (page.element.querySelector('.md-quote-remove') as HTMLButtonElement).click();
    await settle();
    expect(page.last('changed')).toMatchObject({ origin: 'user' });
    expect(page.doc()).toEqual(doc(p(text('轉寄'))));
  });

  it('keeps a quote with inline images through the serializer and lets image sources change only the display', () => {
    const page = new Harness().start();
    const image: JsonNode = { type: 'image', attrs: { cid: 'pasted@example.com', alt: '截圖', width: 200, height: null } };
    page.setDocument(doc(p(text('見圖')), image, quote('reply', true)));
    const before = page.content();
    expect(page.element.querySelector('.md-image-placeholder')?.textContent).toBe('圖片：截圖');
    page.send({ type: 'setImageSources', session, sources: { 'pasted@example.com': 'https://compose-images.maildesk.invalid/d1/pasted' } });
    const img = page.element.querySelector('.md-image img');
    expect(img?.getAttribute('src')).toBe('https://compose-images.maildesk.invalid/d1/pasted');
    expect(img?.getAttribute('width')).toBe('200');
    const after = page.content();
    expect(after.html).toBe(before.html);
    expect(after.doc).toEqual(before.doc);
    expect(String(after.html)).toContain('cid:logo@example.com');
    expect(String(after.html)).toContain('<img src="cid:pasted@example.com" alt="截圖" width="200">');
  });

  it('renders the signature HTML only through the allow list', () => {
    const page = new Harness().start();
    page.setDocument(
      doc(p(), { type: 'signature', attrs: { id: '1', html: '<div style="color:#c62828">王<script>window.hacked = 1</script><img src="https://remote.example.com/x.png" onerror="alert(1)"></div>', text: '王' } }),
    );
    const rendered = page.element.querySelector('.md-signature');
    expect(rendered?.innerHTML).toBe('<p><span class="md-color-c1">王</span></p>');
  });

  it('does not delete the typed node below with Backspace at the start of the document', async () => {
    const page = new Harness().start();
    const value = doc(p(), signature('7', '王小明'));
    page.setDocument(value);
    page.key('Backspace');
    await settle();
    expect(page.of('changed')).toHaveLength(1);
    expect(page.doc()).toEqual(value);
  });
});

describe('commands', () => {
  it('applies a template in place of everything except the typed nodes and selects the first variable', async () => {
    const page = new Harness().start();
    page.setDocument(doc(p(text('舊內容')), p(text('更多')), signature('7', '簽名'), forwardHeader, quote('forward', false)));
    page.command('applyTemplate', { content: [{ type: 'paragraph', content: [text('您好，'), variable('收件者名稱')] }, { type: 'paragraph', content: [variable('日期')] }] });
    const content = page.content();
    expect(content.doc).toEqual(doc(p(text('您好，'), variable('收件者名稱')), p(variable('日期')), signature('7', '簽名'), forwardHeader, quote('forward', false)));
    expect(content.unfilledVariables).toBe(2);
    await settle(150);
    expect(page.last('selection')).toMatchObject({ inVariable: true });
    page.command('nextVariable');
    const selection = page.editor.state.selection;
    expect(selection instanceof NodeSelection && selection.node.attrs.name).toBe('日期');
  });

  it('moves between template variables with Tab, indents in lists and otherwise gives the focus back', async () => {
    const page = new Harness().start();
    page.setDocument(doc(p(variable('甲'), text(' '), variable('乙'))));
    page.command('nextVariable');
    page.key('Tab');
    const selection = page.editor.state.selection;
    expect(selection instanceof NodeSelection && selection.node.attrs.name).toBe('乙');
    page.key('Tab');
    expect(page.last('focusLeave')).toEqual({ type: 'focusLeave', direction: 'next', session });

    page.setDocument(doc({ type: 'bulletList', content: [{ type: 'listItem', content: [p(text('一'))] }, { type: 'listItem', content: [p(text('二'))] }] }));
    const leaves = page.of('focusLeave').length;
    const { view } = page.editor;
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 9)));
    page.key('Tab');
    await settle();
    expect(page.of('focusLeave')).toHaveLength(leaves);
    expect(page.doc()).toEqual(
      doc({ type: 'bulletList', content: [{ type: 'listItem', content: [p(text('一')), { type: 'bulletList', content: [{ type: 'listItem', content: [p(text('二'))] }] }] }] }),
    );

    page.setDocument(doc(p(text('一般段落'))));
    page.key('Tab', true);
    expect(page.last('focusLeave')).toEqual({ type: 'focusLeave', direction: 'previous', session });
  });

  it('sets colors, sizes, alignment, indentation and links, and clears formatting', () => {
    const page = new Harness().start();
    page.setDocument(doc(p(text('文字'))));
    page.editor.commands.selectAll();
    page.command('setColor', { color: 'c5' });
    page.command('setFontSize', { size: 'huge' });
    page.command('setAlign', { align: 'right' });
    page.command('indent');
    page.command('indent');
    page.command('setLink', { href: 'https://example.com/a' });
    expect(page.doc()).toEqual(
      doc({
        type: 'paragraph',
        attrs: { align: 'right', indent: 2 },
        content: [text('文字', [{ type: 'link', attrs: { href: 'https://example.com/a' } }, { type: 'textColor', attrs: { color: 'c5' } }, { type: 'fontSize', attrs: { size: 'huge' } }])],
      }),
    );
    page.command('clearFormatting');
    expect(page.doc()).toEqual(doc(p(text('文字'))));
    page.command('outdent');
    expect(page.last('rejected')).toMatchObject({ reason: 'invalid-payload' });
  });

  it('inserts the address as linked text when nothing is selected', () => {
    const page = new Harness().start();
    page.setDocument(doc(p(text('見 '))));
    page.editor.commands.setTextSelection(4);
    page.command('setLink', { href: 'https://example.com' });
    expect(page.doc()).toEqual(doc(p(text('見 '), text('https://example.com', [{ type: 'link', attrs: { href: 'https://example.com' } }]))));
  });

  it('converts to plain text with the signature and quote as text, and back to HTML line by line', () => {
    const page = new Harness().start();
    page.setDocument(doc(p(text('內文', [{ type: 'bold' }])), signature('7', '王小明'), quote('reply', true)));
    page.command('convertToPlain');
    expect(page.last('changed')).toMatchObject({ origin: 'host' });
    const plain = doc(
      { type: 'paragraph', content: [text('內文')] },
      { type: 'paragraph', content: [text('-- ')] },
      { type: 'paragraph', content: [text('王小明')] },
      { type: 'paragraph', content: [text('林大華 寫道：')] },
      { type: 'paragraph', content: [text('> 原信')] },
    );
    expect(page.doc()).toEqual(plain);
    page.command('toggleBold');
    expect(page.last('rejected')).toMatchObject({ reason: 'invalid-payload' });
    page.command('convertToHtml');
    expect(page.doc()).toEqual(doc(p(text('內文')), p(text('-- ')), p(text('王小明')), p(text('林大華 寫道：')), p(text('> 原信'))));
  });

  it('keeps the document read-only for the user while locked but still answers the host', () => {
    const page = new Harness().start();
    page.setDocument(doc(p(text('x'))));
    page.send({ type: 'setLocked', session, locked: true });
    expect(page.editor.isEditable).toBe(false);
    expect(page.content().text).toBe('x');
    page.send({ type: 'setLocked', session, locked: false });
    expect(page.editor.isEditable).toBe(true);
  });
});

describe('writing assistant ranges', () => {
  it('reads the selected text and range, or the body before the first typed node when nothing usable is selected', () => {
    const page = new Harness().start();
    page.setDocument(doc(p(text('第一段')), p(), p(text('第二段'), { type: 'hardBreak' }, text('換行')), signature('7', '王小明'), quote('reply', true)));
    page.editor.commands.setTextSelection({ from: 2, to: 4 });
    expect(page.selection()).toEqual({ type: 'selectedText', requestId: 's-1', revision: page.revision, from: 2, to: 4, text: '一段', whole: false, session });
    page.editor.commands.setTextSelection(3);
    expect(page.selection()).toMatchObject({ from: 0, to: 15, text: '第一段\n\n第二段\n換行', whole: true });
    // 全選連同簽名與引文時不能整段取代，同樣改用整份內文
    page.editor.commands.selectAll();
    expect(page.selection()).toMatchObject({ from: 0, to: 15, whole: true });
    expect(page.rejections()).toEqual([]);
  });

  it('replaces the remembered range after edits outside it, once, as one step that undo restores', async () => {
    const page = new Harness().start();
    page.setDocument(doc(p(text('前文')), p(text('要改寫的句子')), p(text('後文'))));
    page.editor.commands.setTextSelection({ from: 5, to: 11 });
    const selected = page.selection();
    expect(selected).toMatchObject({ text: '要改寫的句子', whole: false });
    page.editor.commands.setTextSelection(1);
    page.type('新');
    page.editor.commands.setTextSelection(page.editor.state.doc.content.size - 1);
    page.type('！');
    await settle();

    page.command('replaceRange', { range: selected?.requestId, expected: '要改寫的句子', text: '改好的句子' });
    expect(page.rejections()).toEqual([]);
    expect(page.last('changed')).toMatchObject({ origin: 'host' });
    expect(page.doc()).toEqual(doc(p(text('新前文')), p(text('改好的句子')), p(text('後文！'))));

    page.command('replaceRange', { range: selected?.requestId, expected: '改好的句子', text: '再一次' });
    expect(page.rejections()).toEqual(['invalid-payload']);
    page.command('undo');
    expect(page.doc()).toEqual(doc(p(text('新前文')), p(text('要改寫的句子')), p(text('後文！'))));
  });

  it('refuses to replace when the text inside the range changed, the document was replaced or the text differs', async () => {
    const page = new Harness().start();
    page.setDocument(doc(p(text('原本的內容'))));
    page.editor.commands.setTextSelection({ from: 1, to: 6 });
    const edited = page.selection();
    page.editor.commands.setTextSelection(3);
    page.type('改');
    await settle();
    page.command('replaceRange', { range: edited?.requestId, expected: '原本的內容', text: '建議' });

    page.editor.commands.selectAll();
    const beforeReset = page.selection();
    page.setDocument(doc(p(text('原本改的內容'))));
    page.command('replaceRange', { range: beforeReset?.requestId, expected: '原本改的內容', text: '建議' });

    page.editor.commands.selectAll();
    const current = page.selection();
    page.command('replaceRange', { range: current?.requestId, expected: '別的文字', text: '建議' });
    page.command('replaceRange', { range: 'never-read', expected: '', text: '建議' });

    expect(page.rejections()).toEqual(['invalid-payload', 'invalid-payload', 'invalid-payload', 'invalid-payload']);
    expect(page.doc()).toEqual(doc(p(text('原本改的內容'))));
  });

  it('replaces the whole body before the signature and quote and keeps an empty paragraph before the signature', () => {
    const page = new Harness().start();
    page.setDocument(doc(p(), signature('7', '王小明'), quote('reply', true)));
    const body = page.selection();
    expect(body).toMatchObject({ from: 0, to: 2, text: '', whole: true });
    page.command('replaceRange', { range: body?.requestId, expected: '', text: '您好：\n\n謝謝。' });
    expect(page.doc()).toEqual(doc(p(text('您好：')), p(), p(text('謝謝。')), p(), signature('7', '王小明'), quote('reply', true)));
  });

  it('inserts text at the end of the selection without replacing it', () => {
    const page = new Harness().start();
    page.setDocument(doc(p(text('甲乙'))));
    page.editor.commands.setTextSelection({ from: 1, to: 2 });
    page.command('insertText', { text: '丙' });
    expect(page.doc()).toEqual(doc(p(text('甲丙乙'))));
    page.command('insertText', { text: '第一行\n第二行' });
    expect(page.doc()).toEqual(doc(p(text('甲丙第一行')), p(text('第二行乙'))));
    page.command('undo');
    expect(page.doc()).toEqual(doc(p(text('甲丙乙'))));
  });

  it('reads and replaces in the plain format too', () => {
    const page = new Harness().start('plain');
    page.setDocument({ type: 'doc', content: [{ type: 'paragraph', content: [text('純文字')] }] });
    const body = page.selection();
    expect(body).toMatchObject({ text: '純文字', whole: true });
    page.command('replaceRange', { range: body?.requestId, expected: '純文字', text: '改寫\n兩行' });
    expect(page.doc()).toEqual({ type: 'doc', content: [{ type: 'paragraph', content: [text('改寫')] }, { type: 'paragraph', content: [text('兩行')] }] });
  });

  it('reports the composition state without any text and refuses to read or replace the selection while composing', async () => {
    const page = new Harness().start();
    page.setDocument(doc(p(text('前'))));
    page.editor.commands.setTextSelection({ from: 1, to: 2 });
    const range = page.selection();
    page.editor.commands.setTextSelection(2);
    const revision = page.revision;

    page.compositionStart();
    expect(page.last('composition')).toEqual({ type: 'composition', composing: true, session });
    page.send({ type: 'requestSelection', session, revision, requestId: 'during' });
    page.send({ type: 'runCommand', session, revision, command: 'replaceRange', args: { range: range?.requestId, expected: '前', text: '後' } });
    expect(page.of('rejected').map((message) => [message.reason, message.rejectedType])).toEqual([
      ['composing', 'requestSelection'],
      ['composing', 'runCommand'],
    ]);
    expect(page.of('selectedText')).toHaveLength(1);

    page.type('中');
    page.compositionEnd('中');
    await settle();
    expect(page.of('composition')).toEqual([
      { type: 'composition', composing: true, session },
      { type: 'composition', composing: false, session },
    ]);
    const lastChanged = page.sent.lastIndexOf(page.last('changed') as Message);
    const ended = page.sent.findIndex((message) => message.type === 'composition' && message.composing === false);
    expect(ended).toBeGreaterThan(lastChanged);
    // 組字發生在範圍之後，範圍沒有被改動，所以組字結束後可以取代
    page.command('replaceRange', { range: range?.requestId, expected: '前', text: '後' });
    expect(page.doc()).toEqual(doc(p(text('後中'))));
  });
});

describe('import and paste', () => {
  it('imports HTML with the paste rules, without typed nodes, and always reports the result', () => {
    const page = new Harness().start();
    page.send({
      type: 'importHtml',
      session,
      revision: 3,
      html: '<div>草稿</div><div class="maildesk-signature">簽名</div><table><tr><td><table><tr><td>a</td><td>b</td></tr></table></td><td>c</td></tr></table><img src="https://remote.example.com/x.png">',
    });
    expect(page.last('changed')).toMatchObject({ revision: 3, origin: 'host' });
    expect(page.last('importReport')).toEqual({ type: 'importReport', flattenedTables: 1, droppedImages: 1, droppedElements: 0, session });
    expect(JSON.stringify(page.doc())).not.toContain('"signature"');
    page.send({ type: 'importHtml', session, revision: 4, html: '<p>乾淨</p>' });
    expect(page.last('importReport')).toEqual({ type: 'importReport', flattenedTables: 0, droppedImages: 0, droppedElements: 0, session });
  });

  it('pastes HTML through the pipeline, hands embedded images to the host and reports what was dropped', async () => {
    const page = new Harness().start();
    page.setDocument(doc(p()));
    page.paste('<p>貼上<b>粗體</b></p><img src="https://remote.example.com/x.png"><img src="data:image/gif;base64,R0lGODlhAQABAAAAACw=">', '貼上粗體');
    await settle();
    expect(page.doc()).toEqual(doc(p(text('貼上'), text('粗體', [{ type: 'bold' }]))));
    expect(page.last('pasteReport')).toEqual({ type: 'pasteReport', flattenedTables: 0, droppedImages: 1, droppedElements: 0, session });
    expect(page.last('imagePasted')).toEqual({ type: 'imagePasted', name: 'image.gif', mimeType: 'image/gif', data: 'R0lGODlhAQABAAAAACw=', session });
    expect(page.last('changed')).toMatchObject({ origin: 'user' });
  });

  it('sends no paste report when nothing was lost', () => {
    const page = new Harness().start();
    page.setDocument(doc(p()));
    page.paste('<p>乾淨</p>', '乾淨');
    expect(page.of('pasteReport')).toHaveLength(0);
  });

  it('gives the focus back with Tab in the plain format', () => {
    const page = new Harness().start('plain');
    page.key('Tab');
    expect(page.last('focusLeave')).toEqual({ type: 'focusLeave', direction: 'next', session });
  });

  it('pastes only text in the plain format', async () => {
    const page = new Harness().start('plain');
    page.setDocument({ type: 'doc', content: [{ type: 'paragraph' }] });
    page.paste('<p><b>粗體</b></p>', '第一行\r\n第二行');
    await settle();
    expect(page.doc()).toEqual({ type: 'doc', content: [{ type: 'paragraph', content: [text('第一行')] }, { type: 'paragraph', content: [text('第二行')] }] });
  });
});

describe('editor page sources', () => {
  const sources = import.meta.glob<string>(['./*.ts', '!./*.test.ts'], { eager: true, query: '?raw', import: 'default' });
  const pages = import.meta.glob<string>(['./index.html', './editor.css'], { eager: true, query: '?raw', import: 'default' });

  it('never insert strings as HTML into the editor page', () => {
    expect(Object.keys(sources).length).toBeGreaterThan(5);
    for (const [path, source] of Object.entries(sources)) {
      expect(source, path).not.toMatch(/innerHTML|outerHTML|insertAdjacentHTML|document\.write|createContextualFragment|eval\(|new Function/);
    }
  });

  it('contain no interface text of their own and no inline styles', () => {
    const range = (from: number, to: number): string => `${String.fromCodePoint(from)}-${String.fromCodePoint(to)}`;
    const cjk = new RegExp(`[${range(0x2e80, 0x9fff)}${range(0xac00, 0xd7af)}${range(0xf900, 0xfaff)}${range(0xfe30, 0xfe4f)}${range(0xff00, 0xffef)}]`, 'u');
    for (const [path, source] of Object.entries({ ...sources, ...pages })) {
      const code = source.replace(/<!--[\s\S]*?-->/g, '').replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|[^:'"])\/\/.*$/gm, '$1');
      expect(code, path).not.toMatch(cjk);
    }
    const html = pages['./index.html'] ?? '';
    expect(html).toContain('<title></title>');
    expect(html).not.toMatch(/style=/);
    expect(html).toContain("style-src 'self';");
    expect(html).toContain("connect-src 'none'");
  });
});
