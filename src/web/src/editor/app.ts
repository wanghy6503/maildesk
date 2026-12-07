// 編輯器頁面的控制器：接收並驗證主機訊息、維持文件修訂、回報變更與選取狀態，
// 並處理貼上、拖放與組字。頁面只透過傳入的訊息通道與主機溝通。

import { Editor, type AnyExtension } from '@tiptap/core';
import { Node as ProseMirrorNode, type Slice } from '@tiptap/pm/model';
import { EditorState, NodeSelection, type Transaction } from '@tiptap/pm/state';
import type { EditorView } from '@tiptap/pm/view';
import type { JsonObject } from '../shared/envelope';
import { removeQuote, runCommand, setQuoteCollapsed, viewStateMeta } from './commands';
import { EditingKeys } from './keys';
import type { EditorFormat, JsonNode } from './model';
import { createNodeViews, type QuoteAction, type ViewContext } from './node-views';
import {
  htmlToBlocks,
  htmlToSlice,
  imageMimeTypes,
  linesToParagraphs,
  maxImageBytes,
  plainTextToSlice,
  type PasteReport,
  type PastedImage,
} from './paste';
import {
  documentMessageTypes,
  readHostMessage,
  type EditorMessage,
  type EditorRejectReason,
  type EditorStrings,
  type HostMessage,
  type SelectionState,
} from './protocol';
import { insertPlainText, RangeTracker, replaceTrackedRange, selectionSnapshot } from './ranges';
import { createHtmlExtensions, createPlainExtensions, htmlSchema } from './schema';
import { serialize, toPlainLines } from './serialize';

/** WebView2 的訊息通道（測試時以假的通道取代）。 */
export interface EditorChannel {
  postMessage(message: unknown): void;
  postMessageWithAdditionalObjects?(message: unknown, additionalObjects: readonly unknown[]): void;
}

export interface EditorAppOptions {
  /** 放置編輯器的容器；格式轉換時在同一個容器中重建編輯器。 */
  readonly element: HTMLElement;
  readonly channel: EditorChannel;
  /** 網址查詢字串中的工作階段（沒有時為 undefined，由第一則 init 決定）。 */
  readonly locationSession: string | undefined;
  /** 受信任頁面的來源（引文框架依它允許頁面決定框架高度）。 */
  readonly origin: string;
}

export interface EditorApp {
  handleHostMessage(data: unknown): void;
  /** 目前的 Tiptap 編輯器；init 之前為 undefined。 */
  readonly editor: Editor | undefined;
}

const selectionInterval = 100;
const compositionSettleDelay = 30;
const markNames = ['bold', 'italic', 'underline', 'strike', 'code', 'link', 'textColor', 'fontSize'] as const;

function hasCounts(report: PasteReport): boolean {
  return report.flattenedTables > 0 || report.droppedImages > 0 || report.droppedElements > 0;
}

function isDarkColor(value: string): boolean | undefined {
  const hex = /^#([0-9a-f]{6})$/i.exec(value.trim())?.[1];
  const rgb = /^rgba?\(\s*([0-9.]+)[\s,]+([0-9.]+)[\s,]+([0-9.]+)/i.exec(value.trim());
  let channels: number[] | undefined;
  if (hex !== undefined) {
    channels = [0, 2, 4].map((index) => parseInt(hex.slice(index, index + 2), 16));
  } else if (rgb !== null) {
    channels = [rgb[1], rgb[2], rgb[3]].map(Number);
  }
  if (channels === undefined) {
    return undefined;
  }
  const [red = 0, green = 0, blue = 0] = channels;
  return 0.2126 * red + 0.7152 * green + 0.0722 * blue < 128;
}

function readFileAsBase64(file: File): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => {
      const result = typeof reader.result === 'string' ? reader.result : '';
      resolve(result.slice(result.indexOf(',') + 1));
    };
    reader.onerror = () => {
      reject(reader.error ?? new Error('The file could not be read.'));
    };
    reader.readAsDataURL(file);
  });
}

export function createEditorApp(options: EditorAppOptions): EditorApp {
  const { element, channel, locationSession } = options;
  let session: string | undefined;
  let format: EditorFormat = 'html';
  let strings: EditorStrings | undefined;
  let spellcheck = false;
  let language = '';
  let appliedTokens: string[] = [];
  let editor: Editor | undefined;
  let revision = 0;
  let locked = false;

  let pendingDocument = false;
  let pendingUser = false;
  /** 組字已結束、但還沒送出組字之後的那一次 changed。 */
  let compositionEnded = false;
  /** 最後一次告訴主機的組字狀態。 */
  let composingReported = false;
  let handlingHost = false;
  let flushTimer: ReturnType<typeof setTimeout> | undefined;
  let selectionTimer: ReturnType<typeof setTimeout> | undefined;
  let lastSelectionAt = Number.NEGATIVE_INFINITY;
  let lastSelection = '';

  const imageSources = new Map<string, string>();
  const quoteDisplays = new Map<string, string>();
  const listeners = new Set<() => void>();
  const ranges = new RangeTracker();

  function notifyViews(): void {
    for (const listener of listeners) {
      listener();
    }
  }

  function post(message: EditorMessage): void {
    const current = session ?? locationSession;
    channel.postMessage(current === undefined ? message : { ...message, session: current });
  }

  function reject(reason: EditorRejectReason, type: string | null): void {
    post({ type: 'rejected', reason, rejectedType: type });
  }

  function isComposing(): boolean {
    return editor?.view.composing ?? false;
  }

  /**
   * 把組字狀態的改變告訴主機（只有狀態，不含任何文字），主機據此在組字期間停用撰寫助手的採用。
   * 組字結束的通知在組字之後的那一次 changed 之後送出。
   */
  function reportComposition(): void {
    const composing = isComposing();
    // 組字之後的文件變更還沒送出時先不說組字結束，主機才不會在讀到最新的修訂之前就採用建議
    if (composing !== composingReported && (composing || !pendingDocument)) {
      composingReported = composing;
      post({ type: 'composition', composing });
    }
  }

  // ---- 變更與選取的回報 ----

  /**
   * 把累積的文件變更回報給主機。輸入法組字期間文件裡是尚未確定的組字文字，這時不回報任何東西；
   * 組字結束（確定或取消）後才一次回報。
   */
  function flush(): void {
    if (flushTimer !== undefined) {
      clearTimeout(flushTimer);
      flushTimer = undefined;
    }
    if (editor === undefined || isComposing()) {
      return;
    }
    if (pendingDocument) {
      pendingDocument = false;
      revision += 1;
      post({ type: 'changed', revision, origin: pendingUser ? 'user' : 'host' });
      pendingUser = false;
      compositionEnded = false;
    }
    scheduleSelection();
  }

  function scheduleFlush(): void {
    flushTimer ??= setTimeout(flush, 0);
  }

  function selectionState(current: Editor): SelectionState {
    const { state } = current;
    const { selection } = state;
    const $from = selection.$from;
    const blocks: string[] = [];
    if (selection instanceof NodeSelection && selection.node.isBlock) {
      blocks.push(selection.node.type.name);
    }
    for (let depth = $from.depth; depth >= 1; depth--) {
      blocks.push($from.node(depth).type.name);
    }
    const html = format === 'html';
    const attribute = (mark: string, name: string): string | null => {
      const value = current.getAttributes(mark)[name] as unknown;
      return html && current.isActive(mark) && typeof value === 'string' ? value : null;
    };
    const align = html && $from.parent.type.name === 'paragraph' ? ($from.parent.attrs.align as SelectionState['align']) : null;
    return {
      focused: current.view.hasFocus(),
      marks: html ? markNames.filter((name) => current.isActive(name)) : [],
      color: attribute('textColor', 'color') as SelectionState['color'],
      size: attribute('fontSize', 'size') as SelectionState['size'],
      align,
      blocks,
      link: attribute('link', 'href'),
      canUndo: current.can().undo(),
      canRedo: current.can().redo(),
      inVariable: selection instanceof NodeSelection && selection.node.type.name === 'templateVariable',
    };
  }

  function sendSelection(): void {
    selectionTimer = undefined;
    if (editor === undefined || isComposing()) {
      return;
    }
    reportComposition();
    const state = selectionState(editor);
    const key = JSON.stringify(state);
    lastSelectionAt = Date.now();
    if (key !== lastSelection) {
      lastSelection = key;
      post({ type: 'selection', ...state });
    }
  }

  /** 選取狀態節流到每 100 毫秒最多一次。 */
  function scheduleSelection(): void {
    if (selectionTimer !== undefined) {
      return;
    }
    selectionTimer = setTimeout(sendSelection, Math.max(0, lastSelectionAt + selectionInterval - Date.now()));
  }

  // ---- 貼上、拖放與檔案 ----

  function postImages(images: readonly PastedImage[]): void {
    for (const image of images) {
      post({ type: 'imagePasted', name: image.name, mimeType: image.mimeType, data: image.data });
    }
  }

  /** 圖片檔交給主機保存為內嵌圖片（純文字草稿中由主機加為一般附件）；其他檔案以檔案物件交給主機加為附件。 */
  function handleFiles(files: readonly File[]): void {
    const others: File[] = [];
    let droppedImages = 0;
    for (const file of files) {
      const mimeType = file.type.toLowerCase();
      if (!(imageMimeTypes as readonly string[]).includes(mimeType)) {
        others.push(file);
        continue;
      }
      if (file.size > maxImageBytes) {
        droppedImages += 1;
        continue;
      }
      void readFileAsBase64(file).then(
        (data) => {
          post({ type: 'imagePasted', name: file.name === '' ? 'image' : file.name.slice(0, 255), mimeType, data });
        },
        () => undefined,
      );
    }
    if (droppedImages > 0) {
      post({ type: 'pasteReport', flattenedTables: 0, droppedImages, droppedElements: 0 });
    }
    if (others.length > 0 && channel.postMessageWithAdditionalObjects !== undefined) {
      const current = session ?? locationSession;
      channel.postMessageWithAdditionalObjects(current === undefined ? { type: 'filesDropped' } : { type: 'filesDropped', session: current }, others);
    }
  }

  /** 剪貼簿或拖入的內容轉為片段；HTML 的轉換結果（丟棄的內容與圖片）一併回報。 */
  function contentSlice(view: EditorView, html: string, text: string): Slice | undefined {
    const { schema } = view.state;
    if (format === 'plain') {
      const plain = text !== '' ? text : html === '' ? '' : toPlainLines(htmlDocument(html).doc, serializeStrings()).join('\n');
      return plain === '' ? undefined : plainTextToSlice(plain, schema);
    }
    if (html.trim() !== '') {
      const parsed = htmlToSlice(html, schema, { keepContentIds: false });
      postImages(parsed.images);
      if (hasCounts(parsed.report)) {
        post({ type: 'pasteReport', ...parsed.report });
      }
      return parsed.slice;
    }
    return text === '' ? undefined : plainTextToSlice(text, schema);
  }

  function handlePaste(view: EditorView, event: ClipboardEvent): boolean {
    const data = event.clipboardData;
    if (data === null) {
      return false;
    }
    if (locked) {
      return true;
    }
    const html = data.getData('text/html');
    const text = data.getData('text/plain');
    const files = Array.from(data.files);
    if (files.length > 0 && html.trim() === '' && text.trim() === '') {
      handleFiles(files);
      return true;
    }
    const slice = contentSlice(view, html, text);
    if (slice !== undefined) {
      view.dispatch(view.state.tr.replaceSelection(slice).scrollIntoView().setMeta('paste', true).setMeta('uiEvent', 'paste'));
    }
    return true;
  }

  function handleDrop(view: EditorView, event: DragEvent, moved: boolean): boolean {
    if (moved) {
      return false;
    }
    const data = event.dataTransfer;
    if (data === null) {
      return false;
    }
    event.preventDefault();
    if (locked) {
      return true;
    }
    const files = Array.from(data.files);
    if (files.length > 0) {
      handleFiles(files);
      return true;
    }
    const slice = contentSlice(view, data.getData('text/html'), data.getData('text/plain'));
    const position = view.posAtCoords({ left: event.clientX, top: event.clientY })?.pos;
    if (slice !== undefined && position !== undefined) {
      view.dispatch(view.state.tr.replaceRange(position, position, slice).scrollIntoView().setMeta('uiEvent', 'drop'));
    }
    return true;
  }

  // ---- 編輯器的建立 ----

  function serializeStrings(): { imageAlt: string } {
    return { imageAlt: strings?.imageAlt ?? '{alt}' };
  }

  function quoteAction(action: QuoteAction): void {
    if (editor === undefined) {
      return;
    }
    switch (action) {
      case 'expand':
        setQuoteCollapsed(editor, false);
        break;
      case 'collapse':
        setQuoteCollapsed(editor, true);
        break;
      case 'remove':
        if (!locked) {
          removeQuote(editor);
        }
        break;
      case 'makeEditable':
        if (!locked) {
          post({ type: 'requestConfirm', action: 'makeQuoteEditable' });
        }
        break;
    }
  }

  const viewContext: ViewContext = {
    strings: () => strings ?? { quoteExpand: '', quoteCollapse: '', quoteRemove: '', quoteMakeEditable: '', quoteUnavailable: '', variablePlaceholder: '', imageAlt: '' },
    imageSource: (cid) => imageSources.get(cid),
    quoteDisplay: (id) => quoteDisplays.get(id),
    subscribe: (listener) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    quoteAction,
    origin: options.origin,
  };

  function editorAttributes(): Record<string, string> {
    return { spellcheck: String(spellcheck), lang: language, role: 'textbox', 'aria-multiline': 'true' };
  }

  function createEditor(content: JsonNode): Editor {
    const keys = EditingKeys.configure({
      onFocusLeave: (direction) => {
        post({ type: 'focusLeave', direction });
      },
    });
    const extra: AnyExtension[] = [keys];
    const created = new Editor({
      element,
      extensions: format === 'html' ? createHtmlExtensions(createNodeViews(viewContext), extra) : createPlainExtensions(extra),
      // 內容安全政策不允許行內樣式，所需的基本樣式改由打包的樣式表提供
      injectCSS: false,
      enableInputRules: false,
      enablePasteRules: false,
      editable: !locked,
      content: content as unknown as JsonObject,
      editorProps: {
        attributes: editorAttributes,
        handlePaste,
        handleDrop: (view, event, _slice, moved) => handleDrop(view, event, moved),
        handleDOMEvents: {
          // 格式只由主機的命令改變：瀏覽器原生的格式化（例如 Ctrl+B）一律擋下
          beforeinput: (_view, event) => {
            if (event.inputType.startsWith('format')) {
              event.preventDefault();
              return true;
            }
            return false;
          },
          // 編輯器內的連結不能點擊開啟
          click: (_view, event) => {
            if (event.target instanceof Element && event.target.closest('a') !== null) {
              event.preventDefault();
            }
            return false;
          },
          auxclick: (_view, event) => {
            if (event.target instanceof Element && event.target.closest('a') !== null) {
              event.preventDefault();
            }
            return false;
          },
        },
      },
    });
    created.on('transaction', ({ transaction }: { transaction: Transaction }) => {
      ranges.map(transaction);
      if (transaction.docChanged) {
        pendingDocument = true;
        if (!handlingHost && transaction.getMeta(viewStateMeta) !== true) {
          pendingUser = true;
        }
      }
      if (handlingHost) {
        return;
      }
      if (transaction.docChanged) {
        scheduleFlush();
      } else {
        scheduleSelection();
      }
    });
    created.on('focus', scheduleSelection);
    created.on('blur', scheduleSelection);
    return created;
  }

  /** 以新的格式與內容重建編輯器（格式轉換）。焦點原本在編輯器中時交回新的編輯器。 */
  function rebuild(nextFormat: EditorFormat, content: JsonNode): void {
    const hadFocus = editor?.view.hasFocus() ?? false;
    ranges.clear();
    editor?.destroy();
    element.replaceChildren();
    format = nextFormat;
    editor = createEditor(content);
    if (hadFocus) {
      editor.commands.focus('start');
    }
  }

  /** 以新的文件取代整個編輯狀態：主機宣告新的起點，復原紀錄不會回到上一份文件。 */
  function replaceDocument(current: Editor, doc: ProseMirrorNode): void {
    // 新的起點：先前讀出的範圍都屬於舊的文件，之後的取代一律拒絕
    ranges.clear();
    current.view.updateState(EditorState.create({ doc, plugins: current.state.plugins }));
    pendingDocument = false;
    pendingUser = false;
  }

  function htmlDocument(html: string): { doc: JsonNode; report: PasteReport; images: readonly PastedImage[] } {
    const parsed = htmlToBlocks(html, htmlSchema, { keepContentIds: true });
    const doc = htmlSchema.topNodeType.create(null, parsed.content).toJSON() as JsonNode;
    return { doc, report: parsed.report, images: parsed.images };
  }

  function plainDocument(lines: readonly string[]): JsonNode {
    const paragraphs = linesToParagraphs(lines.length > 0 ? lines : [''], htmlSchema).map((node) => {
      const json = node.toJSON() as JsonNode;
      return json.content === undefined ? { type: 'paragraph' } : { type: 'paragraph', content: json.content };
    });
    return { type: 'doc', content: paragraphs };
  }

  // ---- 主機訊息 ----

  function applyTokens(tokens: readonly (readonly [string, string])[]): void {
    const root = document.documentElement;
    for (const name of appliedTokens) {
      root.style.removeProperty(name);
    }
    // 以 CSSOM 設定變數不受「不允許行內樣式」的政策限制
    for (const [name, value] of tokens) {
      root.style.setProperty(name, value);
    }
    appliedTokens = tokens.map(([name]) => name);
    const surface = getComputedStyle(root).getPropertyValue('--md-surface-content');
    const dark = isDarkColor(surface);
    if (dark !== undefined) {
      root.dataset.theme = dark ? 'dark' : 'light';
    }
  }

  function apply(message: HostMessage): boolean {
    switch (message.type) {
      case 'init': {
        const first = session === undefined;
        session = message.session;
        strings = message.strings;
        spellcheck = message.spellcheck;
        language = message.language;
        document.documentElement.lang = language;
        applyTokens(message.tokens);
        if (first) {
          format = message.format;
          editor = createEditor({ type: 'doc', content: [{ type: 'paragraph' }] });
          scheduleSelection();
        } else {
          editor?.view.setProps({ attributes: editorAttributes() });
          notifyViews();
        }
        return true;
      }
      case 'setDocument': {
        const current = editor;
        if (current === undefined) {
          return false;
        }
        replaceDocument(current, ProseMirrorNode.fromJSON(current.schema, message.doc));
        revision = message.revision;
        post({ type: 'changed', revision, origin: 'host' });
        scheduleSelection();
        return true;
      }
      case 'importHtml': {
        const current = editor;
        if (current === undefined) {
          return false;
        }
        const imported = htmlDocument(message.html);
        const doc = format === 'html' ? imported.doc : plainDocument(toPlainLines(imported.doc, serializeStrings()));
        replaceDocument(current, ProseMirrorNode.fromJSON(current.schema, doc));
        revision = message.revision;
        post({ type: 'changed', revision, origin: 'host' });
        post({ type: 'importReport', ...imported.report });
        postImages(imported.images);
        scheduleSelection();
        return true;
      }
      case 'runCommand': {
        const current = editor;
        if (current === undefined) {
          return false;
        }
        const { command } = message;
        if (command.command === 'convertToPlain' || command.command === 'convertToHtml') {
          const target: EditorFormat = command.command === 'convertToPlain' ? 'plain' : 'html';
          if (target === format) {
            return false;
          }
          const json = current.getJSON() as JsonNode;
          rebuild(target, target === 'plain' ? plainDocument(toPlainLines(json, serializeStrings())) : json);
          pendingDocument = true;
          pendingUser = false;
          return true;
        }
        if (command.command === 'replaceRange') {
          return replaceTrackedRange(current, ranges.take(command.range), command.expected, command.text);
        }
        if (command.command === 'insertText') {
          return insertPlainText(current, command.text);
        }
        return runCommand(current, command);
      }
      case 'setQuoteDisplay':
        quoteDisplays.clear();
        quoteDisplays.set(message.sourceMessageId, message.html);
        notifyViews();
        return true;
      case 'setImageSources':
        imageSources.clear();
        for (const [cid, url] of message.sources) {
          imageSources.set(cid, url);
        }
        notifyViews();
        return true;
      case 'requestContent': {
        const current = editor;
        if (current === undefined) {
          return false;
        }
        const doc = current.getJSON() as JsonNode;
        post({ type: 'content', requestId: message.requestId, revision, doc: doc as unknown as JsonObject, ...serialize(doc, format, serializeStrings()) });
        return true;
      }
      case 'requestSelection': {
        const current = editor;
        if (current === undefined) {
          return false;
        }
        const snapshot = selectionSnapshot(current.state);
        ranges.remember(message.requestId, snapshot);
        post({ type: 'selectedText', requestId: message.requestId, revision, ...snapshot });
        return true;
      }
      case 'setLocked': {
        locked = message.locked;
        const current = editor;
        if (current !== undefined) {
          const hadFocus = current.view.hasFocus();
          current.setEditable(!locked, false);
          if (hadFocus) {
            current.view.focus();
          }
        }
        return true;
      }
      case 'focus':
        if (editor !== undefined) {
          editor.commands.focus(message.at === 'restore' ? null : message.at);
        }
        return true;
    }
  }

  function handleHostMessage(data: unknown): void {
    // 先送出尚未回報的變更，讓修訂反映目前的文件，過期的主機訊息才判斷得出來
    flush();
    const result = readHostMessage(data, { locationSession, session, format, revision });
    if (!result.ok) {
      reject(result.reason, result.type);
      return;
    }
    const message = result.value;
    if (documentMessageTypes.has(message.type) && isComposing()) {
      // 組字中改動文件或讀取內容都會碰到尚未確定的文字，請主機在組字結束後重送
      reject('composing', message.type);
      return;
    }
    handlingHost = true;
    let applied: boolean;
    try {
      applied = apply(message);
    } finally {
      handlingHost = false;
    }
    if (!applied) {
      reject('invalid-payload', message.type);
    }
    flush();
  }

  // 組字結束後編輯器還會把最後的 DOM 變更讀回文件模型，稍後再回報才不會漏掉確定的文字；
  // 不論內容是否改變都回報一次，讓主機知道組字已經結束；這段時間內若已因主機的訊息送出過，就不再重複
  element.addEventListener('compositionstart', () => {
    if (editor !== undefined) {
      reportComposition();
    }
  });
  element.addEventListener('compositionend', () => {
    compositionEnded = true;
    setTimeout(() => {
      if (compositionEnded && editor !== undefined && !isComposing()) {
        pendingDocument = true;
        pendingUser = true;
        flush();
      }
      if (editor !== undefined && !isComposing()) {
        reportComposition();
      }
    }, compositionSettleDelay);
  });

  post({ type: 'ready' });

  return {
    handleHostMessage,
    get editor() {
      return editor;
    },
  };
}
