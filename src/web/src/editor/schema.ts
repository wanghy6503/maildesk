// 編輯器的 schema 就是允許清單：只有這裡列出的節點與標記能存在於文件模型中，
// 貼上或主機送來的內容只要不符合就會被丟棄或拒絕。
// 這裡的節點與標記都不註冊快捷鍵與輸入規則：格式命令由主機的命令系統下發，
// 編輯器自己只處理文字編輯的按鍵（Enter、Backspace、Tab 等，由另外的按鍵擴充處理）。
// 色彩、字級、對齊與縮排在編輯器中只以類別呈現，因為編輯器頁面的內容安全政策不允許行內樣式。

import { Mark, Node, getSchema, type AnyExtension, type NodeViewRenderer } from '@tiptap/core';
import { ListKeymap } from '@tiptap/extension-list';
import { Dropcursor, Gapcursor, UndoRedo } from '@tiptap/extensions';
import type { Schema } from '@tiptap/pm/model';
import {
  isAlignment,
  isAllowedHref,
  isColorName,
  isContentId,
  isFontSize,
  maxIndent,
  type Alignment,
  type ColorName,
  type FontSize,
} from './model';

/** 由類別讀出屬性；類別由本編輯器的呈現或貼上管線的轉換產生。 */
function classValue(element: HTMLElement, prefix: string): string | undefined {
  for (const name of Array.from(element.classList)) {
    if (name.startsWith(prefix)) {
      return name.slice(prefix.length);
    }
  }
  return undefined;
}

export function alignClass(align: Alignment): string | undefined {
  return align === 'left' ? undefined : `md-align-${align}`;
}

export function indentClass(indent: number): string | undefined {
  return indent > 0 ? `md-indent-${String(indent)}` : undefined;
}

export function colorClass(color: ColorName): string {
  return `md-color-${color}`;
}

export function sizeClass(size: FontSize): string {
  return `md-size-${size}`;
}

function joinClasses(...names: (string | undefined)[]): string | null {
  const present = names.filter((name): name is string => name !== undefined);
  return present.length > 0 ? present.join(' ') : null;
}

const Doc = Node.create({
  name: 'doc',
  topNode: true,
  content: '(block | signature | quote | forwardHeader)+',
});

const PlainDoc = Node.create({
  name: 'doc',
  topNode: true,
  content: 'paragraph+',
});

const Text = Node.create({
  name: 'text',
  group: 'inline',
});

const HardBreak = Node.create({
  name: 'hardBreak',
  group: 'inline',
  inline: true,
  selectable: false,
  linebreakReplacement: true,
  parseHTML() {
    return [{ tag: 'br' }];
  },
  renderHTML() {
    return ['br'];
  },
  renderText() {
    return '\n';
  },
});

const Paragraph = Node.create({
  name: 'paragraph',
  group: 'block flow',
  content: 'inline*',
  priority: 1000,
  addAttributes() {
    return {
      align: { default: 'left', rendered: false },
      indent: { default: 0, rendered: false },
    };
  },
  parseHTML() {
    return [
      {
        tag: 'p',
        getAttrs: (element) => {
          const align = classValue(element, 'md-align-');
          const indent = Number(classValue(element, 'md-indent-') ?? '0');
          return {
            align: isAlignment(align) ? align : 'left',
            indent: Number.isInteger(indent) && indent >= 0 && indent <= maxIndent ? indent : 0,
          };
        },
      },
    ];
  },
  renderHTML({ node }) {
    const classes = joinClasses(alignClass(node.attrs.align as Alignment), indentClass(node.attrs.indent as number));
    return classes === null ? ['p', 0] : ['p', { class: classes }, 0];
  },
});

/** 純文字格式的段落：沒有任何屬性。 */
const PlainParagraph = Node.create({
  name: 'paragraph',
  group: 'block',
  content: 'inline*',
  priority: 1000,
  parseHTML() {
    return [{ tag: 'p' }];
  },
  renderHTML() {
    return ['p', 0];
  },
});

const BulletList = Node.create({
  name: 'bulletList',
  group: 'block flow',
  content: 'listItem+',
  parseHTML() {
    return [{ tag: 'ul' }];
  },
  renderHTML() {
    return ['ul', 0];
  },
});

const OrderedList = Node.create({
  name: 'orderedList',
  group: 'block flow',
  content: 'listItem+',
  addAttributes() {
    return { start: { default: 1, rendered: false } };
  },
  parseHTML() {
    return [
      {
        tag: 'ol',
        getAttrs: (element) => {
          const start = Number(element.getAttribute('start') ?? '1');
          return { start: Number.isSafeInteger(start) && start >= 1 && start <= 1_000_000 ? start : 1 };
        },
      },
    ];
  },
  renderHTML({ node }) {
    const start = node.attrs.start as number;
    return start === 1 ? ['ol', 0] : ['ol', { start: String(start) }, 0];
  },
});

const ListItem = Node.create({
  name: 'listItem',
  content: 'paragraph block*',
  defining: true,
  priority: 300,
  parseHTML() {
    return [{ tag: 'li' }];
  },
  renderHTML() {
    return ['li', 0];
  },
  addKeyboardShortcuts() {
    return { Enter: () => this.editor.commands.splitListItem(this.name) };
  },
});

const Blockquote = Node.create({
  name: 'blockquote',
  group: 'block flow',
  content: 'block+',
  defining: true,
  parseHTML() {
    return [{ tag: 'blockquote' }];
  },
  renderHTML() {
    return ['blockquote', 0];
  },
});

const CodeBlock = Node.create({
  name: 'codeBlock',
  group: 'block flow',
  content: 'text*',
  marks: '',
  code: true,
  defining: true,
  parseHTML() {
    return [{ tag: 'pre', preserveWhitespace: 'full' }];
  },
  renderHTML() {
    return ['pre', ['code', 0]];
  },
});

const HorizontalRule = Node.create({
  name: 'horizontalRule',
  group: 'block flow',
  parseHTML() {
    return [{ tag: 'hr' }];
  },
  renderHTML() {
    return ['hr'];
  },
});

const Table = Node.create({
  name: 'table',
  group: 'block',
  content: 'tableRow+',
  isolating: true,
  parseHTML() {
    return [{ tag: 'table' }];
  },
  renderHTML() {
    return ['table', ['tbody', 0]];
  },
});

const TableRow = Node.create({
  name: 'tableRow',
  content: '(tableCell | tableHeader)+',
  parseHTML() {
    return [{ tag: 'tr' }];
  },
  renderHTML() {
    return ['tr', 0];
  },
});

function spanAttributes(element: HTMLElement): { colspan: number; rowspan: number } {
  const read = (name: string): number => {
    const value = Number(element.getAttribute(name) ?? '1');
    return Number.isSafeInteger(value) && value >= 1 && value <= 1000 ? value : 1;
  };
  return { colspan: read('colspan'), rowspan: read('rowspan') };
}

function renderSpans(attrs: Record<string, unknown>): Record<string, string> {
  const result: Record<string, string> = {};
  if (attrs.colspan !== 1) {
    result.colspan = String(attrs.colspan);
  }
  if (attrs.rowspan !== 1) {
    result.rowspan = String(attrs.rowspan);
  }
  return result;
}

/** 儲存格不能再放表格：巢狀表格在貼上時攤平。 */
const TableCell = Node.create({
  name: 'tableCell',
  content: 'flow+',
  isolating: true,
  addAttributes() {
    return { colspan: { default: 1, rendered: false }, rowspan: { default: 1, rendered: false } };
  },
  parseHTML() {
    return [{ tag: 'td', getAttrs: spanAttributes }];
  },
  renderHTML({ node }) {
    return ['td', renderSpans(node.attrs), 0];
  },
});

const TableHeader = Node.create({
  name: 'tableHeader',
  content: 'flow+',
  isolating: true,
  addAttributes() {
    return { colspan: { default: 1, rendered: false }, rowspan: { default: 1, rendered: false } };
  },
  parseHTML() {
    return [{ tag: 'th', getAttrs: spanAttributes }];
  },
  renderHTML({ node }) {
    return ['th', renderSpans(node.attrs), 0];
  },
});

export interface TypedNodeViews {
  readonly image: NodeViewRenderer;
  readonly templateVariable: NodeViewRenderer;
  readonly signature: NodeViewRenderer;
  readonly quote: NodeViewRenderer;
}

/** 內嵌圖片以 Content-ID 參照草稿的內嵌附件；顯示網址由主機另外提供，不存在文件中。 */
function createImage(views: TypedNodeViews | undefined) {
  return Node.create({
    name: 'image',
    group: 'block flow',
    atom: true,
    selectable: true,
    draggable: true,
    addAttributes() {
      return {
        cid: { default: null, rendered: false },
        alt: { default: '', rendered: false },
        width: { default: null, rendered: false },
        height: { default: null, rendered: false },
      };
    },
    parseHTML() {
      return [
        {
          tag: 'img[data-cid]',
          getAttrs: (element) => {
            const cid = element.getAttribute('data-cid');
            if (!isContentId(cid)) {
              return false;
            }
            const dimension = (name: string): number | null => {
              const value = Number(element.getAttribute(name) ?? '');
              return Number.isSafeInteger(value) && value >= 1 && value <= 100_000 ? value : null;
            };
            return { cid, alt: (element.getAttribute('alt') ?? '').slice(0, 1000), width: dimension('width'), height: dimension('height') };
          },
        },
      ];
    },
    renderHTML({ node }) {
      return ['img', { 'data-cid': String(node.attrs.cid), alt: String(node.attrs.alt) }];
    },
    ...(views === undefined ? {} : { addNodeView: () => views.image }),
  });
}

/** 範本變數：選取後輸入即取代。不從 HTML 解析，只由主機的文件或範本建立。 */
function createTemplateVariable(views: TypedNodeViews | undefined) {
  return Node.create({
    name: 'templateVariable',
    group: 'inline',
    inline: true,
    atom: true,
    selectable: true,
    addAttributes() {
      return { name: { default: null, rendered: false } };
    },
    parseHTML() {
      return [];
    },
    renderHTML({ node }) {
      return ['span', { class: 'md-variable' }, String(node.attrs.name)];
    },
    renderText({ node }) {
      return String(node.attrs.name);
    },
    ...(views === undefined ? {} : { addNodeView: () => views.templateVariable }),
  });
}

/**
 * 簽名、引文、轉寄標頭是具型別的區塊：內容只存在屬性中，編輯器內不可直接編輯，
 * 由主機以節點型別整塊替換或移除，從不以字串比對尋找。不從 HTML 解析，避免貼上的內容偽造出這些節點。
 */
function createSignature(views: TypedNodeViews | undefined) {
  return Node.create({
    name: 'signature',
    atom: true,
    selectable: true,
    draggable: false,
    addAttributes() {
      return { id: { default: null, rendered: false }, html: { default: null, rendered: false }, text: { default: null, rendered: false } };
    },
    parseHTML() {
      return [];
    },
    renderHTML({ node }) {
      return ['div', { class: 'md-signature' }, String(node.attrs.text)];
    },
    ...(views === undefined ? {} : { addNodeView: () => views.signature }),
  });
}

function createQuote(views: TypedNodeViews | undefined) {
  return Node.create({
    name: 'quote',
    atom: true,
    selectable: true,
    draggable: false,
    addAttributes() {
      return {
        sourceMessageId: { default: null, rendered: false },
        kind: { default: null, rendered: false },
        attribution: { default: null, rendered: false },
        html: { default: null, rendered: false },
        text: { default: null, rendered: false },
        collapsed: { default: null, rendered: false },
      };
    },
    parseHTML() {
      return [];
    },
    renderHTML({ node }) {
      return ['div', { class: 'md-quote' }, String(node.attrs.attribution)];
    },
    ...(views === undefined ? {} : { addNodeView: () => views.quote }),
  });
}

/** 轉寄標頭的一列：標籤以中日韓文字結尾時用全形冒號，否則用半形冒號加空白。 */
export function forwardRowText(label: string, value: string): string {
  const last = label.at(-1) ?? '';
  return /[\u3000-\u9fff\uf900-\ufaff\uff00-\uffef]/.test(last) ? `${label}\uff1a${value}` : `${label}: ${value}`;
}

const ForwardHeader = Node.create({
  name: 'forwardHeader',
  atom: true,
  selectable: true,
  draggable: false,
  addAttributes() {
    return { title: { default: null, rendered: false }, rows: { default: null, rendered: false } };
  },
  parseHTML() {
    return [];
  },
  renderHTML({ node }) {
    const rows = node.attrs.rows as readonly { label: string; value: string }[];
    return [
      'div',
      { class: 'md-forward-header' },
      ['div', String(node.attrs.title)],
      ...rows.map((row) => ['div', forwardRowText(row.label, row.value)] as const),
    ];
  },
});

const Bold = Mark.create({
  name: 'bold',
  parseHTML() {
    return [{ tag: 'strong' }, { tag: 'b' }];
  },
  renderHTML() {
    return ['strong', 0];
  },
});

const Italic = Mark.create({
  name: 'italic',
  parseHTML() {
    return [{ tag: 'em' }, { tag: 'i' }];
  },
  renderHTML() {
    return ['em', 0];
  },
});

const Underline = Mark.create({
  name: 'underline',
  parseHTML() {
    return [{ tag: 'u' }];
  },
  renderHTML() {
    return ['u', 0];
  },
});

const Strike = Mark.create({
  name: 'strike',
  parseHTML() {
    return [{ tag: 's' }, { tag: 'strike' }, { tag: 'del' }];
  },
  renderHTML() {
    return ['s', 0];
  },
});

const Code = Mark.create({
  name: 'code',
  excludes: '_',
  code: true,
  parseHTML() {
    return [{ tag: 'code' }];
  },
  renderHTML() {
    return ['code', 0];
  },
});

/** 連結只保留 href，只接受 http:、https: 與 mailto:；編輯器內不可點擊開啟。 */
const Link = Mark.create({
  name: 'link',
  priority: 1000,
  inclusive: false,
  addAttributes() {
    return { href: { default: null, rendered: false } };
  },
  parseHTML() {
    return [
      {
        tag: 'a[href]',
        getAttrs: (element) => {
          const href = element.getAttribute('href');
          return href !== null && isAllowedHref(href) ? { href: href.trim() } : false;
        },
      },
    ];
  },
  renderHTML({ mark }) {
    return ['a', { href: String(mark.attrs.href), rel: 'noopener noreferrer nofollow' }, 0];
  },
});

const TextColor = Mark.create({
  name: 'textColor',
  addAttributes() {
    return { color: { default: null, rendered: false } };
  },
  parseHTML() {
    return [
      {
        tag: 'span',
        getAttrs: (element) => {
          const color = classValue(element, 'md-color-');
          return isColorName(color) ? { color } : false;
        },
      },
    ];
  },
  renderHTML({ mark }) {
    return ['span', { class: colorClass(mark.attrs.color as ColorName) }, 0];
  },
});

const FontSizeMark = Mark.create({
  name: 'fontSize',
  addAttributes() {
    return { size: { default: null, rendered: false } };
  },
  parseHTML() {
    return [
      {
        tag: 'span',
        getAttrs: (element) => {
          const size = classValue(element, 'md-size-');
          return isFontSize(size) ? { size } : false;
        },
      },
    ];
  },
  renderHTML({ mark }) {
    return ['span', { class: sizeClass(mark.attrs.size as FontSize) }, 0];
  },
});

/** 復原與重做由主機的命令下發，不註冊快捷鍵。 */
const History = UndoRedo.extend({
  addKeyboardShortcuts() {
    return {};
  },
});

/** HTML 格式的節點與標記。views 為 undefined 時（例如單元測試的 schema）不建立節點檢視。 */
export function createHtmlExtensions(views?: TypedNodeViews, extra: readonly AnyExtension[] = []): AnyExtension[] {
  return [
    Doc,
    Text,
    HardBreak,
    Paragraph,
    BulletList,
    OrderedList,
    ListItem,
    ListKeymap,
    Blockquote,
    CodeBlock,
    HorizontalRule,
    Table,
    TableRow,
    TableCell,
    TableHeader,
    createImage(views),
    createTemplateVariable(views),
    createSignature(views),
    createQuote(views),
    ForwardHeader,
    Link,
    Bold,
    Italic,
    Underline,
    Strike,
    Code,
    TextColor,
    FontSizeMark,
    History,
    Gapcursor,
    Dropcursor,
    ...extra,
  ];
}

/** 純文字格式：只有段落、文字與換行。 */
export function createPlainExtensions(extra: readonly AnyExtension[] = []): AnyExtension[] {
  return [PlainDoc, Text, HardBreak, PlainParagraph, History, ...extra];
}

export const htmlSchema: Schema = getSchema(createHtmlExtensions());
export const plainSchema: Schema = getSchema(createPlainExtensions());
