import { getHostChannel, readSessionFromLocation } from '../shared/host';
import { frameDocument, readHostMessage, type PageMessage, type ShowMessage } from './protocol';

const session = readSessionFromLocation();
const channel = getHostChannel();
const thread = document.getElementById('thread');
if (thread === null) {
  throw new Error('The reader page is missing its thread container.');
}

let revision = 0;

function post(message: PageMessage): void {
  channel.postMessage({ ...message, session, revision });
}

// 框架高度由排版引擎依內容決定（見樣式表的 frame-sizing）；受信任頁面只從外部觀察框架元素的大小，
// 不讀取框架內容，也不需要郵件端配合。
const resizeObserver = new ResizeObserver((entries) => {
  for (const entry of entries) {
    const frame = entry.target as HTMLIFrameElement;
    const id = frame.dataset.messageId;
    if (id !== undefined) {
      post({ type: 'frameResized', id, height: Math.round(frame.getBoundingClientRect().height) });
    }
  }
});

function showMessage(message: ShowMessage): void {
  const frame = document.createElement('iframe');
  // 空的 sandbox 屬性不授與任何能力：不能執行指令碼、送出表單、開新視窗、導覽頂層、鎖定指標、下載，
  // 也沒有同源權限。屬性必須在框架插入文件前設定，導覽開始時才會套用。
  frame.setAttribute('sandbox', '');
  frame.referrerPolicy = 'no-referrer';
  frame.title = `郵件 ${message.id}`;
  frame.dataset.messageId = message.id;
  // 先插入文件並完成排版，之後才指定框架文件。框架在獨立程序時，若框架文件在框架取得寬度之前就開始排版，
  // frame-sizing 會依幾乎為零的寬度（或尚未有內容的文件）決定高度，之後也不再修正；同一程序的框架不受影響。
  // 插入時框架會先同步載入空白文件並觸發一次 load，所以載入事件在插入之後才登記。
  thread?.append(frame);
  frame.getBoundingClientRect();
  frame.addEventListener('load', () => {
    post({ type: 'frameLoaded', id: message.id, height: Math.round(frame.getBoundingClientRect().height) });
  }, { once: true });
  // 郵件 HTML 只成為框架自己的文件內容，從不插入受信任頁面的文件
  frame.srcdoc = frameDocument(message.html, message.csp, location.origin);
  resizeObserver.observe(frame);
}

channel.addEventListener('message', (event) => {
  const result = readHostMessage(event.data, session, revision);
  if (!result.ok) {
    post({ type: 'rejected', reason: result.reason, rejectedType: result.type ?? null });
    return;
  }

  revision = result.value.revision;
  switch (result.value.type) {
    case 'showMessage':
      showMessage(result.value);
      break;
    case 'clear':
      resizeObserver.disconnect();
      thread.replaceChildren();
      break;
  }
});

// 郵件框架不能執行指令碼，因此任何來自框架的 postMessage 都代表防護失效，回報給主機
window.addEventListener('message', (event) => {
  post({ type: 'frameMessage', origin: event.origin });
});

post({ type: 'ready' });
