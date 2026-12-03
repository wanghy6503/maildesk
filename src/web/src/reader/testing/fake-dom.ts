// 單元測試用的最小文件模型：只實作卡片清單用到的部分，並記錄框架的建立順序。
// 任何把字串當成 HTML 解讀的介面（innerHTML、outerHTML、insertAdjacentHTML）都直接拋出例外，
// 所以頁面程式只要誤用一次，測試就會失敗。

type Listener = (event: FakeEvent) => void;

export class FakeEvent {
  readonly type: string;
  readonly bubbles: boolean;
  readonly key: string;
  target: FakeElement | null = null;
  defaultPrevented = false;
  propagationStopped = false;

  constructor(type: string, init: { bubbles?: boolean; key?: string } = {}) {
    this.type = type;
    this.bubbles = init.bubbles ?? false;
    this.key = init.key ?? '';
  }

  preventDefault(): void {
    this.defaultPrevented = true;
  }

  stopPropagation(): void {
    this.propagationStopped = true;
  }
}

export class FakeNode {
  parentNode: FakeElement | null = null;
  readonly ownerDocument: FakeDocument;

  constructor(ownerDocument: FakeDocument) {
    this.ownerDocument = ownerDocument;
  }

  get parentElement(): FakeElement | null {
    return this.parentNode;
  }

  get isConnected(): boolean {
    let node: FakeNode | null = this.parentNode;
    while (node !== null) {
      if (node === this.ownerDocument.documentElement) {
        return true;
      }
      node = node.parentNode;
    }
    return (this as FakeNode) === this.ownerDocument.documentElement;
  }

  get textContent(): string {
    return '';
  }

  remove(): void {
    this.parentNode?.removeChild(this);
  }
}

export class FakeText extends FakeNode {
  data: string;

  constructor(ownerDocument: FakeDocument, data: string) {
    super(ownerDocument);
    this.data = data;
  }

  override get textContent(): string {
    return this.data;
  }
}

/** 由 data-* 屬性組成的 dataset，名稱以駝峰式與連字號互相轉換。 */
function createDataset(element: FakeElement): Record<string, string | undefined> {
  const attribute = (name: string): string => `data-${name.replace(/[A-Z]/g, (letter) => `-${letter.toLowerCase()}`)}`;
  const target: Record<string, string | undefined> = {};
  return new Proxy(target, {
    get: (_, name) => (typeof name === 'string' ? (element.getAttribute(attribute(name)) ?? undefined) : undefined),
    set: (_, name, value) => {
      element.setAttribute(attribute(String(name)), String(value));
      return true;
    },
    deleteProperty: (_, name) => {
      element.removeAttribute(attribute(String(name)));
      return true;
    },
  });
}

export class FakeElement extends FakeNode {
  readonly tagName: string;
  readonly namespaceURI: string;
  readonly childNodes: FakeNode[] = [];
  readonly attributes = new Map<string, string>();
  readonly dataset: Record<string, string | undefined>;
  /** 這個元素第一次接上文件時的屬性與當時的排版次數。 */
  connectedWith: { attributes: Map<string, string>; layoutCount: number } | null = null;
  /** 每次指定 srcdoc 時的排版次數與是否已接上文件。 */
  readonly srcdocAssignments: { layoutCount: number; connected: boolean; value: string }[] = [];
  max = 1;
  value = 0;
  private readonly listeners = new Map<string, Listener[]>();

  constructor(ownerDocument: FakeDocument, tagName: string, namespaceURI: string) {
    super(ownerDocument);
    this.tagName = tagName.toUpperCase();
    this.namespaceURI = namespaceURI;
    this.dataset = createDataset(this);
  }

  get children(): FakeElement[] {
    return this.childNodes.filter((node): node is FakeElement => node instanceof FakeElement);
  }

  get firstElementChild(): FakeElement | null {
    return this.children[0] ?? null;
  }

  get nextElementSibling(): FakeElement | null {
    const siblings = this.parentNode?.children ?? [];
    return siblings[siblings.indexOf(this) + 1] ?? null;
  }

  override get textContent(): string {
    return this.childNodes.map((node) => node.textContent).join('');
  }

  override set textContent(value: string) {
    this.replaceChildren(value);
  }

  set innerHTML(_: string) {
    throw new Error('innerHTML must not be used: host text is never parsed as HTML.');
  }

  set outerHTML(_: string) {
    throw new Error('outerHTML must not be used: host text is never parsed as HTML.');
  }

  insertAdjacentHTML(): void {
    throw new Error('insertAdjacentHTML must not be used: host text is never parsed as HTML.');
  }

  get id(): string {
    return this.getAttribute('id') ?? '';
  }

  set id(value: string) {
    this.setAttribute('id', value);
  }

  get className(): string {
    return this.getAttribute('class') ?? '';
  }

  set className(value: string) {
    this.setAttribute('class', value);
  }

  get title(): string {
    return this.getAttribute('title') ?? '';
  }

  set title(value: string) {
    this.setAttribute('title', value);
  }

  get type(): string {
    return this.getAttribute('type') ?? '';
  }

  set type(value: string) {
    this.setAttribute('type', value);
  }

  get hidden(): boolean {
    return this.attributes.has('hidden');
  }

  set hidden(value: boolean) {
    if (value) {
      this.setAttribute('hidden', '');
    } else {
      this.removeAttribute('hidden');
    }
  }

  get tabIndex(): number {
    return Number(this.getAttribute('tabindex') ?? '-1');
  }

  set tabIndex(value: number) {
    this.setAttribute('tabindex', String(value));
  }

  get referrerPolicy(): string {
    return this.getAttribute('referrerpolicy') ?? '';
  }

  set referrerPolicy(value: string) {
    this.setAttribute('referrerpolicy', value);
  }

  get srcdoc(): string {
    return this.getAttribute('srcdoc') ?? '';
  }

  set srcdoc(value: string) {
    this.srcdocAssignments.push({ layoutCount: this.ownerDocument.layoutCount, connected: this.isConnected, value });
    this.setAttribute('srcdoc', value);
  }

  get classList(): { add(name: string): void; remove(name: string): void; contains(name: string): boolean; toggle(name: string, force?: boolean): boolean } {
    const names = (): string[] => this.className.split(/\s+/).filter((name) => name !== '');
    return {
      add: (name) => {
        this.className = [...new Set([...names(), name])].join(' ');
      },
      remove: (name) => {
        this.className = names().filter((existing) => existing !== name).join(' ');
      },
      contains: (name) => names().includes(name),
      toggle: (name, force) => {
        const add = force ?? !names().includes(name);
        this.className = add ? [...new Set([...names(), name])].join(' ') : names().filter((existing) => existing !== name).join(' ');
        return add;
      },
    };
  }

  getAttribute(name: string): string | null {
    return this.attributes.get(name) ?? null;
  }

  setAttribute(name: string, value: string): void {
    this.attributes.set(name, value);
  }

  hasAttribute(name: string): boolean {
    return this.attributes.has(name);
  }

  removeAttribute(name: string): void {
    this.attributes.delete(name);
  }

  append(...nodes: (FakeNode | string)[]): void {
    for (const node of nodes) {
      this.insertBefore(typeof node === 'string' ? new FakeText(this.ownerDocument, node) : node, null);
    }
  }

  insertBefore(node: FakeNode, reference: FakeNode | null): FakeNode {
    node.parentNode?.removeChild(node);
    const index = reference === null ? -1 : this.childNodes.indexOf(reference);
    if (index < 0) {
      this.childNodes.push(node);
    } else {
      this.childNodes.splice(index, 0, node);
    }
    node.parentNode = this;
    this.ownerDocument.connected(node);
    return node;
  }

  removeChild(node: FakeNode): FakeNode {
    const index = this.childNodes.indexOf(node);
    if (index >= 0) {
      this.childNodes.splice(index, 1);
      node.parentNode = null;
      this.ownerDocument.disconnected(node);
    }
    return node;
  }

  replaceChildren(...nodes: (FakeNode | string)[]): void {
    for (const child of [...this.childNodes]) {
      this.removeChild(child);
    }
    this.append(...nodes);
  }

  contains(node: FakeNode | null): boolean {
    let current: FakeNode | null = node;
    while (current !== null) {
      if (current === this) {
        return true;
      }
      current = current.parentNode;
    }
    return false;
  }

  /** 所有子孫元素（深度優先、文件順序）。 */
  descendants(): FakeElement[] {
    return this.children.flatMap((child) => [child, ...child.descendants()]);
  }

  addEventListener(type: string, listener: Listener): void {
    this.listeners.set(type, [...(this.listeners.get(type) ?? []), listener]);
  }

  removeEventListener(type: string, listener: Listener): void {
    this.listeners.set(type, (this.listeners.get(type) ?? []).filter((existing) => existing !== listener));
  }

  dispatchEvent(event: FakeEvent): boolean {
    event.target ??= this;
    const path: FakeElement[] = [this];
    for (let parent = this.parentNode; event.bubbles && parent !== null; parent = parent.parentNode) {
      path.push(parent);
    }
    for (const element of path) {
      if (event.propagationStopped) {
        break;
      }
      for (const listener of element.listeners.get(event.type) ?? []) {
        listener(event);
      }
    }
    return !event.defaultPrevented;
  }

  click(): void {
    this.dispatchEvent(new FakeEvent('click', { bubbles: true }));
  }

  focus(): void {
    this.ownerDocument.activeElement = this;
    this.dispatchEvent(new FakeEvent('focusin', { bubbles: true }));
  }

  /** 讀取版面位置會強制排版；這裡只計算次數，位置一律從原點開始。 */
  getBoundingClientRect(): { top: number; bottom: number; left: number; right: number; width: number; height: number } {
    this.ownerDocument.layoutCount += 1;
    return { top: 0, bottom: 0, left: 0, right: this.ownerDocument.width, width: this.ownerDocument.width, height: 0 };
  }

  scrollIntoView(): void {
    this.ownerDocument.scrolledTo = this;
  }
}

export class FakeDocument {
  readonly documentElement: FakeElement;
  readonly body: FakeElement;
  activeElement: FakeElement | null;
  layoutCount = 0;
  /** 所有元素的寬度（測試可以改變它模擬窗格寬度改變）。 */
  width = 600;
  scrolledTo: FakeElement | null = null;
  readonly scrollingElement = null;

  constructor() {
    this.documentElement = new FakeElement(this, 'html', 'http://www.w3.org/1999/xhtml');
    this.body = new FakeElement(this, 'body', 'http://www.w3.org/1999/xhtml');
    this.documentElement.append(this.body);
    this.activeElement = this.body;
  }

  createElement(tag: string): FakeElement {
    return new FakeElement(this, tag, 'http://www.w3.org/1999/xhtml');
  }

  createElementNS(namespace: string, tag: string): FakeElement {
    return new FakeElement(this, tag, namespace);
  }

  createTextNode(data: string): FakeText {
    return new FakeText(this, data);
  }

  connected(node: FakeNode): void {
    if (!node.isConnected || !(node instanceof FakeElement)) {
      return;
    }
    for (const element of [node, ...node.descendants()]) {
      element.connectedWith ??= { attributes: new Map(element.attributes), layoutCount: this.layoutCount };
    }
  }

  disconnected(node: FakeNode): void {
    if (node instanceof FakeElement && node.contains(this.activeElement)) {
      this.activeElement = this.body;
    }
  }
}
