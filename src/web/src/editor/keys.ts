// 編輯器自己處理的按鍵：只有文字編輯（含復原與重做，主機把文字輸入中的 Ctrl+Z、Ctrl+Y 交給控制項）。
// 格式的快捷鍵由主機的命令系統解析後下發。
// Tab 與 Shift+Tab 在範本變數之間移動、在清單中縮排，其他位置把焦點交還主機。

import { Extension } from '@tiptap/core';
import { GapCursor } from '@tiptap/pm/gapcursor';
import { Selection } from '@tiptap/pm/state';
import { isInVariable, selectVariable } from './commands';

export interface EditingKeysOptions {
  onFocusLeave: (direction: 'next' | 'previous') => void;
}

export const EditingKeys = Extension.create<EditingKeysOptions>({
  name: 'editingKeys',
  priority: 1000,

  addOptions() {
    return { onFocusLeave: () => undefined };
  },

  addKeyboardShortcuts() {
    const editor = this.editor;
    const tab = (direction: 'next' | 'previous'): boolean => {
      if (isInVariable(editor.state) && selectVariable(editor, direction, false)) {
        return true;
      }
      if (editor.isActive('listItem')) {
        // 無法再縮排或減少縮排時仍留在清單中，不把焦點交出去
        if (direction === 'next') {
          editor.commands.sinkListItem('listItem');
        } else {
          editor.commands.liftListItem('listItem');
        }
        return true;
      }
      if (selectVariable(editor, direction, false)) {
        return true;
      }
      this.options.onFocusLeave(direction);
      return true;
    };
    return {
      Tab: () => tab('next'),
      'Shift-Tab': () => tab('previous'),
      // Ctrl+Enter 是主機的寄送命令，不在編輯器中產生換行或跳出程式碼區塊
      'Mod-Enter': () => true,
      'Mod-z': () => editor.commands.undo(),
      'Mod-y': () => editor.commands.redo(),
      'Mod-Shift-z': () => editor.commands.redo(),
      'Shift-Enter': () => editor.commands.first(({ commands }) => [() => commands.newlineInCode(), () => commands.insertContent({ type: 'hardBreak' })]),
      // 文件開頭的 Backspace 什麼都不做：瀏覽器原生的刪除可能把下方不可編輯的區塊（簽名、引文）一起刪掉
      Backspace: () => {
        const { selection, doc } = editor.state;
        if (selection instanceof GapCursor && selection.from === Selection.atStart(doc).from) {
          return true;
        }
        return selection.empty && selection.$from.depth === 1 && selection.from === Selection.atStart(doc).from;
      },
    };
  },
});
