import { getHostChannel, readSessionFromLocation } from '../shared/host';
import type { RejectReason } from '../shared/envelope';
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

// 只觀察框架元素本身的大小，不讀取框架內容；寬度改變時由卡片清單重建框架
const resizeObserver = new ResizeObserver((entries) => {
  for (const entry of entries) {
    view.frameResized(entry.target as HTMLIFrameElement, entry.contentRect.width);
  }
});

const view = new ThreadView({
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

// 郵件框架不能執行指令碼，因此任何來自框架的 postMessage 都代表防護失效：一律不處理，只回報給主機
window.addEventListener('message', () => {
  reject('malformed', undefined, 'frame');
});

post({ type: 'ready' });
