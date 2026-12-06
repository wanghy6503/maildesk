// 受信任頁面與郵件框架中的尋找代理之間的訊息（window.postMessage）。郵件框架不能執行指令碼，
// 代理由主機放進每份框架文件自己的隔離環境，郵件內容碰不到它的變數；它送出的訊息帶主機給的權杖（目前頁面的工作階段），
// 受信任頁面以權杖與來源視窗辨認它。受信任頁面送給代理的訊息不帶權杖：框架中的任何聽眾都收得到它們。
// 兩個方向的訊息都只允許列出的欄位，任何一處不符就整則忽略。

import { hasOnlyKeys, isObject, isSessionId, type JsonObject } from '../../shared/envelope';
import { matchLimit } from './text-index';

/** 每則訊息都帶這個值，與其他用途的訊息區分。 */
export const findChannel = 'maildesk-find';

/** 查詢最多的值數與每個值的長度上限，與主機送來的 find 訊息相同。 */
export const findValueLimits = { count: 4, length: 256 } as const;

/**
 * 標示的顏色：全部命中與目前命中各自的底色與文字色，來自受信任頁面目前的主題 tokens。
 * 代理只在標示期間把它們寫進框架文件採用的樣式表；樣式表一直存在時，框架的捲動會明顯變慢。
 */
export interface FindColors {
  readonly match: string;
  readonly matchText: string;
  readonly current: string;
  readonly currentText: string;
}

const colorKeys = ['match', 'matchText', 'current', 'currentText'] as const;

/** 只接受色彩該有的字元，任何值都無法結束規則或加入其他規則。 */
const colorPattern = /^(#[0-9A-Fa-f]{3,8}|rgba?\([0-9.,%\s/]+\)|[A-Za-z]+)$/;

/** 命中在框架可視範圍中的位置（CSS 像素）。 */
export interface MatchRect {
  readonly top: number;
  readonly bottom: number;
  readonly left: number;
  readonly right: number;
}

/** 受信任頁面送給代理。generation 是主機的查詢世代，代理的回覆原樣帶回。 */
export type PageToAgent =
  | { readonly channel: typeof findChannel; readonly type: 'find'; readonly generation: number; readonly values: readonly string[]; readonly colors: FindColors }
  /** 只標示前 count 個命中（整個討論串最多標示 matchLimit 個，排在後面的郵件分到的可能較少）。 */
  | { readonly channel: typeof findChannel; readonly type: 'limit'; readonly generation: number; readonly count: number }
  /** 把第 index 個命中（從 0 起算）設為目前的命中並回報它的位置；null 表示這份文件沒有目前的命中。 */
  | { readonly channel: typeof findChannel; readonly type: 'current'; readonly generation: number; readonly index: number | null }
  | { readonly channel: typeof findChannel; readonly type: 'clear' };

/** 代理送給受信任頁面。 */
export type AgentToPage =
  /** 代理已就緒（文件已解析完成），可以接收查詢。 */
  | { readonly channel: typeof findChannel; readonly token: string; readonly type: 'ready' }
  /** 一次查詢的結果：命中數（最多 matchLimit）與是否超過上限。 */
  | { readonly channel: typeof findChannel; readonly token: string; readonly type: 'found'; readonly generation: number; readonly count: number; readonly truncated: boolean }
  /** 目前的命中已設定；rect 是它的位置，沒有目前的命中或命中不在畫面上時為 null。 */
  | {
      readonly channel: typeof findChannel;
      readonly token: string;
      readonly type: 'current';
      readonly generation: number;
      readonly index: number | null;
      readonly rect: MatchRect | null;
    };

function isCount(value: unknown, max: number): value is number {
  return typeof value === 'number' && Number.isSafeInteger(value) && value >= 0 && value <= max;
}

function isGeneration(value: unknown): value is number {
  return typeof value === 'number' && Number.isSafeInteger(value) && value >= 0;
}

/** 查詢的值：1 ～ 4 個、每個 1 ～ 256 個字元而且不全是空白。 */
export function isFindValues(value: unknown): value is readonly string[] {
  return (
    Array.isArray(value) &&
    value.length >= 1 &&
    value.length <= findValueLimits.count &&
    value.every((item) => typeof item === 'string' && item.length <= findValueLimits.length && item.trim() !== '')
  );
}

/** 標示的顏色：四個欄位都是色彩。 */
export function isFindColors(value: unknown): value is FindColors {
  return (
    isObject(value) &&
    hasOnlyKeys(value, colorKeys) &&
    colorKeys.every((key) => typeof value[key] === 'string' && colorPattern.test(value[key]))
  );
}

function isRect(value: unknown): value is MatchRect {
  return (
    isObject(value) &&
    hasOnlyKeys(value, ['top', 'bottom', 'left', 'right']) &&
    ['top', 'bottom', 'left', 'right'].every((key) => typeof value[key] === 'number' && Number.isFinite(value[key]))
  );
}

function has(message: JsonObject, keys: readonly string[]): boolean {
  return hasOnlyKeys(message, keys) && keys.every((key) => key in message);
}

/** 代理讀取受信任頁面的訊息；不合規時傳回 null。 */
export function readPageToAgent(value: unknown): PageToAgent | null {
  if (!isObject(value) || value.channel !== findChannel) {
    return null;
  }
  switch (value.type) {
    case 'find':
      return has(value, ['channel', 'type', 'generation', 'values', 'colors']) &&
        isGeneration(value.generation) &&
        isFindValues(value.values) &&
        isFindColors(value.colors)
        ? (value as unknown as PageToAgent)
        : null;
    case 'limit':
      return has(value, ['channel', 'type', 'generation', 'count']) && isGeneration(value.generation) && isCount(value.count, matchLimit)
        ? (value as unknown as PageToAgent)
        : null;
    case 'current':
      return has(value, ['channel', 'type', 'generation', 'index']) &&
        isGeneration(value.generation) &&
        (value.index === null || isCount(value.index, matchLimit - 1))
        ? (value as unknown as PageToAgent)
        : null;
    case 'clear':
      return has(value, ['channel', 'type']) ? (value as unknown as PageToAgent) : null;
    default:
      return null;
  }
}

/** 受信任頁面讀取代理的訊息：權杖必須是目前頁面的工作階段；不合規時傳回 null。 */
export function readAgentToPage(value: unknown, token: string): AgentToPage | null {
  if (!isObject(value) || value.channel !== findChannel || !isSessionId(value.token) || value.token !== token) {
    return null;
  }
  switch (value.type) {
    case 'ready':
      return has(value, ['channel', 'token', 'type']) ? (value as unknown as AgentToPage) : null;
    case 'found':
      return has(value, ['channel', 'token', 'type', 'generation', 'count', 'truncated']) &&
        isGeneration(value.generation) &&
        isCount(value.count, matchLimit) &&
        typeof value.truncated === 'boolean'
        ? (value as unknown as AgentToPage)
        : null;
    case 'current':
      return has(value, ['channel', 'token', 'type', 'generation', 'index', 'rect']) &&
        isGeneration(value.generation) &&
        (value.index === null || isCount(value.index, matchLimit - 1)) &&
        (value.rect === null || isRect(value.rect))
        ? (value as unknown as AgentToPage)
        : null;
    default:
      return null;
  }
}
