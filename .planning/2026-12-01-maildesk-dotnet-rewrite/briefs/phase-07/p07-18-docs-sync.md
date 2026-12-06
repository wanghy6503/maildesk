# P07-18 文件同步（Phase 7）

- **Effort**：medium　**性質**：只修改文件，不修改程式碼與測試
- **先讀**：`.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-07-compose-send.md`（本 Phase 的唯一結果紀錄）、`docs/SPEC.md` 第 7、8 章、`docs/adr/0016-compose-drafts-and-sending.md`，以及上一個 Phase 怎麼寫這些文件（`git log --stat -- CHANGELOG.md docs/TESTING.md docs/FEATURE_MATRIX.md docs/PROVIDER_MATRIX.md` 找 Phase 6 的提交當範例）。

## 要更新的文件

1. **`CHANGELOG.md`** 的「未發行」：以使用者看得懂的語言加入撰寫、草稿、寄送、待寄匣的條目（沿用既有條目的寫法與粒度；不寫內部的類別名稱）。
2. **`docs/TESTING.md`**：高風險情境表中 M10、M11、M12、M13、M15、M16（寄送部分）、M21、U02 的「驗證方式」與「狀態」——寫出實際的測試類別（到測試專案與類別名稱，例如 Integration 的 `Sending/...Tests`），沒有驗證或只有部分驗證的照實寫（U02 只有模擬，真實輸入法待人工確認；M12 只有 Gmail 重播）。以 `tests/` 實際存在的測試為準：用檔名與測試名稱搜尋，不要猜。
3. **`docs/FEATURE_MATRIX.md`**：屬於撰寫、草稿、寄送、待寄匣、簽名、範本、寄件身分的功能列更新狀態；需要真實帳號或人工的項目標「待環境驗證」。
4. **`docs/PROVIDER_MATRIX.md`**：Gmail 與其他供應者的寄送相關列：寄件副本政策（Gmail 不附加、其他核對後附加）、草稿同步需要 UIDPLUS；真實 Gmail 的寄送「尚未驗證」。
5. **`docs/SPEC.md` 的 7.16 與 8.16 驗證表**：仿照 6.19 的格式，每個小節（7.2 ～ 7.12、8.2 ～ 8.12 中可以驗證的）對應到實際的測試類別。只修改這兩個驗證小節與 3.18 的資料表說明（`message` 加入「是否被取代」——確認欄位名稱後寫入），不要改其他條文。
6. **`docs/ARCHITECTURE.md`**：加入 Phase 7 新增的模組（撰寫、草稿、寄送、排程、待寄匣在 Core／Infrastructure／Presentation／Desktop 的位置與相依），沿用文件既有的結構。

## 規則

- 文件使用台灣繁體中文；引用專案內的檔案用相對路徑。Markdown 的行尾兩個空白是換行標記，不可移除。
- 只修改上面列出的文件；不修改程式碼、測試、`.planning/`。
- 事實以程式碼與測試為準；Handoff 與程式碼不一致時以程式碼為準並在回報中指出。
- 結束時在 worktree 提交一次（`docs: Phase 7 的文件同步` 之類），回報每個文件的修改摘要、找到的不一致、分支與 commit。
