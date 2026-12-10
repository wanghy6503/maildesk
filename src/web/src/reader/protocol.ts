// 閱讀頁與主機之間的訊息。主機送來的每一則訊息修訂編號都必須比上一則接受的大；
// 頁面送出的訊息帶最後一則接受的主機修訂編號，讓主機知道頁面是依哪一份狀態送出的。
// 所有欄位都必須列在這裡、型別與長度都符合，任何一處不符就整則拒絕；頁面不替主機猜測或修正資料。

import { hasOnlyKeys, isObject, isSessionId, readEnvelope, type JsonObject, type ReadResult, type RejectReason } from '../shared/envelope';
import { findValueLimits, isFindValues } from './find/agent-protocol';
import { matchLimit } from './find/text-index';
import { stringKeys, type StringTable } from './string-keys';

/** 欄位的上限。主機產生的資料超過時代表主機端有錯，整則拒絕，而不是截斷後顯示。 */
export const limits = {
  /** 一個討論串的卡片與摺疊群組合計。 */
  items: 500,
  attachments: 100,
  notices: 8,
  noticeDetails: 10,
  noticeActions: 4,
  cardActions: 6,
  /** 卡片標頭的警示：每種最多一則。 */
  cardWarnings: 4,
  detailRows: 16,
  /** 名稱、摘要、通知與字串表的文字。 */
  text: 1000,
  /** 時間、大小、標籤這類短文字。 */
  shortText: 200,
  avatarText: 8,
  /** 詳細標頭一列的值（收件者可能很多）。 */
  detailValue: 20_000,
  /** 框架的內容：截斷後的 HTML 加上以 data: 網址寫入的圖片（每封郵件合計 25 MB，Base64 後約 3,400 萬字元）。 */
  frameContent: 50_000_000,
  frameCsp: 2000,
  language: 35,
  /** 信內尋找的查詢值：最多幾個、每個最多幾個字元。 */
  findValues: findValueLimits.count,
  findValue: findValueLimits.length,
  /** 信內尋找最多標示的命中數。 */
  findMatches: matchLimit,
  /** 邀請卡片的資料列、說明文字與回覆按鈕。 */
  inviteRows: 8,
  inviteNotes: 6,
  inviteAnswers: 3,
  /** 邀請卡片列出的時間衝突，與「同時加入行事曆」可以選擇的行事曆。 */
  inviteConflicts: 3,
  inviteCalendars: 50,
  /** 邀請卡片上與行事曆有關的按鈕（提議新時間、接受或拒絕提議、從行事曆移除）。 */
  inviteCommands: 4,
} as const;

export const noticeKinds = ['suspicious', 'remoteContent', 'truncated', 'bodyUnavailable', 'dataProblem', 'converted'] as const;
export const attachmentStates = ['notDownloaded', 'downloading', 'downloaded', 'failed'] as const;
export const attachmentIcons = [
  'file',
  'image',
  'audio',
  'video',
  'pdf',
  'document',
  'spreadsheet',
  'presentation',
  'archive',
  'text',
  'message',
  'calendar',
  'executable',
] as const;
export const attachmentActions = ['open', 'save', 'cancel', 'preview'] as const;
/**
 * 卡片上的動作。一般郵件的卡片是退訂（有退訂方式時）、回覆、全部回覆、轉寄與「更多」（逐封命令的選單由主機以原生選單呈現）；
 * 草稿卡片是繼續編輯與捨棄。按鈕的文字來自字串表，頁面只決定呈現的位置。
 */
export const cardActionIds = ['reply', 'replyAll', 'forward', 'more', 'continueDraft', 'discardDraft', 'unsubscribe'] as const;
/** 卡片標頭的警示：回覆地址與寄件者的組織不同、含有文字與實際網址不符的連結。 */
export const cardWarningKinds = ['replyTo', 'deceptiveLinks'] as const;
export const colorModes = ['theme', 'originalOnPaper', 'mailAdapts'] as const;
export const avatarColors = ['identity-1', 'identity-2', 'identity-3', 'identity-4', 'identity-5', 'identity-6', 'identity-7', 'identity-8'] as const;

export type NoticeKind = (typeof noticeKinds)[number];
export type AttachmentState = (typeof attachmentStates)[number];
export type AttachmentIcon = (typeof attachmentIcons)[number];
export type AttachmentAction = (typeof attachmentActions)[number];
export type CardActionId = (typeof cardActionIds)[number];
export type CardWarningKind = (typeof cardWarningKinds)[number];
export type ColorMode = (typeof colorModes)[number];
export type AvatarColor = (typeof avatarColors)[number];

/** 邀請卡片的種類：決定標示的樣式。 */
export const inviteMethods = ['request', 'update', 'cancel', 'reply', 'other', 'counter', 'declineCounter'] as const;
/** 邀請卡片資料列的種類；地點是網址時可以按下（主機經連結的確認開啟）。 */
export const inviteRowKinds = ['time', 'originalTime', 'recurrence', 'location', 'organizer', 'attendees'] as const;
export const inviteAnswerIds = ['accept', 'tentative', 'decline'] as const;
/** 與行事曆有關的按鈕：提議新時間、接受或拒絕收到的提議、把被取消的事件從行事曆移除。 */
export const inviteCommandIds = ['proposeNewTime', 'acceptProposal', 'declineProposal', 'removeFromCalendar'] as const;
/** 邀請卡片上的動作：三種回覆、匯出行事曆檔、開啟地點的連結、前往較新的版本、在行事曆中檢視我的副本，以及與行事曆有關的按鈕。 */
export const inviteActionIds = ['accept', 'tentative', 'decline', 'export', 'openLocation', 'showNewer', 'showInCalendar', ...inviteCommandIds] as const;

export type InviteMethod = (typeof inviteMethods)[number];
export type InviteRowKind = (typeof inviteRowKinds)[number];
export type InviteAnswerId = (typeof inviteAnswerIds)[number];
export type InviteActionId = (typeof inviteActionIds)[number];
export type InviteCommandId = (typeof inviteCommandIds)[number];

export interface InviteRow {
  readonly kind: InviteRowKind;
  readonly label: string;
  readonly value: string;
  /** 值是可以按下的網址（只有地點會是）；按下時頁面只送出動作，網址由主機自己的資料決定。 */
  readonly link: boolean;
}

export interface InviteAnswer {
  readonly id: InviteAnswerId;
  readonly label: string;
  /** 這是目前的答案：按鈕保持按下的狀態。 */
  readonly selected: boolean;
}

/** 邀請已在我的行事曆中。status 是「尚未同步」、outdated 是副本較舊的說明；actionLabel 為 null 時沒有「在行事曆中檢視」。 */
export interface InviteCopy {
  readonly text: string;
  readonly status: string | null;
  readonly outdated: string | null;
  readonly actionLabel: string | null;
}

/** 與邀請的時段衝突的事件（最多三個）；按下標題時頁面只送出它在清單中的位置。 */
export interface InviteConflicts {
  readonly text: string;
  readonly items: readonly { readonly title: string; readonly time: string }[];
}

/** 「同時加入行事曆」的核取方塊與行事曆的選擇；恰好一個行事曆是選擇中的。 */
export interface InviteAddition {
  readonly label: string;
  readonly checked: boolean;
  readonly calendarLabel: string;
  readonly calendars: readonly { readonly id: string; readonly name: string; readonly selected: boolean }[];
}

/** 邀請卡片的行事曆區塊；帳號沒有開啟行事曆同步時整個是 null。 */
export interface InviteCalendar {
  readonly copy: InviteCopy | null;
  readonly conflicts: InviteConflicts | null;
  readonly add: InviteAddition | null;
}

/** 郵件中的會議邀請，呈現在郵件卡片的內文上方。所有文字由主機產生並已在地化。 */
export interface Invite {
  readonly method: InviteMethod;
  readonly methodText: string;
  readonly title: string;
  /** 已取消：標題以刪除線呈現。 */
  readonly cancelled: boolean;
  /** 卡片區塊的名稱（輔助技術使用）。 */
  readonly label: string;
  readonly rows: readonly InviteRow[];
  readonly notes: readonly string[];
  readonly answersLabel: string;
  /** 回覆的按鈕；不能回覆時是空的。 */
  readonly answers: readonly InviteAnswer[];
  /** 回覆正在送出：按鈕暫時不能按。 */
  readonly busy: boolean;
  /** 較新版本的提示；actionLabel 為 null 時沒有「前往」。 */
  readonly newer: { readonly text: string; readonly actionLabel: string | null } | null;
  readonly exportLabel: string;
  readonly calendar: InviteCalendar | null;
  /** 與行事曆有關的按鈕，依呈現的順序；按下時頁面只送出動作。 */
  readonly commands: readonly { readonly id: InviteCommandId; readonly label: string }[];
}

export interface DetailRow {
  readonly label: string;
  readonly value: string;
}

export interface NoticeAction {
  /** 主機定義的動作識別，按下時原樣送回。 */
  readonly id: string;
  readonly label: string;
}

export interface Notice {
  /** 種類決定圖示與色彩；同一張卡片中每種最多一則。 */
  readonly kind: NoticeKind;
  readonly text: string;
  readonly details: readonly string[];
  readonly actions: readonly NoticeAction[];
}

export interface Attachment {
  readonly id: string;
  readonly name: string;
  /** 已格式化的大小文字。 */
  readonly size: string;
  readonly state: AttachmentState;
  /** 下載進度（0～100）；不在下載中或進度未知時為 null。 */
  readonly progress: number | null;
  readonly icon: AttachmentIcon;
}

export interface CardAction {
  readonly id: CardActionId;
  /**
   * 不可用的原因；可用時為 null。不可用的按鈕仍然可以取得焦點與按下（主機收到後說明原因、不執行），
   * 使用者因此能以鍵盤讀到原因。
   */
  readonly unavailableReason: string | null;
}

/** 卡片標頭的一則警示；摺疊與展開時都顯示。 */
export interface CardWarning {
  readonly kind: CardWarningKind;
  readonly text: string;
}

export type Body =
  /** 下載中：骨架；text 是額外的說明（例如下載很久時），沒有時為 null。 */
  | { readonly kind: 'loading'; readonly text: string | null }
  /** 沒有可顯示的內文：只顯示說明文字。 */
  | { readonly kind: 'message'; readonly text: string }
  /** 郵件內容：在沙箱框架中顯示。 */
  | {
      readonly kind: 'frame';
      /** 消毒後的框架內容；只會成為沙箱框架的文件，絕不插入受信任頁面。 */
      readonly frameContent: string;
      /** 框架文件自己的內容安全政策，放在框架文件的最前面。 */
      readonly frameCsp: string;
      /** 內容中有帶 md-quote 類別、可以摺疊的末端引文。 */
      readonly hasQuote: boolean;
      /** 引文預設摺疊；使用者在頁面中切換後以使用者的選擇為準。 */
      readonly quoteCollapsed: boolean;
      readonly colorMode: ColorMode;
    };

export interface Card {
  readonly messageId: string;
  /** 展開狀態由主機決定；頁面送出 toggleCard 後等待主機的 updateCard。 */
  readonly expanded: boolean;
  /** 最後一封顯示的郵件不能摺疊。 */
  readonly collapsible: boolean;
  /** 草稿以草稿卡片呈現：展開時是收件者、摘要與動作，沒有內文、通知、附件與詳細標頭。 */
  readonly draft: boolean;
  /** 衝突副本的標示（「衝突的版本」與它的來源）；不是衝突副本時為 null。 */
  readonly conflict: string | null;
  /** 寄件者的顯示名稱，沒有時是位址。 */
  readonly sender: string;
  /** 展開時顯示在名稱旁的位址；與名稱相同或沒有時為空字串。 */
  readonly senderAddress: string;
  readonly avatar: { readonly text: string; readonly color: AvatarColor };
  /** 內文摘要的第一行；尚未下載時為空字串。 */
  readonly snippet: string;
  readonly hasAttachments: boolean;
  readonly time: string;
  /** 完整的日期與時間，作為時間的提示文字。 */
  readonly fullTime: string;
  /** 收件者摘要，按下時展開詳細標頭。 */
  readonly recipients: string;
  readonly details: readonly DetailRow[];
  /** 標頭的警示，每種最多一則；沒有時是空的。 */
  readonly warnings: readonly CardWarning[];
  readonly notices: readonly Notice[];
  /** 郵件中的會議邀請；沒有時為 null。 */
  readonly invite: Invite | null;
  readonly attachments: readonly Attachment[];
  /** 卡片的動作，依呈現的順序；只在展開時顯示。 */
  readonly actions: readonly CardAction[];
  /** 摺疊的卡片可以不帶內文（展開時主機再以 updateCard 送來）；展開而沒有內文時顯示骨架。 */
  readonly body: Body | null;
}

export type CardChanges = Partial<Omit<Card, 'messageId'>>;

export type ThreadItem =
  | ({ readonly kind: 'card' } & Card)
  /** 連續數封摺疊的郵件合成的一列；按下時頁面送出 expandGroup。 */
  | { readonly kind: 'group'; readonly groupId: string; readonly label: string };

interface HostEnvelope {
  readonly session: string;
  readonly revision: number;
}

export type HostMessage = HostEnvelope &
  (
    | { readonly type: 'init'; readonly strings: StringTable; readonly language: string; readonly reducedMotion: boolean }
    | {
        readonly type: 'showThread';
        readonly threadId: string;
        /** 隱藏郵件的提示文字；沒有隱藏的郵件時為 null。 */
        readonly hidden: { readonly text: string } | null;
        readonly items: readonly ThreadItem[];
      }
    | { readonly type: 'updateCard'; readonly messageId: string; readonly changes: CardChanges }
    | { readonly type: 'removeCard'; readonly messageId: string }
    | { readonly type: 'scrollToCard'; readonly messageId: string }
    | { readonly type: 'focusCard'; readonly messageId: string }
    | { readonly type: 'clear' }
    /**
     * 在討論串已載入的內文中尋找：values 是查詢的值（原文，之後可能另加正規化的值），各自比對後合併；
     * generation 是主機的查詢世代，結果原樣帶回。showCurrent 為 false 時只標示命中、不設目前的命中。
     */
    | { readonly type: 'find'; readonly generation: number; readonly values: readonly string[]; readonly showCurrent: boolean }
    | { readonly type: 'findNext' }
    | { readonly type: 'findPrevious' }
    /** 結束尋找並移除所有標示。 */
    | { readonly type: 'clearFind' }
  );

export type PageMessage =
  | { readonly type: 'ready' }
  | {
      readonly type: 'rejected';
      readonly reason: RejectReason;
      /** 被拒絕訊息的型別；讀不出型別或不是主機的訊息時為 null。 */
      readonly rejectedType: string | null;
      /** host：主機的訊息不合規；frame：郵件框架送來 postMessage（框架不能執行指令碼，出現就代表防護失效）。 */
      readonly source: 'host' | 'frame';
    }
  | { readonly type: 'toggleCard'; readonly messageId: string; readonly expanded: boolean }
  | { readonly type: 'expandGroup'; readonly threadId: string; readonly groupId: string }
  | { readonly type: 'showHidden'; readonly threadId: string }
  | { readonly type: 'noticeAction'; readonly messageId: string; readonly kind: NoticeKind; readonly action: string }
  | { readonly type: 'attachmentAction'; readonly messageId: string; readonly attachmentId: string; readonly action: AttachmentAction }
  | { readonly type: 'saveAllAttachments'; readonly messageId: string }
  | { readonly type: 'detailsToggled'; readonly messageId: string; readonly open: boolean }
  /**
   * 使用者在頁面中切換了一封郵件的末端引文：expanded 是切換之後引文是否展開。主機依它保存這封郵件的選擇，
   * 列印時以同樣的狀態處理引文，之後送來的內文也帶著這個選擇。
   */
  | { readonly type: 'quoteToggled'; readonly messageId: string; readonly expanded: boolean }
  /** 鍵盤焦點移到某一張卡片之內（點擊也會移動焦點）；移到卡片以外的頁面元素時 messageId 為 null。 */
  | { readonly type: 'cardFocused'; readonly messageId: string | null }
  | { readonly type: 'cardAction'; readonly messageId: string; readonly action: CardActionId }
  /**
   * 信內尋找的結果：總數（最多 findMatches）、目前是第幾個（從 1 起算，沒有目前的命中時為 null）、命中是否超過上限。
   * generation 是這個結果所屬的查詢世代；結果隨內文載入與使用者移動目前的命中而更新，每次都送出完整的值。
   */
  | { readonly type: 'findResult'; readonly generation: number; readonly total: number; readonly current: number | null; readonly limitReached: boolean }
  | { readonly type: 'inviteAction'; readonly messageId: string; readonly action: InviteActionId }
  /** 按下邀請卡片上列出的第 index 個時間衝突（從 0 起算）。 */
  | { readonly type: 'inviteConflict'; readonly messageId: string; readonly index: number }
  /** 「同時加入行事曆」的勾選或行事曆的選擇改變：送出兩者目前的值。 */
  | { readonly type: 'inviteCalendar'; readonly messageId: string; readonly add: boolean; readonly calendarId: string };

const hostTypes: ReadonlySet<string> = new Set([
  'init',
  'showThread',
  'updateCard',
  'removeCard',
  'scrollToCard',
  'focusCard',
  'clear',
  'find',
  'findNext',
  'findPrevious',
  'clearFind',
]);
const pageTypes: ReadonlySet<string> = new Set([
  'ready',
  'rejected',
  'toggleCard',
  'expandGroup',
  'showHidden',
  'noticeAction',
  'attachmentAction',
  'saveAllAttachments',
  'detailsToggled',
  'quoteToggled',
  'cardFocused',
  'cardAction',
  'findResult',
  'inviteAction',
  'inviteConflict',
  'inviteCalendar',
]);
const rejectReasons: readonly RejectReason[] = ['malformed', 'unknown-type', 'wrong-session', 'stale-revision', 'invalid-payload', 'composing'];

/** 郵件、討論串、附件、群組與動作的識別：主機的資料列識別碼或 MIME 部分編號，不含會被誤當成標記的字元。 */
const identifierPattern = /^[A-Za-z0-9._:-]{1,64}$/;
const languagePattern = /^[A-Za-z]{2,8}(-[A-Za-z0-9]{1,8})*$/;

/** 驗證失敗時拋出，只在本檔內部使用，由讀取函式轉成 invalid-payload。 */
class InvalidPayload extends Error {}

function fail(): never {
  throw new InvalidPayload();
}

function object(value: unknown, keys: readonly string[]): JsonObject {
  return isObject(value) && hasOnlyKeys(value, keys) ? value : fail();
}

function text(value: unknown, max: number): string {
  return typeof value === 'string' && value.length <= max ? value : fail();
}

function nonEmptyText(value: unknown, max: number): string {
  const result = text(value, max);
  return result.trim() === '' ? fail() : result;
}

function identifier(value: unknown): string {
  return typeof value === 'string' && identifierPattern.test(value) ? value : fail();
}

function bool(value: unknown): boolean {
  return typeof value === 'boolean' ? value : fail();
}

function oneOf<T extends string>(value: unknown, allowed: readonly T[]): T {
  return typeof value === 'string' && (allowed as readonly string[]).includes(value) ? (value as T) : fail();
}

function generation(value: unknown): number {
  return typeof value === 'number' && Number.isSafeInteger(value) && value >= 0 ? value : fail();
}

function list<T>(value: unknown, max: number, read: (item: unknown) => T): T[] {
  return Array.isArray(value) && value.length <= max ? value.map(read) : fail();
}

function unique<T>(items: readonly T[], key: (item: T) => string): readonly T[] {
  return new Set(items.map(key)).size === items.length ? items : fail();
}

/** 必要欄位：物件中沒有這個欄位也算不符（undefined 不是任何合法的值）。 */
function required(source: JsonObject, key: string): unknown {
  return key in source ? source[key] : fail();
}

function readDetailRow(value: unknown): DetailRow {
  const row = object(value, ['label', 'value']);
  return { label: text(required(row, 'label'), limits.shortText), value: text(required(row, 'value'), limits.detailValue) };
}

function readNotice(value: unknown): Notice {
  const notice = object(value, ['kind', 'text', 'details', 'actions']);
  const actions = list(required(notice, 'actions'), limits.noticeActions, (item) => {
    const action = object(item, ['id', 'label']);
    return { id: identifier(required(action, 'id')), label: nonEmptyText(required(action, 'label'), limits.shortText) };
  });
  return {
    kind: oneOf(required(notice, 'kind'), noticeKinds),
    text: nonEmptyText(required(notice, 'text'), limits.text),
    details: list(required(notice, 'details'), limits.noticeDetails, (item) => text(item, limits.text)),
    actions: unique(actions, (action) => action.id),
  };
}

function readAttachment(value: unknown): Attachment {
  const attachment = object(value, ['id', 'name', 'size', 'state', 'progress', 'icon']);
  const progress = required(attachment, 'progress');
  if (progress !== null && (typeof progress !== 'number' || !Number.isFinite(progress) || progress < 0 || progress > 100)) {
    fail();
  }
  return {
    id: identifier(required(attachment, 'id')),
    name: nonEmptyText(required(attachment, 'name'), limits.text),
    size: text(required(attachment, 'size'), limits.shortText),
    state: oneOf(required(attachment, 'state'), attachmentStates),
    progress,
    icon: oneOf(required(attachment, 'icon'), attachmentIcons),
  };
}

function readCardAction(value: unknown): CardAction {
  const action = object(value, ['id', 'unavailableReason']);
  const reason = required(action, 'unavailableReason');
  return {
    id: oneOf(required(action, 'id'), cardActionIds),
    unavailableReason: reason === null ? null : nonEmptyText(reason, limits.text),
  };
}

function readCardWarning(value: unknown): CardWarning {
  const warning = object(value, ['kind', 'text']);
  return { kind: oneOf(required(warning, 'kind'), cardWarningKinds), text: nonEmptyText(required(warning, 'text'), limits.text) };
}

function readInvite(value: unknown): Invite | null {
  if (value === null) {
    return null;
  }
  const invite = object(value, ['method', 'methodText', 'title', 'cancelled', 'label', 'rows', 'notes', 'answersLabel', 'answers', 'busy', 'newer', 'exportLabel', 'calendar', 'commands']);
  const rows = list(required(invite, 'rows'), limits.inviteRows, (item) => {
    const row = object(item, ['kind', 'label', 'value', 'link']);
    return {
      kind: oneOf(required(row, 'kind'), inviteRowKinds),
      label: nonEmptyText(required(row, 'label'), limits.shortText),
      value: nonEmptyText(required(row, 'value'), limits.text),
      link: bool(required(row, 'link')),
    };
  });
  const answers = list(required(invite, 'answers'), limits.inviteAnswers, (item) => {
    const answer = object(item, ['id', 'label', 'selected']);
    return {
      id: oneOf(required(answer, 'id'), inviteAnswerIds),
      label: nonEmptyText(required(answer, 'label'), limits.shortText),
      selected: bool(required(answer, 'selected')),
    };
  });
  const commands = list(required(invite, 'commands'), limits.inviteCommands, (item) => {
    const command = object(item, ['id', 'label']);
    return { id: oneOf(required(command, 'id'), inviteCommandIds), label: nonEmptyText(required(command, 'label'), limits.shortText) };
  });
  const newer = required(invite, 'newer');
  let readNewer: Invite['newer'] = null;
  if (newer !== null) {
    const hint = object(newer, ['text', 'actionLabel']);
    const actionLabel = required(hint, 'actionLabel');
    readNewer = {
      text: nonEmptyText(required(hint, 'text'), limits.text),
      actionLabel: actionLabel === null ? null : nonEmptyText(actionLabel, limits.shortText),
    };
  }
  return {
    method: oneOf(required(invite, 'method'), inviteMethods),
    methodText: nonEmptyText(required(invite, 'methodText'), limits.shortText),
    title: nonEmptyText(required(invite, 'title'), limits.text),
    cancelled: bool(required(invite, 'cancelled')),
    label: nonEmptyText(required(invite, 'label'), limits.shortText),
    rows: unique(rows, (row) => row.kind),
    notes: list(required(invite, 'notes'), limits.inviteNotes, (item) => nonEmptyText(item, limits.text)),
    answersLabel: nonEmptyText(required(invite, 'answersLabel'), limits.shortText),
    answers: unique(answers, (answer) => answer.id),
    busy: bool(required(invite, 'busy')),
    newer: readNewer,
    exportLabel: nonEmptyText(required(invite, 'exportLabel'), limits.shortText),
    calendar: readInviteCalendar(required(invite, 'calendar')),
    commands: unique(commands, (command) => command.id),
  };
}

function nullableText(value: unknown, max: number): string | null {
  return value === null ? null : nonEmptyText(value, max);
}

function readInviteCalendar(value: unknown): InviteCalendar | null {
  if (value === null) {
    return null;
  }
  const calendar = object(value, ['copy', 'conflicts', 'add']);
  const copyValue = required(calendar, 'copy');
  let copy: InviteCopy | null = null;
  if (copyValue !== null) {
    const source = object(copyValue, ['text', 'status', 'outdated', 'actionLabel']);
    copy = {
      text: nonEmptyText(required(source, 'text'), limits.text),
      status: nullableText(required(source, 'status'), limits.shortText),
      outdated: nullableText(required(source, 'outdated'), limits.text),
      actionLabel: nullableText(required(source, 'actionLabel'), limits.shortText),
    };
  }
  const conflictsValue = required(calendar, 'conflicts');
  let conflicts: InviteConflicts | null = null;
  if (conflictsValue !== null) {
    const source = object(conflictsValue, ['text', 'items']);
    const items = list(required(source, 'items'), limits.inviteConflicts, (item) => {
      const conflict = object(item, ['title', 'time']);
      return { title: nonEmptyText(required(conflict, 'title'), limits.text), time: nonEmptyText(required(conflict, 'time'), limits.shortText) };
    });
    if (items.length === 0) {
      fail();
    }
    conflicts = { text: nonEmptyText(required(source, 'text'), limits.text), items };
  }
  const addValue = required(calendar, 'add');
  let add: InviteAddition | null = null;
  if (addValue !== null) {
    const source = object(addValue, ['label', 'checked', 'calendarLabel', 'calendars']);
    const calendars = list(required(source, 'calendars'), limits.inviteCalendars, (item) => {
      const choice = object(item, ['id', 'name', 'selected']);
      return { id: identifier(required(choice, 'id')), name: nonEmptyText(required(choice, 'name'), limits.text), selected: bool(required(choice, 'selected')) };
    });
    if (calendars.filter((choice) => choice.selected).length !== 1) {
      fail();
    }
    add = {
      label: nonEmptyText(required(source, 'label'), limits.shortText),
      checked: bool(required(source, 'checked')),
      calendarLabel: nonEmptyText(required(source, 'calendarLabel'), limits.shortText),
      calendars: unique(calendars, (choice) => choice.id),
    };
  }
  return { copy, conflicts, add };
}

function readBody(value: unknown): Body | null {
  if (value === null) {
    return null;
  }
  if (!isObject(value)) {
    fail();
  }
  switch (value.kind) {
    case 'loading': {
      const body = object(value, ['kind', 'text']);
      const note = required(body, 'text');
      return { kind: 'loading', text: note === null ? null : nonEmptyText(note, limits.text) };
    }
    case 'message': {
      const body = object(value, ['kind', 'text']);
      return { kind: 'message', text: nonEmptyText(required(body, 'text'), limits.text) };
    }
    case 'frame': {
      const body = object(value, ['kind', 'frameContent', 'frameCsp', 'hasQuote', 'quoteCollapsed', 'colorMode']);
      return {
        kind: 'frame',
        frameContent: text(required(body, 'frameContent'), limits.frameContent),
        frameCsp: nonEmptyText(required(body, 'frameCsp'), limits.frameCsp),
        hasQuote: bool(required(body, 'hasQuote')),
        quoteCollapsed: bool(required(body, 'quoteCollapsed')),
        colorMode: oneOf(required(body, 'colorMode'), colorModes),
      };
    }
    default:
      return fail();
  }
}

/** 卡片除了識別碼以外的每個欄位與它的讀取方式；showThread 需要全部，updateCard 只需要要改的。 */
const cardFieldReaders: { readonly [K in keyof CardChanges]-?: (value: unknown) => NonNullable<CardChanges[K]> | null } = {
  expanded: bool,
  collapsible: bool,
  draft: bool,
  conflict: (value) => (value === null ? null : nonEmptyText(value, limits.text)),
  sender: (value) => nonEmptyText(value, limits.text),
  senderAddress: (value) => text(value, limits.text),
  avatar: (value) => {
    const avatar = object(value, ['text', 'color']);
    return { text: text(required(avatar, 'text'), limits.avatarText), color: oneOf(required(avatar, 'color'), avatarColors) };
  },
  snippet: (value) => text(value, limits.text),
  hasAttachments: bool,
  time: (value) => text(value, limits.shortText),
  fullTime: (value) => text(value, limits.shortText),
  recipients: (value) => text(value, limits.text),
  details: (value) => list(value, limits.detailRows, readDetailRow),
  warnings: (value) => unique(list(value, limits.cardWarnings, readCardWarning), (warning) => warning.kind),
  notices: (value) => unique(list(value, limits.notices, readNotice), (notice) => notice.kind),
  invite: readInvite,
  attachments: (value) => unique(list(value, limits.attachments, readAttachment), (attachment) => attachment.id),
  actions: (value) => unique(list(value, limits.cardActions, readCardAction), (action) => action.id),
  body: readBody,
};

const cardFields = Object.keys(cardFieldReaders) as (keyof CardChanges)[];

function readCardChanges(source: JsonObject, requireAll: boolean): CardChanges {
  const changes: Record<string, unknown> = {};
  for (const field of cardFields) {
    if (field in source) {
      changes[field] = cardFieldReaders[field](source[field]);
    } else if (requireAll) {
      fail();
    }
  }
  return changes;
}

function readItem(value: unknown): ThreadItem {
  if (!isObject(value)) {
    fail();
  }
  if (value.kind === 'group') {
    const group = object(value, ['kind', 'groupId', 'label']);
    return { kind: 'group', groupId: identifier(required(group, 'groupId')), label: nonEmptyText(required(group, 'label'), limits.text) };
  }
  if (value.kind === 'card') {
    const card = object(value, ['kind', 'messageId', ...cardFields]);
    return { kind: 'card', messageId: identifier(required(card, 'messageId')), ...(readCardChanges(card, true) as Omit<Card, 'messageId'>) };
  }
  return fail();
}

function readStrings(value: unknown): StringTable {
  const table = object(value, stringKeys);
  const strings: Record<string, string> = {};
  for (const key of stringKeys) {
    strings[key] = text(required(table, key), limits.text);
  }
  return strings as StringTable;
}

function readPayload(message: JsonObject & { type: string }, envelope: HostEnvelope): HostMessage {
  const base = ['type', 'session', 'revision'];
  switch (message.type) {
    case 'init': {
      const init = object(message, [...base, 'strings', 'language', 'reducedMotion']);
      const language = text(required(init, 'language'), limits.language);
      return {
        type: 'init',
        ...envelope,
        strings: readStrings(required(init, 'strings')),
        language: languagePattern.test(language) ? language : fail(),
        reducedMotion: bool(required(init, 'reducedMotion')),
      };
    }
    case 'showThread': {
      const show = object(message, [...base, 'threadId', 'hidden', 'items']);
      const hidden = required(show, 'hidden');
      const items = list(required(show, 'items'), limits.items, readItem);
      unique(items, (item) => (item.kind === 'card' ? `card:${item.messageId}` : `group:${item.groupId}`));
      return {
        type: 'showThread',
        ...envelope,
        threadId: identifier(required(show, 'threadId')),
        hidden: hidden === null ? null : { text: nonEmptyText(required(object(hidden, ['text']), 'text'), limits.text) },
        items,
      };
    }
    case 'updateCard': {
      const update = object(message, [...base, 'messageId', ...cardFields]);
      const changes = readCardChanges(update, false);
      if (Object.keys(changes).length === 0) {
        fail();
      }
      return { type: 'updateCard', ...envelope, messageId: identifier(required(update, 'messageId')), changes };
    }
    case 'removeCard':
    case 'scrollToCard':
    case 'focusCard': {
      const target = object(message, [...base, 'messageId']);
      return { type: message.type, ...envelope, messageId: identifier(required(target, 'messageId')) };
    }
    case 'clear':
      object(message, base);
      return { type: 'clear', ...envelope };
    case 'find': {
      const find = object(message, [...base, 'generation', 'values', 'showCurrent']);
      const values = required(find, 'values');
      return {
        type: 'find',
        ...envelope,
        generation: generation(required(find, 'generation')),
        values: isFindValues(values) ? [...values] : fail(),
        showCurrent: bool(required(find, 'showCurrent')),
      };
    }
    case 'findNext':
    case 'findPrevious':
    case 'clearFind':
      object(message, base);
      return { type: message.type, ...envelope };
    default:
      return fail();
  }
}

/** 讀取一則主機訊息：外框、工作階段、修訂必須比上一則接受的大，內容的每個欄位都必須合規。 */
export function readHostMessage(value: unknown, session: string, lastRevision: number): ReadResult<HostMessage> {
  const envelope = readEnvelope(value, session, hostTypes);
  if (!envelope.ok) {
    return envelope;
  }
  const message = envelope.value;
  if (message.revision <= lastRevision) {
    return { ok: false, reason: 'stale-revision', type: message.type };
  }
  try {
    return { ok: true, value: readPayload(message, { session, revision: message.revision }) };
  } catch (error) {
    if (error instanceof InvalidPayload) {
      return { ok: false, reason: 'invalid-payload', type: message.type };
    }
    throw error;
  }
}

function readPagePayload(message: JsonObject & { type: string }): void {
  const base = ['type', 'session', 'revision'];
  switch (message.type) {
    case 'ready':
      object(message, base);
      return;
    case 'rejected': {
      const rejected = object(message, [...base, 'reason', 'rejectedType', 'source']);
      oneOf(required(rejected, 'reason'), rejectReasons);
      const type = required(rejected, 'rejectedType');
      if (type !== null) {
        text(type, 64);
      }
      oneOf(required(rejected, 'source'), ['host', 'frame']);
      return;
    }
    case 'toggleCard': {
      const toggle = object(message, [...base, 'messageId', 'expanded']);
      identifier(required(toggle, 'messageId'));
      bool(required(toggle, 'expanded'));
      return;
    }
    case 'expandGroup': {
      const group = object(message, [...base, 'threadId', 'groupId']);
      identifier(required(group, 'threadId'));
      identifier(required(group, 'groupId'));
      return;
    }
    case 'showHidden':
      identifier(required(object(message, [...base, 'threadId']), 'threadId'));
      return;
    case 'noticeAction': {
      const action = object(message, [...base, 'messageId', 'kind', 'action']);
      identifier(required(action, 'messageId'));
      oneOf(required(action, 'kind'), noticeKinds);
      identifier(required(action, 'action'));
      return;
    }
    case 'attachmentAction': {
      const action = object(message, [...base, 'messageId', 'attachmentId', 'action']);
      identifier(required(action, 'messageId'));
      identifier(required(action, 'attachmentId'));
      oneOf(required(action, 'action'), attachmentActions);
      return;
    }
    case 'saveAllAttachments':
      identifier(required(object(message, [...base, 'messageId']), 'messageId'));
      return;
    case 'detailsToggled': {
      const details = object(message, [...base, 'messageId', 'open']);
      identifier(required(details, 'messageId'));
      bool(required(details, 'open'));
      return;
    }
    case 'quoteToggled': {
      const quote = object(message, [...base, 'messageId', 'expanded']);
      identifier(required(quote, 'messageId'));
      bool(required(quote, 'expanded'));
      return;
    }
    case 'cardFocused': {
      const focused = required(object(message, [...base, 'messageId']), 'messageId');
      if (focused !== null) {
        identifier(focused);
      }
      return;
    }
    case 'cardAction': {
      const action = object(message, [...base, 'messageId', 'action']);
      identifier(required(action, 'messageId'));
      oneOf(required(action, 'action'), cardActionIds);
      return;
    }
    case 'findResult': {
      const result = object(message, [...base, 'generation', 'total', 'current', 'limitReached']);
      generation(required(result, 'generation'));
      const total = required(result, 'total');
      if (typeof total !== 'number' || !Number.isSafeInteger(total) || total < 0 || total > limits.findMatches) {
        fail();
      }
      const current = required(result, 'current');
      if (current !== null && (typeof current !== 'number' || !Number.isSafeInteger(current) || current < 1 || current > total)) {
        fail();
      }
      bool(required(result, 'limitReached'));
      return;
    }
    case 'inviteAction': {
      const action = object(message, [...base, 'messageId', 'action']);
      identifier(required(action, 'messageId'));
      oneOf(required(action, 'action'), inviteActionIds);
      return;
    }
    case 'inviteConflict': {
      const conflict = object(message, [...base, 'messageId', 'index']);
      identifier(required(conflict, 'messageId'));
      const index = required(conflict, 'index');
      if (typeof index !== 'number' || !Number.isSafeInteger(index) || index < 0 || index >= limits.inviteConflicts) {
        fail();
      }
      return;
    }
    case 'inviteCalendar': {
      const choice = object(message, [...base, 'messageId', 'add', 'calendarId']);
      identifier(required(choice, 'messageId'));
      bool(required(choice, 'add'));
      identifier(required(choice, 'calendarId'));
      return;
    }
    default:
      fail();
  }
}

/**
 * 檢查一則頁面訊息是否符合協定（主機端的規則，修訂不得小於主機已接受的最後一則）。
 * 頁面自己不需要它；它是頁面訊息格式的可執行定義，供測試確認頁面送出的訊息與範例檔都合規。
 */
export function readPageMessage(value: unknown, session: string, lastRevision: number): ReadResult<PageMessage> {
  if (!isObject(value) || typeof value.type !== 'string') {
    return { ok: false, reason: 'malformed' };
  }
  const type = value.type;
  if (!pageTypes.has(type)) {
    return { ok: false, reason: 'unknown-type', type };
  }
  if (!isSessionId(value.session) || typeof value.revision !== 'number' || !Number.isSafeInteger(value.revision) || value.revision < 0) {
    return { ok: false, reason: 'malformed', type };
  }
  if (value.session !== session) {
    return { ok: false, reason: 'wrong-session', type };
  }
  if (value.revision < lastRevision) {
    return { ok: false, reason: 'stale-revision', type };
  }
  try {
    readPagePayload({ ...value, type });
  } catch (error) {
    if (error instanceof InvalidPayload) {
      return { ok: false, reason: 'invalid-payload', type };
    }
    throw error;
  }
  const message: JsonObject = { ...value };
  delete message.session;
  delete message.revision;
  return { ok: true, value: message as unknown as PageMessage };
}
