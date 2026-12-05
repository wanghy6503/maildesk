// 由文件模型（JSON）產生郵件的 HTML 片段與純文字替代版本。只依節點型別決定格式，結果完全由輸入決定，
// 同一份文件永遠得到同一段輸出，不經過 DOM。所有文字與屬性值都經過跳脫；
// 只有兩處原樣放入 HTML：簽名的 HTML（由本編輯器序列化，可信任）與引文的 HTML（主機已消毒），
// 序列化器只負責包住它們。

import { isTypedBlock, palette, type ColorName, type EditorFormat, type FontSize, type JsonMark, type JsonNode } from './model';
import { forwardRowText } from './schema';

export interface SerializedContent {
  readonly html: string;
  readonly text: string;
  /** 不含簽名、引文與轉寄標頭的純文字（送出前檢查是否提到附件）。 */
  readonly userText: string;
  /** 尚未填寫的範本變數數量。 */
  readonly unfilledVariables: number;
}

export interface SerializeStrings {
  /** 圖片的文字替代；`{alt}` 換成替代文字，替代文字是空的時去掉結尾的分隔符號。 */
  readonly imageAlt: string;
}

/** 簽名分隔線：兩個減號加一個空白，郵件軟體據此辨識簽名。 */
const signatureSeparator = '-- ';
const indentStep = 40;
const replyQuoteStyle = 'margin:0 0 0 .8ex;border-left:1px #ccc solid;padding-left:1ex';
const forwardQuoteStyle = 'margin:0';
const cellStyle = 'border:1px solid #ccc;padding:4px';
const variableStyle = 'background-color:#fff59d';
const fontSizeValues: Readonly<Record<FontSize, string>> = { small: 'x-small', large: 'large', huge: 'x-large' };

const textEscapes: Readonly<Record<string, string>> = { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' };

function escapeHtml(value: string): string {
  return value.replace(/[&<>"']/g, (character) => textEscapes[character] ?? character);
}

function stringAttr(node: JsonNode | JsonMark, name: string): string {
  const value = node.attrs?.[name];
  return typeof value === 'string' ? value : '';
}

function numberAttr(node: JsonNode, name: string, fallback: number): number {
  const value = node.attrs?.[name];
  return typeof value === 'number' ? value : fallback;
}

export function imageLabel(template: string, alt: string): string {
  return alt === '' ? template.replace('{alt}', '').replace(/[\s:\uff1a,\uff0c\u3001-]+$/u, '') : template.replace('{alt}', alt);
}

// ---- HTML ----

function sameMark(a: JsonMark, b: JsonMark): boolean {
  return a.type === b.type && JSON.stringify(a.attrs ?? {}) === JSON.stringify(b.attrs ?? {});
}

function openMark(mark: JsonMark): string {
  switch (mark.type) {
    case 'bold':
      return '<strong>';
    case 'italic':
      return '<em>';
    case 'underline':
      return '<u>';
    case 'strike':
      return '<s>';
    case 'code':
      return '<code>';
    case 'link':
      return `<a href="${escapeHtml(stringAttr(mark, 'href'))}">`;
    case 'textColor': {
      const color = palette[stringAttr(mark, 'color') as ColorName] as (typeof palette)[ColorName] | undefined;
      return `<span style="color:${color?.light ?? 'inherit'}">`;
    }
    case 'fontSize':
      return `<span style="font-size:${fontSizeValues[stringAttr(mark, 'size') as FontSize]}">`;
    default:
      return '<span>';
  }
}

function closeMark(mark: JsonMark): string {
  switch (mark.type) {
    case 'bold':
      return '</strong>';
    case 'italic':
      return '</em>';
    case 'underline':
      return '</u>';
    case 'strike':
      return '</s>';
    case 'code':
      return '</code>';
    case 'link':
      return '</a>';
    default:
      return '</span>';
  }
}

function inlineHtml(nodes: readonly JsonNode[] | undefined): string {
  let html = '';
  const active: JsonMark[] = [];
  for (const node of nodes ?? []) {
    const marks = node.marks ?? [];
    let keep = 0;
    while (keep < active.length && keep < marks.length && sameMark(active[keep] as JsonMark, marks[keep] as JsonMark)) {
      keep += 1;
    }
    while (active.length > keep) {
      html += closeMark(active.pop() as JsonMark);
    }
    for (const mark of marks.slice(keep)) {
      html += openMark(mark);
      active.push(mark);
    }
    switch (node.type) {
      case 'text':
        html += escapeHtml(node.text ?? '');
        break;
      case 'hardBreak':
        html += '<br>';
        break;
      case 'templateVariable':
        html += `<span style="${variableStyle}">${escapeHtml(stringAttr(node, 'name'))}</span>`;
        break;
    }
  }
  while (active.length > 0) {
    html += closeMark(active.pop() as JsonMark);
  }
  return html;
}

function paragraphStyle(node: JsonNode): string {
  const rules: string[] = [];
  const align = stringAttr(node, 'align');
  if (align === 'center' || align === 'right') {
    rules.push(`text-align:${align}`);
  }
  const indent = numberAttr(node, 'indent', 0);
  if (indent > 0) {
    rules.push(`margin-left:${String(indent * indentStep)}px`);
  }
  return rules.length > 0 ? ` style="${rules.join(';')}"` : '';
}

function hasDefaultParagraphAttrs(node: JsonNode): boolean {
  return paragraphStyle(node) === '';
}

function paragraphHtml(node: JsonNode): string {
  const inline = inlineHtml(node.content);
  return `<div${paragraphStyle(node)}>${inline === '' ? '<br>' : inline}</div>`;
}

function listItemHtml(item: JsonNode): string {
  const [first, ...rest] = item.content ?? [];
  if (first?.type === 'paragraph' && hasDefaultParagraphAttrs(first)) {
    const inline = inlineHtml(first.content);
    return `<li>${inline === '' ? '<br>' : inline}${blocksHtml(rest)}</li>`;
  }
  return `<li>${blocksHtml(item.content)}</li>`;
}

function cellHtml(cell: JsonNode): string {
  const tag = cell.type === 'tableHeader' ? 'th' : 'td';
  const colspan = numberAttr(cell, 'colspan', 1);
  const rowspan = numberAttr(cell, 'rowspan', 1);
  const spans = (colspan === 1 ? '' : ` colspan="${String(colspan)}"`) + (rowspan === 1 ? '' : ` rowspan="${String(rowspan)}"`);
  return `<${tag} style="${cellStyle}"${spans}>${blocksHtml(cell.content)}</${tag}>`;
}

function textAsHtml(text: string): string {
  return text
    .split('\n')
    .map((line) => `<div>${line === '' ? '<br>' : escapeHtml(line)}</div>`)
    .join('');
}

function blockHtml(node: JsonNode): string {
  switch (node.type) {
    case 'paragraph':
      return paragraphHtml(node);
    case 'bulletList':
      return `<ul>${(node.content ?? []).map(listItemHtml).join('')}</ul>`;
    case 'orderedList': {
      const start = numberAttr(node, 'start', 1);
      return `<ol${start === 1 ? '' : ` start="${String(start)}"`}>${(node.content ?? []).map(listItemHtml).join('')}</ol>`;
    }
    case 'blockquote':
      return `<blockquote style="${replyQuoteStyle}">${blocksHtml(node.content)}</blockquote>`;
    case 'codeBlock': {
      const text = (node.content ?? []).map((child) => child.text ?? '').join('');
      // HTML 剖析時會吃掉 pre 開頭的第一個換行，內容本身以換行開頭時多補一個
      return `<pre>${text.startsWith('\n') ? '\n' : ''}${escapeHtml(text)}</pre>`;
    }
    case 'horizontalRule':
      return '<hr>';
    case 'table':
      return `<table style="border-collapse:collapse"><tbody>${(node.content ?? [])
        .map((row) => `<tr>${(row.content ?? []).map(cellHtml).join('')}</tr>`)
        .join('')}</tbody></table>`;
    case 'image': {
      const width = node.attrs?.width;
      const height = node.attrs?.height;
      const size =
        (typeof width === 'number' ? ` width="${String(width)}"` : '') + (typeof height === 'number' ? ` height="${String(height)}"` : '');
      return `<div><img src="cid:${escapeHtml(stringAttr(node, 'cid'))}" alt="${escapeHtml(stringAttr(node, 'alt'))}"${size}></div>`;
    }
    case 'signature':
      return `<div class="maildesk-signature">${stringAttr(node, 'html')}</div>`;
    case 'forwardHeader': {
      const rows = (node.attrs?.rows ?? []) as readonly { label: string; value: string }[];
      return (
        '<div class="maildesk-forward-header">' +
        `<div>${escapeHtml(stringAttr(node, 'title'))}</div>` +
        rows.map((row) => `<div>${escapeHtml(forwardRowText(row.label, row.value))}</div>`).join('') +
        '</div>'
      );
    }
    case 'quote': {
      const attribution = stringAttr(node, 'attribution');
      const html = stringAttr(node, 'html');
      const style = stringAttr(node, 'kind') === 'forward' ? forwardQuoteStyle : replyQuoteStyle;
      return (
        (attribution === '' ? '' : `<div class="gmail_quote_attribution">${escapeHtml(attribution)}</div>`) +
        `<blockquote class="gmail_quote" style="${style}">${html === '' ? textAsHtml(stringAttr(node, 'text')) : html}</blockquote>`
      );
    }
    default:
      return '';
  }
}

function blocksHtml(blocks: readonly JsonNode[] | undefined): string {
  return (blocks ?? []).map(blockHtml).join('');
}

// ---- 純文字 ----

function inlineText(nodes: readonly JsonNode[] | undefined): string {
  let text = '';
  // 連續帶同一個連結的節點（例如連結中有一段粗體）合成一段，網址只寫一次
  let linkText = '';
  let linkHref: string | undefined;
  const endLink = (): void => {
    if (linkHref !== undefined) {
      text += linkText === linkHref ? linkText : `${linkText} <${linkHref}>`;
    }
    linkText = '';
    linkHref = undefined;
  };
  for (const node of nodes ?? []) {
    const link = node.marks?.find((mark) => mark.type === 'link');
    const href = link === undefined ? undefined : stringAttr(link, 'href');
    if (href !== linkHref) {
      endLink();
      linkHref = href;
    }
    const value = node.type === 'hardBreak' ? '\n' : node.type === 'templateVariable' ? stringAttr(node, 'name') : (node.text ?? '');
    if (linkHref === undefined) {
      text += value;
    } else {
      linkText += value;
    }
  }
  endLink();
  return text;
}

function prefixLines(lines: readonly string[], first: string, rest: string): string[] {
  return lines.map((line, index) => (index === 0 ? first : rest) + line);
}

/** 引用的一行：空行為「>」，原本以「>」開頭的再加一層，其餘加「> 」。 */
function quoteLine(line: string): string {
  if (line === '') {
    return '>';
  }
  return line.startsWith('>') ? `>${line}` : `> ${line}`;
}

function listItemLines(item: JsonNode, marker: string, strings: SerializeStrings): string[] {
  const lines = blocksLines(item.content, strings);
  return prefixLines(lines.length > 0 ? lines : [''], marker, ' '.repeat(marker.length));
}

function cellText(cell: JsonNode, strings: SerializeStrings): string {
  return blocksLines(cell.content, strings).join(' ').trim();
}

function blockLines(node: JsonNode, strings: SerializeStrings): string[] {
  switch (node.type) {
    case 'paragraph':
      return inlineText(node.content).split('\n');
    case 'bulletList':
      return (node.content ?? []).flatMap((item) => listItemLines(item, '- ', strings));
    case 'orderedList': {
      const start = numberAttr(node, 'start', 1);
      return (node.content ?? []).flatMap((item, index) => listItemLines(item, `${String(start + index)}. `, strings));
    }
    case 'blockquote':
      return blocksLines(node.content, strings).map(quoteLine);
    case 'codeBlock':
      return (node.content ?? [])
        .map((child) => child.text ?? '')
        .join('')
        .split('\n');
    case 'horizontalRule':
      return ['---'];
    case 'table':
      return (node.content ?? []).map((row) => (row.content ?? []).map((cell) => cellText(cell, strings)).join('\t'));
    case 'image':
      return [`[${imageLabel(strings.imageAlt, stringAttr(node, 'alt'))}]`];
    case 'signature': {
      const text = stringAttr(node, 'text');
      return text === '' ? [signatureSeparator] : [signatureSeparator, ...text.split('\n')];
    }
    case 'forwardHeader': {
      const rows = (node.attrs?.rows ?? []) as readonly { label: string; value: string }[];
      return [stringAttr(node, 'title'), ...rows.map((row) => forwardRowText(row.label, row.value))];
    }
    case 'quote': {
      const attribution = stringAttr(node, 'attribution');
      const text = stringAttr(node, 'text');
      const lines = text === '' ? [] : text.split('\n');
      // 回覆的引文每行加引用符號；轉寄與 HTML 一致，不加引用的標示
      const body = stringAttr(node, 'kind') === 'forward' ? lines : lines.map(quoteLine);
      return attribution === '' ? body : [attribution, ...body];
    }
    default:
      return [];
  }
}

/** 每個段落是一行，區塊之間不另外加空行（空白行就是空段落）。 */
function blocksLines(blocks: readonly JsonNode[] | undefined, strings: SerializeStrings): string[] {
  return (blocks ?? []).flatMap((block) => blockLines(block, strings));
}

function countVariables(node: JsonNode): number {
  let count = node.type === 'templateVariable' ? 1 : 0;
  for (const child of node.content ?? []) {
    count += countVariables(child);
  }
  return count;
}

/** 序列化整份文件。純文字格式的 HTML 是每行一個 div 的跳脫文字，只供預覽之類的用途。 */
export function serialize(doc: JsonNode, format: EditorFormat, strings: SerializeStrings): SerializedContent {
  const blocks = doc.content ?? [];
  const text = blocksLines(blocks, strings).join('\n');
  const userBlocks = blocks.filter((block) => !isTypedBlock(block.type));
  return {
    html: `<div dir="auto">${format === 'html' ? blocksHtml(blocks) : blocks.map(paragraphHtml).join('')}</div>`,
    text,
    userText: blocksLines(userBlocks, strings).join('\n'),
    unfilledVariables: countVariables(doc),
  };
}

/** 文件的純文字（每行一個段落），供轉為純文字格式使用。 */
export function toPlainLines(doc: JsonNode, strings: SerializeStrings): string[] {
  return blocksLines(doc.content, strings);
}
