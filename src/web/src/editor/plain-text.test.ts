import { describe, expect, it } from 'vitest';
import { toPlainText, type JsonNode } from './plain-text';

const paragraph = (...content: JsonNode[]): JsonNode => ({ type: 'paragraph', content });
const text = (value: string, marks?: JsonNode['marks']): JsonNode => (marks === undefined ? { type: 'text', text: value } : { type: 'text', text: value, marks });

describe('toPlainText', () => {
  it('separates blocks with a blank line and keeps hard breaks', () => {
    const doc = { type: 'doc', content: [paragraph(text('第一行'), { type: 'hardBreak' }, text('第二行')), paragraph(text('下一段'))] };
    expect(toPlainText(doc)).toBe('第一行\n第二行\n\n下一段');
  });

  it('writes the link target after the link text unless they are the same', () => {
    const doc = {
      type: 'doc',
      content: [
        paragraph(text('說明', [{ type: 'link', attrs: { href: 'https://example.com/a' } }])),
        paragraph(text('https://example.com/b', [{ type: 'link', attrs: { href: 'https://example.com/b' } }])),
      ],
    };
    expect(toPlainText(doc)).toBe('說明 <https://example.com/a>\n\nhttps://example.com/b');
  });

  it('numbers ordered lists from their start and indents nested lists', () => {
    const doc = {
      type: 'doc',
      content: [
        {
          type: 'orderedList',
          attrs: { start: 9 },
          content: [
            { type: 'listItem', content: [paragraph(text('九'))] },
            { type: 'listItem', content: [paragraph(text('十')), { type: 'bulletList', content: [{ type: 'listItem', content: [paragraph(text('子項'))] }] }] },
          ],
        },
      ],
    };
    expect(toPlainText(doc)).toBe('9. 九\n10. 十\n    - 子項');
  });

  it('quotes every line of a blockquote, including the blank separator', () => {
    const doc = { type: 'doc', content: [{ type: 'blockquote', content: [paragraph(text('甲')), paragraph(text('乙'))] }] };
    expect(toPlainText(doc)).toBe('> 甲\n>\n> 乙');
  });

  it('writes the signature after the standard separator', () => {
    const doc = { type: 'doc', content: [paragraph(text('內文')), { type: 'signature', attrs: { id: 'work', text: '王小明\n範例公司' } }] };
    expect(toPlainText(doc)).toBe('內文\n\n-- \n王小明\n範例公司');
  });

  it('gives the same text for the same document every time', () => {
    const doc = { type: 'doc', content: [paragraph(text('一致'))] };
    expect(toPlainText(doc)).toBe(toPlainText(structuredClone(doc)));
  });
});
