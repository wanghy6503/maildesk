// 貼上與匯入的 HTML 轉換管線。HTML 先在惰性文件中解析（不執行指令碼、不載入任何資源），
// 依轉換規則把來源的樣式改寫成本編輯器認得的結構，再只保留 schema 會用到的元素與屬性，
// 最後依 schema 解析成文件內容。被攤平或丟棄的內容逐項計數，由呼叫端回報給主機。
// 具型別的節點（簽名、引文、轉寄標頭、範本變數）沒有任何解析規則，所以不可能由這裡產生。

import { DOMParser as SchemaParser, Fragment, Slice, type Node as ProseMirrorNode, type Schema } from '@tiptap/pm/model';
import { isAllowedHref, isContentId, maxIndent, palette, colorNames, type ColorName, type FontSize } from './model';
import { alignClass, colorClass, indentClass, sizeClass } from './schema';

export interface PasteReport {
  readonly flattenedTables: number;
  readonly droppedImages: number;
  readonly droppedElements: number;
}

export const imageMimeTypes = ['image/png', 'image/jpeg', 'image/gif', 'image/webp'] as const;
export type ImageMimeType = (typeof imageMimeTypes)[number];

/** 貼上或拖入的圖片，交給主機保存為內嵌附件。 */
export interface PastedImage {
  readonly name: string;
  readonly mimeType: ImageMimeType;
  /** Base64（不含 data: 前綴）。 */
  readonly data: string;
}

/** 單一圖片的上限（解碼後的位元組）。 */
export const maxImageBytes = 10 * 1024 * 1024;

export interface ConvertOptions {
  /**
   * 是否保留以 Content-ID 參照的圖片（`cid:`）。匯入草稿與把引文改為可編輯時，參照的是草稿自己的內嵌附件，所以保留；
   * 貼上時剪貼簿中的 `cid:` 不屬於這份草稿，與遠端圖片一樣丟棄。
   */
  readonly keepContentIds: boolean;
}

export interface ConvertedHtml {
  readonly body: HTMLElement;
  readonly report: PasteReport;
  readonly images: readonly PastedImage[];
}

interface Counters {
  flattenedTables: number;
  droppedImages: number;
  droppedElements: number;
}

/** 整個移除、不算遺失內容的元素（中繼資料、指令碼、樣式）。 */
const silentTags = new Set([
  'SCRIPT', 'STYLE', 'META', 'TITLE', 'LINK', 'BASE', 'NOSCRIPT', 'TEMPLATE', 'XML', 'COLGROUP', 'COL', 'PARAM', 'SOURCE', 'TRACK', 'HEAD',
  // Word 的段落標記佔位（內容只有不換行空白）
  'O:P',
]);

/** 連同內容移除而且會被回報的元素：使用者看得到、但 schema 無法保留的內容。 */
const droppedTags = new Set([
  'IFRAME', 'FRAME', 'FRAMESET', 'OBJECT', 'EMBED', 'APPLET', 'VIDEO', 'AUDIO', 'CANVAS', 'SVG', 'MATH',
  'INPUT', 'SELECT', 'TEXTAREA', 'MAP', 'CAPTION', 'PROGRESS', 'METER', 'DIALOG', 'PORTAL',
]);

/** 當作一般區塊容器的元素：改為 div，保留區塊的分界。 */
const containerTags = new Set([
  'SECTION', 'ARTICLE', 'HEADER', 'FOOTER', 'MAIN', 'ASIDE', 'NAV', 'FIGURE', 'FIGCAPTION', 'ADDRESS', 'DL', 'DT', 'DD',
  'CENTER', 'DETAILS', 'SUMMARY', 'FIELDSET', 'LEGEND', 'FORM', 'HGROUP', 'MENU',
]);

/** 轉換之後保留的元素；其他元素拆掉外殼、保留內容。 */
const keptTags = new Set([
  'P', 'BR', 'STRONG', 'B', 'EM', 'I', 'U', 'S', 'STRIKE', 'DEL', 'CODE', 'A', 'SPAN', 'UL', 'OL', 'LI', 'BLOCKQUOTE', 'PRE', 'HR',
  'TABLE', 'TR', 'TD', 'TH', 'IMG', 'DIV',
]);

const blockTags = new Set([
  'P', 'DIV', 'UL', 'OL', 'LI', 'BLOCKQUOTE', 'PRE', 'TABLE', 'TBODY', 'THEAD', 'TFOOT', 'TR', 'TD', 'TH', 'HR', 'IMG',
  'H1', 'H2', 'H3', 'H4', 'H5', 'H6', ...containerTags,
]);

const monospaceFonts = /courier|consolas|monaco|menlo|lucida console|monospace|cascadia (?:code|mono)|source code|fira (?:code|mono)/i;

// ---- 樣式 ----

/** 解析行內樣式。不用瀏覽器的 CSSOM，因為它會丟掉 mso- 開頭的 Office 專用屬性。後面的宣告覆寫前面的。 */
export function parseStyle(text: string | null): Map<string, string> {
  const declarations = new Map<string, string>();
  for (const part of (text ?? '').split(';')) {
    const colon = part.indexOf(':');
    if (colon <= 0) {
      continue;
    }
    const name = part.slice(0, colon).trim().toLowerCase();
    const value = part.slice(colon + 1).trim().replace(/\s*!important$/i, '').toLowerCase();
    if (name !== '' && value !== '') {
      declarations.set(name, value);
    }
  }
  return declarations;
}

function styleOf(element: Element): Map<string, string> {
  return parseStyle(element.getAttribute('style'));
}

function lengthToPixels(value: string, base = 16): number | undefined {
  const match = /^(-?[0-9]*\.?[0-9]+)(px|pt|em|rem|%|in|cm|mm)?$/.exec(value.trim());
  if (match === null) {
    return undefined;
  }
  const number = Number(match[1]);
  switch (match[2]) {
    case undefined:
    case 'px':
      return number;
    case 'pt':
      return (number * 4) / 3;
    case 'em':
    case 'rem':
      return number * base;
    case '%':
      return (number / 100) * base;
    case 'in':
      return number * 96;
    case 'cm':
      return (number * 96) / 2.54;
    case 'mm':
      return (number * 96) / 25.4;
    default:
      return undefined;
  }
}

function isHidden(element: Element): boolean {
  if (element.hasAttribute('hidden')) {
    return true;
  }
  const style = styleOf(element);
  const zero = (name: string): boolean => {
    const value = style.get(name);
    return value !== undefined && lengthToPixels(value) === 0;
  };
  return (
    style.get('display') === 'none' ||
    style.get('visibility') === 'hidden' ||
    style.get('mso-hide') === 'all' ||
    style.get('opacity') === '0' ||
    zero('font-size') ||
    (zero('max-height') && style.get('overflow') === 'hidden') ||
    (zero('width') && zero('height'))
  );
}

const namedColors: Readonly<Record<string, readonly [number, number, number]>> = {
  black: [0, 0, 0], windowtext: [0, 0, 0], white: [255, 255, 255], red: [255, 0, 0], green: [0, 128, 0], blue: [0, 0, 255],
  yellow: [255, 255, 0], orange: [255, 165, 0], purple: [128, 0, 128], gray: [128, 128, 128], grey: [128, 128, 128],
  navy: [0, 0, 128], maroon: [128, 0, 0], teal: [0, 128, 128], olive: [128, 128, 0], silver: [192, 192, 192],
  lime: [0, 255, 0], aqua: [0, 255, 255], fuchsia: [255, 0, 255], brown: [165, 42, 42], pink: [255, 192, 203],
};

export function parseCssColor(value: string): readonly [number, number, number] | undefined {
  const text = value.trim().toLowerCase();
  const named = namedColors[text];
  if (named !== undefined) {
    return named;
  }
  const hex = /^#([0-9a-f]{3,8})$/.exec(text)?.[1];
  if (hex !== undefined) {
    if (hex.length === 3 || hex.length === 4) {
      return [0, 1, 2].map((index) => parseInt((hex[index] ?? '0').repeat(2), 16)) as unknown as readonly [number, number, number];
    }
    if (hex.length === 6 || hex.length === 8) {
      return [0, 2, 4].map((index) => parseInt(hex.slice(index, index + 2), 16)) as unknown as readonly [number, number, number];
    }
    return undefined;
  }
  const rgb = /^rgba?\(\s*([0-9.]+%?)[\s,]+([0-9.]+%?)[\s,]+([0-9.]+%?)/.exec(text);
  if (rgb !== null) {
    const channel = (part: string | undefined): number => {
      const raw = part ?? '0';
      const number = raw.endsWith('%') ? (Number(raw.slice(0, -1)) * 255) / 100 : Number(raw);
      return Math.max(0, Math.min(255, Math.round(number)));
    };
    return [channel(rgb[1]), channel(rgb[2]), channel(rgb[3])];
  }
  return undefined;
}

function luminance([red, green, blue]: readonly [number, number, number]): number {
  const linear = (channel: number): number => {
    const value = channel / 255;
    return value <= 0.03928 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4;
  };
  return 0.2126 * linear(red) + 0.7152 * linear(green) + 0.0722 * linear(blue);
}

/** 把任意色彩對應到色盤中最接近的一色；近黑與近白（一般的文字色與背景色）不保留。 */
export function paletteColorFor(value: string): ColorName | undefined {
  const rgb = parseCssColor(value);
  if (rgb === undefined) {
    return undefined;
  }
  const light = luminance(rgb);
  if (light < 0.04 || light > 0.85) {
    return undefined;
  }
  let best: ColorName | undefined;
  let bestDistance = Number.POSITIVE_INFINITY;
  for (const name of colorNames) {
    const candidate = parseCssColor(palette[name].light);
    if (candidate === undefined) {
      continue;
    }
    const distance = (candidate[0] - rgb[0]) ** 2 + (candidate[1] - rgb[1]) ** 2 + (candidate[2] - rgb[2]) ** 2;
    if (distance < bestDistance) {
      bestDistance = distance;
      best = name;
    }
  }
  return best;
}

/** 字級對應到小、大、特大；接近預設值的字級不保留。 */
export function fontSizeFor(value: string): FontSize | undefined {
  // small 是 Gmail 的標準字級，與 medium 一樣視為預設值
  const keywords: Readonly<Record<string, FontSize | null>> = {
    'xx-small': 'small', 'x-small': 'small', smaller: 'small', small: null, medium: null,
    large: 'large', larger: 'large', 'x-large': 'huge', 'xx-large': 'huge', 'xxx-large': 'huge',
  };
  const keyword = keywords[value];
  if (keyword !== undefined) {
    return keyword ?? undefined;
  }
  const pixels = lengthToPixels(value);
  if (pixels === undefined || pixels <= 0) {
    return undefined;
  }
  if (pixels < 12.5) {
    return 'small';
  }
  if (pixels <= 16.5) {
    return undefined;
  }
  return pixels < 21 ? 'large' : 'huge';
}

/** 舊式 font 元素的 size（1～7）。 */
function fontElementSize(value: string | null): FontSize | undefined {
  switch (value?.trim()) {
    case '1':
    case '2':
    case '-1':
    case '-2':
      return 'small';
    case '4':
    case '5':
    case '+1':
    case '+2':
      return 'large';
    case '6':
    case '7':
    case '+3':
    case '+4':
      return 'huge';
    default:
      return undefined;
  }
}

// ---- DOM 工具 ----

function elements(root: Element, selector = '*'): Element[] {
  return Array.from(root.querySelectorAll(selector));
}

function unwrap(element: Element): void {
  element.replaceWith(...Array.from(element.childNodes));
}

function rename(element: Element, tag: string): Element {
  const replacement = element.ownerDocument.createElement(tag);
  for (const attribute of Array.from(element.attributes)) {
    replacement.setAttribute(attribute.name, attribute.value);
  }
  replacement.append(...Array.from(element.childNodes));
  element.replaceWith(replacement);
  return replacement;
}

function isBlockElement(node: Node): node is Element {
  return node.nodeType === 1 && blockTags.has((node as Element).tagName);
}

function hasBlockChild(element: Element): boolean {
  return Array.from(element.childNodes).some(isBlockElement);
}

function isInsidePre(element: Element): boolean {
  return element.closest('pre') !== null;
}

/** 區塊的文字：換行元素成為換行，原始碼中的換行（排版用的軟換行）與不換行空白成為空白。 */
function blockText(element: Element): string {
  let text = '';
  const visit = (node: Node): void => {
    if (node.nodeType === 3) {
      text += (node.nodeValue ?? '').replace(/[\r\n]+/g, ' ').replace(/\u00a0/g, ' ');
    } else if (node.nodeType === 1) {
      if ((node as Element).tagName === 'BR') {
        text += '\n';
        return;
      }
      node.childNodes.forEach(visit);
    }
  };
  element.childNodes.forEach(visit);
  return text;
}

/** 預先格式化區塊的文字：保留原本的換行，換行元素也成為換行。 */
function preText(element: Element): string {
  let text = '';
  const visit = (node: Node): void => {
    if (node.nodeType === 3) {
      text += (node.nodeValue ?? '').replace(/\r\n?/g, '\n').replace(/\u00a0/g, ' ');
    } else if (node.nodeType === 1) {
      if ((node as Element).tagName === 'BR') {
        text += '\n';
        return;
      }
      node.childNodes.forEach(visit);
    }
  };
  element.childNodes.forEach(visit);
  return text;
}

// ---- 轉換步驟 ----

function removeComments(root: Element): void {
  const walker = root.ownerDocument.createTreeWalker(root, 128);
  const comments: Node[] = [];
  for (let node = walker.nextNode(); node !== null; node = walker.nextNode()) {
    comments.push(node);
  }
  for (const comment of comments) {
    comment.parentNode?.removeChild(comment);
  }
}

function removeSilentAndHidden(root: Element): void {
  for (const element of elements(root)) {
    if (!element.isConnected) {
      continue;
    }
    if (silentTags.has(element.tagName.toUpperCase()) || isHidden(element)) {
      element.remove();
    }
  }
}

function decodedSize(base64: string): number {
  const padding = base64.endsWith('==') ? 2 : base64.endsWith('=') ? 1 : 0;
  return Math.floor((base64.length * 3) / 4) - padding;
}

function imageName(mimeType: ImageMimeType): string {
  const extension = { 'image/png': 'png', 'image/jpeg': 'jpg', 'image/gif': 'gif', 'image/webp': 'webp' }[mimeType];
  return `image.${extension}`;
}

/** 解析 data: 網址形式的圖片；不是允許的格式或超過上限時傳回 undefined。 */
export function readDataImage(source: string): PastedImage | undefined {
  const match = /^data:(image\/(?:png|jpeg|gif|webp));base64,([A-Za-z0-9+/=\s]+)$/i.exec(source.trim());
  if (match === null) {
    return undefined;
  }
  const mimeType = (match[1] ?? '').toLowerCase() as ImageMimeType;
  const data = (match[2] ?? '').replace(/\s+/g, '');
  if (data.length === 0 || decodedSize(data) > maxImageBytes) {
    return undefined;
  }
  return { name: imageName(mimeType), mimeType, data };
}

function dimensionOf(element: Element, name: 'width' | 'height'): number | undefined {
  const fromStyle = styleOf(element).get(name);
  const value = fromStyle === undefined ? element.getAttribute(name) : fromStyle;
  if (value === null) {
    return undefined;
  }
  const pixels = lengthToPixels(value);
  return pixels === undefined ? undefined : Math.round(pixels);
}

function processImages(root: Element, options: ConvertOptions, counters: Counters, images: PastedImage[]): void {
  for (const picture of elements(root, 'picture')) {
    unwrap(picture);
  }
  for (const image of elements(root, 'img')) {
    const width = dimensionOf(image, 'width');
    const height = dimensionOf(image, 'height');
    // 寬高皆為 1 像素（或更小）的圖片是追蹤像素，不是內容
    if (width !== undefined && height !== undefined && width <= 1 && height <= 1) {
      image.remove();
      continue;
    }
    const source = (image.getAttribute('src') ?? '').trim();
    if (options.keepContentIds && /^cid:/i.test(source) && isContentId(source.slice(4))) {
      const kept = image.ownerDocument.createElement('img');
      kept.setAttribute('data-cid', source.slice(4));
      kept.setAttribute('alt', (image.getAttribute('alt') ?? '').slice(0, 1000));
      if (width !== undefined && width >= 1) {
        kept.setAttribute('width', String(width));
      }
      if (height !== undefined && height >= 1) {
        kept.setAttribute('height', String(height));
      }
      image.replaceWith(kept);
      continue;
    }
    const pasted = /^data:/i.test(source) ? readDataImage(source) : undefined;
    if (pasted === undefined) {
      counters.droppedImages += 1;
    } else {
      images.push(pasted);
    }
    image.remove();
  }
}

/** 語意上的區塊容器改為 div；置中的 center 改以對齊樣式表示。 */
function renameContainers(root: Element): void {
  for (const element of elements(root)) {
    if (!containerTags.has(element.tagName)) {
      continue;
    }
    const renamed = rename(element, 'div');
    if (element.tagName === 'CENTER') {
      renamed.setAttribute('style', `text-align:center;${renamed.getAttribute('style') ?? ''}`);
    }
  }
}

function removeDropped(root: Element, counters: Counters): void {
  for (const element of elements(root)) {
    if (element.isConnected && droppedTags.has(element.tagName.toUpperCase())) {
      counters.droppedElements += 1;
      element.remove();
    }
  }
}

interface WordListItem {
  readonly element: Element;
  readonly level: number;
  readonly ordered: boolean;
  readonly start: number | undefined;
}

/** Word 以樣式標示的清單項目（mso-list），項目符號在 mso-list:Ignore 的元素中。 */
function readWordListItem(element: Element): WordListItem | undefined {
  const list = styleOf(element).get('mso-list');
  if (list === undefined || !/l\d+\s+level\d+/.test(list)) {
    return undefined;
  }
  const level = Number(/level(\d+)/.exec(list)?.[1] ?? '1');
  let marker = '';
  for (const candidate of elements(element)) {
    if (candidate.isConnected && styleOf(candidate).get('mso-list') === 'ignore') {
      marker += candidate.textContent;
      candidate.remove();
    }
  }
  const trimmed = marker.replace(/[\s\u00a0]+/g, '');
  const numbered = /^\(?([0-9]+|[a-z]|[ivxlcdm]+)[.)]/i.exec(trimmed);
  const start = numbered !== null && /^[0-9]+$/.test(numbered[1] ?? '') ? Number(numbered[1]) : undefined;
  return { element, level: Number.isInteger(level) && level >= 1 ? level : 1, ordered: numbered !== null, start };
}

function convertWordLists(root: Element): void {
  const doc = root.ownerDocument;
  const handled = new Set<Element>();
  for (const candidate of elements(root, 'p, div, h1, h2, h3, h4, h5, h6, li')) {
    if (handled.has(candidate) || !candidate.isConnected || styleOf(candidate).get('mso-list') === undefined) {
      continue;
    }
    // 收集連續的清單段落（中間只隔著空白文字）
    const run: WordListItem[] = [];
    let node: Node | null = candidate;
    while (node !== null) {
      if (node.nodeType === 3 && (node.nodeValue ?? '').trim() === '') {
        node = node.nextSibling;
        continue;
      }
      if (node.nodeType !== 1) {
        break;
      }
      const item = readWordListItem(node as Element);
      if (item === undefined) {
        break;
      }
      run.push(item);
      handled.add(item.element);
      node = node.nextSibling;
    }
    if (run.length === 0) {
      continue;
    }
    const stack: { level: number; list: Element; lastItem: Element | undefined }[] = [];
    const anchor = doc.createElement('div');
    candidate.before(anchor);
    for (const item of run) {
      while (stack.length > 0 && (stack.at(-1)?.level ?? 0) > item.level) {
        stack.pop();
      }
      let top = stack.at(-1);
      if (top === undefined || top.level < item.level) {
        const list = doc.createElement(item.ordered ? 'ol' : 'ul');
        if (item.ordered && item.start !== undefined && item.start !== 1) {
          list.setAttribute('start', String(item.start));
        }
        if (top?.lastItem !== undefined) {
          top.lastItem.append(list);
        } else if (top === undefined) {
          anchor.append(list);
        } else {
          // 跳級的巢狀清單沒有可以掛的上層項目，放在上層清單的新項目中
          const holder = doc.createElement('li');
          top.list.append(holder);
          holder.append(list);
        }
        top = { level: item.level, list, lastItem: undefined };
        stack.push(top);
      }
      const listItem = doc.createElement('li');
      const paragraph = doc.createElement('p');
      paragraph.append(...Array.from(item.element.childNodes));
      listItem.append(paragraph);
      top.list.append(listItem);
      top.lastItem = listItem;
      item.element.remove();
    }
    anchor.replaceWith(...Array.from(anchor.childNodes));
  }
}

function convertHeadings(root: Element): void {
  for (const heading of elements(root, 'h1, h2, h3, h4, h5, h6')) {
    const doc = root.ownerDocument;
    const paragraph = rename(heading, 'p');
    const strong = doc.createElement('strong');
    strong.append(...Array.from(paragraph.childNodes));
    const size: FontSize | undefined = heading.tagName === 'H1' ? 'huge' : heading.tagName === 'H2' ? 'large' : undefined;
    if (size === undefined) {
      paragraph.append(strong);
    } else {
      const span = doc.createElement('span');
      span.className = sizeClass(size);
      span.append(strong);
      paragraph.append(span);
    }
  }
}

function hasMonospaceFont(element: Element): boolean {
  if (['CODE', 'TT', 'KBD', 'SAMP'].includes(element.tagName)) {
    return true;
  }
  const family = styleOf(element).get('font-family') ?? (element.tagName === 'FONT' ? element.getAttribute('face') : null);
  return family !== null && monospaceFonts.test(family);
}

/** 段落中所有文字都在等寬字型的範圍內。 */
function isMonospaceBlock(block: Element): boolean {
  const walker = block.ownerDocument.createTreeWalker(block, 4);
  let found = false;
  for (let node = walker.nextNode(); node !== null; node = walker.nextNode()) {
    if ((node.nodeValue ?? '').replace(/[\s\u00a0]/g, '') === '') {
      continue;
    }
    found = true;
    let ancestor: Element | null = node.parentElement;
    let monospace = false;
    while (ancestor !== null) {
      if (hasMonospaceFont(ancestor)) {
        monospace = true;
        break;
      }
      if (ancestor === block) {
        break;
      }
      ancestor = ancestor.parentElement;
    }
    if (!monospace) {
      return false;
    }
  }
  return found;
}

function convertMonospace(root: Element): void {
  const doc = root.ownerDocument;
  for (const pre of elements(root, 'pre')) {
    pre.textContent = preText(pre);
  }
  for (const block of elements(root, 'p, div')) {
    if (!block.isConnected || hasBlockChild(block) || isInsidePre(block) || !isMonospaceBlock(block)) {
      continue;
    }
    const lines = [blockText(block)];
    let next = block.nextElementSibling;
    while (next !== null && ['P', 'DIV'].includes(next.tagName) && !hasBlockChild(next) && isMonospaceBlock(next)) {
      lines.push(blockText(next));
      const following = next.nextElementSibling;
      next.remove();
      next = following;
    }
    const pre = doc.createElement('pre');
    pre.textContent = lines.join('\n');
    block.replaceWith(pre);
  }
}

function directRows(table: Element): Element[] {
  return Array.from(table.children).flatMap((child) =>
    child.tagName === 'TR' ? [child] : ['THEAD', 'TBODY', 'TFOOT'].includes(child.tagName) ? Array.from(child.children).filter((row) => row.tagName === 'TR') : [],
  );
}

function directCells(row: Element): Element[] {
  return Array.from(row.children).filter((cell) => cell.tagName === 'TD' || cell.tagName === 'TH');
}

function spanValue(cell: Element, name: string): number {
  const value = Number(cell.getAttribute(name) ?? '1');
  return Number.isSafeInteger(value) && value >= 1 && value <= 1000 ? value : 1;
}

/**
 * 表格轉為表格節點。巢狀表格（儲存格中的表格）與只有一個儲存格的表格（多半是版面配置用的外框）
 * 攤平成一般區塊並計數；其餘表格只保留列、儲存格與合併的列數、欄數。
 */
function convertTables(root: Element, counters: Counters): void {
  const doc = root.ownerDocument;
  for (const table of elements(root, 'table').reverse()) {
    if (!table.isConnected) {
      continue;
    }
    const rows = directRows(table);
    const cells = rows.flatMap(directCells);
    const outer = table.parentElement?.closest('table') ?? null;
    if (outer !== null || cells.length <= 1) {
      const flattened = doc.createElement('div');
      for (const cell of cells) {
        const block = doc.createElement('div');
        block.append(...Array.from(cell.childNodes));
        flattened.append(block);
      }
      table.replaceWith(flattened);
      counters.flattenedTables += 1;
      continue;
    }
    const normalized = doc.createElement('table');
    for (const row of rows) {
      const rowCells = directCells(row);
      if (rowCells.length === 0) {
        continue;
      }
      const newRow = doc.createElement('tr');
      for (const cell of rowCells) {
        const newCell = doc.createElement(cell.tagName === 'TH' ? 'th' : 'td');
        const colspan = spanValue(cell, 'colspan');
        const rowspan = spanValue(cell, 'rowspan');
        if (colspan !== 1) {
          newCell.setAttribute('colspan', String(colspan));
        }
        if (rowspan !== 1) {
          newCell.setAttribute('rowspan', String(rowspan));
        }
        newCell.setAttribute('style', cell.getAttribute('style') ?? '');
        newCell.append(...Array.from(cell.childNodes));
        newRow.append(newCell);
      }
      normalized.append(newRow);
    }
    table.replaceWith(normalized);
  }
}

interface InlineFormat {
  bold?: boolean;
  italic?: boolean;
  underline?: boolean;
  strike?: boolean;
  color?: ColorName;
  size?: FontSize;
}

function inlineFormatOf(element: Element): InlineFormat {
  const style = styleOf(element);
  const format: InlineFormat = {};
  const weight = style.get('font-weight');
  if (weight !== undefined) {
    format.bold = weight === 'bold' || weight === 'bolder' || Number(weight) >= 600;
  }
  const fontStyle = style.get('font-style');
  if (fontStyle !== undefined) {
    format.italic = fontStyle === 'italic' || fontStyle === 'oblique';
  }
  const decoration = `${style.get('text-decoration') ?? ''} ${style.get('text-decoration-line') ?? ''}`;
  if (decoration.includes('underline')) {
    format.underline = true;
  }
  if (decoration.includes('line-through')) {
    format.strike = true;
  }
  const color = style.get('color') ?? (element.tagName === 'FONT' ? element.getAttribute('color') : null) ?? undefined;
  // 連結自己的顏色（例如 Word 的超連結樣式）只是連結的外觀，不是使用者指定的文字色
  if (color !== undefined && element.closest('a') === null) {
    format.color = paletteColorFor(color);
  }
  const size = style.get('font-size');
  if (size !== undefined) {
    format.size = fontSizeFor(size);
  } else if (element.tagName === 'FONT') {
    format.size = fontElementSize(element.getAttribute('size'));
  }
  return format;
}

function styleText(format: InlineFormat): string {
  const parts: string[] = [];
  if (format.bold !== undefined) {
    parts.push(`font-weight:${format.bold ? 'bold' : 'normal'}`);
  }
  if (format.italic !== undefined) {
    parts.push(`font-style:${format.italic ? 'italic' : 'normal'}`);
  }
  const decorations = [format.underline === true ? 'underline' : '', format.strike === true ? 'line-through' : ''].filter((value) => value !== '');
  if (decorations.length > 0) {
    parts.push(`text-decoration:${decorations.join(' ')}`);
  }
  if (format.color !== undefined) {
    parts.push(`color:${palette[format.color].light}`);
  }
  if (format.size !== undefined) {
    parts.push(`font-size:${{ small: '10px', large: '18px', huge: '24px' }[format.size]}`);
  }
  return parts.join(';');
}

function wrapNodes(nodes: readonly Node[], format: InlineFormat, tag: string): void {
  const first = nodes[0];
  if (first === undefined) {
    return;
  }
  const doc = first.ownerDocument;
  if (doc === null) {
    return;
  }
  const wrappers: Element[] = [];
  if (format.bold === true && tag !== 'B' && tag !== 'STRONG') {
    wrappers.push(doc.createElement('strong'));
  }
  if (format.italic === true && tag !== 'I' && tag !== 'EM') {
    wrappers.push(doc.createElement('em'));
  }
  if (format.underline === true && tag !== 'U') {
    wrappers.push(doc.createElement('u'));
  }
  if (format.strike === true && !['S', 'STRIKE', 'DEL'].includes(tag)) {
    wrappers.push(doc.createElement('s'));
  }
  if (format.color !== undefined) {
    const span = doc.createElement('span');
    span.className = colorClass(format.color);
    wrappers.push(span);
  }
  if (format.size !== undefined) {
    const span = doc.createElement('span');
    span.className = sizeClass(format.size);
    wrappers.push(span);
  }
  const outer = wrappers[0];
  if (outer === undefined) {
    return;
  }
  first.parentNode?.insertBefore(outer, first);
  let inner = outer;
  for (const wrapper of wrappers.slice(1)) {
    inner.append(wrapper);
    inner = wrapper;
  }
  inner.append(...nodes);
}

/**
 * 把行內樣式改寫成標記用的元素與類別。區塊元素的格式往下推給子區塊（子區塊自己的宣告優先），
 * 直接位於區塊中的行內內容以包裝元素表示，因為一個元素在解析時只能對應一種節點或標記。
 */
function convertInlineStyles(root: Element): void {
  for (const element of elements(root)) {
    if (!element.isConnected || isInsidePre(element)) {
      continue;
    }
    const format = inlineFormatOf(element);
    const tag = element.tagName;
    if ((tag === 'B' || tag === 'STRONG') && format.bold === false) {
      // Google 文件會以 font-weight:normal 的粗體元素包住整段內容
      element.removeAttribute('style');
      unwrap(element);
      continue;
    }
    if ((tag === 'I' || tag === 'EM') && format.italic === false) {
      element.removeAttribute('style');
      unwrap(element);
      continue;
    }
    const children = Array.from(element.childNodes);
    if (hasBlockChild(element)) {
      const inherited = styleText(format);
      let run: Node[] = [];
      const flush = (): void => {
        wrapNodes(run, format, tag);
        run = [];
      };
      for (const child of children) {
        if (isBlockElement(child)) {
          flush();
          if (inherited !== '') {
            child.setAttribute('style', `${inherited};${child.getAttribute('style') ?? ''}`);
          }
        } else {
          run.push(child);
        }
      }
      flush();
    } else {
      wrapNodes(children, format, tag);
    }
  }
}

function alignmentOf(element: Element): 'center' | 'right' | undefined {
  const value = styleOf(element).get('text-align') ?? element.getAttribute('align')?.toLowerCase();
  if (value === 'center' || value === 'right') {
    return value;
  }
  return undefined;
}

function indentOf(element: Element): number {
  const style = styleOf(element);
  const value = style.get('margin-left') ?? style.get('padding-left');
  const pixels = value === undefined ? undefined : lengthToPixels(value);
  if (pixels === undefined || pixels <= 0) {
    return 0;
  }
  return Math.max(0, Math.min(maxIndent, Math.round(pixels / 40)));
}

/** 段落的對齊與縮排記為類別；有子區塊的容器把對齊推給子區塊。 */
function convertParagraphStyles(root: Element): void {
  for (const element of elements(root, 'p, div')) {
    const align = alignmentOf(element);
    if (hasBlockChild(element)) {
      if (align !== undefined) {
        for (const child of Array.from(element.children)) {
          if (['P', 'DIV'].includes(child.tagName) && alignmentOf(child) === undefined) {
            child.setAttribute('style', `text-align:${align};${child.getAttribute('style') ?? ''}`);
          }
        }
      }
      continue;
    }
    const classes = [align === undefined ? undefined : alignClass(align), indentClass(indentOf(element))].filter(
      (name): name is string => name !== undefined,
    );
    element.setAttribute('data-md-class', classes.join(' '));
  }
}

function isWhitespaceText(node: Node): boolean {
  return node.nodeType === 3 && (node.nodeValue ?? '').trim() === '';
}

/** 瀏覽器在區塊結尾放的換行只是讓空區塊有高度，不是內容。 */
function removeTrailingBreaks(root: Element): void {
  for (const block of elements(root, 'p, div, li, td, th, blockquote')) {
    let last = block.lastChild;
    while (last !== null && isWhitespaceText(last)) {
      last = last.previousSibling;
    }
    if (last !== null && last.nodeType === 1 && (last as Element).tagName === 'BR') {
      last.parentNode?.removeChild(last);
    }
  }
}

function hasVisibleContent(element: Element): boolean {
  return element.textContent.replace(/[\s\u00a0\u200b]/g, '') !== '' || element.querySelector('img, br, hr') !== null;
}

/** 沒有子區塊的 div 是一個段落（例如 Gmail 的每一行）；只有空白的段落清空。 */
function normalizeParagraphs(root: Element): void {
  for (const element of elements(root, 'div').reverse()) {
    if (!hasBlockChild(element)) {
      rename(element, 'p');
    }
  }
  for (const paragraph of elements(root, 'p')) {
    if (!hasVisibleContent(paragraph)) {
      paragraph.replaceChildren();
    }
  }
}

const allowedClassPattern = /^md-(?:align-(?:center|right)|indent-[1-4]|color-c(?:[1-9]|10)|size-(?:small|large|huge))$/;

/** 只保留 schema 會用到的元素與屬性；不認得的元素拆掉外殼、保留內容。 */
function sanitize(root: Element): void {
  for (const element of elements(root)) {
    if (!element.isConnected) {
      continue;
    }
    const current = element;
    const tag = current.tagName;
    if (!keptTags.has(tag)) {
      unwrap(current);
      continue;
    }
    const pending = current.getAttribute('data-md-class') ?? '';
    const classes = `${current.getAttribute('class') ?? ''} ${pending}`
      .split(/\s+/)
      .filter((name) => allowedClassPattern.test(name));
    const keep: Record<string, string> = {};
    if (tag === 'A') {
      const href = current.getAttribute('href');
      if (href === null || !isAllowedHref(href)) {
        unwrap(current);
        continue;
      }
      keep.href = href.trim();
    } else if (tag === 'OL') {
      const start = current.getAttribute('start');
      if (start !== null && /^[1-9][0-9]{0,5}$/.test(start)) {
        keep.start = start;
      }
    } else if (tag === 'TD' || tag === 'TH') {
      for (const name of ['colspan', 'rowspan']) {
        const value = current.getAttribute(name);
        if (value !== null) {
          keep[name] = value;
        }
      }
    } else if (tag === 'IMG') {
      const cid = current.getAttribute('data-cid');
      if (cid === null) {
        current.remove();
        continue;
      }
      keep['data-cid'] = cid;
      for (const name of ['alt', 'width', 'height']) {
        const value = current.getAttribute(name);
        if (value !== null) {
          keep[name] = value;
        }
      }
    }
    for (const attribute of Array.from(current.attributes)) {
      current.removeAttribute(attribute.name);
    }
    for (const [name, value] of Object.entries(keep)) {
      current.setAttribute(name, value);
    }
    if ((tag === 'P' || tag === 'SPAN') && classes.length > 0) {
      current.setAttribute('class', classes.join(' '));
    }
    if (tag === 'SPAN' && classes.length === 0) {
      unwrap(current);
    }
  }
}

/**
 * 轉換 HTML：解析、套用轉換規則並只保留允許的元素與屬性。
 * 傳回的 body 屬於惰性文件，只用來交給 schema 解析，不會插入編輯器頁面。
 */
export function convertHtml(html: string, options: ConvertOptions): ConvertedHtml {
  const parsed = new DOMParser().parseFromString(html, 'text/html');
  const body = parsed.body;
  const counters: Counters = { flattenedTables: 0, droppedImages: 0, droppedElements: 0 };
  const images: PastedImage[] = [];
  removeComments(parsed.documentElement);
  removeSilentAndHidden(body);
  processImages(body, options, counters, images);
  removeDropped(body, counters);
  renameContainers(body);
  convertWordLists(body);
  convertHeadings(body);
  convertMonospace(body);
  convertTables(body, counters);
  convertInlineStyles(body);
  convertParagraphStyles(body);
  removeTrailingBreaks(body);
  normalizeParagraphs(body);
  sanitize(body);
  return { body, report: { ...counters }, images };
}

function isEmptyParagraph(node: ProseMirrorNode): boolean {
  return node.type.name === 'paragraph' && node.content.size === 0;
}

/** 段落結尾的換行在瀏覽器中不佔一行（後面接著區塊的分界），去掉它；只有換行的段落因此成為空段落。 */
function withoutTrailingBreak(node: ProseMirrorNode): ProseMirrorNode {
  if (node.type.name !== 'paragraph' || node.lastChild?.type.name !== 'hardBreak') {
    return node;
  }
  return node.copy(node.content.cut(0, node.content.size - 1));
}

/** 連續的空段落合併為一個（保留最後一個），容器內也一樣。 */
export function collapseEmptyParagraphs(fragment: Fragment): Fragment {
  const nodes: ProseMirrorNode[] = [];
  fragment.forEach((child) => {
    nodes.push(withoutTrailingBreak(child));
  });
  const children: ProseMirrorNode[] = [];
  nodes.forEach((child, index) => {
    const next = nodes[index + 1];
    if (isEmptyParagraph(child) && next !== undefined && isEmptyParagraph(next)) {
      return;
    }
    children.push(child.isTextblock || child.isLeaf ? child : child.copy(collapseEmptyParagraphs(child.content)));
  });
  return Fragment.from(children);
}

export interface ParsedSlice {
  readonly slice: Slice;
  readonly report: PasteReport;
  readonly images: readonly PastedImage[];
}

/**
 * 貼上的 HTML 轉為可以插入游標處的片段。兩端盡量開放，讓單行內容併入目前的段落；
 * 但不打開表格這類隔離的節點，表格整個成為新的區塊，不會拆散到目前的段落中。
 */
export function htmlToSlice(html: string, schema: Schema, options: ConvertOptions): ParsedSlice {
  const converted = convertHtml(html, options);
  const parsed = SchemaParser.fromSchema(schema).parseSlice(converted.body);
  return { slice: Slice.maxOpen(collapseEmptyParagraphs(parsed.content), false), report: converted.report, images: converted.images };
}

export interface ParsedBlocks {
  readonly content: Fragment;
  readonly report: PasteReport;
  readonly images: readonly PastedImage[];
}

/** HTML 轉為一串完整的區塊（匯入整份文件、把引文改為可編輯）。 */
export function htmlToBlocks(html: string, schema: Schema, options: ConvertOptions): ParsedBlocks {
  const converted = convertHtml(html, options);
  const doc = SchemaParser.fromSchema(schema).parse(converted.body);
  return { content: collapseEmptyParagraphs(doc.content), report: converted.report, images: converted.images };
}

const singleUrl = /^(?:https?:\/\/|mailto:)\S+$/i;

/** 純文字的換行正規化為 LF，每行一個段落；整段是單一網址時成為連結。 */
export function plainTextToSlice(text: string, schema: Schema): Slice {
  const normalized = text.replace(/\r\n?/g, '\n');
  const paragraph = schema.nodes.paragraph;
  if (paragraph === undefined) {
    return Slice.empty;
  }
  const link = schema.marks.link;
  const trimmed = normalized.trim();
  if (link !== undefined && singleUrl.test(trimmed) && isAllowedHref(trimmed)) {
    return new Slice(Fragment.from(paragraph.create(null, schema.text(trimmed, [link.create({ href: trimmed })]))), 1, 1);
  }
  const lines = normalized.split('\n');
  const paragraphs = lines.map((line) => paragraph.create(null, line === '' ? null : schema.text(line)));
  return new Slice(Fragment.from(paragraphs), 1, 1);
}

/** 純文字的每一行成為一個段落（完整的區塊）。 */
export function linesToParagraphs(lines: readonly string[], schema: Schema): ProseMirrorNode[] {
  const paragraph = schema.nodes.paragraph;
  if (paragraph === undefined) {
    return [];
  }
  return lines.map((line) => paragraph.create(null, line === '' ? null : schema.text(line)));
}
