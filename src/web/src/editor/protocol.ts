// 編輯器與主機之間的白名單訊息。修訂編號是文件的修訂：
// 編輯器每次回報文件變更都把修訂加一；主機設定文件時必須給出比目前更大的修訂；
// 主機的其他訊息帶它所知道的最新修訂，比編輯器目前的修訂舊就是過期，一律拒絕。

import { Node as ProseMirrorNode, type Schema } from '@tiptap/pm/model';
import { hasOnlyKeys, isObject, readEnvelope, type JsonObject, type ReadResult, type RejectReason } from '../shared/envelope';
import { isAllowedHref } from './schema';

export const formattingCommands = [
  'toggleBold',
  'toggleItalic',
  'toggleBulletList',
  'toggleOrderedList',
  'toggleBlockquote',
  'setLink',
  'unsetLink',
  'undo',
  'redo',
  'setSignature',
  'removeSignature',
] as const;

export type FormattingCommand = (typeof formattingCommands)[number];

export type CommandArguments =
  | { readonly command: 'setLink'; readonly href: string }
  | { readonly command: 'setSignature'; readonly id: string; readonly text: string }
  | { readonly command: Exclude<FormattingCommand, 'setLink' | 'setSignature'> };

export type HostMessage =
  | { readonly type: 'setDocument'; readonly revision: number; readonly doc: ProseMirrorNode }
  | { readonly type: 'runCommand'; readonly revision: number; readonly command: CommandArguments }
  | { readonly type: 'requestContent'; readonly revision: number; readonly requestId: string };

export type EditorMessage =
  | { readonly type: 'ready' }
  | { readonly type: 'documentChanged'; readonly doc: JsonObject }
  | {
      readonly type: 'selectionChanged';
      readonly focused: boolean;
      readonly from: number;
      readonly to: number;
      readonly marks: readonly string[];
      readonly blocks: readonly string[];
    }
  | { readonly type: 'content'; readonly requestId: string; readonly doc: JsonObject; readonly html: string; readonly text: string }
  | { readonly type: 'pasteReport'; readonly flattenedTables: number; readonly droppedImages: number }
  | { readonly type: 'rejected'; readonly reason: RejectReason; readonly rejectedType: string | null };

const hostTypes: ReadonlySet<string> = new Set(['setDocument', 'runCommand', 'requestContent']);
const requestIdPattern = /^[A-Za-z0-9-]{1,64}$/;
const signatureIdPattern = /^[A-Za-z0-9-]{1,64}$/;

function invalid(type: string): ReadResult<never> {
  return { ok: false, reason: 'invalid-payload', type };
}

/** 主機送來的文件必須完全符合 schema；未知節點、未知標記或內容結構不合都整份拒絕。 */
export function readDocument(value: unknown, schema: Schema): ProseMirrorNode | undefined {
  if (!isObject(value) || value.type !== 'doc') {
    return undefined;
  }
  try {
    const doc = ProseMirrorNode.fromJSON(schema, value);
    doc.check();
    return doc;
  } catch {
    return undefined;
  }
}

function readCommand(message: JsonObject): CommandArguments | undefined {
  const { command, args } = message;
  if (typeof command !== 'string' || !(formattingCommands as readonly string[]).includes(command)) {
    return undefined;
  }
  switch (command) {
    case 'setLink':
      return isObject(args) && hasOnlyKeys(args, ['href']) && typeof args.href === 'string' && isAllowedHref(args.href)
        ? { command, href: args.href }
        : undefined;
    case 'setSignature':
      return isObject(args) &&
        hasOnlyKeys(args, ['id', 'text']) &&
        typeof args.id === 'string' &&
        signatureIdPattern.test(args.id) &&
        typeof args.text === 'string'
        ? { command, id: args.id, text: args.text }
        : undefined;
    default:
      return args === undefined ? { command: command as Exclude<FormattingCommand, 'setLink' | 'setSignature'> } : undefined;
  }
}

export function readHostMessage(value: unknown, session: string, currentRevision: number, schema: Schema): ReadResult<HostMessage> {
  const envelope = readEnvelope(value, session, hostTypes);
  if (!envelope.ok) {
    return envelope;
  }
  const message = envelope.value;
  const { type, revision } = message;

  if (type === 'setDocument') {
    if (revision <= currentRevision) {
      return { ok: false, reason: 'stale-revision', type };
    }
    if (!hasOnlyKeys(message, ['type', 'session', 'revision', 'doc'])) {
      return invalid(type);
    }
    const doc = readDocument(message.doc, schema);
    return doc === undefined ? invalid(type) : { ok: true, value: { type, revision, doc } };
  }

  if (revision < currentRevision) {
    return { ok: false, reason: 'stale-revision', type };
  }
  if (revision > currentRevision) {
    // 主機不可能知道尚未發生的修訂
    return invalid(type);
  }

  if (type === 'runCommand') {
    const command = hasOnlyKeys(message, ['type', 'session', 'revision', 'command', 'args']) ? readCommand(message) : undefined;
    return command === undefined ? invalid(type) : { ok: true, value: { type, revision, command } };
  }

  const { requestId } = message;
  return hasOnlyKeys(message, ['type', 'session', 'revision', 'requestId']) && typeof requestId === 'string' && requestIdPattern.test(requestId)
    ? { ok: true, value: { type: 'requestContent', revision, requestId } }
    : invalid(type);
}
