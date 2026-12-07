// 撰寫助手需要的選取範圍：讀出選取的文字與範圍、記住範圍並隨之後的每一筆交易移動，
// 採用建議時只在範圍內的文字沒有被改動、而且仍與當初讀出的文字完全相同時才取代。
// 範圍以主機的要求識別碼記住；整份文件被取代（設定文件、匯入、格式轉換）時全部作廢。

import type { Editor } from '@tiptap/core';
import { closeHistory } from '@tiptap/pm/history';
import type { Node as ProseMirrorNode } from '@tiptap/pm/model';
import { TextSelection, type EditorState, type Transaction } from '@tiptap/pm/state';
import { isTypedBlock } from './model';
import { linesToParagraphs, plainTextToSlice } from './paste';

/** 一次讀出的選取：範圍（文件中的位置）與其中的純文字。 */
export interface SelectionSnapshot {
  readonly from: number;
  readonly to: number;
  readonly text: string;
  /** 沒有可用的選取時是整份內文：文件開頭到第一個簽名、轉寄標頭或引文之前。 */
  readonly whole: boolean;
}

interface TrackedRange {
  from: number;
  to: number;
  /** 範圍內的文字被改動過（輸入、刪除或取代），之後的取代一律拒絕。 */
  touched: boolean;
  readonly whole: boolean;
}

/** 同時記住的範圍數量上限；超過時丟掉最舊的。 */
export const maxTrackedRanges = 32;

/** 範圍的純文字：段落之間以換行分隔，換行節點是換行，範本變數寫成 {{名稱}}，圖片沒有文字。 */
export function rangeText(doc: ProseMirrorNode, from: number, to: number): string {
  return doc.textBetween(from, to, '\n', (node) => {
    switch (node.type.name) {
      case 'hardBreak':
        return '\n';
      case 'templateVariable':
        return `{{${String(node.attrs.name)}}}`;
      default:
        return '';
    }
  });
}

function containsTypedBlock(doc: ProseMirrorNode, from: number, to: number): boolean {
  let found = false;
  doc.nodesBetween(from, to, (node) => {
    if (isTypedBlock(node.type.name)) {
      found = true;
    }
    return !found;
  });
  return found;
}

/** 內文（使用者撰寫的部分）的範圍：文件開頭到第一個具型別的區塊之前。 */
export function bodyRange(doc: ProseMirrorNode): { from: number; to: number } {
  let end = doc.content.size;
  let found = false;
  doc.forEach((node, offset) => {
    if (!found && isTypedBlock(node.type.name)) {
      found = true;
      end = offset;
    }
  });
  return { from: 0, to: end };
}

/**
 * 讀出選取。選取不是空的、而且不含簽名、轉寄標頭或引文時是那個範圍；
 * 否則（沒有選取、選取了具型別的區塊、全選連同簽名與引文）是整份內文。
 */
export function selectionSnapshot(state: EditorState): SelectionSnapshot {
  const { doc, selection } = state;
  if (!selection.empty && !containsTypedBlock(doc, selection.from, selection.to)) {
    return { from: selection.from, to: selection.to, text: rangeText(doc, selection.from, selection.to), whole: false };
  }
  const body = bodyRange(doc);
  return { ...body, text: rangeText(doc, body.from, body.to), whole: true };
}

export class RangeTracker {
  private readonly ranges = new Map<string, TrackedRange>();

  remember(id: string, snapshot: SelectionSnapshot): void {
    this.ranges.delete(id);
    this.ranges.set(id, { from: snapshot.from, to: snapshot.to, touched: false, whole: snapshot.whole });
    while (this.ranges.size > maxTrackedRanges) {
      const oldest = this.ranges.keys().next().value;
      if (oldest === undefined) {
        break;
      }
      this.ranges.delete(oldest);
    }
  }

  /**
   * 以交易的每一步移動範圍。某一步改動了範圍內的文字（重疊的取代，或插在範圍中間）時標記為已改動；
   * 插在範圍的開頭之前或結尾之後不算，範圍只是隨之移動。
   */
  map(transaction: Transaction): void {
    if (!transaction.docChanged || this.ranges.size === 0) {
      return;
    }
    for (const range of this.ranges.values()) {
      for (const stepMap of transaction.mapping.maps) {
        stepMap.forEach((oldStart, oldEnd) => {
          if (oldStart < range.to && oldEnd > range.from) {
            range.touched = true;
          }
        });
        range.from = stepMap.map(range.from, 1);
        range.to = Math.max(range.from, stepMap.map(range.to, -1));
      }
    }
  }

  clear(): void {
    this.ranges.clear();
  }

  /** 取出並忘記一個範圍；不存在時為 undefined。 */
  take(id: string): TrackedRange | undefined {
    const range = this.ranges.get(id);
    this.ranges.delete(id);
    return range;
  }

  get size(): number {
    return this.ranges.size;
  }
}

/** 把游標放在 position，並把這筆交易獨立成一個復原步驟。 */
function finish(editor: Editor, tr: Transaction, position: number): void {
  const bounded = Math.max(0, Math.min(position, tr.doc.content.size));
  tr.setSelection(TextSelection.near(tr.doc.resolve(bounded), -1));
  closeHistory(tr);
  editor.view.dispatch(tr.scrollIntoView());
  // 之後使用者的輸入不併入這一步，復原時只還原這次的取代
  editor.view.dispatch(closeHistory(editor.state.tr));
}

/**
 * 以純文字取代記住的範圍。範圍內的文字被改動過、範圍已不在文件中，或範圍內的文字與 expected 不同時不取代並傳回 false。
 * 整份內文的範圍以段落取代（每一行一個段落），之後緊接著具型別的區塊時保留一個空段落讓游標停在簽名之前；
 * 其他範圍以貼上純文字相同的方式放入。取代是一個獨立的復原步驟。
 */
export function replaceTrackedRange(editor: Editor, range: TrackedRange | undefined, expected: string, text: string): boolean {
  if (range === undefined || range.touched) {
    return false;
  }
  const { state } = editor;
  const { doc, schema } = state;
  if (range.from < 0 || range.to > doc.content.size || range.from > range.to || rangeText(doc, range.from, range.to) !== expected) {
    return false;
  }
  const tr = state.tr;
  if (range.whole) {
    const lines = text.replace(/\r\n?/g, '\n').split('\n');
    const paragraphs = linesToParagraphs(lines, schema);
    const next = doc.resolve(range.to).nodeAfter;
    const last = paragraphs.at(-1);
    if (next !== null && isTypedBlock(next.type.name) && last !== undefined && last.content.size > 0) {
      paragraphs.push(...linesToParagraphs([''], schema));
    }
    tr.replaceWith(range.from, range.to, paragraphs);
  } else {
    tr.replaceRange(range.from, range.to, plainTextToSlice(text, schema));
  }
  finish(editor, tr, tr.mapping.map(range.to, 1));
  return true;
}

/** 在游標（選取的結尾）插入純文字，不取代選取的內容；插入是一個獨立的復原步驟。 */
export function insertPlainText(editor: Editor, text: string): boolean {
  const { state } = editor;
  const position = state.selection.to;
  const tr = state.tr.replaceRange(position, position, plainTextToSlice(text, state.schema));
  if (!tr.docChanged) {
    return false;
  }
  finish(editor, tr, tr.mapping.map(position, 1));
  return true;
}
