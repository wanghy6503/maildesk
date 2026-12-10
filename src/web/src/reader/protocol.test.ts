import { describe, expect, it } from 'vitest';
import { limits, readHostMessage, readPageMessage } from './protocol';
import { fixture, fixtures } from './testing/fixtures';

const session = '0123456789abcdef';

type Json = Record<string, unknown>;

/** 依路徑（以點分隔，數字是陣列索引）取得要修改的物件與欄位名稱。 */
function locate(message: Json, path: string): [Record<string, unknown>, string] {
  const parts = path.split('.');
  const last = parts.pop() ?? '';
  let target: unknown = message;
  for (const part of parts) {
    target = (target as Record<string, unknown>)[part];
  }
  return [target as Record<string, unknown>, last];
}

function withValue(name: string, path: string, value: unknown): Json {
  const message = fixture(name);
  const [target, key] = locate(message, path);
  target[key] = value;
  return message;
}

function without(name: string, path: string): Json {
  const message = fixture(name);
  const [target, key] = locate(message, path);
  if (Array.isArray(target)) {
    target.splice(Number(key), 1);
  } else {
    Reflect.deleteProperty(target, key);
  }
  return message;
}

/** 換成另一種 JSON 型別的值。 */
function wrongType(value: unknown): unknown {
  if (typeof value === 'string') {
    return 42;
  }
  if (typeof value === 'number') {
    return '1';
  }
  if (typeof value === 'boolean') {
    return 'true';
  }
  return value === null ? 42 : 'x';
}

function reasonOf(value: unknown, lastRevision: number): string | undefined {
  const result = readHostMessage(value, session, lastRevision);
  return result.ok ? undefined : result.reason;
}

function hostReason(value: Json): string | undefined {
  return reasonOf(value, (value.revision as number) - 1);
}

const envelopeKeys = ['type', 'session', 'revision'];

describe('host message fixtures', () => {
  const hostFixtures = fixtures('host.');

  it('cover every host message type', () => {
    expect(hostFixtures.map(([, message]) => message.type).sort()).toEqual(
      ['clear', 'clearFind', 'find', 'findNext', 'findPrevious', 'focusCard', 'init', 'removeCard', 'scrollToCard', 'showThread', 'updateCard'].sort(),
    );
  });

  it.each(hostFixtures)('%s passes validation', (_, message) => {
    const result = readHostMessage(message, session, (message.revision as number) - 1);
    expect(result.ok ? undefined : result.reason).toBeUndefined();
  });

  it.each(hostFixtures)('%s is rejected when its revision is not newer than the last accepted one', (_, message) => {
    const revision = message.revision as number;
    expect(reasonOf(message, revision)).toBe('stale-revision');
    expect(reasonOf(message, revision + 5)).toBe('stale-revision');
  });

  it.each(hostFixtures)('%s is rejected for another session', (name) => {
    expect(hostReason(withValue(name, 'session', 'fedcba9876543210'))).toBe('wrong-session');
    expect(hostReason(withValue(name, 'session', 'short'))).toBe('malformed');
  });

  it.each(hostFixtures)('%s is rejected with an extra field', (name) => {
    expect(hostReason(withValue(name, 'sandbox', 'allow-scripts'))).toBe('invalid-payload');
  });

  const fields = hostFixtures.flatMap(([name, message]) =>
    Object.keys(message)
      .filter((key) => !envelopeKeys.includes(key))
      .map((key): [string, string, unknown] => [name, key, message[key]]),
  );

  it.each(fields)('%s is rejected when %s has the wrong type', (name, key, value) => {
    expect(hostReason(withValue(name, key, wrongType(value)))).toBe('invalid-payload');
  });

  it.each(fields.filter(([name, key]) => name !== 'host.updateCard' || key === 'messageId'))('%s is rejected without %s', (name, key) => {
    expect(hostReason(without(name, key))).toBe('invalid-payload');
  });
});

describe('readHostMessage', () => {
  it.each([
    ['a string', 'showThread', 'malformed'],
    ['an array', [], 'malformed'],
    ['null', null, 'malformed'],
    ['an unknown type', { type: 'runScript', session, revision: 9, code: 'alert(1)' }, 'unknown-type'],
    ['a page message type', { type: 'toggleCard', session, revision: 9, messageId: '1', expanded: true }, 'unknown-type'],
    ['a fractional revision', { type: 'clear', session, revision: 1.5 }, 'malformed'],
  ])('rejects %s', (_, value, reason) => {
    expect(reasonOf(value, 0)).toBe(reason);
  });

  const tooLong = (max: number): string => 'x'.repeat(max + 1);
  const card = (index: number): Json => ({ ...(fixture('host.showThread').items as Json[])[0], messageId: `m${String(index)}` });

  it.each<[string, string, string, unknown]>([
    ['a card without an avatar', 'host.showThread', 'items.0.avatar', undefined],
    ['a card with an extra field', 'host.showThread', 'items.0.color', 'red'],
    ['a group with an extra field', 'host.showThread', 'items.1.count', 3],
    ['an item of an unknown kind', 'host.showThread', 'items.1.kind', 'banner'],
    ['a message id with markup', 'host.showThread', 'items.0.messageId', '"><script>'],
    ['an empty message id', 'host.showThread', 'items.0.messageId', ''],
    ['a thread id that is too long', 'host.showThread', 'threadId', tooLong(64)],
    ['a sender name over the limit', 'host.showThread', 'items.0.sender', tooLong(limits.text)],
    ['an empty sender name', 'host.showThread', 'items.0.sender', ' '],
    ['an unknown identity color', 'host.showThread', 'items.0.avatar.color', 'identity-9'],
    ['avatar text over the limit', 'host.showThread', 'items.0.avatar.text', tooLong(limits.avatarText)],
    ['a time over the limit', 'host.showThread', 'items.0.time', tooLong(limits.shortText)],
    ['a detail value over the limit', 'host.showThread', 'items.0.details.0.value', tooLong(limits.detailValue)],
    ['a detail row with an extra field', 'host.showThread', 'items.0.details.0.link', 'https://example.com'],
    ['too many detail rows', 'host.showThread', 'items.0.details', Array.from({ length: limits.detailRows + 1 }, () => ({ label: 'a', value: 'b' }))],
    ['an unknown notice kind', 'host.showThread', 'items.2.notices.0.kind', 'phishing'],
    ['two notices of the same kind', 'host.showThread', 'items.2.notices.1.kind', 'suspicious'],
    ['an empty notice text', 'host.showThread', 'items.2.notices.0.text', ''],
    ['too many notice details', 'host.showThread', 'items.2.notices.0.details', Array.from({ length: limits.noticeDetails + 1 }, () => 'x')],
    ['too many notice actions', 'host.showThread', 'items.2.notices.1.actions', Array.from({ length: limits.noticeActions + 1 }, (_, i) => ({ id: `a${String(i)}`, label: 'x' }))],
    ['a notice action id with spaces', 'host.showThread', 'items.2.notices.1.actions.0.id', 'show remote'],
    ['two notice actions with the same id', 'host.showThread', 'items.2.notices.1.actions.1.id', 'show-remote-once'],
    ['an unknown attachment state', 'host.showThread', 'items.2.attachments.0.state', 'queued'],
    ['an unknown attachment icon', 'host.showThread', 'items.2.attachments.0.icon', 'javascript'],
    ['a negative progress', 'host.showThread', 'items.2.attachments.1.progress', -1],
    ['a progress over 100', 'host.showThread', 'items.2.attachments.1.progress', 100.5],
    ['two attachments with the same id', 'host.showThread', 'items.2.attachments.1.id', '2'],
    ['too many attachments', 'host.showThread', 'items.2.attachments', Array.from({ length: limits.attachments + 1 }, (_, i) => ({ id: String(i), name: 'a.txt', size: '1 KB', state: 'notDownloaded', progress: null, icon: 'text' }))],
    ['an unknown body kind', 'host.showThread', 'items.2.body.kind', 'html'],
    ['a blank frame policy', 'host.showThread', 'items.2.body.frameCsp', '  '],
    ['a frame policy over the limit', 'host.showThread', 'items.2.body.frameCsp', tooLong(limits.frameCsp)],
    ['an unknown color mode', 'host.showThread', 'items.2.body.colorMode', 'invert'],
    ['a frame body with an extra field', 'host.showThread', 'items.2.body.sandbox', 'allow-scripts'],
    ['a loading body without its text field', 'host.showThread', 'items.3.body', { kind: 'loading' }],
    ['a hidden notice with an extra field', 'host.showThread', 'hidden', { text: 'x', count: 1 }],
    ['an empty hidden notice', 'host.showThread', 'hidden', { text: '' }],
    ['two cards with the same message id', 'host.showThread', 'items.3.messageId', '1003'],
    ['a string table without a key', 'host.init', 'strings.pageTitle', undefined],
    ['a string table with an unknown key', 'host.init', 'strings.extra', 'x'],
    ['a string over the limit', 'host.init', 'strings.draft', tooLong(limits.text)],
    ['a string that is not text', 'host.init', 'strings.draft', ['x']],
    ['a language with an underscore', 'host.init', 'language', 'zh_TW'],
    ['an empty language', 'host.init', 'language', ''],
    ['a card update with an unknown field', 'host.updateCard', 'sandbox', 'allow-scripts'],
    ['a card update with an invalid body', 'host.updateCard', 'body', { kind: 'frame' }],
    ['an unknown card action', 'host.showThread', 'items.2.actions.0.id', 'openWindow'],
    ['a card action with an extra field', 'host.showThread', 'items.2.actions.0.command', 'message.reply'],
    ['a card action without its reason field', 'host.showThread', 'items.2.actions.0', { id: 'reply' }],
    ['a blank unavailable reason', 'host.showThread', 'items.2.actions.0.unavailableReason', ' '],
    ['two card actions with the same id', 'host.showThread', 'items.2.actions.1.id', 'reply'],
    [
      'too many card actions',
      'host.showThread',
      'items.2.actions',
      ['reply', 'replyAll', 'forward', 'more', 'continueDraft', 'discardDraft', 'reply'].map((id) => ({ id, unavailableReason: null })),
    ],
    ['a card without its actions', 'host.showThread', 'items.0.actions', undefined],
    ['a card without its conflict field', 'host.showThread', 'items.0.conflict', undefined],
    ['an empty conflict text', 'host.showThread', 'items.6.conflict', ''],
    ['a conflict text over the limit', 'host.showThread', 'items.6.conflict', tooLong(limits.text)],
    ['a card without its warnings', 'host.showThread', 'items.0.warnings', undefined],
    ['an unknown warning kind', 'host.showThread', 'items.2.warnings.0.kind', 'phishing'],
    ['two warnings of the same kind', 'host.showThread', 'items.2.warnings.1.kind', 'replyTo'],
    ['an empty warning text', 'host.showThread', 'items.2.warnings.0.text', ' '],
    ['a warning text over the limit', 'host.showThread', 'items.2.warnings.0.text', tooLong(limits.text)],
    ['a warning with an extra field', 'host.showThread', 'items.2.warnings.0.link', 'https://example.com'],
    ['too many warnings', 'host.showThread', 'items.2.warnings', Array.from({ length: limits.cardWarnings + 1 }, () => ({ kind: 'replyTo', text: 'x' }))],
    ['a card update with an unknown warning kind', 'host.updateCard', 'warnings.0.kind', 'phishing'],
    ['a card without its invite field', 'host.showThread', 'items.0.invite', undefined],
    ['an invite of an unknown method', 'host.showThread', 'items.4.invite.method', 'publish'],
    ['an invite without its commands', 'host.showThread', 'items.4.invite.commands', undefined],
    ['an invite command that is not a calendar command', 'host.showThread', 'items.4.invite.commands.0.id', 'export'],
    ['an invite command without a label', 'host.showThread', 'items.4.invite.commands.0.label', ' '],
    ['too many invite commands', 'host.showThread', 'items.4.invite.commands', Array.from({ length: limits.inviteCommands + 1 }, () => ({ id: 'proposeNewTime', label: 'a' }))],
    ['an invite with an extra field', 'host.showThread', 'items.4.invite.script', 'x'],
    ['an empty invite title', 'host.showThread', 'items.4.invite.title', ' '],
    ['an invite title over the limit', 'host.showThread', 'items.4.invite.title', tooLong(limits.text)],
    ['an invite row of an unknown kind', 'host.showThread', 'items.4.invite.rows.0.kind', 'description'],
    ['two invite rows of the same kind', 'host.showThread', 'items.4.invite.rows.1.kind', 'time'],
    ['an invite row without its link flag', 'host.showThread', 'items.4.invite.rows.3.link', undefined],
    ['an invite row with a link address', 'host.showThread', 'items.4.invite.rows.3.href', 'https://example.com'],
    ['too many invite rows', 'host.showThread', 'items.4.invite.rows', Array.from({ length: limits.inviteRows + 1 }, () => ({ kind: 'time', label: 'a', value: 'b', link: false }))],
    ['a blank invite note', 'host.showThread', 'items.4.invite.notes', [' ']],
    ['too many invite notes', 'host.showThread', 'items.4.invite.notes', Array.from({ length: limits.inviteNotes + 1 }, () => 'x')],
    ['an unknown invite answer', 'host.showThread', 'items.4.invite.answers.0.id', 'counter'],
    ['two invite answers with the same id', 'host.showThread', 'items.4.invite.answers.1.id', 'accept'],
    ['an invite answer that is not a flag', 'host.showThread', 'items.4.invite.answers.0.selected', 'yes'],
    ['a newer hint without its action label field', 'host.showThread', 'items.4.invite.newer', { text: '有較新的版本' }],
    ['a newer hint with an empty text', 'host.showThread', 'items.4.invite.newer', { text: '', actionLabel: null }],
    ['an invite without its export label', 'host.showThread', 'items.4.invite.exportLabel', undefined],
    ['an invite without its calendar field', 'host.showThread', 'items.4.invite.calendar', undefined],
    ['a calendar with an extra field', 'host.showThread', 'items.4.invite.calendar.free', true],
    ['a calendar without its copy field', 'host.showThread', 'items.4.invite.calendar.copy', undefined],
    ['a copy without its status field', 'host.showThread', 'items.4.invite.calendar.copy.status', undefined],
    ['a copy with a blank text', 'host.showThread', 'items.4.invite.calendar.copy.text', ' '],
    ['a copy that carries a calendar address', 'host.showThread', 'items.4.invite.calendar.copy.href', 'https://example.com/cal/'],
    ['conflicts without items', 'host.showThread', 'items.4.invite.calendar.conflicts.items', []],
    ['too many conflicts', 'host.showThread', 'items.4.invite.calendar.conflicts.items', Array.from({ length: limits.inviteConflicts + 1 }, () => ({ title: 'a', time: 'b' }))],
    ['a conflict with an event identifier', 'host.showThread', 'items.4.invite.calendar.conflicts.items.0.uid', 'x@example.com'],
    ['a calendar choice with markup in its id', 'host.showThread', 'items.4.invite.calendar.add.calendars.0.id', '"><b>'],
    ['two calendar choices with the same id', 'host.showThread', 'items.4.invite.calendar.add.calendars.1.id', '12'],
    ['no selected calendar choice', 'host.showThread', 'items.4.invite.calendar.add.calendars.1.selected', false],
    ['two selected calendar choices', 'host.showThread', 'items.4.invite.calendar.add.calendars.0.selected', true],
    ['too many calendar choices', 'host.showThread', 'items.4.invite.calendar.add.calendars', Array.from({ length: limits.inviteCalendars + 1 }, (_, i) => ({ id: String(i), name: 'x', selected: i === 0 }))],
    ['an addition that is not a flag', 'host.showThread', 'items.4.invite.calendar.add.checked', 'yes'],
  ])('rejects %s', (_, name, path, value) => {
    const message = value === undefined ? without(name, path) : withValue(name, path, value);
    expect(hostReason(message)).toBe('invalid-payload');
  });

  it('rejects a thread with more items than the limit', () => {
    const message = withValue('host.showThread', 'items', Array.from({ length: limits.items + 1 }, (_, i) => card(i)));
    expect(hostReason(message)).toBe('invalid-payload');
  });

  it('accepts a thread with exactly the item limit', () => {
    const message = withValue('host.showThread', 'items', Array.from({ length: limits.items }, (_, i) => card(i)));
    expect(hostReason(message)).toBeUndefined();
  });

  it('rejects frame content over the limit', () => {
    const message = withValue('host.showThread', 'items.2.body.frameContent', 'x'.repeat(limits.frameContent + 1));
    expect(hostReason(message)).toBe('invalid-payload');
  });

  it('accepts a card without an invite and an invite without answers or a newer version', () => {
    expect(hostReason(withValue('host.showThread', 'items.4.invite', null))).toBeUndefined();
    const plain = withValue('host.showThread', 'items.4.invite.answers', []);
    const [invite, key] = locate(plain, 'items.4.invite.newer');
    invite[key] = null;
    expect(hostReason(plain)).toBeUndefined();
    expect(hostReason(withValue('host.showThread', 'items.4.invite.newer', { text: '有較新的版本', actionLabel: null }))).toBeUndefined();
  });

  it('accepts an invite without a calendar section, and a calendar section with only some of its parts', () => {
    expect(hostReason(withValue('host.showThread', 'items.4.invite.calendar', null))).toBeUndefined();
    expect(hostReason(withValue('host.showThread', 'items.4.invite.calendar', { copy: null, conflicts: null, add: null }))).toBeUndefined();
    expect(hostReason(withValue('host.showThread', 'items.4.invite.calendar.copy', { text: '已在「工作」中', status: null, outdated: null, actionLabel: null }))).toBeUndefined();
  });

  it('rejects a card update without any change', () => {
    expect(hostReason({ type: 'updateCard', session, revision: 3, messageId: '1004' })).toBe('invalid-payload');
  });

  it('reads a partial card update into its changes', () => {
    const result = readHostMessage({ type: 'updateCard', session, revision: 3, messageId: '1004', expanded: false }, session, 2);
    expect(result).toEqual({ ok: true, value: { type: 'updateCard', session, revision: 3, messageId: '1004', changes: { expanded: false } } });
  });

  it('keeps message text exactly as sent', () => {
    const markup = '<img src=x onerror="alert(1)">';
    const result = readHostMessage(withValue('host.showThread', 'items.0.sender', markup), session, 1);
    expect(result.ok && result.value.type === 'showThread' ? result.value.items[0] : undefined).toMatchObject({ sender: markup });
  });

  it.each<[string, string, unknown]>([
    ['no values', 'values', []],
    ['more values than the limit', 'values', ['a', 'b', 'c', 'd', 'e']],
    ['a value over the length limit', 'values', [tooLong(limits.findValue)]],
    ['a blank value', 'values', ['  ']],
    ['a value that is not text', 'values', [42]],
    ['a negative generation', 'generation', -1],
    ['a fractional generation', 'generation', 2.5],
  ])('rejects a find with %s', (_, path, value) => {
    expect(hostReason(withValue('host.find', path, value))).toBe('invalid-payload');
  });

  it('reads the find values exactly as sent, including markup and surrounding spaces', () => {
    const result = readHostMessage(withValue('host.find', 'values', [' <b>報告</b> ', 'x'.repeat(limits.findValue)]), session, 7);
    expect(result.ok && result.value.type === 'find' ? result.value.values : undefined).toEqual([' <b>報告</b> ', 'x'.repeat(limits.findValue)]);
  });
});

describe('page message fixtures', () => {
  const pageFixtures = fixtures('page.');

  it('cover every page message type', () => {
    expect([...new Set(pageFixtures.map(([, message]) => message.type))].sort()).toEqual(
      [
        'attachmentAction',
        'cardAction',
        'cardFocused',
        'detailsToggled',
        'expandGroup',
        'findResult',
        'inviteAction',
        'inviteCalendar',
        'inviteConflict',
        'noticeAction',
        'quoteToggled',
        'ready',
        'rejected',
        'saveAllAttachments',
        'showHidden',
        'toggleCard',
      ].sort(),
    );
  });

  it('accepts a notice action on the conversion notice', () => {
    const result = readPageMessage({ type: 'noticeAction', session, revision: 1, messageId: '1004', kind: 'converted', action: 'copy-original' }, session, 0);
    expect(result.ok ? undefined : result.reason).toBeUndefined();
  });

  it.each(pageFixtures)('%s passes the host-side rules', (_, message) => {
    const result = readPageMessage(message, session, 0);
    expect(result.ok ? undefined : result.reason).toBeUndefined();
  });

  it.each(pageFixtures)('%s is rejected for another session, an older revision and an extra field', (name, message) => {
    expect(readPageMessage(withValue(name, 'session', 'fedcba9876543210'), session, 0)).toMatchObject({ ok: false, reason: 'wrong-session' });
    expect(readPageMessage(message, session, (message.revision as number) + 1)).toMatchObject({ ok: false, reason: 'stale-revision' });
    expect(readPageMessage(withValue(name, 'path', 'C:\\Windows'), session, 0)).toMatchObject({ ok: false, reason: 'invalid-payload' });
  });

  const fields = pageFixtures.flatMap(([name, message]) =>
    Object.keys(message)
      .filter((key) => !envelopeKeys.includes(key))
      .map((key): [string, string, unknown] => [name, key, message[key]]),
  );

  it.each(fields)('%s is rejected when %s has the wrong type or is missing', (name, key, value) => {
    expect(readPageMessage(withValue(name, key, wrongType(value)), session, 0)).toMatchObject({ ok: false, reason: 'invalid-payload' });
    expect(readPageMessage(without(name, key), session, 0)).toMatchObject({ ok: false, reason: 'invalid-payload' });
  });

  it.each([
    ['an unknown type', { type: 'openFile', session, revision: 1, path: 'C:\\Windows\\win.ini' }, 'unknown-type'],
    ['a host message type', { type: 'showThread', session, revision: 1 }, 'unknown-type'],
    ['an unknown reject reason', { type: 'rejected', session, revision: 1, reason: 'oops', rejectedType: null, source: 'host' }, 'invalid-payload'],
    ['an unknown reject source', { type: 'rejected', session, revision: 1, reason: 'malformed', rejectedType: null, source: 'other' }, 'invalid-payload'],
    ['an unknown attachment action', { type: 'attachmentAction', session, revision: 1, messageId: '1', attachmentId: '2', action: 'run' }, 'invalid-payload'],
    ['an unknown card action', { type: 'cardAction', session, revision: 1, messageId: '1', action: 'openWindow' }, 'invalid-payload'],
    ['an unknown invite action', { type: 'inviteAction', session, revision: 1, messageId: '1', action: 'counter' }, 'invalid-payload'],
    ['an invite action that carries an address', { type: 'inviteAction', session, revision: 1, messageId: '1', action: 'openLocation', url: 'https://example.com' }, 'invalid-payload'],
    ['a conflict past the listed ones', { type: 'inviteConflict', session, revision: 1, messageId: '1', index: 3 }, 'invalid-payload'],
    ['a negative conflict', { type: 'inviteConflict', session, revision: 1, messageId: '1', index: -1 }, 'invalid-payload'],
    ['a fractional conflict', { type: 'inviteConflict', session, revision: 1, messageId: '1', index: 0.5 }, 'invalid-payload'],
    ['a calendar choice with markup in its id', { type: 'inviteCalendar', session, revision: 1, messageId: '1', add: true, calendarId: '"><b>' }, 'invalid-payload'],
    ['a focused card with markup in its id', { type: 'cardFocused', session, revision: 1, messageId: '"><b>' }, 'invalid-payload'],
    ['a find result over the match limit', { type: 'findResult', session, revision: 1, generation: 1, total: 1000, current: null, limitReached: true }, 'invalid-payload'],
    ['a find result whose current match is past the total', { type: 'findResult', session, revision: 1, generation: 1, total: 3, current: 4, limitReached: false }, 'invalid-payload'],
    ['a find result whose current match counts from zero', { type: 'findResult', session, revision: 1, generation: 1, total: 3, current: 0, limitReached: false }, 'invalid-payload'],
    ['a find result with a fractional total', { type: 'findResult', session, revision: 1, generation: 1, total: 1.5, current: null, limitReached: false }, 'invalid-payload'],
    ['a find result with a negative generation', { type: 'findResult', session, revision: 1, generation: -1, total: 0, current: null, limitReached: false }, 'invalid-payload'],
    ['a negative revision', { type: 'ready', session, revision: -1 }, 'malformed'],
    ['a string', 'ready', 'malformed'],
  ])('rejects %s', (_, value, reason) => {
    expect(readPageMessage(value, session, 0)).toMatchObject({ ok: false, reason });
  });
});
