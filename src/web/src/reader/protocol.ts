// 閱讀頁與主機之間的訊息。主機送來的每一則訊息修訂編號都必須比上一則大，
// 頁面送出的訊息帶最後一則接受的主機修訂編號，讓主機知道頁面看到哪裡。

import { hasOnlyKeys, readEnvelope, type ReadResult, type RejectReason } from '../shared/envelope';

export interface ShowMessage {
  readonly type: 'showMessage';
  readonly session: string;
  readonly revision: number;
  /** 郵件在討論串中的識別碼，只用來對應框架。 */
  readonly id: string;
  /** 原始郵件 HTML；只會成為沙箱框架的文件內容，絕不插入受信任頁面。 */
  readonly html: string;
  /** 主機為這封郵件產生的內容安全政策。 */
  readonly csp: string;
}

export interface ClearMessages {
  readonly type: 'clear';
  readonly session: string;
  readonly revision: number;
}

export type HostMessage = ShowMessage | ClearMessages;

export type PageMessage =
  | { readonly type: 'ready' }
  | { readonly type: 'frameLoaded'; readonly id: string; readonly height: number }
  | { readonly type: 'frameResized'; readonly id: string; readonly height: number }
  | { readonly type: 'frameMessage'; readonly origin: string }
  | { readonly type: 'rejected'; readonly reason: RejectReason; readonly rejectedType: string | null };

const hostTypes: ReadonlySet<string> = new Set(['showMessage', 'clear']);
const idPattern = /^[A-Za-z0-9-]{1,64}$/;

export function readHostMessage(value: unknown, session: string, lastRevision: number): ReadResult<HostMessage> {
  const envelope = readEnvelope(value, session, hostTypes);
  if (!envelope.ok) {
    return envelope;
  }
  const message = envelope.value;
  if (message.revision <= lastRevision) {
    return { ok: false, reason: 'stale-revision', type: message.type };
  }

  switch (message.type) {
    case 'showMessage': {
      const { id, html, csp } = message;
      if (
        !hasOnlyKeys(message, ['type', 'session', 'revision', 'id', 'html', 'csp']) ||
        typeof id !== 'string' ||
        !idPattern.test(id) ||
        typeof html !== 'string' ||
        typeof csp !== 'string' ||
        csp.trim() === ''
      ) {
        return { ok: false, reason: 'invalid-payload', type: message.type };
      }
      return { ok: true, value: { type: 'showMessage', session, revision: message.revision, id, html, csp } };
    }
    case 'clear':
      if (!hasOnlyKeys(message, ['type', 'session', 'revision'])) {
        return { ok: false, reason: 'invalid-payload', type: message.type };
      }
      return { ok: true, value: { type: 'clear', session, revision: message.revision } };
    default:
      return { ok: false, reason: 'unknown-type', type: message.type };
  }
}

const attributeEscapes: Readonly<Record<string, string>> = {
  '&': '&amp;',
  '"': '&quot;',
  '<': '&lt;',
  '>': '&gt;',
};

function escapeAttribute(value: string): string {
  return value.replace(/[&"<>]/g, (character) => attributeEscapes[character] ?? character);
}

/**
 * 組出沙箱框架的文件。內容安全政策放在最前面，在解析任何郵件內容之前就已生效；
 * 郵件可以再加更嚴格的政策，但無法放寬已生效的政策。
 */
export function frameDocument(html: string, csp: string, embedderOrigin: string): string {
  return (
    '<!doctype html><html><head>' +
    `<meta http-equiv="Content-Security-Policy" content="${escapeAttribute(csp)}">` +
    '<meta name="referrer" content="no-referrer">' +
    // 讓受信任頁面以 CSS 的 frame-sizing 依內容高度排版框架；高度由瀏覽器排版引擎傳遞，不需要任何指令碼。
    // 框架是不透明來源，與受信任頁面跨來源，因此必須明確列出允許取得內容大小的嵌入來源。
    `<meta name="responsive-embedded-sizing" content="allow-origins=${escapeAttribute(embedderOrigin)}">` +
    '</head><body>' +
    html +
    '</body></html>'
  );
}
