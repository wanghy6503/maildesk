import { describe, expect, it } from 'vitest';
import type { JsonMark, JsonNode } from './model';
import { serialize } from './serialize';

const strings = { imageAlt: '圖片：{alt}' };

const text = (value: string, ...marks: JsonMark[]): JsonNode => (marks.length === 0 ? { type: 'text', text: value } : { type: 'text', text: value, marks });
const paragraph = (...content: JsonNode[]): JsonNode => (content.length === 0 ? { type: 'paragraph' } : { type: 'paragraph', content });
const doc = (...content: JsonNode[]): JsonNode => ({ type: 'doc', content });
const item = (...content: JsonNode[]): JsonNode => ({ type: 'listItem', content });
const link = (href: string): JsonMark => ({ type: 'link', attrs: { href } });

function html(...blocks: JsonNode[]): string {
  return serialize(doc(...blocks), 'html', strings).html;
}

function plain(...blocks: JsonNode[]): string {
  return serialize(doc(...blocks), 'html', strings).text;
}

const signature: JsonNode = { type: 'signature', attrs: { id: '7', html: '<div>王小明</div><div>範例公司</div>', text: '王小明\n範例公司' } };
const replyQuote: JsonNode = {
  type: 'quote',
  attrs: {
    sourceMessageId: 'm-1',
    kind: 'reply',
    attribution: '2026/11/30 10:00 林大華 <lin@example.com> 寫道：',
    html: '<p>請提供報價。<img src="cid:logo@example.com" alt="logo"></p>',
    text: '請提供報價。\n> 更早的引文\n\n謝謝',
    collapsed: true,
  },
};
const forwardHeader: JsonNode = {
  type: 'forwardHeader',
  attrs: {
    title: '---------- 轉寄的郵件 ----------',
    rows: [
      { label: '寄件者', value: '林大華 <lin@example.com>' },
      { label: '主旨', value: '報價' },
    ],
  },
};
const forwardQuote: JsonNode = { type: 'quote', attrs: { ...replyQuote.attrs, kind: 'forward', attribution: '', collapsed: false } };

describe('HTML serialization', () => {
  it('wraps the content in a direction-aware div and writes each paragraph as a div', () => {
    expect(html(paragraph(text('第一行')), paragraph(), paragraph(text('第三行')))).toBe('<div dir="auto"><div>第一行</div><div><br></div><div>第三行</div></div>');
  });

  it.each([
    ['bold', { type: 'bold' }, '<strong>x</strong>'],
    ['italic', { type: 'italic' }, '<em>x</em>'],
    ['underline', { type: 'underline' }, '<u>x</u>'],
    ['strike', { type: 'strike' }, '<s>x</s>'],
    ['code', { type: 'code' }, '<code>x</code>'],
    ['link', link('https://example.com/a?b=1&c=2'), '<a href="https://example.com/a?b=1&amp;c=2">x</a>'],
    ['color', { type: 'textColor', attrs: { color: 'c1' } }, '<span style="color:#c62828">x</span>'],
    ['small size', { type: 'fontSize', attrs: { size: 'small' } }, '<span style="font-size:x-small">x</span>'],
    ['large size', { type: 'fontSize', attrs: { size: 'large' } }, '<span style="font-size:large">x</span>'],
    ['huge size', { type: 'fontSize', attrs: { size: 'huge' } }, '<span style="font-size:x-large">x</span>'],
  ] as const)('writes the %s mark', (_, mark, expected) => {
    expect(html(paragraph(text('x', mark)))).toBe(`<div dir="auto"><div>${expected}</div></div>`);
  });

  it('writes the light palette value for every color', () => {
    const colors = ['c1', 'c2', 'c3', 'c4', 'c5', 'c6', 'c7', 'c8', 'c9', 'c10'];
    const output = html(paragraph(...colors.map((color) => text(color, { type: 'textColor', attrs: { color } }))));
    expect(output.match(/color:#[0-9a-f]{6}/g)).toEqual([
      'color:#c62828', 'color:#d84315', 'color:#8d6e00', 'color:#2e7d32', 'color:#00796b',
      'color:#1565c0', 'color:#3949ab', 'color:#7b1fa2', 'color:#ad1457', 'color:#616161',
    ]);
  });

  it('keeps an outer mark open across neighbouring text and escapes every text', () => {
    const output = html(paragraph(text('<a> & ', { type: 'bold' }), text('"b"', { type: 'bold' }, { type: 'italic' }), text(' c')));
    expect(output).toBe('<div dir="auto"><div><strong>&lt;a&gt; &amp; <em>&quot;b&quot;</em></strong> c</div></div>');
  });

  it('writes alignment and indentation as inline styles', () => {
    expect(html({ type: 'paragraph', attrs: { align: 'center', indent: 2 }, content: [text('x')] })).toBe(
      '<div dir="auto"><div style="text-align:center;margin-left:80px">x</div></div>',
    );
    expect(html({ type: 'paragraph', attrs: { align: 'left', indent: 0 }, content: [text('x')] })).toBe('<div dir="auto"><div>x</div></div>');
  });

  it('writes lists, nested lists and the start of a numbered list', () => {
    const output = html(
      { type: 'bulletList', content: [item(paragraph(text('一'))), item(paragraph(text('二')), { type: 'orderedList', attrs: { start: 3 }, content: [item(paragraph(text('三')))] })] },
    );
    expect(output).toBe('<div dir="auto"><ul><li>一</li><li>二<ol start="3"><li>三</li></ol></li></ul></div>');
  });

  it('writes quotes, code, rules, line breaks and tables', () => {
    expect(html({ type: 'blockquote', content: [paragraph(text('引'))] })).toBe(
      '<div dir="auto"><blockquote style="margin:0 0 0 .8ex;border-left:1px #ccc solid;padding-left:1ex"><div>引</div></blockquote></div>',
    );
    expect(html({ type: 'codeBlock', content: [text('a < b\n  c')] })).toBe('<div dir="auto"><pre>a &lt; b\n  c</pre></div>');
    expect(html({ type: 'codeBlock', content: [text('\nstart')] })).toBe('<div dir="auto"><pre>\n\nstart</pre></div>');
    expect(html({ type: 'horizontalRule' })).toBe('<div dir="auto"><hr></div>');
    expect(html(paragraph(text('a'), { type: 'hardBreak' }, text('b')))).toBe('<div dir="auto"><div>a<br>b</div></div>');
    const table: JsonNode = {
      type: 'table',
      content: [
        { type: 'tableRow', content: [{ type: 'tableHeader', attrs: { colspan: 2, rowspan: 1 }, content: [paragraph(text('標題'))] }] },
        { type: 'tableRow', content: [{ type: 'tableCell', attrs: { colspan: 1, rowspan: 2 }, content: [paragraph(text('1'))] }, { type: 'tableCell', content: [paragraph(text('2'))] }] },
      ],
    };
    expect(html(table)).toBe(
      '<div dir="auto"><table style="border-collapse:collapse"><tbody>' +
        '<tr><th style="border:1px solid #ccc;padding:4px" colspan="2"><div>標題</div></th></tr>' +
        '<tr><td style="border:1px solid #ccc;padding:4px" rowspan="2"><div>1</div></td><td style="border:1px solid #ccc;padding:4px"><div>2</div></td></tr>' +
        '</tbody></table></div>',
    );
  });

  it('refers to inline images by content identifier', () => {
    expect(html({ type: 'image', attrs: { cid: 'logo@example.com', alt: '公司 "標誌"', width: 120, height: null } })).toBe(
      '<div dir="auto"><div><img src="cid:logo@example.com" alt="公司 &quot;標誌&quot;" width="120"></div></div>',
    );
  });

  it('wraps the signature HTML in the signature container', () => {
    expect(html(paragraph(text('內文')), signature)).toBe(
      '<div dir="auto"><div>內文</div><div class="maildesk-signature"><div>王小明</div><div>範例公司</div></div></div>',
    );
  });

  it('writes a reply quote with the attribution and a bordered gmail quote that keeps its inline images', () => {
    const output = html(paragraph(), replyQuote);
    expect(output).toBe(
      '<div dir="auto"><div><br></div>' +
        '<div class="gmail_quote_attribution">2026/11/30 10:00 林大華 &lt;lin@example.com&gt; 寫道：</div>' +
        '<blockquote class="gmail_quote" style="margin:0 0 0 .8ex;border-left:1px #ccc solid;padding-left:1ex"><p>請提供報價。<img src="cid:logo@example.com" alt="logo"></p></blockquote>' +
        '</div>',
    );
  });

  it('writes a forward with its header and a quote without the left border', () => {
    const output = html(paragraph(), forwardHeader, forwardQuote);
    expect(output).toBe(
      '<div dir="auto"><div><br></div>' +
        '<div class="maildesk-forward-header"><div>---------- 轉寄的郵件 ----------</div><div>寄件者：林大華 &lt;lin@example.com&gt;</div><div>主旨：報價</div></div>' +
        '<blockquote class="gmail_quote" style="margin:0"><p>請提供報價。<img src="cid:logo@example.com" alt="logo"></p></blockquote>' +
        '</div>',
    );
    expect(output).not.toContain('border-left');
  });

  it('uses a half-width colon for labels in other languages', () => {
    const header: JsonNode = { type: 'forwardHeader', attrs: { title: '---------- Forwarded message ----------', rows: [{ label: 'From', value: 'lin@example.com' }] } };
    expect(html(header, forwardQuote)).toContain('<div>From: lin@example.com</div>');
  });

  it('falls back to the quote text when the quote has no HTML', () => {
    const quote: JsonNode = { type: 'quote', attrs: { ...replyQuote.attrs, html: '', text: '無法取得原始內容' } };
    expect(html(quote)).toContain('<blockquote class="gmail_quote" style="margin:0 0 0 .8ex;border-left:1px #ccc solid;padding-left:1ex"><div>無法取得原始內容</div></blockquote>');
  });

  it('writes blank template variables as their name with a highlight', () => {
    expect(html(paragraph(text('您好，'), { type: 'templateVariable', attrs: { name: '收件者名稱' } }))).toBe(
      '<div dir="auto"><div>您好，<span style="background-color:#fff59d">收件者名稱</span></div></div>',
    );
  });

  it('gives the same output for the same document every time', () => {
    const value = doc(paragraph(text('一致', { type: 'bold' })), signature, replyQuote);
    expect(serialize(value, 'html', strings)).toEqual(serialize(structuredClone(value), 'html', strings));
  });
});

describe('plain text serialization', () => {
  it('writes each paragraph as a line without extra blank lines', () => {
    expect(plain(paragraph(text('第一行'), { type: 'hardBreak' }, text('同段第二行')), paragraph(), paragraph(text('第三段')))).toBe('第一行\n同段第二行\n\n第三段');
  });

  it('writes the link target after the link text unless they are the same, once per link', () => {
    expect(plain(paragraph(text('說明', link('https://example.com/a')), text('文件', link('https://example.com/a'), { type: 'bold' }), text(' 與 '), text('https://example.com/b', link('https://example.com/b'))))).toBe(
      '說明文件 <https://example.com/a> 與 https://example.com/b',
    );
  });

  it('numbers ordered lists from their start and indents nested lists', () => {
    const value = plain({
      type: 'orderedList',
      attrs: { start: 9 },
      content: [item(paragraph(text('九'))), item(paragraph(text('十')), { type: 'bulletList', content: [item(paragraph(text('子項')))] })],
    });
    expect(value).toBe('9. 九\n10. 十\n    - 子項');
  });

  it('quotes every line of a blockquote and adds a level to lines that already start with a quote marker', () => {
    expect(plain({ type: 'blockquote', content: [paragraph(text('甲')), paragraph(), paragraph(text('> 乙'))] })).toBe('> 甲\n>\n>> 乙');
  });

  it('writes code, rules, tables and images', () => {
    expect(plain({ type: 'codeBlock', content: [text('a\n  b')] })).toBe('a\n  b');
    expect(plain({ type: 'horizontalRule' })).toBe('---');
    const table: JsonNode = {
      type: 'table',
      content: [
        { type: 'tableRow', content: [{ type: 'tableHeader', content: [paragraph(text('品項'))] }, { type: 'tableHeader', content: [paragraph(text('數量'))] }] },
        { type: 'tableRow', content: [{ type: 'tableCell', content: [paragraph(text('螺絲'))] }, { type: 'tableCell', content: [paragraph(text('1,200'))] }] },
      ],
    };
    expect(plain(table)).toBe('品項\t數量\n螺絲\t1,200');
    expect(plain({ type: 'image', attrs: { cid: 'x', alt: '標誌', width: null, height: null } })).toBe('[圖片：標誌]');
    expect(plain({ type: 'image', attrs: { cid: 'x', alt: '', width: null, height: null } })).toBe('[圖片]');
  });

  it('writes the signature after the standard separator', () => {
    expect(plain(paragraph(text('內文')), paragraph(), signature)).toBe('內文\n\n-- \n王小明\n範例公司');
  });

  it('writes a reply quote with its attribution and every line quoted', () => {
    expect(plain(paragraph(text('好的')), replyQuote)).toBe('好的\n2026/11/30 10:00 林大華 <lin@example.com> 寫道：\n> 請提供報價。\n>> 更早的引文\n>\n> 謝謝');
  });

  it('writes a forward with its header and the original text as it is', () => {
    expect(plain(forwardHeader, forwardQuote)).toBe('---------- 轉寄的郵件 ----------\n寄件者：林大華 <lin@example.com>\n主旨：報價\n請提供報價。\n> 更早的引文\n\n謝謝');
  });

  it('serializes a plain format document as lines and escaped HTML lines', () => {
    const value = doc(paragraph(text('a < b')), paragraph(), paragraph(text('c')));
    const result = serialize(value, 'plain', strings);
    expect(result.text).toBe('a < b\n\nc');
    expect(result.html).toBe('<div dir="auto"><div>a &lt; b</div><div><br></div><div>c</div></div>');
  });
});

describe('user text and template variables', () => {
  it('leaves out the signature, the forward header and the quote', () => {
    const result = serialize(doc(paragraph(text('請見附件')), signature, forwardHeader, forwardQuote), 'html', strings);
    expect(result.userText).toBe('請見附件');
    expect(result.text).toContain('-- ');
  });

  it('counts the blank template variables anywhere in the document', () => {
    const variable = (name: string): JsonNode => ({ type: 'templateVariable', attrs: { name } });
    const value = doc(
      paragraph(text('您好，'), variable('收件者名稱')),
      { type: 'bulletList', content: [item(paragraph(variable('日期'), text(' 與 '), variable('地點')))] },
    );
    expect(serialize(value, 'html', strings).unfilledVariables).toBe(3);
    expect(serialize(doc(paragraph(text('沒有變數'))), 'html', strings).unfilledVariables).toBe(0);
  });
});
