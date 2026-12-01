// 編輯器的 schema 就是允許清單：只有這裡列出的節點與標記能存在於文件模型中，
// 貼上或主機送來的內容只要不符合就會被丟棄或拒絕。

import { Node, getSchema, type AnyExtension } from '@tiptap/core';
import Blockquote from '@tiptap/extension-blockquote';
import Bold from '@tiptap/extension-bold';
import Document from '@tiptap/extension-document';
import HardBreak from '@tiptap/extension-hard-break';
import Italic from '@tiptap/extension-italic';
import Link from '@tiptap/extension-link';
import { BulletList, ListItem, ListKeymap, OrderedList } from '@tiptap/extension-list';
import Paragraph from '@tiptap/extension-paragraph';
import Text from '@tiptap/extension-text';
import { UndoRedo } from '@tiptap/extensions';

const allowedLink = /^(?:https?:\/\/|mailto:)/i;

export function isAllowedHref(href: string): boolean {
  return allowedLink.test(href.trim());
}

/**
 * 簽名是具型別的區塊：內容只存在屬性中，編輯器內不可直接編輯，
 * 由主機以節點型別整塊替換或移除，從不以字串比對尋找。
 * 不從 HTML 解析，避免貼上的內容偽造出簽名節點。
 */
export const Signature = Node.create({
  name: 'signature',
  group: 'block',
  atom: true,
  selectable: true,
  draggable: false,

  addAttributes() {
    return {
      id: { default: '', rendered: false },
      text: { default: '', rendered: false },
    };
  },

  parseHTML() {
    return [];
  },

  renderHTML({ node }) {
    const id = String(node.attrs.id);
    const lines = String(node.attrs.text).split('\n');
    const children = lines.map((line) => ['div', line] as const);
    return ['div', { class: 'signature', 'data-signature-id': id }, ...children];
  },
});

/** 連結只保留 href；其他屬性（class、target 等）一律不進文件模型。 */
const MailLink = Link.extend({
  addAttributes() {
    return {
      href: {
        default: null,
        parseHTML: (element: HTMLElement) => element.getAttribute('href'),
      },
    };
  },
}).configure({
  openOnClick: false,
  enableClickSelection: false,
  protocols: [],
  isAllowedUri: (url) => isAllowedHref(url),
  HTMLAttributes: { rel: 'noopener noreferrer nofollow', target: null, class: null },
});

export function createExtensions(): AnyExtension[] {
  return [
    Document,
    Paragraph,
    Text,
    HardBreak,
    Bold,
    Italic,
    MailLink,
    BulletList,
    OrderedList,
    ListItem,
    ListKeymap,
    Blockquote,
    Signature,
    UndoRedo,
  ];
}

export const editorSchema = getSchema(createExtensions());
