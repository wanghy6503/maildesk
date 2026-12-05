// @vitest-environment jsdom
/// <reference types="vite/client" />
import { describe, expect, it } from 'vitest';
import type { JsonMark, JsonNode } from './model';
import { fontSizeFor, htmlToBlocks, htmlToSlice, paletteColorFor, plainTextToSlice, readDataImage } from './paste';
import { htmlSchema, plainSchema } from './schema';

const fixtures = import.meta.glob<string>('./fixtures/*.html', { eager: true, query: '?raw', import: 'default' });

function fixture(name: string): string {
  const html = fixtures[`./fixtures/${name}.html`];
  if (html === undefined) {
    throw new Error(`Unknown fixture '${name}'.`);
  }
  return html;
}

const t = (text: string, ...marks: JsonMark[]): JsonNode => (marks.length === 0 ? { type: 'text', text } : { type: 'text', marks, text });
const p = (...content: JsonNode[]): JsonNode =>
  content.length === 0 ? { type: 'paragraph', attrs: { align: 'left', indent: 0 } } : { type: 'paragraph', attrs: { align: 'left', indent: 0 }, content };
const styled = (align: string, indent: number, ...content: JsonNode[]): JsonNode => ({ type: 'paragraph', attrs: { align, indent }, content });
const bold: JsonMark = { type: 'bold' };
const italic: JsonMark = { type: 'italic' };
const color = (name: string): JsonMark => ({ type: 'textColor', attrs: { color: name } });
const size = (name: string): JsonMark => ({ type: 'fontSize', attrs: { size: name } });
const link = (href: string): JsonMark => ({ type: 'link', attrs: { href } });
const li = (...content: JsonNode[]): JsonNode => ({ type: 'listItem', content });
const ul = (...items: JsonNode[]): JsonNode => ({ type: 'bulletList', content: items });
const ol = (start: number, ...items: JsonNode[]): JsonNode => ({ type: 'orderedList', attrs: { start }, content: items });
const cell = (content: JsonNode[], colspan = 1): JsonNode => ({ type: 'tableCell', attrs: { colspan, rowspan: 1 }, content });
const row = (...cells: JsonNode[]): JsonNode => ({ type: 'tableRow', content: cells });
const table = (...rows: JsonNode[]): JsonNode => ({ type: 'table', content: rows });

function paste(html: string) {
  const parsed = htmlToSlice(html, htmlSchema, { keepContentIds: false });
  return { content: parsed.slice.content.toJSON() as JsonNode[], report: parsed.report, images: parsed.images, slice: parsed.slice };
}

describe('pasting real clipboard samples', () => {
  it('turns a Word document into paragraphs, styled lists, a code block and a table', () => {
    const result = paste(fixture('word'));
    expect(result.content).toEqual([
      p(t('會議紀錄', bold)),
      p(t('本週進度：'), t('完成驗證', italic), t('，'), t('延後上線', color('c1')), t('。')),
      p(),
      ul(li(p(t('第一項待辦')), ul(li(p(t('子項目'))))), li(p(t('第二項待辦')))),
      p(),
      ol(3, li(p(t('第三步'))), li(p(t('第四步')))),
      { type: 'codeBlock', content: [t('int total = 0;\ntotal += 1;')] },
      table(row(cell([p(t('項目', bold))]), cell([p(t('負責人', bold))])), row(cell([p(t('驗證'))]), cell([p(t('小明'))]))),
      p(t('規格文件', link('https://example.com/spec'))),
    ]);
    expect(result.report).toEqual({ flattenedTables: 0, droppedImages: 0, droppedElements: 0 });
  });

  it('turns an Excel range into a table that keeps merged cells', () => {
    const result = paste(fixture('excel'));
    expect(result.content).toEqual([
      table(
        row(cell([p(t('庫存', bold))], 2)),
        row(cell([p(t('品項'))]), cell([p(t('數量'))])),
        row(cell([p(t('螺絲'))]), cell([p(t('1,200'))])),
        row(cell([p(t('墊片'))]), cell([p(t('350'))])),
      ),
    ]);
    expect(result.report).toEqual({ flattenedTables: 0, droppedImages: 0, droppedElements: 0 });
    // 表格整個成為新的區塊，不拆散到游標所在的段落
    expect(result.slice.openStart).toBe(0);
  });

  it('turns a Gmail message into lines, a list and a plain quote without creating typed nodes', () => {
    const result = paste(fixture('gmail'));
    expect(result.content).toEqual([
      p(t('王小明您好：')),
      p(),
      p(t('附上'), t('報價單', bold), t('，'), t('請參考', color('c6')), t('。')),
      p(),
      ol(1, li(p(t('第一階段'))), li(p(t('第二階段', size('large'))))),
      p(),
      p(t('林大華 <'), t('lin@example.com', link('mailto:lin@example.com')), t('> 於 2026年11月30日 週一 上午10:00寫道：')),
      { type: 'blockquote', content: [p(t('請提供報價。'))] },
      p(),
      p(t('-- ')),
      p(t('陳志明'), { type: 'hardBreak' }, t('範例公司')),
    ]);
    // 引文中以 Content-ID 參照的圖片不屬於這份草稿
    expect(result.report).toEqual({ flattenedTables: 0, droppedImages: 1, droppedElements: 0 });
  });

  it('turns an Outlook message into paragraphs without the hidden preview text, tracking pixel or default colors', () => {
    const result = paste(fixture('outlook'));
    expect(result.content).toEqual([
      p(t('各位同仁好：')),
      p(),
      p(t('本季目標已更新，'), t('請於週五前', bold, color('c7')), t('回覆。')),
      styled('center', 0, t('重要公告', color('c1'), size('huge'))),
      styled(
        'left',
        1,
        t('附註：細節見', color('c10'), size('small')),
        t('計畫書', link('https://example.org/plan'), color('c10'), size('small')),
        t('。', color('c10'), size('small')),
      ),
      p(t('隱形的白色文字')),
      p(),
      p(t('王大明')),
    ]);
    expect(JSON.stringify(result.content)).not.toContain('預覽文字');
    // 追蹤像素不計入；遠端的橫幅圖片被丟棄並回報
    expect(result.report).toEqual({ flattenedTables: 0, droppedImages: 1, droppedElements: 0 });
  });

  it('drops active content from a web page, reports what was lost and hands embedded images to the host', () => {
    const result = paste(fixture('web-page'));
    expect(result.content).toEqual([
      p(t('產品公告', bold, size('large'))),
      p(t('新版本'), t('今天', bold, color('c1')), t('上線，'), t('請參考', italic), t('版本說明', link('https://example.com/notes')), t('。')),
      p(t('危險連結 與 資料連結')),
      ul(li(p(t('功能一', color('c6')))), li(p(t('功能二')))),
      p(t('送出')),
      table(row(cell([p(t('外框')), p(t('內層甲')), p(t('內層乙'))]), cell([p(t('旁邊'))]))),
    ]);
    // 被丟棄：iframe、輸入欄位與 SVG；遠端圖片一張；巢狀表格攤平一個
    expect(result.report).toEqual({ flattenedTables: 1, droppedImages: 1, droppedElements: 3 });
    expect(result.images).toHaveLength(1);
    expect(result.images[0]?.mimeType).toBe('image/png');
    expect(result.images[0]?.name).toBe('image.png');
  });
});

describe('transformation rules', () => {
  it('never creates typed nodes, template variables or images from pasted HTML', () => {
    const html =
      '<div class="md-signature maildesk-signature" data-signature-id="1">Ming</div>' +
      '<div class="gmail_quote_attribution">Lin wrote:</div><blockquote class="gmail_quote">Hi</blockquote>' +
      '<span class="md-variable">Name</span><img data-cid="logo" src="cid:logo">';
    const json = JSON.stringify(paste(html).content);
    expect(json).not.toMatch(/"type":"(signature|quote|forwardHeader|templateVariable|image)"/);
  });

  it('keeps images that refer to the draft by content identifier when importing', () => {
    const blocks = htmlToBlocks('<p>Logo:</p><p><img src="cid:logo@example.com" alt="Logo" width="120" height="40"></p>', htmlSchema, { keepContentIds: true });
    expect(blocks.content.toJSON()).toContainEqual({ type: 'image', attrs: { cid: 'logo@example.com', alt: 'Logo', width: 120, height: 40 } });
    expect(blocks.report.droppedImages).toBe(0);
  });

  it('merges consecutive empty paragraphs into one', () => {
    expect(paste('<p>a</p><p></p><p>&nbsp;</p><div><br></div><p>b</p>').content).toEqual([p(t('a')), p(), p(t('b'))]);
  });

  it('removes hidden elements', () => {
    const html =
      '<p>visible</p><p style="display:none">a</p><p style="visibility:hidden">b</p><p hidden>c</p>' +
      '<p style="font-size:0">d</p><p style="mso-hide:all">e</p><p style="opacity:0">f</p>';
    expect(paste(html).content).toEqual([p(t('visible'))]);
  });

  it('turns monospace paragraphs into one code block and keeps the lines of a pre element', () => {
    expect(paste('<p style="font-family:Consolas">a = 1</p><p><code>b = 2</code></p><p>text</p>').content).toEqual([
      { type: 'codeBlock', content: [t('a = 1\nb = 2')] },
      p(t('text')),
    ]);
    expect(paste('<pre>line 1\n  line 2<br>line 3</pre>').content).toEqual([{ type: 'codeBlock', content: [t('line 1\n  line 2\nline 3')] }]);
  });

  it('keeps colors other than near black and near white as the nearest palette color', () => {
    expect(paletteColorFor('#000000')).toBeUndefined();
    expect(paletteColorFor('#333333')).toBeUndefined();
    expect(paletteColorFor('#ffffff')).toBeUndefined();
    expect(paletteColorFor('rgb(250, 250, 250)')).toBeUndefined();
    expect(paletteColorFor('windowtext')).toBeUndefined();
    expect(paletteColorFor('#ff0000')).toBe('c1');
    expect(paletteColorFor('rgb(0, 128, 0)')).toBe('c4');
    expect(paletteColorFor('#0000ff')).toBe('c6');
    expect(paletteColorFor('not a color')).toBeUndefined();
  });

  it('keeps only font sizes that differ from the default', () => {
    expect(fontSizeFor('11pt')).toBeUndefined();
    expect(fontSizeFor('16px')).toBeUndefined();
    expect(fontSizeFor('small')).toBeUndefined();
    expect(fontSizeFor('medium')).toBeUndefined();
    expect(fontSizeFor('8pt')).toBe('small');
    expect(fontSizeFor('x-small')).toBe('small');
    expect(fontSizeFor('14pt')).toBe('large');
    expect(fontSizeFor('large')).toBe('large');
    expect(fontSizeFor('28px')).toBe('huge');
    expect(fontSizeFor('xx-large')).toBe('huge');
  });

  it('ignores the font weight reset that Google Docs wraps around everything', () => {
    expect(paste('<b style="font-weight:normal" id="docs-internal-guid-1"><p><span style="font-weight:700">bold</span> plain</p></b>').content).toEqual([
      p(t('bold', bold), t(' plain')),
    ]);
  });

  it('keeps only links with an allowed scheme and only the href attribute', () => {
    const result = paste('<p><a href=" https://example.com/x " target="_blank" title="t">ok</a> <a href="file:///c:/x">file</a> <a name="anchor">anchor</a></p>');
    expect(result.content).toEqual([p(t('ok', link('https://example.com/x')), t(' file anchor'))]);
  });

  it('accepts only allowed image formats within the size limit as embedded images', () => {
    expect(readDataImage('data:image/png;base64,iVBORw0KGgo=')?.mimeType).toBe('image/png');
    expect(readDataImage('data:image/svg+xml;base64,PHN2Zz4=')).toBeUndefined();
    expect(readDataImage('data:image/png,raw')).toBeUndefined();
    expect(readDataImage(`data:image/png;base64,${'A'.repeat(14_000_000)}`)).toBeUndefined();
  });
});

describe('plain text', () => {
  it('normalizes CRLF and CR to LF and makes each line a paragraph, keeping blank lines', () => {
    const slice = plainTextToSlice('第一行\r\n第二行\r\rx', htmlSchema);
    expect(slice.content.toJSON()).toEqual([p(t('第一行')), p(t('第二行')), p(), p(t('x'))]);
    expect([slice.openStart, slice.openEnd]).toEqual([1, 1]);
  });

  it('turns a single address into a link', () => {
    expect(plainTextToSlice('  https://example.com/path?q=1\r\n', htmlSchema).content.toJSON()).toEqual([
      p(t('https://example.com/path?q=1', link('https://example.com/path?q=1'))),
    ]);
    expect(plainTextToSlice('see https://example.com', htmlSchema).content.toJSON()).toEqual([p(t('see https://example.com'))]);
  });

  it('never adds links in the plain format', () => {
    expect(plainTextToSlice('https://example.com', plainSchema).content.toJSON()).toEqual([{ type: 'paragraph', content: [t('https://example.com')] }]);
  });
});
