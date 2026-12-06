// 信內尋找的比對：把郵件文件中可見的文字節點接成一份正規化的文字，在其中尋找查詢的值，再把命中對回原文的範圍。
// 正規化是 NFKC（全形與半形等價）後轉成小寫；連續的空白合併成一個空白；預設不顯示的字元（零寬空白、軟連字號）去掉。
// 只走訪文字節點，不讀屬性、樣式與指令碼；區塊元素與換行之間放一個不會被查詢比對到的分隔，命中不會跨段落。

/** 一次尋找最多的命中數；超過時只標示前面這麼多個，並回報已達上限。 */
export const matchLimit = 999;

/** 區塊之間的分隔。查詢裡的空白都正規化成一般空白，所以分隔永遠不會出現在命中之中。 */
const separator = '\n';

const combiningMark = /^\p{M}$/u;
const ignorable = /^\p{Default_Ignorable_Code_Point}$/u;
const whitespace = /^\s$/u;

/** 不尋找其中文字的元素：指令碼、樣式、樣板與表單的輸入內容都不是畫面上的文字。 */
const skippedElements: ReadonlySet<string> = new Set(['script', 'style', 'noscript', 'template', 'textarea', 'select', 'head', 'title']);

/** 開始與結束都會換行的元素；文字跨越它們時視為不同的段落。郵件的樣式可能改變顯示方式，這裡依元素的預設行為判斷。 */
const blockElements: ReadonlySet<string> = new Set([
  'address', 'article', 'aside', 'blockquote', 'body', 'br', 'caption', 'center', 'dd', 'details', 'dialog', 'div', 'dl', 'dt',
  'fieldset', 'figcaption', 'figure', 'footer', 'form', 'h1', 'h2', 'h3', 'h4', 'h5', 'h6', 'header', 'hr', 'li', 'main',
  'nav', 'ol', 'p', 'pre', 'section', 'summary', 'table', 'tbody', 'td', 'tfoot', 'th', 'thead', 'tr', 'ul', 'img',
]);

/**
 * 走訪文件需要的基本操作。郵件可以用與屬性同名的元素（例如 name="body" 的圖片）遮蔽文件或表單上的屬性，
 * 所以呼叫端從乾淨的原型取得這些操作，而不是直接讀取文件上的屬性。
 */
export interface DomAccess {
  /** 文件的 body；沒有時為 null。 */
  body(): Element | null;
  createTreeWalker(root: Node, whatToShow: number): TreeWalker;
  isElement(node: Node): boolean;
  parentNode(node: Node): Node | null;
  localName(element: Element): string;
  /** 元素是否有畫面上的方塊（display:none 之類的元素與它的子孫沒有）。 */
  isRendered(element: Element): boolean;
  createRange(): Range;
}

/** 從原型取得一個屬性的讀取方法，不經過物件本身（物件上同名的屬性遮蔽不了它）。 */
export function prototypeGetter(prototype: object, name: string): (target: unknown) => unknown {
  const descriptor = Object.getOwnPropertyDescriptor(prototype, name);
  if (descriptor?.get === undefined) {
    throw new Error(`The DOM prototype has no '${name}' property.`);
  }
  const accessor = descriptor as { get(this: unknown): unknown };
  return (target) => accessor.get.call(target);
}

/** 以一個視窗的原型建立文件的基本操作；不認得畫面狀態的環境（測試的文件模型）一律視為可見。 */
export function domAccess(view: typeof globalThis, document: Document): DomAccess {
  const body = prototypeGetter(view.Document.prototype, 'body');
  const nodeType = prototypeGetter(view.Node.prototype, 'nodeType');
  const parentNode = prototypeGetter(view.Node.prototype, 'parentNode');
  const localName = prototypeGetter(view.Element.prototype, 'localName');
  const documentPrototype = view.Document.prototype;
  const elementPrototype = view.Element.prototype as Partial<Element>;
  const RangeType = view.Range;
  return {
    body: () => body(document) as Element | null,
    createTreeWalker: (root, whatToShow) => documentPrototype.createTreeWalker.call(document, root, whatToShow),
    isElement: (node) => nodeType(node) === 1,
    parentNode: (node) => parentNode(node) as Node | null,
    localName: (element) => localName(element) as string,
    isRendered: (element) => (elementPrototype.checkVisibility === undefined ? true : elementPrototype.checkVisibility.call(element)),
    createRange: () => new RangeType(),
  };
}

/** 正規化之後的文字，以及每個字元（UTF-16 單位）來自哪一個文字節點的哪一段。分隔的節點是 -1。 */
export interface TextIndex {
  readonly text: string;
  readonly nodes: readonly Text[];
  readonly node: Int32Array;
  readonly start: Int32Array;
  readonly end: Int32Array;
}

/** 一個命中在正規化文字中的範圍 [start, end)。 */
export interface Match {
  readonly start: number;
  readonly end: number;
}

export interface MatchResult {
  /** 依文件順序、互不重疊的命中，最多 matchLimit 個。 */
  readonly matches: readonly Match[];
  /** 文件中的命中超過 matchLimit 個。 */
  readonly truncated: boolean;
}

class IndexBuilder {
  private readonly parts: string[] = [];
  private length = 0;
  private node = new Int32Array(256);
  private start = new Int32Array(256);
  private end = new Int32Array(256);
  /** 上一個輸出的字元是空白或分隔（開頭也算），下一個空白因此不必輸出。 */
  private afterSpace = true;

  /** 加入一段原文；nodeIndex 是它所屬的文字節點，偏移以原文的 UTF-16 單位計。 */
  append(source: string, nodeIndex: number): void {
    let chunkStart = 0;
    let offset = 0;
    for (const character of source) {
      if (offset > chunkStart && !combiningMark.test(character)) {
        this.appendChunk(source.slice(chunkStart, offset), nodeIndex, chunkStart, offset);
        chunkStart = offset;
      }
      offset += character.length;
    }
    if (offset > chunkStart) {
      this.appendChunk(source.slice(chunkStart, offset), nodeIndex, chunkStart, offset);
    }
  }

  /** 段落的邊界；連續的邊界只留一個。 */
  separate(): void {
    if (this.length > 0 && this.parts[this.parts.length - 1] !== separator) {
      this.push(separator, -1, 0, 0);
    }
    this.afterSpace = true;
  }

  build(nodes: readonly Text[]): TextIndex {
    return {
      text: this.parts.join(''),
      nodes,
      node: this.node.subarray(0, this.length),
      start: this.start.subarray(0, this.length),
      end: this.end.subarray(0, this.length),
    };
  }

  /** 一個基底字元與它後面的組合符號一起正規化，結果的每個字元都對回這整段原文。 */
  private appendChunk(chunk: string, nodeIndex: number, start: number, end: number): void {
    for (const character of foldChunk(chunk)) {
      if (whitespace.test(character)) {
        if (!this.afterSpace) {
          this.push(' ', nodeIndex, start, end);
          this.afterSpace = true;
        }
      } else if (!ignorable.test(character)) {
        for (let index = 0; index < character.length; index++) {
          this.push(character.charAt(index), nodeIndex, start, end);
        }
        this.afterSpace = false;
      }
    }
  }

  private push(unit: string, nodeIndex: number, start: number, end: number): void {
    if (this.length === this.node.length) {
      this.node = grow(this.node);
      this.start = grow(this.start);
      this.end = grow(this.end);
    }
    this.parts.push(unit);
    this.node[this.length] = nodeIndex;
    this.start[this.length] = start;
    this.end[this.length] = end;
    this.length += 1;
  }
}

function grow(array: Int32Array<ArrayBuffer>): Int32Array<ArrayBuffer> {
  const next = new Int32Array(array.length * 2);
  next.set(array);
  return next;
}

/** ASCII 與常用的中日韓統一表意文字經 NFKC 與小寫轉換後不變（大寫英文字母除外），不必呼叫較慢的正規化。 */
function foldChunk(chunk: string): string {
  if (chunk.length === 1) {
    const code = chunk.charCodeAt(0);
    if (code < 0x80) {
      return code >= 0x41 && code <= 0x5a ? String.fromCharCode(code + 0x20) : chunk;
    }
    if ((code >= 0x4e00 && code <= 0x9fff) || (code >= 0x3400 && code <= 0x4dbf)) {
      return chunk;
    }
  }
  return chunk.normalize('NFKC').toLowerCase();
}

/**
 * 把查詢的一個值正規化成與索引相同的形式，去掉開頭與結尾的空白；沒有可比對的字元時傳回空字串。
 */
export function foldQuery(value: string): string {
  const builder = new IndexBuilder();
  builder.append(value, 0);
  return builder.build([]).text.trim();
}

/** 走訪一份文件，收集可見的文字。 */
export function buildIndex(dom: DomAccess): TextIndex {
  const builder = new IndexBuilder();
  const nodes: Text[] = [];
  const root = dom.body();
  if (root === null) {
    return builder.build(nodes);
  }
  const walker = dom.createTreeWalker(root, 0x1 | 0x4);
  const rendered = new Map<Element, boolean>();
  const isRendered = (element: Element | null): boolean => {
    if (element === null) {
      return true;
    }
    let known = rendered.get(element);
    if (known === undefined) {
      known = dom.isRendered(element);
      rendered.set(element, known);
    }
    return known;
  };
  // 每個文字節點的最近區塊祖先；與上一個文字節點不同時，兩者之間有段落的邊界
  let lastBlock: Node | null = null;
  const blockOf = (text: Text): Node => {
    let node: Node | null = dom.parentNode(text);
    while (node !== null && node !== root) {
      if (dom.isElement(node) && blockElements.has(dom.localName(node as Element))) {
        return node;
      }
      node = dom.parentNode(node);
    }
    return root;
  };

  for (let node = walker.nextNode(); node !== null; ) {
    if (dom.isElement(node)) {
      const element = node as Element;
      const name = dom.localName(element);
      if (skippedElements.has(name) || !isRendered(element)) {
        node = nextOutside(walker, element);
        continue;
      }
      if (blockElements.has(name)) {
        builder.separate();
      }
    } else {
      const text = node as Text;
      const value = text.data;
      if (value.length > 0) {
        const block = blockOf(text);
        if (lastBlock !== null && block !== lastBlock) {
          builder.separate();
        }
        lastBlock = block;
        nodes.push(text);
        builder.append(value, nodes.length - 1);
      }
    }
    node = walker.nextNode();
  }
  return builder.build(nodes);
}

/** 跳過一個元素的所有子孫，傳回它之後的下一個節點。 */
function nextOutside(walker: TreeWalker, element: Element): Node | null {
  walker.currentNode = element;
  for (;;) {
    const sibling = walker.nextSibling();
    if (sibling !== null) {
      return sibling;
    }
    const parent = walker.parentNode();
    if (parent === null) {
      return null;
    }
  }
}

/**
 * 在索引中尋找每個查詢的值（已正規化、非空），合併成依文件順序、互不重疊的命中：同一個值的命中彼此不重疊，
 * 不同的值重疊時取聯集。最多傳回 matchLimit 個。
 */
export function findMatches(index: TextIndex, values: readonly string[]): MatchResult {
  const found: Match[] = [];
  let truncated = false;
  // 某個值的命中超過上限時，只有在它最後一個被算到的命中之前的結果是完整的
  let complete = Number.POSITIVE_INFINITY;
  for (const value of new Set(values)) {
    if (value.length === 0) {
      continue;
    }
    let count = 0;
    for (let position = index.text.indexOf(value); position >= 0; position = index.text.indexOf(value, position + value.length)) {
      if (count === matchLimit + 1) {
        truncated = true;
        complete = Math.min(complete, position);
        break;
      }
      found.push({ start: position, end: position + value.length });
      count += 1;
    }
  }
  found.sort((a, b) => a.start - b.start || b.end - a.end);
  const merged: Match[] = [];
  for (const match of found) {
    if (match.start >= complete) {
      break;
    }
    const last = merged[merged.length - 1];
    if (last !== undefined && match.start < last.end) {
      if (match.end > last.end) {
        merged[merged.length - 1] = { start: last.start, end: match.end };
      }
    } else {
      merged.push(match);
    }
  }
  if (merged.length > matchLimit) {
    return { matches: merged.slice(0, matchLimit), truncated: true };
  }
  return { matches: merged, truncated };
}

/** 一個命中在原文中的範圍。 */
export function rangeOf(index: TextIndex, match: Match, dom: DomAccess): Range {
  const first = index.node[match.start] ?? -1;
  const last = index.node[match.end - 1] ?? -1;
  const startNode = index.nodes[first];
  const endNode = index.nodes[last];
  if (startNode === undefined || endNode === undefined) {
    throw new Error('A match must not include a block separator.');
  }
  const range = dom.createRange();
  range.setStart(startNode, index.start[match.start] ?? 0);
  range.setEnd(endNode, index.end[match.end - 1] ?? 0);
  return range;
}
