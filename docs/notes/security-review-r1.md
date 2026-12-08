# R1 安全檢視

- 日期：2026-12-08
- 基準：`feat/maildesk-rewrite` 的 `15f606f`（已包含安裝與更新）
- 依據：[信任邊界](../THREAT_BOUNDARIES.md)、[ADR-0007](../adr/0007-html-rendering-and-compose-editor.md)、[ADR-0008](../adr/0008-ai-architecture-and-trust-boundaries.md)、[ADR-0009](../adr/0009-secrets-oauth-and-security-boundaries.md)、[ADR-0012](../adr/0012-web-content-hosting-and-overlays.md)、[ADR-0014](../adr/0014-oauth-implementation.md)、[ADR-0019](../adr/0019-ai-gateway-agent-tools-and-permissions.md)、[ADR-0020](../adr/0020-windows-integration-and-local-archive.md)、[ADR-0021](../adr/0021-settings-diagnostics-backup-restore.md)、[ADR-0022](../adr/0022-packaging-installation-and-updates.md)，以及 Legacy 歷年安全修正的教訓（禁止 `file:` 與自訂協定、外部字串組成的路徑必須在根目錄內、輔助視窗與主閱讀區同一政策、回覆與轉寄不抓遠端圖片、不提供關閉憑證驗證、日誌遮罩機密、不經 shell 啟動外部程式）
- 方法：逐面閱讀程式碼；既有的測試與驗證紀錄已經證明的部分引用測試，不重新推導；疑點寫攻擊測試（攻擊樣本）證明實際行為，確認是問題的修正並以同一個測試作為回歸測試。

## 結論摘要

（檢視進行中）

## 相依套件弱點掃描

| 範圍 | 指令 | 結果 |
|------|------|------|
| 所有產品、測試與工具專案（23 個，含遞移相依） | `dotnet list MailDesk.slnx package --vulnerable --include-transitive`（來源 nuget.org） | 23 個專案都是「has no vulnerable packages given the current sources」 |
| 網頁資產的正式相依（打包進產品的 21 個） | `npm audit --omit=dev`（`src/web`） | `found 0 vulnerabilities`（info、low、moderate、high、critical 都是 0） |

沒有需要升級的套件。掃描只涵蓋 NuGet 與 npm 的公告資料庫；隨附的原生元件不在其中：WebView2 執行階段隨系統的 Evergreen 通道更新；OpenCC 1.4.2 的原生程式庫（`third_party/opencc/opencc.dll`）以原始碼建置，處理不可信的郵件文字（簡繁轉換），它的安全公告要另外追蹤（列入給 Main 的建議）。

## 逐面檢視

（檢視進行中）
