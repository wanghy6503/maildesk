# P10-10 信箱存取政策與工具

- **Effort**：max　**依賴**：P10-01、P08-02（查詢語言）
- **先讀**：`briefs/phase-10/common.md`；規格 11.1、11.5 第 3 ～ 4 點（代號與圍欄）、11.9 第 1 與 7 點、11.11（主要依據）、11.18；第 9 章（查詢語言與本機查詢）；ADR-0019 第 4 ～ 6 點；`src/MailDesk.Core/Ai/Access/MailboxAccess.cs` 與 `src/MailDesk.Core/Ai/Proposals/AiProposals.cs`；Legacy 研究報告 06 第 3 章（`mail-access` 的授權、排除優先、輸出閘門）。現有程式：讀取契約與資料夾樹（`MailDesk.Core.Mailbox`、`Storage/Reading`）、本機查詢（`Storage/Search` 的 `LocalSearch` 與它的介面）、閱讀的文字服務（`IMessageTextSource`）、附件的中繼資料與內容檔案區、寄件身分（`Compose/Identities`）、聯絡人（`IContactBook`）、架構測試的寫法（`tests/MailDesk.Architecture.Tests`）。

## 範圍

1. **存取政策**（Infrastructure `Ai/Access`，實作 `IMailboxAccessPolicy`）：兩種用戶端各自的授權存在設定檔（區段名稱自訂，例如 `aiAccess`）；預設 `MailboxGrant.None`；新增帳號到授權時，**垃圾郵件與垃圾桶預設在排除清單中**（以資料夾角色判斷）。檢查依 11.11 第 2 ～ 3 點：等級、帳號、**排除優先**（討論串中任何一封郵件的任何副本位於排除的資料夾，或帶排除的標籤）、整批拒絕、找不到與未授權相同。檢查讀取目前的資料（授權與郵件位置改變後立即生效）。
2. **工具（Core 介面、Infrastructure 實作）**：定義一個 Core 介面給代理迴圈（P10-12）與 MCP（P10-15）共用，例如：
   - 依授權等級列出可用的工具（`AiToolDefinition`，含 JSON schema）；
   - 以「用戶端種類、工作階段、顯示名稱」（`AiProposalOrigin`）為上下文呼叫一個工具，參數是 JSON 文字；結果是閘門後的文字、是否錯誤、**這次結果中出現的討論串與郵件識別碼**（供引用驗證）、建立的提案識別碼。
   - 11.11 第 6 點的全部工具、參數上限與結果；識別碼依第 5 點（格式不正確等同找不到）；`search_mail` 與 `count_mail` 以查詢語言解析，解析錯誤回傳錯誤與原因，**授權的過濾在計數與上限之前**；`get_attachment_text` 不觸發下載；`get_proposal_status` 只查同一個用戶端與工作階段的提案。
   - 參數以型別化的反序列化與明確的檢查驗證：未知的屬性、型別錯誤、超過上限都是「參數無效」，不執行任何查詢。
3. **輸出閘門**：結果只由通過檢查的項目產生；純文字，開頭固定說明（11.11 第 4 點，英文與台灣繁體中文都可以，與介面語言無關，建議英文加中文各一句）；郵件的主旨、名稱、位址、內文與附件檔名放在 `<email id="m:…">…</email>` 圍欄中，並依 11.5 第 4 點移除對話範本標記、無效化圍欄標籤；內文取自 `IMessageTextSource` 的原文純文字（未經台灣繁體顯示的轉換），每封最多 8,000 個字元並標示截斷。請把圍欄的函式放在可以被 P10-05 共用的位置（Infrastructure `Ai` 下的公用類別，或 Core 的純函式），並寫清楚用法。
4. **提案工具**：整理、草稿與寄送等級的工具先以存取政策檢查（等級、每個討論串或帳號、回覆草稿的郵件所屬的討論串），通過後呼叫 `IAiProposalSink.SubmitAsync`，回傳「已建立待使用者確認的提案 `p:<n>`；在使用者確認之前不會有任何變更」。**工具本身不執行任何動作。** 測試以假的 `IAiProposalSink` 驗證（真正的實作是 P10-11）。
5. **稽核（移轉 `0018_ai_access_audit.sql`，你擁有；基準中沒有 `0017` 時建立佔位檔）**：11.11 第 7 點；提供讀取（依時間、用戶端篩選、分頁）與清除的 Core 介面，供 P10-15 的介面使用；保留期限的清理。
6. **架構測試——沒有旁路**：在 `tests/MailDesk.Architecture.Tests` 新增規則，以 `System.Reflection.Metadata` 檢查 Infrastructure 中 `MailDesk.Infrastructure.Ai` 與 `MailDesk.Infrastructure.Mcp` 命名空間（含子命名空間）的型別，**不得參考**下列成員：`IMailOperations`、`IUndoHistory`、`IDraftService`、`ISnoozeService` 的寫入方法、`IContactBook` 的寫入方法、寄送與提交的命令（`ISubmissionCommands`、`ISendFreezer` 等）、`IFolderManagement`、`IComposeLauncher`；寫一個會讓規則失敗的反例測試（例如以測試組件中的型別驗證偵測邏輯本身）。規則清單集中在一處，之後新增有副作用的服務時容易擴充。

## 不要做

- 提案的儲存、確認畫面與執行（P10-11）、代理迴圈（P10-12）、MCP 伺服器與它的設定介面（P10-15）、授權的編輯介面（P10-12、P10-15）。

## 允許修改的共用檔案

- `tests/MailDesk.Architecture.Tests` 新增上述規則；相依注入在你的範圍內提供 `AddMailboxAccess()`（或相近的名稱）。

## 驗收

- 政策的表格化測試：等級的包含關係、未授權帳號、排除資料夾、排除標籤（使用標籤的帳號）、一封郵件在排除位置使整個討論串被擋、不存在與未授權回傳相同結果、批次任一被擋整批拒絕、空清單、授權改變與郵件搬移後立即生效、預設不開放任何帳號、新增帳號時垃圾郵件與垃圾桶預設排除。
- 每個工具的正向與拒絕測試（以儲存的測試資料）；授權過濾在上限之前（未授權的討論串不佔名額、計數不包含它們）；識別碼格式錯誤與不存在、未授權的訊息相同；參數無效時沒有執行查詢。
- 閘門：結果只含授權的項目；郵件內容在圍欄中、對話範本標記被移除、郵件中的 `</email>` 無法提前結束圍欄；內文是純文字且有長度上限。
- 提案工具只呼叫 `IAiProposalSink`，等級不足或作用對象被擋時沒有建立提案。
- 稽核：每次呼叫一筆、結果分類正確、不含郵件內容、保留期限。
- 架構規則與它的反例測試。
- `pwsh scripts/check.ps1 -Check Build,Format`、架構測試、Core 與 Infrastructure 中你新增與受影響的測試通過。
