# P12-05 安全檢視（Effort：high）

先讀 `common.md`。依據：`docs/THREAT_BOUNDARIES.md`（目前只完整涵蓋閱讀，Phase 5 寫成）、`docs/adr/0007-html-rendering-and-compose-editor.md`、`0008-ai-architecture-and-trust-boundaries.md`、`0009-secrets-oauth-and-security-boundaries.md`、`0012-web-content-hosting-and-overlays.md`、`0014-oauth-implementation.md`、`0019-ai-gateway-agent-tools-and-permissions.md`、`0020-windows-integration-and-local-archive.md`、`0021-settings-diagnostics-backup-restore.md`、`0022-packaging-installation-and-updates.md`；Legacy 歷年安全修正的教訓在 `.planning/2026-12-01-maildesk-dotnet-rewrite/findings.md` 的「AI、MCP、Views 與雲端相依」一節最後一點（禁止 `file:` 與自訂協定、外部字串組成的路徑都要驗證在根目錄內、輔助視窗與主閱讀區同一政策、回覆與轉寄不抓遠端圖片、不提供關閉憑證驗證、日誌遮罩機密、不經 shell 啟動外部程式）與 `research/legacy-06-ai-mcp-views-cloud.md`。

## 目標

1. **逐面檢視**（讀程式碼，必要時寫攻擊測試證明）：
   - 閱讀器：消毒、沙箱框架、內容安全政策、資源攔截、導覽與新視窗、遠端圖片代取、連結開啟、右鍵選單、信內尋找的代理；獨立閱讀視窗、列印主機、PDF 與附件預覽、原始郵件檢視是否與主閱讀區同一套政策。
   - 編輯器與橋接：撰寫頁的訊息驗證、貼上與拖放的內容（HTML、檔案、圖片）、內嵌圖片、範本與簽名、回覆與轉寄的引文（不抓遠端圖片）、閱讀頁與撰寫頁的使用者資料夾分離。
   - OAuth 與機密：PKCE、state、本機回送的接收（只綁迴路位址、一次性、逾時）、權杖的儲存（DPAPI）、記憶體與日誌中的權杖、撤銷。
   - AI：送出內容的範圍與同意、不可信郵件的圍欄、模型輸出的後處理（再次消毒、不當作命令）、工具與提案只能經確認才有副作用、金鑰的保存。
   - MCP：預設關閉、只綁迴路位址、權杖的產生與比對（固定時間比較）、來源與 Host 標頭檢查（DNS 重新綁定）、存取等級與授權範圍、輸出標示為不可信、標準輸入輸出模式。
   - 啟動路由：`mailto:` 與命令列參數視為不可信（夾帶本機檔案、超長、控制字元）、單一執行個體的參數轉送管道（誰可以連線、訊息大小上限、驗證）、郵件檔的開啟。
   - 檔案與路徑：附件另存與開啟、匯出 EML／mbox、匯入、備份與還原（ZIP 的路徑穿越、檔案數與大小的上限、還原到的目錄）、診斷匯出、內容檔案區、外部程式的啟動（不經 shell）。
   - 更新（P12-04 同時進行中，以 ADR-0022 與它的設計檢視；程式碼由 Main 在整合時檢視）：更新來源的傳輸安全、套件的驗證、不帶識別。
2. **相依套件弱點掃描**：`dotnet list package --vulnerable --include-transitive`（所有產品與測試專案）、網頁資產 `npm audit`（只看打包進產品的正式相依）。有弱點的逐項判斷是否可利用、能否升級；升級套件屬於共用檔案的修改，寫成建議由 Main 決定，除非是高風險且可利用（那時做最小的升級並醒目標示）。
3. **修正**：高風險的發現全部修正，每項都有回歸測試（攻擊樣本）；中、低風險可以修就修，不修的寫明理由。
4. **報告與文件**：新增 `docs/notes/security-review-r1.md`（每個檢視面：檢查的內容、證據、結論、發現與處理）；更新 `docs/THREAT_BOUNDARIES.md`，把撰寫、AI、MCP、啟動路由、列印與預覽、備份還原、更新的信任區、邊界與威脅補進表格（沿用既有的格式與編號方式，引用規格章節）。

## 你擁有的範圍

- `docs/notes/security-review-r1.md`（新增）、`docs/THREAT_BOUNDARIES.md`（允許修改）
- 修正需要的產品修改（範圍不限，但要最小、逐項列出檔案與原因）；**避開同時進行的任務正在修改的檔案**：`src/MailDesk.Desktop/Program.cs`、`src/MailDesk.Desktop/Installation/`、`Updates/`、`Performance/`、「關於」頁。需要修改它們時寫成建議由 Main 處理
- 測試：攻擊樣本與回歸測試放在受影響專案的既有測試資料夾或 `Security/`（新增）

## 驗收條件

1. 報告中每個檢視面逐項有結論（檢查了什麼、證據、結論）。
2. 高風險發現全部修正並有回歸測試；中、低風險的處理或不處理的理由。
3. 弱點掃描的結果與處理。
4. `docs/THREAT_BOUNDARIES.md` 涵蓋 R1 所有的信任邊界。
5. Build、Format、架構測試與受影響專案的相關測試全部通過。
