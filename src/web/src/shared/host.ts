// WebView2 在頁面中提供的訊息通道。頁面只透過它與 .NET 溝通，不使用任何主機物件。

interface WebViewChannel {
  postMessage(message: unknown): void;
  addEventListener(type: 'message', listener: (event: MessageEvent<unknown>) => void): void;
}

export function getHostChannel(): WebViewChannel {
  const channel = (globalThis as { chrome?: { webview?: WebViewChannel } }).chrome?.webview;
  if (channel === undefined) {
    throw new Error('This page must be hosted in WebView2; chrome.webview is not available.');
  }
  return channel;
}

/** 工作階段識別碼由主機放在網址查詢字串中，頁面載入後不再改變。 */
export function readSessionFromLocation(): string {
  return new URLSearchParams(location.search).get('session') ?? '';
}
