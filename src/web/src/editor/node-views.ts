// 具型別節點、範本變數與內嵌圖片在編輯器中的呈現。內容只以 DOM API 建立：文字一律以 textContent 寫入；
// 簽名的 HTML 雖然由本編輯器序列化，仍經過貼上管線的轉換與允許清單後才插入；
// 引文的 HTML 是不可信內容，只會成為沒有任何能力的沙箱框架自己的文件，從不插入編輯器頁面。

import type { NodeViewRenderer, NodeViewRendererProps } from '@tiptap/core';
import type { Node as ProseMirrorNode } from '@tiptap/pm/model';
import type { NodeView } from '@tiptap/pm/view';
import { convertHtml } from './paste';
import type { EditorStrings } from './protocol';
import type { TypedNodeViews } from './schema';
import { imageLabel } from './serialize';

export type QuoteAction = 'expand' | 'collapse' | 'remove' | 'makeEditable';

/** 節點檢視需要的外部狀態：介面文字、主機提供的顯示資料，以及引文按鈕的動作。 */
export interface ViewContext {
  strings(): EditorStrings;
  imageSource(cid: string): string | undefined;
  quoteDisplay(sourceMessageId: string): string | undefined;
  /** 介面文字或顯示資料改變時通知；傳回取消訂閱的函式。 */
  subscribe(listener: () => void): () => void;
  quoteAction(action: QuoteAction): void;
  /** 受信任頁面的來源，寫進引文框架，允許頁面依框架內容決定框架高度。 */
  readonly origin: string;
}

const attributeEscapes: Readonly<Record<string, string>> = { '&': '&amp;', '"': '&quot;', '<': '&lt;', '>': '&gt;' };

function escapeAttribute(value: string): string {
  return value.replace(/[&"<>]/g, (character) => attributeEscapes[character] ?? character);
}

/**
 * 引文框架的文件。內容安全政策放在最前面，框架也繼承編輯器頁面的政策，所以引文不能執行指令碼、
 * 不能對外連線，圖片只能是主機換好的 data: 網址。高度由瀏覽器依內容排版，不需要任何指令碼。
 */
export function quoteFrameDocument(html: string, embedderOrigin: string): string {
  return (
    '<!doctype html><html><head>' +
    `<meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data:">` +
    '<meta name="referrer" content="no-referrer">' +
    `<meta name="responsive-embedded-sizing" content="allow-origins=${escapeAttribute(embedderOrigin)}">` +
    '</head><body>' +
    html +
    '</body></html>'
  );
}

function element<K extends keyof HTMLElementTagNameMap>(tag: K, className?: string, text?: string): HTMLElementTagNameMap[K] {
  const created = document.createElement(tag);
  if (className !== undefined) {
    created.className = className;
  }
  if (text !== undefined) {
    created.textContent = text;
  }
  return created;
}

function placeholder(context: ViewContext, alt: string): HTMLElement {
  return element('span', 'md-image-placeholder', imageLabel(context.strings().imageAlt, alt));
}

/** 已轉換為允許清單的內嵌圖片換成顯示用的網址；沒有網址時以替代文字的佔位取代。 */
function resolveImages(root: HTMLElement, context: ViewContext): void {
  for (const image of Array.from(root.querySelectorAll('img[data-cid]'))) {
    const cid = image.getAttribute('data-cid') ?? '';
    const source = context.imageSource(cid);
    if (source === undefined) {
      image.replaceWith(placeholder(context, image.getAttribute('alt') ?? ''));
    } else {
      image.setAttribute('src', source);
    }
  }
}

/** 簽名的 HTML 只插入轉換後的允許元素（與貼上相同的規則），保留內嵌圖片的 Content-ID 參照。 */
function renderSignature(html: string, context: ViewContext): DocumentFragment {
  const converted = convertHtml(html, { keepContentIds: true });
  const fragment = document.createDocumentFragment();
  for (const child of Array.from(converted.body.childNodes)) {
    fragment.append(document.importNode(child, true));
  }
  const holder = element('div');
  holder.append(fragment);
  resolveImages(holder, context);
  const result = document.createDocumentFragment();
  result.append(...Array.from(holder.childNodes));
  return result;
}

interface ViewParts {
  readonly dom: HTMLElement;
  render(node: ProseMirrorNode): void;
  readonly stopEvent?: (event: Event) => boolean;
}

/** 共同的節點檢視外殼：屬性不變時不重建，介面文字或顯示資料改變時重建。 */
function createView(props: NodeViewRendererProps, context: ViewContext, parts: ViewParts): NodeView {
  let current = props.node;
  parts.render(current);
  const unsubscribe = context.subscribe(() => {
    parts.render(current);
  });
  return {
    dom: parts.dom,
    update(node) {
      if (node.type !== current.type) {
        return false;
      }
      if (!node.sameMarkup(current)) {
        current = node;
        parts.render(current);
      }
      current = node;
      return true;
    },
    ignoreMutation: () => true,
    stopEvent: parts.stopEvent ?? (() => false),
    destroy: unsubscribe,
  };
}

function isInsideButton(event: Event): boolean {
  return event.target instanceof Element && event.target.closest('button') !== null;
}

export function createNodeViews(context: ViewContext): TypedNodeViews {
  const image: NodeViewRenderer = (props) => {
    const dom = element('div', 'md-image');
    return createView(props, context, {
      dom,
      render(node) {
        const cid = String(node.attrs.cid);
        const alt = String(node.attrs.alt);
        const source = context.imageSource(cid);
        if (source === undefined) {
          dom.replaceChildren(placeholder(context, alt));
          return;
        }
        const img = element('img');
        img.src = source;
        img.alt = alt;
        if (typeof node.attrs.width === 'number') {
          img.width = node.attrs.width;
        }
        if (typeof node.attrs.height === 'number') {
          img.height = node.attrs.height;
        }
        img.draggable = false;
        dom.replaceChildren(img);
      },
    });
  };

  const templateVariable: NodeViewRenderer = (props) => {
    const dom = element('span', 'md-variable');
    return createView(props, context, {
      dom,
      render(node) {
        const name = String(node.attrs.name);
        dom.textContent = name;
        dom.setAttribute('aria-label', context.strings().variablePlaceholder.replace('{name}', name));
      },
    });
  };

  const signature: NodeViewRenderer = (props) => {
    const dom = element('div', 'md-signature');
    return createView(props, context, {
      dom,
      render(node) {
        dom.replaceChildren(renderSignature(String(node.attrs.html), context));
      },
    });
  };

  const quote: NodeViewRenderer = (props) => {
    const dom = element('div', 'md-quote');
    const button = (label: string, className: string, action: QuoteAction): HTMLButtonElement => {
      const created = element('button', `md-quote-button ${className}`, label);
      created.type = 'button';
      created.addEventListener('click', (event) => {
        event.preventDefault();
        context.quoteAction(action);
      });
      return created;
    };
    return createView(props, context, {
      dom,
      stopEvent: isInsideButton,
      render(node) {
        const strings = context.strings();
        dom.dataset.kind = String(node.attrs.kind);
        if (node.attrs.collapsed === true) {
          dom.dataset.collapsed = 'true';
          dom.replaceChildren(button(strings.quoteExpand, 'md-quote-expand', 'expand'));
          return;
        }
        dom.dataset.collapsed = 'false';
        const toolbar = element('div', 'md-quote-toolbar');
        toolbar.append(
          button(strings.quoteCollapse, 'md-quote-collapse', 'collapse'),
          button(strings.quoteRemove, 'md-quote-remove', 'remove'),
          button(strings.quoteMakeEditable, 'md-quote-make-editable', 'makeEditable'),
        );
        const parts: HTMLElement[] = [toolbar];
        const attribution = String(node.attrs.attribution);
        if (attribution !== '') {
          parts.push(element('div', 'md-quote-attribution', attribution));
        }
        const display = context.quoteDisplay(String(node.attrs.sourceMessageId));
        const text = String(node.attrs.text);
        if (display !== undefined) {
          const frame = element('iframe', 'md-quote-frame');
          frame.setAttribute('sandbox', '');
          frame.setAttribute('referrerpolicy', 'no-referrer');
          frame.title = attribution;
          frame.srcdoc = quoteFrameDocument(display, context.origin);
          parts.push(frame);
        } else if (text !== '') {
          parts.push(element('div', 'md-quote-text', text));
        } else {
          parts.push(element('div', 'md-quote-unavailable', strings.quoteUnavailable));
        }
        dom.replaceChildren(...parts);
      },
    });
  };

  return { image, templateVariable, signature, quote };
}
