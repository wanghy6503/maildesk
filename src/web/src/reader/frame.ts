// 組出每封郵件的沙箱框架文件。郵件內容只會成為框架自己的文件，從不插入受信任頁面；
// 受信任頁面在內容之前加上政策、高度量測的宣告與基本樣式。

import type { ColorMode } from './protocol';

/**
 * 框架基本樣式需要的主題值。框架是另一份文件，讀不到受信任頁面的 CSS 變數，
 * 所以由受信任頁面讀出目前的值後寫進框架文件；主題或字級改變時重建框架。
 */
export interface FrameTokens {
  /** 主機標示的主題；決定框架的配色方案。 */
  readonly theme: 'light' | 'dark' | 'high-contrast';
  readonly text: string;
  readonly link: string;
  readonly surface: string;
  readonly fontFamily: string;
  /** 字級倍率；框架以縮放套用。 */
  readonly zoom: number;
  /** 信內尋找標示全部命中的底色與文字色。 */
  readonly findMatch: string;
  readonly findMatchText: string;
  /** 信內尋找標示目前命中的底色與文字色。 */
  readonly findCurrent: string;
  readonly findCurrentText: string;
}

export const defaultFrameTokens: FrameTokens = {
  theme: 'light',
  text: '#161D29',
  link: '#1D4FCC',
  surface: '#FFFFFF',
  fontFamily: 'sans-serif',
  zoom: 1,
  findMatch: '#A86400',
  findMatchText: '#FFFFFF',
  findCurrent: '#2257D6',
  findCurrentText: '#FFFFFF',
};

export interface FrameDocumentOptions {
  readonly content: string;
  readonly csp: string;
  /** 受信任頁面的來源：只有它可以依框架內容決定框架高度。 */
  readonly embedderOrigin: string;
  readonly colorMode: ColorMode;
  /** 是否加入隱藏末端引文（md-quote）的樣式。 */
  readonly hideQuote: boolean;
  readonly tokens: FrameTokens;
}

// 主題值來自主機寫在根元素上的 CSS 變數；寫進框架的樣式元素之前仍只接受色彩與字族該有的字元，
// 讓任何意外的值都無法結束樣式元素或加入其他規則。
const colorPattern = /^(#[0-9A-Fa-f]{3,8}|rgba?\([0-9.,%\s/]+\)|[A-Za-z]+)$/;
const fontFamilyPattern = /^[A-Za-z0-9 ,"'-]+$/;

function safeColor(value: string, fallback: string): string {
  const trimmed = value.trim();
  return colorPattern.test(trimmed) ? trimmed : fallback;
}

function safeFontFamily(value: string, fallback: string): string {
  const trimmed = value.trim();
  return fontFamilyPattern.test(trimmed) ? trimmed : fallback;
}

/** 讀入的主題值經過檢查；不合格的值以預設值取代。 */
export function sanitizeTokens(tokens: FrameTokens): FrameTokens {
  return {
    theme: tokens.theme,
    text: safeColor(tokens.text, defaultFrameTokens.text),
    link: safeColor(tokens.link, defaultFrameTokens.link),
    surface: safeColor(tokens.surface, defaultFrameTokens.surface),
    fontFamily: safeFontFamily(tokens.fontFamily, defaultFrameTokens.fontFamily),
    zoom: Number.isFinite(tokens.zoom) && tokens.zoom >= 0.5 && tokens.zoom <= 3 ? Math.round(tokens.zoom * 1000) / 1000 : 1,
    findMatch: safeColor(tokens.findMatch, defaultFrameTokens.findMatch),
    findMatchText: safeColor(tokens.findMatchText, defaultFrameTokens.findMatchText),
    findCurrent: safeColor(tokens.findCurrent, defaultFrameTokens.findCurrent),
    findCurrentText: safeColor(tokens.findCurrentText, defaultFrameTokens.findCurrentText),
  };
}

/**
 * 框架的基本樣式。郵件自己的樣式元素在內容中（文件順序在後），可以覆寫這裡的預設值；
 * 只有「以主題顯示」的文字色與連結色以 !important 覆寫，因為這種郵件只指定了黑色文字。
 */
export function baseStyle(colorMode: ColorMode, hideQuote: boolean, tokens: FrameTokens): string {
  const safe = sanitizeTokens(tokens);
  const scheme = safe.theme === 'dark' ? 'dark' : 'light';
  const rules = [
    // 內文 16/26，以縮放套用字級倍率；行高用比例，讓郵件中較大的字也有相稱的行距
    `:root{zoom:${String(safe.zoom)}}`,
    `body{margin:0;font-family:${safe.fontFamily};font-size:16px;line-height:1.625;overflow-wrap:break-word}`,
    // 框架依內容高度排版時，根元素不需要捲動；若讓它捲動，比框架寬的內容會在底部產生橫向捲軸、
    // 擠掉可視高度，內容高度的小數也可能比取整後的框架高出不到一個像素，兩者都會多出一條縱向捲軸。
    // 改由 body 承擔橫向捲動，它的高度因此包含橫向捲軸。不支援時框架是固定高度，根元素維持可捲動。
    '@supports (frame-sizing:content-height){:root{overflow:hidden}body{overflow-x:auto}}',
  ];
  switch (colorMode) {
    case 'theme':
      rules.push(
        `:root{color-scheme:${scheme};background:${safe.surface};color:${safe.text}}`,
        `body,body *{color:${safe.text}!important}`,
        `a,a *{color:${safe.link}!important}`,
      );
      break;
    case 'mailAdapts':
      // 郵件宣告支援深色：只告訴它目前的配色方案，顏色由郵件自己的樣式決定
      rules.push(`:root{color-scheme:${scheme};background:${safe.surface}}`);
      break;
    case 'originalOnPaper':
      // 白色的紙面上以原色顯示；紙面的圓角與留白由受信任頁面在框架外繪製
      rules.push(':root{color-scheme:light;background:#ffffff;color:#000000}');
      break;
  }
  if (hideQuote) {
    rules.push('html body .md-quote{display:none!important}');
  }
  // 信內尋找的標示：命中以 CSS 自訂醒目提示標出，不改變文件。同時指定文字色，不論郵件的顏色與紙面都清楚可見；
  // 系統的對比主題（強制色彩）下改用系統的標示色與選取色
  rules.push(
    `::highlight(maildesk-find){background-color:${safe.findMatch};color:${safe.findMatchText}}`,
    `::highlight(maildesk-find-current){background-color:${safe.findCurrent};color:${safe.findCurrentText}}`,
    '@media (forced-colors:active){::highlight(maildesk-find){background-color:Mark;color:MarkText}::highlight(maildesk-find-current){background-color:Highlight;color:HighlightText}}',
  );
  return rules.join('');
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
export function frameDocument(options: FrameDocumentOptions): string {
  return (
    '<!doctype html><html><head>' +
    `<meta http-equiv="Content-Security-Policy" content="${escapeAttribute(options.csp)}">` +
    '<meta name="referrer" content="no-referrer">' +
    // 讓受信任頁面以 CSS 的 frame-sizing 依內容高度排版框架；高度由瀏覽器排版引擎傳遞，不需要任何指令碼。
    // 框架是不透明來源，與受信任頁面跨來源，因此必須明確列出允許取得內容大小的嵌入來源。
    `<meta name="responsive-embedded-sizing" content="allow-origins=${escapeAttribute(options.embedderOrigin)}">` +
    `<style>${baseStyle(options.colorMode, options.hideQuote, options.tokens)}</style>` +
    '</head><body>' +
    options.content +
    '</body></html>'
  );
}
