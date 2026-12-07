// 閱讀頁需要的介面字串鍵。頁面不寫死任何介面語言的文字：主機以 init 傳入這張表的每一個鍵（不多不少），
// 值是已在地化的文字。主機端的資源檔以同樣的鍵產生字串表。

export const stringKeys = [
  'pageTitle',
  'cardList',
  'showHidden',
  'draft',
  'hasAttachments',
  'detailsLabel',
  'messageContent',
  'loading',
  'quotedText',
  'attachments',
  'openAttachment',
  'saveAttachment',
  'cancelDownload',
  'saveAllAttachments',
  'notDownloaded',
  'downloading',
  'downloaded',
  'downloadFailed',
  'noticeInfo',
  'noticeWarning',
  'messageActions',
  'reply',
  'replyAll',
  'forward',
  'moreActions',
  'continueDraft',
  'discardDraft',
  'unsubscribe',
  'previewAttachment',
] as const;

export type StringKey = (typeof stringKeys)[number];

export type StringTable = Readonly<Record<StringKey, string>>;
