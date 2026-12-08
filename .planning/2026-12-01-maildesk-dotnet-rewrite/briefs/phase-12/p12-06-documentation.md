# P12-06 文件定稿（Effort：medium）

先讀 `common.md`。本任務只修改文件，不修改程式碼；文件描述必須與實際行為一致：每一項描述都要在程式碼、測試或設定中找到依據（用 Grep 與讀程式碼核對，不憑文件之間互相引用）。找到文件與行為不一致時，以程式碼為準修正文件；判斷是程式的錯誤時不要改程式，列在回報中由 Main 決定。

## 目標

1. **`docs/OPERATIONS.md`（新增）**：給使用者與維運者的操作手冊。安裝（安裝程式與可攜版、系統需求、瀏覽器元件、SmartScreen 的未簽章警告）、首次啟動與新增帳號（Gmail 需要使用者自己的 OAuth 用戶端、一般 IMAP／SMTP）、設定檔目錄與資料的位置、設定中心的重點、備份（兩種範圍、不含機密、未加密）、還原（到新的設定檔、還原後暫停與核對、重新登入）、重新授權（權杖失效時的處理）、升級（移轉前備份的位置與保留份數）、降級為什麼不行與替代作法、解除安裝（移除的與保留的、如何手動刪除資料）、故障處理（需要處理中心、健康檢查、診斷匯出、詳細記錄、常見錯誤與處理）、啟動參數（`--profile`、`--unregister` 等）。依據：ADR-0020 ～ 0022、規格第 1、13、14 章與實際的程式。
2. **`docs/PROVIDER_MATRIX.md`**：每個供應者的實際驗證狀態（以測試伺服器、重播、真實帳號分開寫），與交接、測試文件一致。
3. **`docs/SPEC.md`**：把仍寫「Phase 12」「待填」「依實際的測試填寫」的地方依實作補上（例如 14.10、14.11 與第 13 章提到安裝程式與更新的地方）；新增安裝、更新與前置檢查的規則（依 ADR-0022 與實作，放在適當的章節）。只改這些地方與你核對時發現不一致的條文，列出每一處。
4. **`README.md`**：R1 的最終版：產品簡介、主要功能、系統需求、安裝與建置、文件索引（含新的 `OPERATIONS.md` 與 `docs/notes/` 中的效能與安全檢視報告）、授權。
5. **一致性核對**：`docs/ARCHITECTURE.md`、`docs/DEVELOPMENT.md`、`docs/TESTING.md`（測試專案表在 Phase 6 之後沒有更新各專案的內容）、`docs/GLOSSARY.md` 與實際的專案、指令、測試專案逐項核對並修正。`docs/THREAT_BOUNDARIES.md` 已由安全檢視的任務更新，只核對、不重寫。

## 你擁有的範圍

- `docs/OPERATIONS.md`（新增）、`docs/PROVIDER_MATRIX.md`、`docs/SPEC.md`、`README.md`、`docs/ARCHITECTURE.md`、`docs/DEVELOPMENT.md`、`docs/TESTING.md`、`docs/GLOSSARY.md`
- 不修改：程式碼、測試、ADR、`docs/FEATURE_MATRIX.md`、`CHANGELOG.md`（由 Main 在發行時更新）、`docs/THREAT_BOUNDARIES.md`、`docs/notes/`

## 驗收條件

1. 每份文件的描述與實際行為逐項核對一致；回報中列出核對的項目數、修正的不一致（文件、條文、原本的描述、實際的行為、依據的檔案）。
2. `OPERATIONS.md` 涵蓋上列主題，每個操作都對應到實際的介面或指令。
3. 規格中沒有留下「Phase 12」「待填」之類的佔位。
4. 疑似程式錯誤的不一致清單（不修改程式）。
