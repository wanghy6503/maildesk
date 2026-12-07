// 編輯器與主機之間的白名單訊息。每則訊息都帶型別與工作階段；會改變或讀取文件的主機訊息另帶修訂：
// setDocument 與 importHtml 必須給出比目前更大的修訂（主機宣告新的起點）；
// 其他帶修訂的訊息必須等於目前的修訂，較小是過期，較大代表主機的狀態不可能成立。
// 未知的型別、不符的工作階段、多餘或缺少的欄位與型別錯誤一律整則拒絕，不部分處理。

import { Node as ProseMirrorNode, type Schema } from '@tiptap/pm/model';
import { hasOnlyKeys, isObject, isRevision, isSessionId, type JsonObject } from '../shared/envelope';
import {
  checkDocumentJson,
  checkTypedBlocks,
  isAlignment,
  isAllowedHref,
  isColorName,
  isContentId,
  isDimension,
  isFontSize,
  isSignatureId,
  isTypedBlock,
  imageHostOrigin,
  type Alignment,
  type ColorName,
  type EditorFormat,
  type FontSize,
  type JsonNode,
} from './model';
import { htmlSchema, plainSchema } from './schema';

export type EditorRejectReason = 'unknown-type' | 'wrong-session' | 'stale-revision' | 'invalid-payload' | 'composing' | 'not-initialized';

export type ReadResult<T> =
  | { readonly ok: true; readonly value: T }
  | { readonly ok: false; readonly reason: EditorRejectReason; readonly type: string | null };

export const stringKeys = [
  'quoteExpand',
  'quoteCollapse',
  'quoteRemove',
  'quoteMakeEditable',
  'quoteUnavailable',
  'variablePlaceholder',
  'imageAlt',
] as const;

export type EditorStrings = Readonly<Record<(typeof stringKeys)[number], string>>;

/** 沒有參數的命令。 */
export const simpleCommands = [
  'toggleBold',
  'toggleItalic',
  'toggleUnderline',
  'toggleStrike',
  'toggleCode',
  'toggleBulletList',
  'toggleOrderedList',
  'toggleBlockquote',
  'indent',
  'outdent',
  'unsetLink',
  'clearFormatting',
  'insertHorizontalRule',
  'removeSignature',
  'expandQuote',
  'collapseQuote',
  'removeQuote',
  'makeQuoteEditable',
  'nextVariable',
  'previousVariable',
  'undo',
  'redo',
  'convertToPlain',
  'convertToHtml',
] as const;

export type SimpleCommand = (typeof simpleCommands)[number];

export type Command =
  | { readonly command: SimpleCommand }
  | { readonly command: 'setColor'; readonly color: ColorName | null }
  | { readonly command: 'setFontSize'; readonly size: FontSize | null }
  | { readonly command: 'setAlign'; readonly align: Alignment }
  | { readonly command: 'setLink'; readonly href: string }
  | { readonly command: 'insertImage'; readonly cid: string; readonly alt: string; readonly width: number | null; readonly height: number | null }
  | { readonly command: 'setSignature'; readonly id: string; readonly html: string; readonly text: string }
  | { readonly command: 'applyTemplate'; readonly content: readonly JsonNode[] }
  | { readonly command: 'replaceRange'; readonly range: string; readonly expected: string; readonly text: string }
  | { readonly command: 'insertText'; readonly text: string };

export type CommandName = Command['command'];

/** 純文字格式下可以執行的命令；其他命令會改變格式或需要 HTML 才有的節點。 */
export const plainCommands: ReadonlySet<CommandName> = new Set<CommandName>(['undo', 'redo', 'convertToHtml', 'applyTemplate', 'replaceRange', 'insertText']);

export type HostMessage =
  | {
      readonly type: 'init';
      readonly session: string;
      readonly format: EditorFormat;
      readonly spellcheck: boolean;
      readonly language: string;
      readonly strings: EditorStrings;
      readonly tokens: readonly (readonly [string, string])[];
    }
  | { readonly type: 'setDocument'; readonly revision: number; readonly doc: JsonNode }
  | { readonly type: 'importHtml'; readonly revision: number; readonly html: string }
  | { readonly type: 'runCommand'; readonly revision: number; readonly command: Command }
  | { readonly type: 'setQuoteDisplay'; readonly sourceMessageId: string; readonly html: string }
  | { readonly type: 'setImageSources'; readonly sources: ReadonlyMap<string, string> }
  | { readonly type: 'requestContent'; readonly revision: number; readonly requestId: string }
  | { readonly type: 'requestSelection'; readonly revision: number; readonly requestId: string }
  | { readonly type: 'setLocked'; readonly locked: boolean }
  | { readonly type: 'focus'; readonly at: 'start' | 'end' | 'restore' };

export type HostMessageType = HostMessage['type'];

export interface PasteCounts {
  readonly flattenedTables: number;
  readonly droppedImages: number;
  readonly droppedElements: number;
}

export interface SelectionState {
  readonly focused: boolean;
  readonly marks: readonly string[];
  readonly color: ColorName | null;
  readonly size: FontSize | null;
  readonly align: Alignment | null;
  readonly blocks: readonly string[];
  readonly link: string | null;
  readonly canUndo: boolean;
  readonly canRedo: boolean;
  readonly inVariable: boolean;
}

/** 編輯器送出的訊息（不含外框的 session，由送出時補上）。 */
export type EditorMessage =
  | { readonly type: 'ready' }
  | { readonly type: 'changed'; readonly revision: number; readonly origin: 'user' | 'host' }
  | {
      readonly type: 'content';
      readonly requestId: string;
      readonly revision: number;
      readonly doc: JsonObject;
      readonly html: string;
      readonly text: string;
      readonly userText: string;
      readonly unfilledVariables: number;
    }
  | ({ readonly type: 'selection' } & SelectionState)
  | {
      readonly type: 'selectedText';
      readonly requestId: string;
      readonly revision: number;
      readonly from: number;
      readonly to: number;
      readonly text: string;
      readonly whole: boolean;
    }
  | { readonly type: 'composition'; readonly composing: boolean }
  | ({ readonly type: 'pasteReport' } & PasteCounts)
  | ({ readonly type: 'importReport' } & PasteCounts)
  | { readonly type: 'imagePasted'; readonly name: string; readonly mimeType: string; readonly data: string }
  | { readonly type: 'filesDropped' }
  | { readonly type: 'focusLeave'; readonly direction: 'next' | 'previous' }
  | { readonly type: 'requestConfirm'; readonly action: 'makeQuoteEditable' }
  | { readonly type: 'rejected'; readonly reason: EditorRejectReason; readonly rejectedType: string | null };

/** 解析主機訊息時需要的編輯器狀態。 */
export interface ProtocolState {
  /** 網址查詢字串中的工作階段；有時 init 必須與它相同。 */
  readonly locationSession: string | undefined;
  /** init 之後確定的工作階段；尚未 init 時為 undefined。 */
  readonly session: string | undefined;
  readonly format: EditorFormat;
  readonly revision: number;
}

const hostTypes: ReadonlySet<string> = new Set<HostMessageType>([
  'init',
  'setDocument',
  'importHtml',
  'runCommand',
  'setQuoteDisplay',
  'setImageSources',
  'requestContent',
  'requestSelection',
  'setLocked',
  'focus',
]);

/** 會改變或讀取文件、帶修訂的主機訊息。 */
export const documentMessageTypes: ReadonlySet<string> = new Set(['setDocument', 'importHtml', 'runCommand', 'requestContent', 'requestSelection']);

const requestIdPattern = /^[A-Za-z0-9-]{1,64}$/;
/** 撰寫助手取代或插入的文字的字元數上限。 */
export const maxAssistantTextLength = 1_000_000;

/** 取代與插入的文字只能有換行與 Tab 這兩種控制字元（主機已把 CRLF 正規化為 LF）。 */
function isAssistantText(value: unknown): value is string {
  if (typeof value !== 'string' || value.length > maxAssistantTextLength) {
    return false;
  }
  for (let index = 0; index < value.length; index++) {
    const code = value.charCodeAt(index);
    if ((code < 0x20 && code !== 0x0a && code !== 0x09) || code === 0x7f) {
      return false;
    }
  }
  return true;
}
const languagePattern = /^[A-Za-z]{2,8}(?:-[A-Za-z0-9]{1,8}){0,6}$/;
const tokenNamePattern = /^--md-[a-z0-9-]{1,64}$/;
const colorValuePattern = /^(?:#[0-9A-Fa-f]{3,8}|(?:rgb|rgba|hsl|hsla)\([0-9.,%\s/]+\)|[A-Za-z]{3,20})$/;
const lengthValuePattern = /^-?[0-9]*\.?[0-9]+(?:px|em|rem|%|pt)?$/;
const fontValuePattern = /^[A-Za-z0-9 ,"'\-\u3000-\u9fff]{1,200}$/;
const maxStringLength = 200;
const maxHtmlLength = 50_000_000;
const maxImageSources = 1000;

function invalid(type: string): ReadResult<never> {
  return { ok: false, reason: 'invalid-payload', type };
}

function schemaFor(format: EditorFormat): Schema {
  return format === 'html' ? htmlSchema : plainSchema;
}

/** 文件必須完全符合允許清單、schema 與具型別區塊的規則；符合時傳回原本的 JSON。 */
export function readDocument(value: unknown, format: EditorFormat): JsonNode | undefined {
  if (!checkDocumentJson(value, format) || value.type !== 'doc') {
    return undefined;
  }
  try {
    ProseMirrorNode.fromJSON(schemaFor(format), value).check();
  } catch {
    return undefined;
  }
  return checkTypedBlocks(value) ? value : undefined;
}

/** 範本的內容：一串一般區塊（不得含具型別的區塊），可以是空的。 */
export function readTemplateContent(value: unknown, format: EditorFormat): readonly JsonNode[] | undefined {
  if (!Array.isArray(value)) {
    return undefined;
  }
  const blocks = value as unknown[];
  if (blocks.some((block) => isObject(block) && typeof block.type === 'string' && isTypedBlock(block.type))) {
    return undefined;
  }
  const doc = readDocument({ type: 'doc', content: blocks.length === 0 ? [{ type: 'paragraph' }] : blocks }, format);
  return doc === undefined ? undefined : (blocks as JsonNode[]);
}

function readStrings(value: unknown): EditorStrings | undefined {
  if (!isObject(value) || !hasOnlyKeys(value, stringKeys)) {
    return undefined;
  }
  for (const key of stringKeys) {
    const text = value[key];
    if (typeof text !== 'string' || text.length > maxStringLength) {
      return undefined;
    }
  }
  return value as unknown as EditorStrings;
}

/** 外觀參數只能是 --md- 開頭的名稱，值只能是色彩、長度或字型；其他值（例如時間、函式）不接受。 */
function readTokens(value: unknown): (readonly [string, string])[] | undefined {
  if (!isObject(value)) {
    return undefined;
  }
  const tokens: (readonly [string, string])[] = [];
  for (const [name, raw] of Object.entries(value)) {
    if (!tokenNamePattern.test(name) || typeof raw !== 'string') {
      return undefined;
    }
    const token = raw.trim();
    if (!(colorValuePattern.test(token) || lengthValuePattern.test(token) || fontValuePattern.test(token))) {
      return undefined;
    }
    tokens.push([name, token]);
  }
  return tokens.length <= 500 ? tokens : undefined;
}

function readCommand(message: JsonObject, format: EditorFormat): Command | undefined {
  const { command, args } = message;
  if (typeof command !== 'string') {
    return undefined;
  }
  if ((simpleCommands as readonly string[]).includes(command)) {
    return args === undefined ? { command: command as SimpleCommand } : undefined;
  }
  if (!isObject(args)) {
    return undefined;
  }
  switch (command) {
    case 'setColor':
      return hasOnlyKeys(args, ['color']) && 'color' in args && (args.color === null || isColorName(args.color))
        ? { command, color: args.color }
        : undefined;
    case 'setFontSize':
      return hasOnlyKeys(args, ['size']) && 'size' in args && (args.size === null || isFontSize(args.size)) ? { command, size: args.size } : undefined;
    case 'setAlign':
      return hasOnlyKeys(args, ['align']) && isAlignment(args.align) ? { command, align: args.align } : undefined;
    case 'setLink':
      return hasOnlyKeys(args, ['href']) && typeof args.href === 'string' && isAllowedHref(args.href) ? { command, href: args.href.trim() } : undefined;
    case 'insertImage': {
      const { cid, alt, width, height } = args;
      return hasOnlyKeys(args, ['cid', 'alt', 'width', 'height']) &&
        isContentId(cid) &&
        typeof alt === 'string' &&
        alt.length <= 1000 &&
        'width' in args &&
        'height' in args &&
        isDimension(width) &&
        isDimension(height)
        ? { command, cid, alt, width, height }
        : undefined;
    }
    case 'setSignature': {
      const { id, html, text } = args;
      return hasOnlyKeys(args, ['id', 'html', 'text']) &&
        isSignatureId(id) &&
        typeof html === 'string' &&
        html.length <= 1_000_000 &&
        typeof text === 'string' &&
        text.length <= 100_000
        ? { command, id, html, text }
        : undefined;
    }
    case 'applyTemplate': {
      if (!hasOnlyKeys(args, ['content'])) {
        return undefined;
      }
      const content = readTemplateContent(args.content, format);
      return content === undefined ? undefined : { command, content };
    }
    case 'replaceRange': {
      const { range, expected, text } = args;
      return hasOnlyKeys(args, ['range', 'expected', 'text']) &&
        typeof range === 'string' &&
        requestIdPattern.test(range) &&
        typeof expected === 'string' &&
        expected.length <= maxAssistantTextLength &&
        isAssistantText(text) &&
        text !== ''
        ? { command, range, expected, text }
        : undefined;
    }
    case 'insertText':
      return hasOnlyKeys(args, ['text']) && isAssistantText(args.text) && args.text !== '' ? { command, text: args.text } : undefined;
    default:
      return undefined;
  }
}

function readImageSources(value: unknown): Map<string, string> | undefined {
  if (!isObject(value)) {
    return undefined;
  }
  const entries = Object.entries(value);
  if (entries.length > maxImageSources) {
    return undefined;
  }
  const sources = new Map<string, string>();
  for (const [cid, url] of entries) {
    if (!isContentId(cid) || typeof url !== 'string' || url.length > 4000 || !url.startsWith(`${imageHostOrigin}/`) || /[\s"'<>\\]/.test(url)) {
      return undefined;
    }
    sources.set(cid, url);
  }
  return sources;
}

/** 取出訊息的修訂並套用先後規則；不合格時傳回拒絕的結果。 */
function checkRevision(message: JsonObject, type: string, current: number): ReadResult<number> {
  const { revision } = message;
  if (!isRevision(revision)) {
    return invalid(type);
  }
  if (type === 'setDocument' || type === 'importHtml') {
    return revision > current ? { ok: true, value: revision } : { ok: false, reason: 'stale-revision', type };
  }
  if (revision < current) {
    return { ok: false, reason: 'stale-revision', type };
  }
  // 主機不可能知道尚未發生的修訂
  return revision > current ? invalid(type) : { ok: true, value: revision };
}

function readInit(message: JsonObject, state: ProtocolState): ReadResult<HostMessage> {
  const type = 'init';
  const { session, format, spellcheck, language } = message;
  if (!isSessionId(session)) {
    return invalid(type);
  }
  const expected = state.session ?? state.locationSession;
  if (expected !== undefined && session !== expected) {
    return { ok: false, reason: 'wrong-session', type };
  }
  if (!hasOnlyKeys(message, ['type', 'session', 'format', 'spellcheck', 'language', 'strings', 'tokens'])) {
    return invalid(type);
  }
  if ((format !== 'html' && format !== 'plain') || typeof spellcheck !== 'boolean' || typeof language !== 'string' || !languagePattern.test(language)) {
    return invalid(type);
  }
  // 再次送出 init 只能改變外觀，不能改變格式（格式由轉換命令改變）
  if (state.session !== undefined && format !== state.format) {
    return invalid(type);
  }
  const strings = readStrings(message.strings);
  const tokens = readTokens(message.tokens);
  if (strings === undefined || tokens === undefined) {
    return invalid(type);
  }
  return { ok: true, value: { type, session, format, spellcheck, language, strings, tokens } };
}

export function readHostMessage(value: unknown, state: ProtocolState): ReadResult<HostMessage> {
  if (!isObject(value) || typeof value.type !== 'string') {
    return { ok: false, reason: 'invalid-payload', type: null };
  }
  const type = value.type.slice(0, 64);
  if (!hostTypes.has(value.type)) {
    return { ok: false, reason: 'unknown-type', type };
  }
  if (type === 'init') {
    return readInit(value, state);
  }
  if (state.session === undefined) {
    return { ok: false, reason: 'not-initialized', type };
  }
  if (typeof value.session !== 'string') {
    return invalid(type);
  }
  if (value.session !== state.session) {
    return { ok: false, reason: 'wrong-session', type };
  }
  const message = value;

  switch (type) {
    case 'setDocument': {
      if (!hasOnlyKeys(message, ['type', 'session', 'revision', 'doc'])) {
        return invalid(type);
      }
      const revision = checkRevision(message, type, state.revision);
      if (!revision.ok) {
        return revision;
      }
      const doc = readDocument(message.doc, state.format);
      return doc === undefined ? invalid(type) : { ok: true, value: { type, revision: revision.value, doc } };
    }
    case 'importHtml': {
      if (!hasOnlyKeys(message, ['type', 'session', 'revision', 'html']) || typeof message.html !== 'string' || message.html.length > maxHtmlLength) {
        return invalid(type);
      }
      const revision = checkRevision(message, type, state.revision);
      return revision.ok ? { ok: true, value: { type, revision: revision.value, html: message.html } } : revision;
    }
    case 'runCommand': {
      if (!hasOnlyKeys(message, ['type', 'session', 'revision', 'command', 'args'])) {
        return invalid(type);
      }
      const revision = checkRevision(message, type, state.revision);
      if (!revision.ok) {
        return revision;
      }
      const command = readCommand(message, state.format);
      if (command === undefined || (state.format === 'plain' && !plainCommands.has(command.command))) {
        return invalid(type);
      }
      return { ok: true, value: { type, revision: revision.value, command } };
    }
    case 'requestContent':
    case 'requestSelection': {
      const { requestId } = message;
      if (!hasOnlyKeys(message, ['type', 'session', 'revision', 'requestId']) || typeof requestId !== 'string' || !requestIdPattern.test(requestId)) {
        return invalid(type);
      }
      const revision = checkRevision(message, type, state.revision);
      return revision.ok ? { ok: true, value: { type, revision: revision.value, requestId } } : revision;
    }
    case 'setQuoteDisplay': {
      const { sourceMessageId, html } = message;
      return hasOnlyKeys(message, ['type', 'session', 'sourceMessageId', 'html']) &&
        typeof sourceMessageId === 'string' &&
        sourceMessageId.length <= 1000 &&
        typeof html === 'string' &&
        html.length <= maxHtmlLength
        ? { ok: true, value: { type, sourceMessageId, html } }
        : invalid(type);
    }
    case 'setImageSources': {
      const sources = hasOnlyKeys(message, ['type', 'session', 'sources']) ? readImageSources(message.sources) : undefined;
      return sources === undefined ? invalid(type) : { ok: true, value: { type, sources } };
    }
    case 'setLocked':
      return hasOnlyKeys(message, ['type', 'session', 'locked']) && typeof message.locked === 'boolean'
        ? { ok: true, value: { type, locked: message.locked } }
        : invalid(type);
    case 'focus': {
      const { at } = message;
      return hasOnlyKeys(message, ['type', 'session', 'at']) && (at === 'start' || at === 'end' || at === 'restore')
        ? { ok: true, value: { type, at } }
        : invalid(type);
    }
    default:
      return { ok: false, reason: 'unknown-type', type };
  }
}
