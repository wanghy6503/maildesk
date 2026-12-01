// 由文件模型（JSON）產生純文字替代版本。只依節點型別決定格式，結果完全由輸入決定，
// 同一份文件永遠得到同一段文字，不經過 DOM。

export interface JsonNode {
  readonly type: string;
  readonly attrs?: Readonly<Record<string, unknown>>;
  readonly content?: readonly JsonNode[];
  readonly marks?: readonly { readonly type: string; readonly attrs?: Readonly<Record<string, unknown>> }[];
  readonly text?: string;
}

/** 簽名分隔線：兩個減號加一個空白，郵件軟體據此辨識簽名。 */
const signatureSeparator = '-- ';

function inlineText(nodes: readonly JsonNode[] | undefined): string {
  let text = '';
  for (const node of nodes ?? []) {
    if (node.type === 'hardBreak') {
      text += '\n';
      continue;
    }
    const value = node.text ?? '';
    const link = node.marks?.find((mark) => mark.type === 'link');
    const href = typeof link?.attrs?.href === 'string' ? link.attrs.href : undefined;
    text += href !== undefined && href !== value ? `${value} <${href}>` : value;
  }
  return text;
}

function prefixLines(lines: readonly string[], first: string, rest: string): string[] {
  return lines.map((line, index) => (index === 0 ? first : rest) + line);
}

function listItemLines(item: JsonNode, marker: string): string[] {
  const lines = (item.content ?? []).flatMap((child) => blockLines(child));
  return prefixLines(lines.length > 0 ? lines : [''], marker, ' '.repeat(marker.length));
}

function blockLines(node: JsonNode): string[] {
  switch (node.type) {
    case 'paragraph':
      return inlineText(node.content).split('\n');
    case 'bulletList':
      return (node.content ?? []).flatMap((item) => listItemLines(item, '- '));
    case 'orderedList': {
      const start = typeof node.attrs?.start === 'number' ? node.attrs.start : 1;
      return (node.content ?? []).flatMap((item, index) => listItemLines(item, `${String(start + index)}. `));
    }
    case 'blockquote':
      return joinBlocks(node.content).map((line) => (line === '' ? '>' : `> ${line}`));
    case 'signature': {
      const text = node.attrs?.text;
      return [signatureSeparator, ...(typeof text === 'string' ? text : '').split('\n')];
    }
    default:
      return [];
  }
}

function joinBlocks(blocks: readonly JsonNode[] | undefined): string[] {
  const lines: string[] = [];
  for (const block of blocks ?? []) {
    if (lines.length > 0) {
      lines.push('');
    }
    lines.push(...blockLines(block));
  }
  return lines;
}

export function toPlainText(doc: JsonNode): string {
  return joinBlocks(doc.content).join('\n');
}
