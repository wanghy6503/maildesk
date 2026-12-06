// @vitest-environment jsdom
import { describe, expect, it } from 'vitest';
import { buildIndex, domAccess, findMatches, foldQuery, matchLimit, rangeOf, type DomAccess } from './text-index';

function load(html: string, hidden: readonly string[] = []): { dom: DomAccess; document: Document } {
  const document = new DOMParser().parseFromString(`<!doctype html><html><head><title>標題</title></head><body>${html}</body></html>`, 'text/html');
  const base = domAccess(globalThis, document);
  // jsdom 沒有版面，以類別名稱模擬沒有畫面方塊的元素
  const dom: DomAccess = { ...base, isRendered: (element) => !hidden.some((name) => element.classList.contains(name)) };
  return { dom, document };
}

/** 尋找並傳回每個命中在原文中的文字。 */
function find(html: string, values: readonly string[], hidden: readonly string[] = []): string[] {
  const { dom } = load(html, hidden);
  const index = buildIndex(dom);
  return findMatches(index, values.map(foldQuery)).matches.map((match) => rangeOf(index, match, dom).toString());
}

describe('foldQuery', () => {
  it('folds case and full-width forms and trims the ends', () => {
    expect(foldQuery('  ＨＥＬＬＯ　Ｗｏｒｌｄ  ')).toBe('hello world');
  });

  it('collapses runs of white space and drops zero-width characters', () => {
    expect(foldQuery('a \t\n b​c­d')).toBe('a bcd');
  });

  it('returns an empty string when nothing can be matched', () => {
    expect(foldQuery(' ​ ')).toBe('');
  });

  it('keeps Chinese text as it is', () => {
    expect(foldQuery('季度報告')).toBe('季度報告');
  });
});

describe('findMatches', () => {
  it('ignores case', () => {
    expect(find('<p>Report, REPORT and report.</p>', ['rEpOrT'])).toEqual(['Report', 'REPORT', 'report']);
  });

  it('treats full-width and half-width forms as the same text in both directions', () => {
    expect(find('<p>ＡＢＣ１２３ and abc123</p>', ['abc123'])).toEqual(['ＡＢＣ１２３', 'abc123']);
    expect(find('<p>ＡＢＣ１２３ and abc123</p>', ['ＡＢＣ１２３'])).toEqual(['ＡＢＣ１２３', 'abc123']);
    expect(find('<p>ｶﾀｶﾅ と カタカナ</p>', ['カタカナ'])).toEqual(['ｶﾀｶﾅ', 'カタカナ']);
  });

  it('maps a match back to the original characters even when normalization changes the length', () => {
    // ㍿ 正規化成四個字元「株式会社」，命中對回原文的一個字元
    expect(find('<p>㍿ と 株式会社</p>', ['株式会社'])).toEqual(['㍿', '株式会社']);
    // é 寫成 e 加上組合符號，與單一字元的 é 相同
    expect(find('<p>café and café</p>', ['café'])).toEqual(['café', 'café']);
  });

  it('finds Chinese text of any length, including a single character', () => {
    expect(find('<p>季度報告與年度報告</p>', ['報'])).toEqual(['報', '報']);
    expect(find('<p>季度報告與年度報告</p>', ['年度報告'])).toEqual(['年度報告']);
  });

  it('matches across inline elements and collapsed white space but not across paragraphs', () => {
    expect(find('<p>quarterly <b>re</b>port</p>', ['quarterly report'])).toEqual(['quarterly report']);
    expect(find('<p>alpha\n   beta</p>', ['alpha beta'])).toEqual(['alpha\n   beta']);
    expect(find('<p>alpha</p><p>beta</p>', ['alpha beta'])).toEqual([]);
    expect(find('<div>alpha<br>beta</div>', ['alphabeta'])).toEqual([]);
    expect(find('<table><tr><td>alpha</td><td>beta</td></tr></table>', ['alphabeta'])).toEqual([]);
  });

  it('merges the matches of several values in document order, taking the union where they overlap', () => {
    expect(find('<p>apple pie and pineapple</p>', ['apple', 'pie'])).toEqual(['apple', 'pie', 'apple']);
    expect(find('<p>abcdef</p>', ['abcd', 'cdef'])).toEqual(['abcdef']);
    expect(find('<p>abcdef</p>', ['abc', 'def'])).toEqual(['abc', 'def']);
    expect(find('<p>報告 报告</p>', ['報告', '报告'])).toEqual(['報告', '报告']);
  });

  it('counts a value that repeats inside itself without overlapping matches', () => {
    expect(find('<p>aaaaa</p>', ['aa'])).toEqual(['aa', 'aa']);
  });

  it('counts the same value given twice only once', () => {
    expect(find('<p>a report</p>', ['report', 'REPORT'])).toEqual(['report']);
  });

  it('searches only text nodes, not attributes, styles, scripts or the document title', () => {
    const html = '<style>.needle{color:red}</style><script>var needle = 1;</script>' +
      '<a href="https://example.com/needle" title="needle"><img alt="needle"></a><p class="needle">no match here</p>';
    expect(find(html, ['needle'])).toEqual([]);
    expect(find(html, ['標題'])).toEqual([]);
  });

  it('skips text that is not rendered, such as a collapsed quote', () => {
    expect(find('<p>visible needle</p><div class="quote"><p>hidden needle</p></div>', ['needle'], ['quote'])).toEqual(['needle']);
  });

  it(`highlights at most ${String(matchLimit)} matches and reports that the limit was reached`, () => {
    const { dom } = load(`<p>${'x '.repeat(1200)}</p>`);
    const result = findMatches(buildIndex(dom), ['x']);
    expect(result.matches).toHaveLength(matchLimit);
    expect(result.truncated).toBe(true);
  });

  it('reports exactly the limit without truncation', () => {
    const { dom } = load(`<p>${'x '.repeat(matchLimit)}</p>`);
    const result = findMatches(buildIndex(dom), ['x']);
    expect(result.matches).toHaveLength(matchLimit);
    expect(result.truncated).toBe(false);
  });

  it('keeps the merged order correct when one of several values reaches the limit', () => {
    const { dom } = load(`<p>${'x '.repeat(1100)} y</p>`);
    const result = findMatches(buildIndex(dom), ['x', 'y']);
    expect(result.truncated).toBe(true);
    expect(result.matches).toHaveLength(matchLimit);
    // y 在超過上限的 x 之後，不能插進前 999 個之中
    const { text } = buildIndex(dom);
    expect(result.matches.every((match) => text.slice(match.start, match.end) === 'x')).toBe(true);
  });

  it('ignores empty values', () => {
    expect(find('<p>text</p>', ['', ' '])).toEqual([]);
  });

  it('does not change the document', () => {
    const { dom, document } = load('<p>Hello <b>wor</b>ld</p><p>ＨＥＬＬＯ again</p>');
    const before = document.documentElement.outerHTML;
    const index = buildIndex(dom);
    const ranges = findMatches(index, ['hello', 'world']).matches.map((match) => rangeOf(index, match, dom));
    expect(ranges.map((range) => range.toString())).toEqual(['Hello', 'world', 'ＨＥＬＬＯ']);
    expect(document.documentElement.outerHTML).toBe(before);
  });

  it('reads an element named after a document property without being misled by it', () => {
    // 郵件以 name 屬性遮蔽 document.body 與表單的屬性，走訪仍以原型的操作進行
    const html = '<img name="body"><form><input name="parentNode"><input name="localName"><p>needle</p></form>';
    expect(find(html, ['needle'])).toEqual(['needle']);
  });
});
