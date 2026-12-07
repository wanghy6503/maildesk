// 主機下發的編輯命令。每個命令只在符合 schema、而且有東西可以作用時執行並傳回 true；
// 無法執行（例如沒有引文時展開引文）傳回 false，由呼叫端以 invalid-payload 回覆主機。
// 具型別的節點一律以節點型別尋找，從不以字串比對。

import type { Editor } from '@tiptap/core';
import { Fragment, Node as ProseMirrorNode, type Schema } from '@tiptap/pm/model';
import { NodeSelection, Selection, TextSelection, type EditorState, type Transaction } from '@tiptap/pm/state';
import { maxIndent, type JsonNode } from './model';
import { htmlToBlocks } from './paste';
import type { Command } from './protocol';
import { forwardRowText } from './schema';

/** 只改變顯示狀態（引文的摺疊）的交易：不是使用者的編輯，也不進入復原紀錄。 */
export const viewStateMeta = 'maildeskViewState';

interface Located {
  readonly node: ProseMirrorNode;
  readonly pos: number;
}

/** 在文件的最上層尋找指定型別的節點（具型別的區塊只能在最上層）。 */
export function findTopLevel(doc: ProseMirrorNode, typeName: string): Located | undefined {
  let found: Located | undefined;
  doc.forEach((node, offset) => {
    if (found === undefined && node.type.name === typeName) {
      found = { node, pos: offset };
    }
  });
  return found;
}

function variablePositions(doc: ProseMirrorNode): number[] {
  const positions: number[] = [];
  doc.descendants((node, pos) => {
    if (node.type.name === 'templateVariable') {
      positions.push(pos);
    }
    return true;
  });
  return positions;
}

export function isInVariable(state: EditorState): boolean {
  return state.selection instanceof NodeSelection && state.selection.node.type.name === 'templateVariable';
}

/**
 * 選取目前選取範圍之後（或之前）的範本變數。wrap 為 true 時到了盡頭從另一端繼續；
 * 沒有可以選取的變數時傳回 false。
 */
export function selectVariable(editor: Editor, direction: 'next' | 'previous', wrap: boolean): boolean {
  const { state } = editor;
  const positions = variablePositions(state.doc);
  if (positions.length === 0) {
    return false;
  }
  const { from, to } = state.selection;
  let target: number | undefined;
  if (direction === 'next') {
    target = positions.find((pos) => pos >= to && !(isInVariable(state) && pos === from)) ?? (wrap ? positions[0] : undefined);
  } else {
    target = [...positions].reverse().find((pos) => pos < from) ?? (wrap ? positions.at(-1) : undefined);
  }
  if (target === undefined) {
    return false;
  }
  editor.view.dispatch(state.tr.setSelection(NodeSelection.create(state.doc, target)).scrollIntoView());
  return true;
}

/** 選取範圍內的所有段落（含清單與引述中的段落）。 */
function paragraphsInSelection(state: EditorState): Located[] {
  const { from, to } = state.selection;
  const found: Located[] = [];
  state.doc.nodesBetween(from, to, (node, pos) => {
    if (node.type.name === 'paragraph') {
      found.push({ node, pos });
      return false;
    }
    return true;
  });
  if (found.length === 0 && state.selection.$from.parent.type.name === 'paragraph') {
    found.push({ node: state.selection.$from.parent, pos: state.selection.$from.before() });
  }
  return found;
}

function updateParagraphs(editor: Editor, change: (attrs: Record<string, unknown>) => Record<string, unknown>): boolean {
  const { state } = editor;
  const paragraphs = paragraphsInSelection(state);
  if (paragraphs.length === 0) {
    return false;
  }
  const tr = state.tr;
  for (const { node, pos } of paragraphs) {
    const attrs = change(node.attrs);
    if (attrs.align !== node.attrs.align || attrs.indent !== node.attrs.indent) {
      tr.setNodeMarkup(pos, undefined, attrs);
    }
  }
  if (tr.docChanged) {
    editor.view.dispatch(tr);
  }
  return true;
}

function changeIndent(editor: Editor, delta: number): boolean {
  if (editor.isActive('listItem')) {
    return delta > 0 ? editor.commands.sinkListItem('listItem') : editor.commands.liftListItem('listItem');
  }
  const paragraphs = paragraphsInSelection(editor.state);
  const changes = paragraphs.some(({ node }) => {
    const indent = node.attrs.indent as number;
    return delta > 0 ? indent < maxIndent : indent > 0;
  });
  if (!changes) {
    return false;
  }
  return updateParagraphs(editor, (attrs) => ({ ...attrs, indent: Math.max(0, Math.min(maxIndent, (attrs.indent as number) + delta)) }));
}

function setLink(editor: Editor, href: string): boolean {
  const { state } = editor;
  const link = state.schema.marks.link;
  if (link === undefined) {
    return false;
  }
  if (state.selection.empty) {
    if (editor.isActive('link')) {
      return editor.chain().extendMarkRange('link').setMark('link', { href }).run();
    }
    // 沒有選取時以網址為文字插入
    const { from } = state.selection;
    const tr = state.tr.insert(from, state.schema.text(href, [...(state.storedMarks ?? state.selection.$from.marks()), link.create({ href })]));
    tr.setSelection(TextSelection.create(tr.doc, from + href.length));
    editor.view.dispatch(tr.scrollIntoView());
    return true;
  }
  return editor.chain().setMark('link', { href }).run();
}

function unsetLink(editor: Editor): boolean {
  const { state } = editor;
  const link = state.schema.marks.link;
  if (link === undefined) {
    return false;
  }
  const { from, to, empty } = state.selection;
  const hasLink = empty ? editor.isActive('link') : state.doc.rangeHasMark(from, to, link);
  if (!hasLink) {
    return false;
  }
  return editor.chain().extendMarkRange('link').unsetMark('link').run();
}

/** 移除選取範圍內的行內標記，並把段落的對齊與縮排還原為預設。 */
function clearFormatting(editor: Editor): boolean {
  const { state } = editor;
  const { from, to, empty } = state.selection;
  const tr = state.tr;
  if (!empty) {
    tr.removeMark(from, to);
  }
  tr.setStoredMarks([]);
  for (const { node, pos } of paragraphsInSelection(state)) {
    if (node.attrs.align !== 'left' || node.attrs.indent !== 0) {
      tr.setNodeMarkup(pos, undefined, { ...node.attrs, align: 'left', indent: 0 });
    }
  }
  editor.view.dispatch(tr);
  return true;
}

function emptyParagraph(schema: Schema): ProseMirrorNode {
  const paragraph = schema.nodes.paragraph;
  if (paragraph === undefined) {
    throw new Error('The schema has no paragraph node.');
  }
  return paragraph.create();
}

/**
 * 設定簽名：取代既有的簽名；沒有簽名時插在轉寄標頭或引文之前，都沒有時插在文件最後。
 * 插入時簽名之前要有一個空段落讓游標停在那裡（前一個區塊已經是空段落時不再補）。
 */
function setSignature(editor: Editor, attrs: { id: string; html: string; text: string }): boolean {
  const { state } = editor;
  const type = state.schema.nodes.signature;
  if (type === undefined) {
    return false;
  }
  const existing = findTopLevel(state.doc, 'signature');
  const tr = state.tr;
  if (existing !== undefined) {
    tr.setNodeMarkup(existing.pos, undefined, attrs);
  } else {
    const before = findTopLevel(state.doc, 'forwardHeader') ?? findTopLevel(state.doc, 'quote');
    const position = before?.pos ?? state.doc.content.size;
    const previous = state.doc.resolve(position).nodeBefore;
    const needsParagraph = !(previous?.type.name === 'paragraph' && previous.content.size === 0);
    const nodes = needsParagraph ? [emptyParagraph(state.schema), type.create(attrs)] : [type.create(attrs)];
    tr.insert(position, nodes);
  }
  editor.view.dispatch(tr);
  return true;
}

function removeTopLevel(editor: Editor, typeName: string): boolean {
  const located = findTopLevel(editor.state.doc, typeName);
  if (located === undefined) {
    return false;
  }
  const tr = editor.state.tr.delete(located.pos, located.pos + located.node.nodeSize);
  ensureContent(tr);
  editor.view.dispatch(tr);
  return true;
}

/** 文件不能只剩具型別的區塊而沒有可以輸入的地方；刪光時補一個空段落。 */
function ensureContent(tr: Transaction): void {
  const { doc } = tr;
  const editable = Array.from({ length: doc.childCount }, (_, index) => doc.child(index)).some(
    (node) => !['signature', 'quote', 'forwardHeader'].includes(node.type.name),
  );
  if (!editable) {
    tr.insert(0, emptyParagraph(doc.type.schema));
  }
}

/** 引文的摺疊狀態只影響顯示：不算使用者的編輯，也不進入復原紀錄。已經是要求的狀態時不做任何事。 */
export function setQuoteCollapsed(editor: Editor, collapsed: boolean): boolean {
  const quote = findTopLevel(editor.state.doc, 'quote');
  if (quote === undefined) {
    return false;
  }
  if (quote.node.attrs.collapsed === collapsed) {
    return true;
  }
  const tr = editor.state.tr.setNodeMarkup(quote.pos, undefined, { ...quote.node.attrs, collapsed });
  tr.setMeta('addToHistory', false).setMeta(viewStateMeta, true);
  editor.view.dispatch(tr);
  return true;
}

/** 移除引文（連同緊接在前的轉寄標頭）。 */
export function removeQuote(editor: Editor): boolean {
  const { state } = editor;
  const quote = findTopLevel(state.doc, 'quote');
  if (quote === undefined) {
    return false;
  }
  const header = findTopLevel(state.doc, 'forwardHeader');
  const start = header !== undefined && header.pos + header.node.nodeSize === quote.pos ? header.pos : quote.pos;
  const tr = state.tr.delete(start, quote.pos + quote.node.nodeSize);
  ensureContent(tr);
  editor.view.dispatch(tr);
  return true;
}

function textParagraphs(schema: Schema, text: string): ProseMirrorNode[] {
  const paragraph = schema.nodes.paragraph;
  if (paragraph === undefined) {
    return [];
  }
  return text.split('\n').map((line) => paragraph.create(null, line === '' ? null : schema.text(line)));
}

/**
 * 把引文改為一般區塊：轉寄標頭成為文字段落，引言成為一個段落，引文的 HTML 依貼上相同的規則轉換
 * （保留以 Content-ID 參照的內嵌圖片）。回覆的內容放在引述中，轉寄的內容不加引述，與序列化的外觀一致。
 */
function makeQuoteEditable(editor: Editor): boolean {
  const { state } = editor;
  const { schema } = state;
  const quote = findTopLevel(state.doc, 'quote');
  const blockquote = schema.nodes.blockquote;
  if (quote === undefined || blockquote === undefined) {
    return false;
  }
  const header = findTopLevel(state.doc, 'forwardHeader');
  const hasHeader = header !== undefined && header.pos + header.node.nodeSize === quote.pos;
  const blocks: ProseMirrorNode[] = [];
  if (hasHeader) {
    const rows = header.node.attrs.rows as readonly { label: string; value: string }[];
    blocks.push(...textParagraphs(schema, [String(header.node.attrs.title), ...rows.map((row) => forwardRowText(row.label, row.value))].join('\n')));
  }
  const attribution = String(quote.node.attrs.attribution);
  if (attribution !== '') {
    blocks.push(...textParagraphs(schema, attribution));
  }
  const html = String(quote.node.attrs.html);
  let content = html === '' ? Fragment.empty : htmlToBlocks(html, schema, { keepContentIds: true }).content;
  if (content.size === 0 || (content.childCount === 1 && content.firstChild?.content.size === 0)) {
    content = Fragment.from(textParagraphs(schema, String(quote.node.attrs.text)));
  }
  if (quote.node.attrs.kind === 'forward') {
    content.forEach((node) => blocks.push(node));
  } else {
    blocks.push(blockquote.create(null, content));
  }
  const start = hasHeader ? header.pos : quote.pos;
  const tr = state.tr.replaceWith(start, quote.pos + quote.node.nodeSize, blocks);
  editor.view.dispatch(tr.scrollIntoView());
  return true;
}

/** 範本的內容取代簽名、轉寄標頭與引文以外的所有內容；具型別的區塊保持原本的順序，放在範本內容之後。 */
function applyTemplate(editor: Editor, content: readonly JsonNode[]): boolean {
  const { state } = editor;
  const { schema } = state;
  const templateNodes = content.map((block) => ProseMirrorNode.fromJSON(schema, block));
  const kept: ProseMirrorNode[] = [];
  state.doc.forEach((node) => {
    if (['signature', 'forwardHeader', 'quote'].includes(node.type.name)) {
      kept.push(node);
    }
  });
  const blocks = [...(templateNodes.length > 0 ? templateNodes : [emptyParagraph(schema)]), ...kept];
  const tr = state.tr.replaceWith(0, state.doc.content.size, blocks);
  const firstVariable = variablePositions(tr.doc)[0];
  tr.setSelection(firstVariable === undefined ? Selection.atStart(tr.doc) : NodeSelection.create(tr.doc, firstVariable));
  editor.view.dispatch(tr.scrollIntoView());
  return true;
}

/** 執行一個命令；格式轉換（需要重建編輯器）與撰寫助手的取代、插入（需要記住的範圍）由呼叫端處理。 */
export function runCommand(editor: Editor, command: Command): boolean {
  const commands = editor.commands;
  switch (command.command) {
    case 'toggleBold':
      return commands.toggleMark('bold');
    case 'toggleItalic':
      return commands.toggleMark('italic');
    case 'toggleUnderline':
      return commands.toggleMark('underline');
    case 'toggleStrike':
      return commands.toggleMark('strike');
    case 'toggleCode':
      return commands.toggleMark('code');
    case 'setColor':
      return command.color === null ? commands.unsetMark('textColor') : commands.setMark('textColor', { color: command.color });
    case 'setFontSize':
      return command.size === null ? commands.unsetMark('fontSize') : commands.setMark('fontSize', { size: command.size });
    case 'toggleBulletList':
      return commands.toggleList('bulletList', 'listItem');
    case 'toggleOrderedList':
      return commands.toggleList('orderedList', 'listItem');
    case 'toggleBlockquote':
      return commands.toggleWrap('blockquote');
    case 'indent':
      return changeIndent(editor, 1);
    case 'outdent':
      return changeIndent(editor, -1);
    case 'setAlign':
      return updateParagraphs(editor, (attrs) => ({ ...attrs, align: command.align }));
    case 'setLink':
      return setLink(editor, command.href);
    case 'unsetLink':
      return unsetLink(editor);
    case 'clearFormatting':
      return clearFormatting(editor);
    case 'insertHorizontalRule':
      return commands.insertContent({ type: 'horizontalRule' });
    case 'insertImage':
      return commands.insertContent({
        type: 'image',
        attrs: { cid: command.cid, alt: command.alt, width: command.width, height: command.height },
      });
    case 'setSignature':
      return setSignature(editor, { id: command.id, html: command.html, text: command.text });
    case 'removeSignature':
      return removeTopLevel(editor, 'signature');
    case 'expandQuote':
      return setQuoteCollapsed(editor, false);
    case 'collapseQuote':
      return setQuoteCollapsed(editor, true);
    case 'removeQuote':
      return removeQuote(editor);
    case 'makeQuoteEditable':
      return makeQuoteEditable(editor);
    case 'applyTemplate':
      return applyTemplate(editor, command.content);
    case 'nextVariable':
      return selectVariable(editor, 'next', true);
    case 'previousVariable':
      return selectVariable(editor, 'previous', true);
    case 'undo':
      return commands.undo();
    case 'redo':
      return commands.redo();
    case 'convertToPlain':
    case 'convertToHtml':
    case 'replaceRange':
    case 'insertText':
      return false;
  }
}
