# 架構決策紀錄（ADR）

本目錄保存 MailDesk 的架構決策。任何新增或異動的架構決策都必須在此留下一份 ADR；程式碼與設定檔的註解不引用 ADR 編號，設計意圖直接寫在註解裡。

## 狀態定義

| 狀態 | 意義 |
|------|------|
| 提議 | 已完成分析與建議，等待使用者確認或技術驗證 |
| 已採納 | 已確認，實作必須遵循 |
| 已取代 | 被較新的 ADR 取代（保留檔案，註明取代者） |
| 已撤回 | 驗證後不成立 |

## 索引

| 編號 | 標題 | 狀態 |
|------|------|------|
| [0001](0001-rewrite-strategy-and-scope.md) | 重寫策略、行為基準與範圍原則 | 已採納 |
| [0002](0002-runtime-and-target-framework.md) | 執行平台、目標框架與版本策略 | 已採納 |
| [0003](0003-ui-framework-and-design-system.md) | 桌面 UI 框架與設計系統基礎 | 已採納 |
| [0004](0004-solution-structure-and-dependency-rules.md) | 方案結構、相依方向與呈現模式 | 已採納 |
| [0005](0005-local-storage-and-reactive-data.md) | 本機儲存與反應式資料流 | 已採納 |
| [0006](0006-mail-protocols-and-sync-engine.md) | 郵件協定、Provider 模型與同步引擎 | 已採納 |
| [0007](0007-html-rendering-and-compose-editor.md) | HTML 閱讀與撰寫的呈現架構 | 已採納 |
| [0008](0008-ai-architecture-and-trust-boundaries.md) | AI 架構與信任邊界 | 已採納（第 1、2 點由 0019 修訂） |
| [0009](0009-secrets-oauth-and-security-boundaries.md) | 機密保存、OAuth 與安全邊界 | 已採納 |
| [0010](0010-testing-and-verification-strategy.md) | 測試與驗證策略 | 已採納 |
| [0011](0011-licensing-and-third-party-assets.md) | 授權與第三方素材 | 已採納 |
| [0012](0012-web-content-hosting-and-overlays.md) | 網頁內容的承載方式與覆蓋層策略 | 已採納 |
| [0013](0013-workspace-interaction-model.md) | 工作區互動模型：選取、開啟、焦點區域與命令作用域 | 已採納 |
| [0014](0014-oauth-implementation.md) | OAuth 的實作方式 | 已採納 |
| [0015](0015-mail-operations-journal.md) | 郵件操作：操作日誌、投影與復原 | 已採納 |
| [0016](0016-compose-drafts-and-sending.md) | 撰寫、草稿與寄送 | 已採納 |
| [0017](0017-search-and-taiwan-traditional-display.md) | 搜尋與台灣繁體顯示 | 已採納 |
| [0018](0018-rules-snooze-reminders-contacts.md) | 規則、稍後處理、提醒與聯絡人 | 已採納 |
| [0019](0019-ai-gateway-agent-tools-and-permissions.md) | AI 閘道、代理工具與權限模型 | 已採納 |
| [0020](0020-windows-integration-and-local-archive.md) | Windows 整合、多視窗與本機封存 | 已採納 |
| [0021](0021-settings-diagnostics-backup-restore.md) | 設定中心、診斷與備份還原 | 已採納 |
| [0022](0022-packaging-installation-and-updates.md) | 封裝、安裝與更新 | 已採納 |
| [0023](0023-contacts-address-books-and-sync.md) | 聯絡人、通訊錄來源與同步 | 已採納 |
| [0024](0024-calendar-model-time-zones-and-sync.md) | 行事曆的資料模型、時區、重複事件與同步 | 已採納 |
| [0025](0025-calendar-editing-recurrence-scopes-and-invitations.md) | 行事曆的編輯、重複事件的編輯範圍、提醒與邀請 | 已採納 |

## 撰寫格式

每份 ADR 依序包含：狀態與日期、背景、決策、理由、已評估的替代方案、影響、驗證方式。篇幅以能讓全新接手的人理解「為什麼這樣選」為準。
