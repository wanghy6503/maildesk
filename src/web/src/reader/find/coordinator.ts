// 受信任頁面上的信內尋找：把主機的查詢交給每封郵件框架中的代理，依畫面上的順序合計命中、分配最多 999 個的標示、
// 決定目前的命中並把它捲到可見，再把總數與目前的位置告訴主機。內文留在框架中，受信任頁面與主機都只看到計數與位置。

import type { PageMessage } from '../protocol';
import { findChannel, readAgentToPage, type FindColors, type MatchRect, type PageToAgent } from './agent-protocol';
import { matchLimit } from './text-index';

/** 一封郵件的框架。 */
export interface MessageFrame {
  readonly messageId: string;
  readonly frame: HTMLIFrameElement;
}

/** 尋找與頁面其他部分的接點；測試以替身提供。 */
export interface FindEnvironment {
  /** 目前有框架的郵件，依畫面上的順序。 */
  frames(): readonly MessageFrame[];
  /** 送給框架中的代理；框架的來源是不透明的，只能以 '*' 送出，所以訊息不帶任何秘密。 */
  postToFrame(frame: HTMLIFrameElement, message: PageToAgent): void;
  /** 送給主機。 */
  post(message: PageMessage): void;
  /** 把框架中的一個位置捲到可見（已在可見範圍內時不捲動）。 */
  reveal(frame: HTMLIFrameElement, rect: MatchRect): void;
  /** 在之後的工作中執行；delay 以毫秒計。 */
  schedule(task: () => void, delay: number): void;
  /** 標示的顏色（目前主題的 tokens），隨查詢交給代理。 */
  colors(): FindColors;
}

/**
 * 新的查詢最多等郵件框架中的代理這麼久：還在載入的郵件就緒之前不回報結果、不決定第一個目前的命中，
 * 免得先回報「沒有符合的結果」或把目前的命中放在後面的郵件；超過之後以已經就緒的郵件為準，之後就緒的郵件再更新結果。
 */
export const readyPatience = 1000;

interface Query {
  readonly generation: number;
  readonly values: readonly string[];
  readonly showCurrent: boolean;
}

interface FrameState {
  /** 代理已就緒（目前這份框架文件）。 */
  ready: boolean;
  /** 已送出查詢、還沒收到結果。 */
  pending: boolean;
  /** 這次查詢的命中數；框架重新載入期間保留上一份文件的結果，避免數字閃動。 */
  count: number;
  truncated: boolean;
  /** 代理目前標示的命中數。 */
  shown: number;
}

/** 目前的命中：哪一個框架的第幾個（以框架為準，其他郵件的命中數改變時它仍指向同一個命中）。 */
/** 一封郵件分到的標示名額。 */
interface Allotment {
  readonly frame: HTMLIFrameElement;
  readonly state: FrameState;
  readonly allotted: number;
}

interface Current {
  readonly frame: HTMLIFrameElement;
  readonly index: number;
}

export class FindCoordinator {
  private readonly env: FindEnvironment;
  private readonly token: string;
  private readonly states = new Map<HTMLIFrameElement, FrameState>();
  private query: Query | null = null;
  private current: Current | null = null;
  /** 收到目前命中的位置時要捲到可見（使用者移動目前的命中或開始新的查詢時）。 */
  private revealPending = false;
  /** 這次查詢已不再等候還沒就緒的框架。 */
  private patienceExpired = false;

  /** @param token 目前頁面的工作階段；代理的訊息必須帶著它。 */
  constructor(env: FindEnvironment, token: string) {
    this.env = env;
    this.token = token;
  }

  /** 開始新的查詢。showCurrent 為 false 時只標示命中，不設目前的命中（搜尋結果開啟的討論串）。 */
  find(generation: number, values: readonly string[], showCurrent: boolean): void {
    this.query = { generation, values, showCurrent };
    this.current = null;
    this.revealPending = showCurrent;
    this.patienceExpired = false;
    this.env.schedule(() => {
      if (this.query?.generation === generation && !this.patienceExpired) {
        this.patienceExpired = true;
        this.settle();
      }
    }, readyPatience);
    for (const { frame } of this.env.frames()) {
      const state = this.state(frame);
      state.count = 0;
      state.truncated = false;
      state.shown = 0;
      state.pending = state.ready;
      if (state.ready) {
        this.sendFind(frame);
      }
    }
    this.settle();
  }

  next(): void {
    this.step(1);
  }

  previous(): void {
    this.step(-1);
  }

  /** 結束尋找：移除所有標示。 */
  clear(): void {
    this.query = null;
    this.current = null;
    this.revealPending = false;
    for (const { frame } of this.env.frames()) {
      const state = this.state(frame);
      state.count = 0;
      state.truncated = false;
      state.shown = 0;
      state.pending = false;
      if (state.ready) {
        this.env.postToFrame(frame, { channel: findChannel, type: 'clear' });
      }
    }
  }

  /** 框架開始載入新的文件：舊文件中的代理已不存在，等新的代理就緒後重送查詢。 */
  frameAssigned(frame: HTMLIFrameElement): void {
    const state = this.states.get(frame);
    if (state !== undefined) {
      state.ready = false;
      state.pending = false;
    }
  }

  /** 框架已移除（郵件摺疊、移除或討論串換掉）：它的命中不再計入。 */
  frameRemoved(frame: HTMLIFrameElement): void {
    if (!this.states.delete(frame)) {
      return;
    }
    if (this.current?.frame === frame) {
      // 目前的命中所在的郵件不見了：之後選的命中不捲動，畫面不會因為別的郵件改變而跳走
      this.current = null;
      this.revealPending = false;
    }
    if (this.query !== null) {
      this.settle();
    }
  }

  /**
   * 處理一則 window 的 message 事件。來源必須是目前的某個郵件框架、內容必須是帶著目前權杖的代理訊息；
   * 符合時處理並傳回 true，否則傳回 false（呼叫端把它當成不該出現的框架訊息回報）。
   */
  receive(source: unknown, data: unknown): boolean {
    const entry = this.env.frames().find((item) => item.frame.contentWindow === source && source !== null);
    if (entry === undefined) {
      return false;
    }
    const message = readAgentToPage(data, this.token);
    if (message === null) {
      return false;
    }
    const { frame } = entry;
    const state = this.state(frame);
    switch (message.type) {
      case 'ready':
        state.ready = true;
        if (this.query !== null) {
          state.pending = true;
          this.sendFind(frame);
        }
        break;
      case 'found':
        if (this.query?.generation === message.generation && state.ready) {
          state.pending = false;
          state.count = message.count;
          state.truncated = message.truncated;
          state.shown = message.count;
          this.settle();
          // 框架重新載入後，目前的命中若在這封郵件中，重新標示它（不捲動）
          if (this.current?.frame === frame) {
            this.sendCurrent(frame, this.current.index);
          }
        }
        break;
      case 'current':
        if (this.query?.generation === message.generation && this.revealPending && this.current?.frame === frame && this.current.index === message.index) {
          this.revealPending = false;
          if (message.rect !== null) {
            this.env.reveal(frame, message.rect);
          }
        }
        break;
    }
    return true;
  }

  private state(frame: HTMLIFrameElement): FrameState {
    let state = this.states.get(frame);
    if (state === undefined) {
      state = { ready: false, pending: false, count: 0, truncated: false, shown: 0 };
      this.states.set(frame, state);
    }
    return state;
  }

  private sendFind(frame: HTMLIFrameElement): void {
    if (this.query !== null) {
      this.env.postToFrame(frame, { channel: findChannel, type: 'find', generation: this.query.generation, values: this.query.values, colors: this.env.colors() });
    }
  }

  private sendCurrent(frame: HTMLIFrameElement, index: number | null): void {
    if (this.query !== null) {
      this.env.postToFrame(frame, { channel: findChannel, type: 'current', generation: this.query.generation, index });
    }
  }

  /** 依畫面上的順序分配標示的名額，前面的郵件先用；每封郵件分到的名額。 */
  private allotments(): Allotment[] {
    let remaining = matchLimit;
    const result: Allotment[] = [];
    for (const { frame } of this.env.frames()) {
      const state = this.states.get(frame);
      if (state === undefined) {
        continue;
      }
      const allotted = Math.min(state.count, remaining);
      remaining -= allotted;
      result.push({ frame, state, allotted });
    }
    return result;
  }

  /** 結果改變之後：調整各郵件的標示數、需要時決定第一個目前的命中，並告訴主機。 */
  private settle(): void {
    const query = this.query;
    if (query === null) {
      return;
    }
    const allotments = this.allotments();
    for (const { frame, state, allotted } of allotments) {
      if (state.ready && !state.pending && state.shown !== allotted) {
        state.shown = allotted;
        this.env.postToFrame(frame, { channel: findChannel, type: 'limit', generation: query.generation, count: allotted });
      }
    }
    if (this.current !== null) {
      const holder = allotments.find((item) => item.frame === this.current?.frame);
      if (holder === undefined || this.current.index >= holder.allotted) {
        this.current = null;
      }
    }
    // 已送出查詢還沒有結果的框架，以及（還在等候期間）代理還沒就緒的框架
    const waiting = allotments.some((item) => item.state.pending || (!this.patienceExpired && !item.state.ready));
    if (query.showCurrent && this.current === null && !waiting) {
      const first = allotments.find((item) => item.allotted > 0);
      if (first !== undefined) {
        this.moveTo({ frame: first.frame, index: 0 }, this.revealPending);
      }
    }
    if (!waiting) {
      this.report(allotments);
    }
  }

  private step(direction: 1 | -1): void {
    if (this.query === null) {
      return;
    }
    const allotments = this.allotments().filter((item) => item.allotted > 0);
    const total = allotments.reduce((sum, item) => sum + item.allotted, 0);
    if (total === 0) {
      this.report(this.allotments());
      return;
    }
    let position = this.position(allotments);
    position = position === null ? (direction === 1 ? 0 : total - 1) : (position + direction + total) % total;
    let offset = position;
    for (const item of allotments) {
      if (offset < item.allotted) {
        this.moveTo({ frame: item.frame, index: offset }, true);
        break;
      }
      offset -= item.allotted;
    }
    this.report(this.allotments());
  }

  /** 目前的命中在整個討論串中是第幾個（從 0 起算）；沒有時為 null。 */
  private position(allotments: readonly Allotment[]): number | null {
    if (this.current === null) {
      return null;
    }
    let before = 0;
    for (const item of allotments) {
      if (item.frame === this.current.frame) {
        return this.current.index < item.allotted ? before + this.current.index : null;
      }
      before += item.allotted;
    }
    return null;
  }

  private moveTo(target: Current, reveal: boolean): void {
    const previous = this.current;
    this.current = target;
    this.revealPending = reveal;
    if (previous !== null && previous.frame !== target.frame) {
      this.sendCurrent(previous.frame, null);
    }
    this.sendCurrent(target.frame, target.index);
  }

  private report(allotments: readonly Allotment[]): void {
    const query = this.query;
    if (query === null) {
      return;
    }
    const sum = allotments.reduce((total, item) => total + item.state.count, 0);
    const total = Math.min(sum, matchLimit);
    const position = this.position(allotments);
    this.env.post({
      type: 'findResult',
      generation: query.generation,
      total,
      current: position === null ? null : position + 1,
      limitReached: sum > matchLimit || allotments.some((item) => item.state.truncated),
    });
  }
}
