import { getHostChannel, readSessionFromLocation } from '../shared/host';
import type { RejectReason } from '../shared/envelope';
import type { FindColors } from './find/agent-protocol';
import { FindCoordinator } from './find/coordinator';
import type { FrameTokens } from './frame';
import { readHostMessage, type HostMessage, type PageMessage } from './protocol';
import { ThreadView } from './thread-view';

const session = readSessionFromLocation();
const channel = getHostChannel();
const list = document.getElementById('thread');
const hiddenBar = document.getElementById('hidden-bar');
if (list === null || hiddenBar === null) {
  throw new Error('The reader page is missing its thread containers.');
}

let revision = 0;

function post(message: PageMessage): void {
  channel.postMessage({ ...message, session, revision });
}

function reject(reason: RejectReason, type: string | undefined, source: 'host' | 'frame'): void {
  post({ type: 'rejected', reason, rejectedType: type === undefined ? null : type.slice(0, 64), source });
}

/** 字級倍率為 1 時 Body 字階的大小；主機寫在根元素上的是乘上倍率後的值，兩者相除就是倍率。 */
const bodyFontSizeAtScaleOne = 14;

/** 讀取主機寫在根元素上的主題值（沒有主機時是樣式表的預設值），供框架的基本樣式使用。 */
function readTokens(): FrameTokens {
  const root = document.documentElement;
  const style = getComputedStyle(root);
  const read = (name: string): string => style.getPropertyValue(name).trim();
  const theme = root.dataset.theme;
  const bodySize = Number.parseFloat(read('--md-font-body-size'));
  return {
    theme: theme === 'dark' || theme === 'high-contrast' ? theme : 'light',
    text: read('--md-text-primary'),
    link: read('--md-accent-text'),
    surface: read('--md-surface-content'),
    fontFamily: read('--md-font-family-ui'),
    zoom: Number.isFinite(bodySize) ? bodySize / bodyFontSizeAtScaleOne : 1,
  };
}

/**
 * 信內尋找標示的顏色：全部命中用星號的強調色、目前的命中用強調色，文字都用強調色底上的文字色。
 * 每次查詢時讀取，主題改變後的查詢就用新的顏色（主題改變時框架重建，代理會重新收到查詢）。
 */
function readFindColors(): FindColors {
  const style = getComputedStyle(document.documentElement);
  const read = (name: string): string => style.getPropertyValue(name).trim();
  return {
    match: read('--md-mail-star'),
    matchText: read('--md-text-on-accent'),
    current: read('--md-accent-fill'),
    currentText: read('--md-text-on-accent'),
  };
}

// 只觀察框架元素本身的大小，不讀取框架內容；寬度改變時由卡片清單重建框架
const resizeObserver = new ResizeObserver((entries) => {
  for (const entry of entries) {
    view.frameResized(entry.target as HTMLIFrameElement, entry.contentRect.width);
  }
});

/** 命中與可視範圍上下緣至少保留的距離；目前的命中太靠邊時捲到中央。 */
const revealMargin = 48;

const find: FindCoordinator = new FindCoordinator(
  {
    frames: () => view.messageFrames(),
    postToFrame: (frame, message) => {
      // 框架的來源是不透明的，只能以 '*' 送出；訊息只有查詢與位置，沒有任何秘密
      frame.contentWindow?.postMessage(message, '*');
    },
    post,
    reveal: (frame, rect) => {
      const frameTop = frame.getBoundingClientRect().top;
      const top = frameTop + rect.top;
      const bottom = frameTop + rect.bottom;
      const viewport = window.innerHeight;
      if (top < revealMargin || bottom > viewport - revealMargin) {
        window.scrollBy({ top: (top + bottom - viewport) / 2, behavior: 'instant' });
      }
    },
    schedule: (task, delay) => {
      window.setTimeout(task, delay);
    },
    colors: readFindColors,
  },
  session,
);

const view: ThreadView = new ThreadView({
  document,
  hiddenBar,
  list,
  embedderOrigin: location.origin,
  post,
  schedule: (task, delay) => {
    window.setTimeout(task, delay);
  },
  readTokens,
  frameObserver: resizeObserver,
  frameListener: find,
});

// 主機在頁面載入時與外觀改變時，把目前的 token 值寫在根元素上並標示主題；框架讀不到這些值，因此重建受影響的框架
new MutationObserver(() => {
  view.refreshTokens();
}).observe(document.documentElement, { attributes: true, attributeFilter: ['style', 'data-theme'] });

/** 套用一則已通過驗證的主機訊息；指定的卡片不存在時傳回 false（主機的狀態與頁面不一致）。 */
function apply(message: HostMessage): boolean {
  switch (message.type) {
    case 'init':
      document.title = message.strings.pageTitle;
      document.documentElement.lang = message.language;
      document.documentElement.dataset.reducedMotion = String(message.reducedMotion);
      view.setStrings(message.strings);
      return true;
    case 'showThread':
      view.show(message);
      return true;
    case 'updateCard':
      return view.update(message.messageId, message.changes);
    case 'removeCard':
      return view.remove(message.messageId);
    case 'scrollToCard':
      return view.scrollTo(message.messageId);
    case 'focusCard':
      return view.focus(message.messageId);
    case 'clear':
      view.clear();
      return true;
    case 'find':
      find.find(message.generation, message.values, message.showCurrent);
      return true;
    case 'findNext':
      find.next();
      return true;
    case 'findPrevious':
      find.previous();
      return true;
    case 'clearFind':
      find.clear();
      return true;
  }
}

channel.addEventListener('message', (event) => {
  const result = readHostMessage(event.data, session, revision);
  if (!result.ok) {
    reject(result.reason, result.type, 'host');
    return;
  }
  if (!apply(result.value)) {
    reject('invalid-payload', result.value.type, 'host');
    return;
  }
  revision = result.value.revision;
});

// 郵件框架不能執行指令碼，框架送來的訊息只可能來自主機放進框架隔離環境的尋找代理（帶著這個工作階段的權杖）；
// 其他任何框架訊息都代表防護失效：不處理，只回報給主機
window.addEventListener('message', (event) => {
  if (!find.receive(event.source, event.data)) {
    reject('malformed', undefined, 'frame');
  }
});

post({ type: 'ready' });
