// 文件模型（JSON）的允許清單與嚴格檢查。主機送來的文件、命令參數與範本內容都先經過這裡：
// 節點、標記與屬性只能是列出的名稱，屬性值必須符合各自的格式；任何一處不符就整份不接受。
// 內容結構（哪些節點可以放在哪裡）另由編輯器的 schema 檢查。

import { isObject, type JsonObject } from '../shared/envelope';

export interface JsonMark {
  readonly type: string;
  readonly attrs?: Readonly<Record<string, unknown>>;
}

export interface JsonNode {
  readonly type: string;
  readonly attrs?: Readonly<Record<string, unknown>>;
  readonly content?: readonly JsonNode[];
  readonly marks?: readonly JsonMark[];
  readonly text?: string;
}

export type EditorFormat = 'html' | 'plain';

export const colorNames = ['c1', 'c2', 'c3', 'c4', 'c5', 'c6', 'c7', 'c8', 'c9', 'c10'] as const;
export type ColorName = (typeof colorNames)[number];

/**
 * 固定色盤。淺色值用於序列化的郵件（收件者的郵件軟體多半是白底），也是淺色主題的顯示色；
 * 深色值只用於深色主題下的編輯器顯示（對應的樣式在樣式表中，與這裡保持一致）。
 */
export const palette: Readonly<Record<ColorName, { readonly light: string; readonly dark: string }>> = {
  c1: { light: '#c62828', dark: '#ff8a80' },
  c2: { light: '#d84315', dark: '#ffab91' },
  c3: { light: '#8d6e00', dark: '#ffd54f' },
  c4: { light: '#2e7d32', dark: '#81c784' },
  c5: { light: '#00796b', dark: '#4db6ac' },
  c6: { light: '#1565c0', dark: '#90caf9' },
  c7: { light: '#3949ab', dark: '#9fa8da' },
  c8: { light: '#7b1fa2', dark: '#ce93d8' },
  c9: { light: '#ad1457', dark: '#f48fb1' },
  c10: { light: '#616161', dark: '#bdbdbd' },
};

export const fontSizes = ['small', 'large', 'huge'] as const;
export type FontSize = (typeof fontSizes)[number];

export const alignments = ['left', 'center', 'right'] as const;
export type Alignment = (typeof alignments)[number];

export const maxIndent = 4;

/** 具型別的區塊節點：只由主機的文件或命令建立，從不由貼上或匯入的 HTML 產生。 */
export const typedBlockNames = ['signature', 'quote', 'forwardHeader'] as const;
export type TypedBlockName = (typeof typedBlockNames)[number];

export function isTypedBlock(name: string): name is TypedBlockName {
  return (typedBlockNames as readonly string[]).includes(name);
}

/** 內嵌圖片的顯示網址只能來自主機提供圖片的虛擬主機；編輯器頁面的內容安全政策也只允許這個來源。 */
export const imageHostOrigin = 'https://compose-images.maildesk.invalid';

const allowedLink = /^(?:https?:\/\/|mailto:)/i;

function hasControlCharacter(value: string): boolean {
  for (let index = 0; index < value.length; index++) {
    const code = value.charCodeAt(index);
    if (code < 0x20 || code === 0x7f) {
      return true;
    }
  }
  return false;
}

export function isAllowedHref(href: string): boolean {
  return href.length <= 8000 && allowedLink.test(href.trim()) && !hasControlCharacter(href);
}

export function isColorName(value: unknown): value is ColorName {
  return typeof value === 'string' && (colorNames as readonly string[]).includes(value);
}

export function isFontSize(value: unknown): value is FontSize {
  return typeof value === 'string' && (fontSizes as readonly string[]).includes(value);
}

export function isAlignment(value: unknown): value is Alignment {
  return typeof value === 'string' && (alignments as readonly string[]).includes(value);
}

function isIntegerIn(value: unknown, min: number, max: number): value is number {
  return typeof value === 'number' && Number.isSafeInteger(value) && value >= min && value <= max;
}

function isStringUpTo(value: unknown, max: number): value is string {
  return typeof value === 'string' && value.length <= max;
}

const contentIdPattern = /^[^\s<>"'\\]{1,255}$/;
const signatureIdPattern = /^(?:0|[1-9][0-9]{0,18})?$/;

export function isContentId(value: unknown): value is string {
  return typeof value === 'string' && contentIdPattern.test(value);
}

export function isSignatureId(value: unknown): value is string {
  return typeof value === 'string' && signatureIdPattern.test(value);
}

export function isVariableName(value: unknown): value is string {
  return typeof value === 'string' && value.length > 0 && value.length <= 100 && !hasControlCharacter(value) && !/[{}]/.test(value);
}

/** 圖片的寬高：正整數或 null（未知）。 */
export function isDimension(value: unknown): value is number | null {
  return value === null || isIntegerIn(value, 1, 100_000);
}

export function isForwardRows(value: unknown): value is readonly { label: string; value: string }[] {
  return (
    Array.isArray(value) &&
    value.length <= 20 &&
    value.every(
      (row: unknown) =>
        isObject(row) &&
        Object.keys(row).length === 2 &&
        isStringUpTo(row.label, 1000) &&
        isStringUpTo(row.value, 20_000),
    )
  );
}

type AttributeCheck = (value: unknown) => boolean;

interface NodeRule {
  /** 每個屬性的檢查；required 的屬性在 JSON 中一定要出現，其餘可以省略（使用預設值）。 */
  readonly attrs: Readonly<Record<string, AttributeCheck>>;
  readonly required?: readonly string[];
}

const htmlNodeRules: Readonly<Record<string, NodeRule>> = {
  doc: { attrs: {} },
  paragraph: { attrs: { align: isAlignment, indent: (value) => isIntegerIn(value, 0, maxIndent) } },
  text: { attrs: {} },
  hardBreak: { attrs: {} },
  bulletList: { attrs: {} },
  orderedList: { attrs: { start: (value) => isIntegerIn(value, 1, 1_000_000) } },
  listItem: { attrs: {} },
  blockquote: { attrs: {} },
  codeBlock: { attrs: {} },
  horizontalRule: { attrs: {} },
  table: { attrs: {} },
  tableRow: { attrs: {} },
  tableCell: { attrs: { colspan: (value) => isIntegerIn(value, 1, 1000), rowspan: (value) => isIntegerIn(value, 1, 1000) } },
  tableHeader: { attrs: { colspan: (value) => isIntegerIn(value, 1, 1000), rowspan: (value) => isIntegerIn(value, 1, 1000) } },
  image: {
    attrs: { cid: isContentId, alt: (value) => isStringUpTo(value, 1000), width: isDimension, height: isDimension },
    required: ['cid'],
  },
  templateVariable: { attrs: { name: isVariableName }, required: ['name'] },
  signature: {
    attrs: { id: isSignatureId, html: (value) => isStringUpTo(value, 1_000_000), text: (value) => isStringUpTo(value, 100_000) },
    required: ['id', 'html', 'text'],
  },
  quote: {
    attrs: {
      sourceMessageId: (value) => typeof value === 'string' && value.length > 0 && value.length <= 1000,
      kind: (value) => value === 'reply' || value === 'forward',
      attribution: (value) => isStringUpTo(value, 2000),
      html: (value) => isStringUpTo(value, 50_000_000),
      text: (value) => isStringUpTo(value, 10_000_000),
      collapsed: (value) => typeof value === 'boolean',
    },
    required: ['sourceMessageId', 'kind', 'attribution', 'html', 'text', 'collapsed'],
  },
  forwardHeader: {
    attrs: { title: (value) => isStringUpTo(value, 1000), rows: isForwardRows },
    required: ['title', 'rows'],
  },
};

/** 純文字格式的文件只有沒有屬性的段落、文字與換行。 */
const plainNodeRules: Readonly<Record<string, NodeRule>> = {
  doc: { attrs: {} },
  paragraph: { attrs: {} },
  text: { attrs: {} },
  hardBreak: { attrs: {} },
};

const markRules: Readonly<Record<string, NodeRule>> = {
  bold: { attrs: {} },
  italic: { attrs: {} },
  underline: { attrs: {} },
  strike: { attrs: {} },
  code: { attrs: {} },
  link: { attrs: { href: (value) => typeof value === 'string' && isAllowedHref(value) }, required: ['href'] },
  textColor: { attrs: { color: isColorName }, required: ['color'] },
  fontSize: { attrs: { size: isFontSize }, required: ['size'] },
};

const nodeKeys = ['type', 'attrs', 'content', 'marks', 'text'];
const inlineLeaves = ['hardBreak', 'templateVariable'];
const maxDepth = 64;
const maxNodes = 200_000;

function checkAttributes(value: unknown, rule: NodeRule): boolean {
  if (value === undefined) {
    return (rule.required ?? []).length === 0;
  }
  if (!isObject(value)) {
    return false;
  }
  for (const [name, attribute] of Object.entries(value)) {
    const check = rule.attrs[name];
    if (check === undefined || !check(attribute)) {
      return false;
    }
  }
  return (rule.required ?? []).every((name) => name in value);
}

function checkMarks(value: unknown): boolean {
  if (!Array.isArray(value)) {
    return false;
  }
  return value.every((mark: unknown) => {
    if (!isObject(mark) || typeof mark.type !== 'string' || !Object.keys(mark).every((key) => key === 'type' || key === 'attrs')) {
      return false;
    }
    const rule = markRules[mark.type];
    return rule !== undefined && checkAttributes(mark.attrs, rule);
  });
}

/**
 * 檢查文件 JSON 的每個節點：只有允許的鍵、節點型別、標記與屬性值。
 * 結構（父子關係、標記能否出現在某處）不在這裡檢查，交給 schema。
 */
export function checkDocumentJson(value: unknown, format: EditorFormat): value is JsonNode {
  const rules = format === 'html' ? htmlNodeRules : plainNodeRules;
  let count = 0;

  function visit(node: unknown, depth: number): boolean {
    count += 1;
    if (depth > maxDepth || count > maxNodes || !isObject(node) || typeof node.type !== 'string') {
      return false;
    }
    if (!Object.keys(node).every((key) => nodeKeys.includes(key))) {
      return false;
    }
    const rule = rules[node.type];
    if (rule === undefined || !checkAttributes(node.attrs, rule)) {
      return false;
    }
    if (node.type === 'text') {
      if (typeof node.text !== 'string' || node.text.length === 0 || node.content !== undefined) {
        return false;
      }
      return node.marks === undefined || (format === 'html' && checkMarks(node.marks));
    }
    if (node.text !== undefined) {
      return false;
    }
    if (node.marks !== undefined) {
      // 行內的非文字節點（換行、範本變數）也可以帶標記，例如在粗體中插入的換行
      return format === 'html' && inlineLeaves.includes(node.type) && node.content === undefined && checkMarks(node.marks);
    }
    if (node.content === undefined) {
      return true;
    }
    return Array.isArray(node.content) && node.content.every((child: unknown) => visit(child, depth + 1));
  }

  return visit(value, 0);
}

/**
 * 具型別區塊的數量與位置規則：簽名、引文、轉寄標頭各最多一個，只能在文件的最上層，
 * 轉寄標頭只能緊接在引文之前。傳回 true 表示符合。
 */
export function checkTypedBlocks(doc: JsonNode): boolean {
  const blocks = doc.content ?? [];
  const counts = new Map<string, number>();
  for (const [index, block] of blocks.entries()) {
    if (!isTypedBlock(block.type)) {
      continue;
    }
    counts.set(block.type, (counts.get(block.type) ?? 0) + 1);
    if ((counts.get(block.type) ?? 0) > 1) {
      return false;
    }
    if (block.type === 'forwardHeader' && blocks[index + 1]?.type !== 'quote') {
      return false;
    }
  }
  return true;
}

export function asJsonObject(node: JsonNode): JsonObject {
  return node as unknown as JsonObject;
}
