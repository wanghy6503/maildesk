// 閱讀頁的圖示：以 16×16 的 SVG 路徑繪製，顏色跟著所在位置的文字色。
// 頁面不能載入任何外部資源（包含字型），所以不使用圖示字型。圖示一律對輔助技術隱藏，意義由旁邊的文字或按鈕名稱表達。

import type { AttachmentIcon } from './protocol';

interface IconShape {
  /** 線條路徑。 */
  readonly stroke?: string;
  /** 實心路徑。 */
  readonly fill?: string;
}

const pageOutline = 'M4 1.75h5.25l3 3v9.5H4Z M9.25 1.75v3h3';

function dot(x: number, y: number, radius: number): string {
  return `M${String(x - radius)} ${String(y)}a${String(radius)} ${String(radius)} 0 1 0 ${String(radius * 2)} 0a${String(radius)} ${String(radius)} 0 1 0 ${String(-radius * 2)} 0`;
}

export const iconShapes = {
  paperclip: { stroke: 'M10.5 5.5 6.2 9.8a1.25 1.25 0 0 0 1.8 1.8l4.6-4.6a2.5 2.5 0 0 0-3.5-3.5L4.4 8.2a3.75 3.75 0 0 0 5.3 5.3l3.8-3.8' },
  info: { stroke: `${dot(8, 8, 6.25)} M8 7.25v4`, fill: dot(8, 5, 0.85) },
  warning: { stroke: 'M8 2.25 14.25 13.25H1.75Z M8 6.5v3.25', fill: dot(8, 11.5, 0.8) },
  dots: { fill: `${dot(3.5, 8, 1.25)} ${dot(8, 8, 1.25)} ${dot(12.5, 8, 1.25)}` },
  reply: { stroke: 'M6.5 4 2.75 7.75 6.5 11.5 M3 7.75h6a4 4 0 0 1 4 4v1' },
  replyAll: { stroke: 'M8.5 4 4.75 7.75 8.5 11.5 M5 7.75h4.5a3.5 3.5 0 0 1 3.5 3.5v1 M5 4 1.25 7.75 5 11.5' },
  forward: { stroke: 'M9.5 4l3.75 3.75L9.5 11.5 M13 7.75H7a4 4 0 0 0-4 4v1' },
  save: { stroke: 'M8 2.5v8 M4.75 7.5 8 10.75l3.25-3.25 M3 13.5h10' },
  cancel: { stroke: 'M4.5 4.5l7 7 M11.5 4.5l-7 7' },
  preview: { stroke: `M1.5 8s2.5-4.75 6.5-4.75S14.5 8 14.5 8s-2.5 4.75-6.5 4.75S1.5 8 1.5 8Z ${dot(8, 8, 2)}` },
  file: { stroke: pageOutline },
  image: { stroke: `M2.75 3.25h10.5v9.5H2.75Z M2.75 11.5 6 8.25l2.5 2.5L10 9.25l3.25 3.25 ${dot(10.25, 5.75, 1)}` },
  audio: { stroke: `M6 12.25V4.5l6.25-1.5v7.5 ${dot(4.5, 12.25, 1.5)} ${dot(10.75, 10.5, 1.5)}` },
  video: { stroke: 'M1.75 4h9v8h-9Z M10.75 7l3.5-2v6l-3.5-2' },
  pdf: { stroke: pageOutline, fill: 'M5.5 9h5v3h-5Z' },
  document: { stroke: `${pageOutline} M6 7.5h4.5 M6 9.75h4.5 M6 12h3` },
  spreadsheet: { stroke: `${pageOutline} M5.75 7.5h5v5h-5Z M5.75 10h5 M8.25 7.5v5` },
  presentation: { stroke: `${pageOutline} M6 12.5v-2 M8 12.5V8 M10 12.5v-3` },
  archive: { stroke: `${pageOutline} M7 3v1 M7 5v1 M7 7v1 M6.25 9.5h1.5v2.5h-1.5Z` },
  text: { stroke: `${pageOutline} M6 8.5h4.5 M6 11h4.5` },
  message: { stroke: 'M1.75 3.5h12.5v9H1.75Z M2 4.25l6 4.5 6-4.5' },
  calendar: { stroke: 'M2 3.25h12v10.5H2Z M2 6.5h12 M5 1.75v2.5 M11 1.75v2.5' },
  executable: { stroke: 'M1.75 2.75h12.5v10.5H1.75Z M1.75 5.5h12.5 M5 8l2 1.5L5 11 M8.5 11.5H11' },
} satisfies Record<string, IconShape> & Record<AttachmentIcon, IconShape>;

export type IconName = keyof typeof iconShapes;

const svgNamespace = 'http://www.w3.org/2000/svg';

export function createIcon(document: Document, name: IconName): SVGSVGElement {
  const shape: IconShape = iconShapes[name];
  const svg = document.createElementNS(svgNamespace, 'svg');
  svg.setAttribute('viewBox', '0 0 16 16');
  svg.setAttribute('aria-hidden', 'true');
  svg.setAttribute('focusable', 'false');
  svg.setAttribute('class', `icon icon-${name}`);
  if (shape.stroke !== undefined) {
    const path = document.createElementNS(svgNamespace, 'path');
    path.setAttribute('d', shape.stroke);
    path.setAttribute('fill', 'none');
    path.setAttribute('stroke', 'currentColor');
    path.setAttribute('stroke-width', '1.25');
    path.setAttribute('stroke-linecap', 'round');
    path.setAttribute('stroke-linejoin', 'round');
    svg.append(path);
  }
  if (shape.fill !== undefined) {
    const path = document.createElementNS(svgNamespace, 'path');
    path.setAttribute('d', shape.fill);
    path.setAttribute('fill', 'currentColor');
    svg.append(path);
  }
  return svg;
}
