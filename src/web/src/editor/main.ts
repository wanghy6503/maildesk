import { Editor } from '@tiptap/core';
import { EditorState, type Transaction } from '@tiptap/pm/state';
import { getHostChannel, readSessionFromLocation } from '../shared/host';
import { toPlainText } from './plain-text';
import { readHostMessage, type CommandArguments, type EditorMessage, type HostMessage } from './protocol';
import { createExtensions } from './schema';

const session = readSessionFromLocation();
const channel = getHostChannel();

let revision = 0;
let pendingDocument = false;
let pendingSelection = true;
let pendingPaste: { flattenedTables: number; droppedImages: number } | undefined;
let flushTimer: number | undefined;
let lastSelection = '';

/** 貼上的 HTML 在惰性文件中分析（不執行指令碼、不載入資源），記下 schema 無法保留的內容，之後如實回報給主機。 */
function analysePaste(html: string): string {
  const parsed = new DOMParser().parseFromString(html, 'text/html');
  const flattenedTables = parsed.querySelectorAll('table').length;
  const droppedImages = parsed.querySelectorAll('img').length;
  if (flattenedTables > 0 || droppedImages > 0) {
    pendingPaste = { flattenedTables, droppedImages };
    scheduleFlush();
  }
  return html;
}

const editor = new Editor({
  element: document.getElementById('editor'),
  extensions: createExtensions(),
  // 內容安全政策不允許行內樣式，所需的基本樣式改由打包的樣式表提供
  injectCSS: false,
  content: { type: 'doc', content: [{ type: 'paragraph' }] },
  editorProps: {
    transformPastedHTML: analysePaste,
  },
});

function post(message: EditorMessage): void {
  channel.postMessage({ ...message, session, revision });
}

function selectionState(): EditorMessage {
  const { selection } = editor.state;
  const blocks: string[] = [];
  for (let depth = 1; depth <= selection.$from.depth; depth++) {
    blocks.push(selection.$from.node(depth).type.name);
  }
  return {
    type: 'selectionChanged',
    focused: editor.isFocused,
    from: selection.from,
    to: selection.to,
    marks: ['bold', 'italic', 'link'].filter((mark) => editor.isActive(mark)),
    blocks,
  };
}

/**
 * 把累積的變更回報給主機。輸入法組字期間文件裡是尚未確定的組字文字，
 * 這時不回報任何東西；組字結束（確定或取消）後才一次回報結果。
 */
function flush(): void {
  if (flushTimer !== undefined) {
    window.clearTimeout(flushTimer);
    flushTimer = undefined;
  }
  if (editor.view.composing) {
    return;
  }
  if (pendingDocument) {
    pendingDocument = false;
    revision += 1;
    post({ type: 'documentChanged', doc: editor.getJSON() });
  }
  if (pendingPaste !== undefined) {
    post({ type: 'pasteReport', ...pendingPaste });
    pendingPaste = undefined;
  }
  if (pendingSelection) {
    pendingSelection = false;
    const state = selectionState();
    // 修訂改變時一定再回報一次，主機才能確認新文件已被接受
    const key = `${String(revision)}:${JSON.stringify(state)}`;
    if (key !== lastSelection) {
      lastSelection = key;
      post(state);
    }
  }
}

function scheduleFlush(): void {
  flushTimer ??= window.setTimeout(flush, 0);
}

function dispatch(transaction: Transaction): void {
  editor.view.dispatch(transaction);
}

function setSignature(id: string, text: string): boolean {
  const { state } = editor;
  const type = state.schema.nodes.signature;
  if (type === undefined) {
    return false;
  }
  let position: number | undefined;
  state.doc.descendants((node, pos) => {
    if (node.type === type) {
      position ??= pos;
    }
    return position === undefined;
  });
  const transaction = state.tr;
  if (position === undefined) {
    transaction.insert(state.doc.content.size, type.create({ id, text }));
  } else {
    transaction.setNodeMarkup(position, undefined, { id, text });
  }
  dispatch(transaction);
  return true;
}

function removeSignature(): boolean {
  const { state } = editor;
  const transaction = state.tr;
  state.doc.descendants((node, pos) => {
    if (node.type.name === 'signature') {
      transaction.delete(transaction.mapping.map(pos), transaction.mapping.map(pos + node.nodeSize));
    }
  });
  if (!transaction.docChanged) {
    return false;
  }
  dispatch(transaction);
  return true;
}

function runCommand(command: CommandArguments): boolean {
  const commands = editor.commands;
  switch (command.command) {
    case 'toggleBold':
      return commands.toggleBold();
    case 'toggleItalic':
      return commands.toggleItalic();
    case 'toggleBulletList':
      return commands.toggleBulletList();
    case 'toggleOrderedList':
      return commands.toggleOrderedList();
    case 'toggleBlockquote':
      return commands.toggleBlockquote();
    case 'setLink':
      return editor.chain().extendMarkRange('link').setLink({ href: command.href }).run();
    case 'unsetLink':
      return editor.chain().extendMarkRange('link').unsetLink().run();
    case 'undo':
      return commands.undo();
    case 'redo':
      return commands.redo();
    case 'setSignature':
      return setSignature(command.id, command.text);
    case 'removeSignature':
      return removeSignature();
  }
}

function handle(message: HostMessage): void {
  switch (message.type) {
    case 'setDocument':
      // 主機設定的文件是新的起點：重新建立編輯狀態，復原紀錄不會回到上一份文件
      editor.view.updateState(EditorState.create({ doc: message.doc, plugins: editor.state.plugins }));
      revision = message.revision;
      pendingDocument = false;
      pendingSelection = true;
      scheduleFlush();
      break;
    case 'runCommand':
      runCommand(message.command);
      break;
    case 'requestContent': {
      const doc = editor.getJSON();
      post({ type: 'content', requestId: message.requestId, doc, html: editor.getHTML(), text: toPlainText(doc) });
      break;
    }
  }
}

channel.addEventListener('message', (event) => {
  // 先送出尚未回報的變更，讓修訂編號反映目前的文件，過期的主機訊息才判斷得出來
  flush();
  const result = readHostMessage(event.data, session, revision, editor.schema);
  if (!result.ok) {
    post({ type: 'rejected', reason: result.reason, rejectedType: result.type ?? null });
    return;
  }
  if (editor.view.composing) {
    // 組字中改動文件或讀取內容都會碰到尚未確定的文字，請主機在組字結束後重送
    post({ type: 'rejected', reason: 'composing', rejectedType: result.value.type });
    return;
  }
  handle(result.value);
});

editor.on('transaction', ({ transaction }) => {
  if (transaction.docChanged) {
    pendingDocument = true;
  }
  pendingSelection = true;
  scheduleFlush();
});
editor.on('focus', () => {
  pendingSelection = true;
  scheduleFlush();
});
editor.on('blur', () => {
  pendingSelection = true;
  scheduleFlush();
});
// 組字結束後編輯器還會把最後的 DOM 變更讀回文件模型，稍後再回報才不會漏掉確定的文字
editor.view.dom.addEventListener('compositionend', () => {
  window.setTimeout(flush, 30);
});

post({ type: 'ready' });
