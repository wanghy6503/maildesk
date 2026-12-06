// 郵件框架中的尋找代理。郵件框架是沙箱（不能執行指令碼、與受信任頁面不同來源、在另一個程序），受信任頁面讀不到它的內容；
// 主機在每份框架文件載入後，把這份程式放進框架自己的隔離環境（郵件內容碰不到它的變數），由它在框架的文件中尋找並以
// CSS 自訂醒目提示標示命中。它不在文件中插入任何元素、不改變內文，只把命中數與目前命中的位置告訴受信任頁面。

import { isObject, isSessionId } from '../../shared/envelope';
import { findChannel, readPageToAgent, type AgentToPage, type FindColors, type MatchRect, type PageToAgent } from './agent-protocol';
import { buildIndex, domAccess, findMatches, foldQuery, prototypeGetter, rangeOf, type DomAccess, type TextIndex } from './text-index';

/** 全部命中與目前命中的醒目提示名稱；標示期間採用的樣式表以 ::highlight() 為它們指定顏色。 */
export const highlightNames = { all: 'maildesk-find', current: 'maildesk-find-current' } as const;

/**
 * 標示的樣式：同時指定底色與文字色，不論郵件的顏色與紙面都清楚可見；系統的對比主題（強制色彩）下改用系統的標示色與選取色。
 * 顏色已通過檢查，只含色彩的字元。
 */
export function highlightStyle(colors: FindColors): string {
  return (
    `::highlight(${highlightNames.all}){background-color:${colors.match};color:${colors.matchText}}` +
    `::highlight(${highlightNames.current}){background-color:${colors.current};color:${colors.currentText}}` +
    `@media (forced-colors:active){::highlight(${highlightNames.all}){background-color:Mark;color:MarkText}` +
    `::highlight(${highlightNames.current}){background-color:Highlight;color:HighlightText}}`
  );
}

/** 標示命中的方式；框架中是 CSS 自訂醒目提示，測試以替身記錄。 */
export interface HighlightTarget {
  /** 以這些範圍取代全部命中的標示；空的時候移除。 */
  show(ranges: readonly Range[]): void;
  /** 目前的命中；null 時移除。 */
  current(range: Range | null): void;
  /**
   * 標示的顏色；null 時移除樣式。樣式只在有標示時存在：框架文件一直帶著 ::highlight() 的樣式時，
   * 受信任頁面捲動時的回應會明顯變慢（實測一百封郵件的討論串，捲動中的回應時間中位數從 2 毫秒變成 25 毫秒）。
   */
  style(colors: FindColors | null): void;
}

/** 代理與框架文件、受信任頁面之間的接點。 */
export interface AgentEnvironment {
  readonly dom: DomAccess;
  readonly highlights: HighlightTarget;
  post(message: AgentToPage): void;
  /** 量測一個範圍在框架可視範圍中的位置；範圍在橫向捲動的內文之外時先把它捲進來。 */
  measure(range: Range): MatchRect | null;
}

/** 一份框架文件中的尋找狀態。 */
export class FindAgent {
  private readonly env: AgentEnvironment;
  private readonly token: string;
  private index: TextIndex | null = null;
  private ranges: Range[] = [];
  private generation = -1;
  private shown = 0;
  private currentIndex: number | null = null;

  constructor(env: AgentEnvironment, token: string) {
    this.env = env;
    this.token = token;
  }

  /** 文件已解析完成，告訴受信任頁面可以送來查詢。 */
  ready(): void {
    this.env.post({ channel: findChannel, token: this.token, type: 'ready' });
  }

  /** 處理一則受信任頁面的訊息（已驗證）。 */
  handle(message: PageToAgent): void {
    switch (message.type) {
      case 'find':
        this.find(message.generation, message.values, message.colors);
        break;
      case 'limit':
        if (message.generation === this.generation) {
          this.shown = Math.min(message.count, this.ranges.length);
          this.env.highlights.show(this.ranges.slice(0, this.shown));
          if (this.currentIndex !== null && this.currentIndex >= this.shown) {
            this.currentIndex = null;
            this.env.highlights.current(null);
          }
        }
        break;
      case 'current':
        if (message.generation === this.generation) {
          this.setCurrent(message.index);
        }
        break;
      case 'clear':
        this.ranges = [];
        this.generation = -1;
        this.shown = 0;
        this.currentIndex = null;
        this.env.highlights.show([]);
        this.env.highlights.current(null);
        this.env.highlights.style(null);
        break;
    }
  }

  private find(generation: number, values: readonly string[], colors: FindColors): void {
    this.generation = generation;
    this.currentIndex = null;
    let truncated = false;
    try {
      // 框架文件載入後內容不再改變（醒目提示不改變文件），所以同一份文件只走訪一次
      this.index ??= buildIndex(this.env.dom);
      const result = findMatches(this.index, values.map(foldQuery));
      const index = this.index;
      this.ranges = result.matches.map((match) => rangeOf(index, match, this.env.dom));
      truncated = result.truncated;
    } catch {
      // 郵件的結構讓走訪失敗時，這封郵件視為沒有命中，不影響其他郵件
      this.ranges = [];
    }
    this.shown = this.ranges.length;
    this.env.highlights.style(this.ranges.length > 0 ? colors : null);
    this.env.highlights.show(this.ranges);
    this.env.highlights.current(null);
    this.env.post({ channel: findChannel, token: this.token, type: 'found', generation, count: this.ranges.length, truncated });
  }

  private setCurrent(index: number | null): void {
    const range = index === null ? undefined : this.ranges[index];
    if (index === null || range === undefined || index >= this.shown) {
      this.currentIndex = null;
      this.env.highlights.current(null);
      this.env.post({ channel: findChannel, token: this.token, type: 'current', generation: this.generation, index: null, rect: null });
      return;
    }
    this.currentIndex = index;
    this.env.highlights.current(range);
    this.env.post({ channel: findChannel, token: this.token, type: 'current', generation: this.generation, index, rect: this.env.measure(range) });
  }
}

/**
 * 以框架文件的 CSS 自訂醒目提示標示命中；目前的命中優先於全部命中的樣式。顏色寫在建構的樣式表中、由文件採用，
 * 不在文件中插入任何元素；文件採用的樣式表從原型的存取方法讀寫（郵件可以用同名的元素遮蔽文件上的屬性）。
 */
function cssHighlights(view: typeof globalThis, document: Document): HighlightTarget {
  const registry = view.CSS.highlights;
  const HighlightType = view.Highlight;
  const adopted = Object.getOwnPropertyDescriptor(view.Document.prototype, 'adoptedStyleSheets') as
    | { get(this: Document): CSSStyleSheet[]; set(this: Document, sheets: CSSStyleSheet[]): void }
    | undefined;
  let sheet: CSSStyleSheet | null = null;
  return {
    style: (colors) => {
      if (adopted === undefined) {
        return;
      }
      const others = adopted.get.call(document).filter((item) => item !== sheet);
      if (colors === null) {
        adopted.set.call(document, others);
        return;
      }
      sheet ??= new view.CSSStyleSheet();
      sheet.replaceSync(highlightStyle(colors));
      adopted.set.call(document, [...others, sheet]);
    },
    show: (ranges) => {
      if (ranges.length === 0) {
        registry.delete(highlightNames.all);
      } else {
        registry.set(highlightNames.all, new HighlightType(...ranges));
      }
    },
    current: (range) => {
      if (range === null) {
        registry.delete(highlightNames.current);
        return;
      }
      const highlight = new HighlightType(range);
      highlight.priority = 1;
      registry.set(highlightNames.current, highlight);
    },
  };
}

/** 已安裝代理的文件在隔離環境中留下的記號；同一份文件再次安裝時不重複。 */
const installedMark = Symbol.for('maildesk.find.agent');

/**
 * 在框架文件的隔離環境中安裝代理。主機在每份框架文件載入後呼叫；同一份文件重複呼叫不會安裝第二次，
 * 在受信任頁面本身（頂層文件）中不做任何事。設定是 { token: 目前頁面的工作階段, origin: 受信任頁面的來源 }。
 * 傳回 installed、again、top 或 invalid，只供主機記錄。
 */
export function install(config: unknown): string {
  if (!isObject(config) || !isSessionId(config.token) || typeof config.origin !== 'string' || config.origin === '') {
    return 'invalid';
  }
  const view = globalThis;
  const marks = view as unknown as Record<symbol, boolean | undefined>;
  const self = view as unknown as Window;
  if (self.top === self || self.parent === self) {
    return 'top';
  }
  if (marks[installedMark] === true) {
    return 'again';
  }
  marks[installedMark] = true;

  const { token, origin } = config;
  const document = view.document;
  // 郵件可以用同名的元素遮蔽文件與視窗上的屬性，所以一律從乾淨的原型取得要用的操作
  const eventTargetPrototype = view.EventTarget.prototype;
  const readyState = prototypeGetter(view.Document.prototype, 'readyState');
  const documentElement = prototypeGetter(view.Document.prototype, 'documentElement');
  const dom = domAccess(view, document);
  const parent = view.parent;

  const agent = new FindAgent(
    {
      dom,
      highlights: cssHighlights(view, document),
      post: (message) => {
        parent.postMessage(message, origin);
      },
      measure: (range) => measure(range, dom, documentElement(document) as Element | null),
    },
    token,
  );

  eventTargetPrototype.addEventListener.call(view, 'message', (event: Event) => {
    const message = event as MessageEvent<unknown>;
    if (message.source !== parent || message.origin !== origin) {
      return;
    }
    const read = readPageToAgent(message.data);
    if (read !== null) {
      agent.handle(read);
    }
  });

  if (readyState(document) === 'loading') {
    eventTargetPrototype.addEventListener.call(document, 'DOMContentLoaded', () => {
      agent.ready();
    }, { once: true });
  } else {
    agent.ready();
  }
  return 'installed';
}

/** 命中在框架可視範圍中的位置。內文可以橫向捲動（寬的表格），命中在可視範圍之外時先把內文捲到命中的位置。 */
function measure(range: Range, dom: DomAccess, root: Element | null): MatchRect | null {
  let rect = range.getBoundingClientRect();
  const width = root?.clientWidth ?? 0;
  const body = dom.body();
  if (body !== null && width > 0 && (rect.left < 0 || rect.right > width)) {
    body.scrollLeft += rect.left - (width - rect.width) / 2;
    rect = range.getBoundingClientRect();
  }
  if (rect.width === 0 && rect.height === 0) {
    return null;
  }
  return { top: rect.top, bottom: rect.bottom, left: rect.left, right: rect.right };
}
