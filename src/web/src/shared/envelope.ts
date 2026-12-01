// 橋接訊息的共同外框。兩個信任區各自定義自己的訊息種類，但外框規則相同：
// 每則訊息都帶型別、工作階段識別碼與修訂編號，任何一項不符就整則拒絕。

export type JsonObject = Record<string, unknown>;

export interface Envelope {
  readonly type: string;
  readonly session: string;
  readonly revision: number;
}

export type RejectReason =
  | 'malformed'
  | 'unknown-type'
  | 'wrong-session'
  | 'stale-revision'
  | 'invalid-payload'
  | 'composing';

export type ReadResult<T> =
  | { readonly ok: true; readonly value: T }
  | { readonly ok: false; readonly reason: RejectReason; readonly type?: string };

const sessionPattern = /^[A-Za-z0-9-]{8,64}$/;

export function isObject(value: unknown): value is JsonObject {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

export function isSessionId(value: unknown): value is string {
  return typeof value === 'string' && sessionPattern.test(value);
}

export function isRevision(value: unknown): value is number {
  return typeof value === 'number' && Number.isSafeInteger(value) && value >= 0;
}

/**
 * 檢查外框並確認訊息屬於目前的工作階段。修訂編號的先後規則由各信任區自行判斷，
 * 因為閱讀頁與編輯器對「過期」的定義不同。
 */
export function readEnvelope(
  value: unknown,
  session: string,
  knownTypes: ReadonlySet<string>,
): ReadResult<Envelope & JsonObject> {
  if (!isObject(value) || typeof value.type !== 'string') {
    return { ok: false, reason: 'malformed' };
  }
  const type = value.type;
  if (!knownTypes.has(type)) {
    return { ok: false, reason: 'unknown-type', type };
  }
  if (!isSessionId(value.session) || !isRevision(value.revision)) {
    return { ok: false, reason: 'malformed', type };
  }
  if (value.session !== session) {
    return { ok: false, reason: 'wrong-session', type };
  }
  return { ok: true, value: { ...value, type, session: value.session, revision: value.revision } };
}

/** 只允許物件含有列出的欄位，避免把未知欄位當成無害而默默接受。 */
export function hasOnlyKeys(value: JsonObject, allowed: readonly string[]): boolean {
  return Object.keys(value).every((key) => allowed.includes(key));
}
