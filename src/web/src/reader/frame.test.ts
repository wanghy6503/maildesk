import { describe, expect, it } from 'vitest';
import { baseStyle, defaultFrameTokens, frameDocument, type FrameDocumentOptions } from './frame';

const origin = 'https://reader.maildesk.example';
const csp = "default-src 'none'; img-src data:; style-src 'unsafe-inline'; form-action 'none'; base-uri 'none'";

function options(overrides: Partial<FrameDocumentOptions> = {}): FrameDocumentOptions {
  return { content: '<p>body</p>', csp, embedderOrigin: origin, colorMode: 'theme', hideQuote: false, tokens: defaultFrameTokens, ...overrides };
}

describe('frameDocument', () => {
  it('puts the policy first and escapes it so message markup cannot close the attribute', () => {
    const html = frameDocument(options({ csp: 'img-src "x"><script>' }));
    expect(html.startsWith('<!doctype html><html><head><meta http-equiv="Content-Security-Policy" content="img-src &quot;x&quot;&gt;&lt;script&gt;">')).toBe(true);
    expect(html).toContain(`<meta name="responsive-embedded-sizing" content="allow-origins=${origin}">`);
    expect(html.endsWith('<body><p>body</p></body></html>')).toBe(true);
  });

  it('declares the policy, the referrer policy, the sizing permission and the base style before any message content', () => {
    const html = frameDocument(options({ content: '<style>p{color:red}</style><p>x</p>' }));
    const order = ['Content-Security-Policy', 'name="referrer"', 'responsive-embedded-sizing', '<style>:root', '</head><body><style>p{color:red}'].map((part) => html.indexOf(part));
    expect(order.every((index) => index >= 0)).toBe(true);
    expect([...order].sort((a, b) => a - b)).toEqual(order);
  });

  it('hides only the trailing quote when asked', () => {
    expect(frameDocument(options({ hideQuote: true }))).toContain('.md-quote{display:none!important}');
    expect(frameDocument(options({ hideQuote: false }))).not.toContain('.md-quote');
  });
});

describe('baseStyle', () => {
  const tokens = { ...defaultFrameTokens, theme: 'dark' as const, text: '#F2F5F9', link: '#8BB5FF', surface: '#1A1F27', zoom: 1.15 };

  it('shows theme mail with the theme text, link and surface colors', () => {
    const style = baseStyle('theme', false, tokens);
    expect(style).toContain(':root{color-scheme:dark;background:#1A1F27;color:#F2F5F9}');
    expect(style).toContain('body,body *{color:#F2F5F9!important}');
    expect(style).toContain('a,a *{color:#8BB5FF!important}');
  });

  it('lets mail that supports dark mode adapt itself', () => {
    const style = baseStyle('mailAdapts', false, tokens);
    expect(style).toContain(':root{color-scheme:dark;background:#1A1F27}');
    expect(style).not.toContain('!important');
  });

  it('shows other mail in its original colors on white paper', () => {
    const style = baseStyle('originalOnPaper', false, tokens);
    expect(style).toContain(':root{color-scheme:light;background:#ffffff;color:#000000}');
    expect(style).not.toContain('#F2F5F9');
  });

  it('applies the font scale as zoom and keeps the mail body size at 16 pixels', () => {
    const style = baseStyle('theme', false, tokens);
    expect(style).toContain(':root{zoom:1.15}');
    expect(style).toContain('font-size:16px;line-height:1.625');
  });

  it('keeps the frame root from scrolling and lets the body scroll wide content sideways, only where the frame follows its content height', () => {
    for (const mode of ['theme', 'mailAdapts', 'originalOnPaper'] as const) {
      expect(baseStyle(mode, false, tokens)).toContain('@supports (frame-sizing:content-height){:root{overflow:hidden}body{overflow-x:auto}}');
    }
  });

  it('never writes a token value that could end the style element or add rules', () => {
    const style = baseStyle('theme', false, {
      ...tokens,
      text: 'red}</style><script>alert(1)</script>',
      link: 'blue;background:url(https://example.com/x)',
      fontFamily: '"Segoe UI"}body{display:none',
      zoom: Number.NaN,
    });
    expect(style).not.toMatch(/<|url\(|display:none|alert/);
    expect(style).toContain(`color:${defaultFrameTokens.text}`);
    expect(style).toContain(':root{zoom:1}');
  });

  it('accepts the color and font family formats the host writes', () => {
    const style = baseStyle('theme', false, { ...tokens, text: 'rgb(16 24 40 / 0.4)', fontFamily: '"Segoe UI Variable Text", "Segoe UI", "Microsoft JhengHei UI", sans-serif' });
    expect(style).toContain('color:rgb(16 24 40 / 0.4)');
    expect(style).toContain('font-family:"Segoe UI Variable Text", "Segoe UI", "Microsoft JhengHei UI", sans-serif');
  });

  it('colors the find highlights with the theme values in every color mode and with system colors under forced colors', () => {
    const themed = { ...tokens, findMatch: '#FFC857', findMatchText: '#0D1626', findCurrent: '#8BB5FF', findCurrentText: '#0D1626' };
    for (const mode of ['theme', 'mailAdapts', 'originalOnPaper'] as const) {
      const style = baseStyle(mode, false, themed);
      expect(style).toContain('::highlight(maildesk-find){background-color:#FFC857;color:#0D1626}');
      expect(style).toContain('::highlight(maildesk-find-current){background-color:#8BB5FF;color:#0D1626}');
      expect(style).toContain(
        '@media (forced-colors:active){::highlight(maildesk-find){background-color:Mark;color:MarkText}::highlight(maildesk-find-current){background-color:Highlight;color:HighlightText}}',
      );
    }
  });

  it('never writes a find highlight color that could add rules', () => {
    const style = baseStyle('theme', false, { ...tokens, findMatch: 'red}body{display:none', findCurrentText: '</style>' });
    expect(style).not.toMatch(/<|display:none/);
    expect(style).toContain(`::highlight(maildesk-find){background-color:${defaultFrameTokens.findMatch};`);
    expect(style).toContain(`color:${defaultFrameTokens.findCurrentText}}`);
  });
});
