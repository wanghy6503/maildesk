# P12-01 效能驗收與調校（Effort：high）

先讀 `common.md`。效能預算：冷啟動約 3 秒內可操作、已快取的開信 p95 300 毫秒內、已索引的本機搜尋 p95 500 毫秒內、沒有持續超過 100 毫秒的介面停頓。既有的量測：`tools/MailDesk.PerfLab`（儲存層，`check.ps1 -Check Perf`）、`tests/MailDesk.Infrastructure.Tests/Storage/Search/LocalSearchBenchmark.cs`（十萬封 p95 57 毫秒）、`tests/MailDesk.WebView.Tests/ReadingPane/OpenTimeTests.cs`（明確執行）、`docs/adr/0003-ui-framework-and-design-system.md` 的冷啟動量測（Phase 1 的外殼）。合成資料：`tools/MailDesk.SyntheticMail`；端對端的啟動工具：`tests/MailDesk.E2E.Tests/Harness/`（`AppSession`、`SyntheticMailbox`、`ServerMailbox`）。

## 目標

1. **應用程式層級的量測工具**（位置由你決定：PerfLab 的新情境、新的工具專案，或 E2E 中明確執行的 `Performance/` 類別；要能以一個文件化的指令重跑，最好接到 `check.ps1 -Check Perf`）。資料：兩個帳號共一萬封的合成資料（已建立全文索引）。量測：
   - 冷啟動：程序啟動到主視窗可操作、到清單第一頁顯示；Release 建置，10 次的中位數與 p95。另外量一次自足式發行（`dotnet publish -c Release -r win-x64 --self-contained`）有無預先編譯（ReadyToRun）的差異，供封裝的預設值參考（輸出放在 `artifacts/` 下，不改發行設定）。
   - 已快取的開信：選取討論串到閱讀區內容就緒，50 次的 p95。
   - 已索引的搜尋：在工作區輸入查詢到第一頁結果顯示，常見字、罕見字、兩詞、沒有結果，各 20 次的 p95。
   - 介面停頓：在產品中加一個**預設關閉**的介面執行緒停頓監測（例如背景執行緒定期把低成本的工作排入介面佇列並量延遲，超過 100 毫秒記一筆日誌：持續時間與當時的活動名稱，不記內容），以環境變數或詳細記錄開啟。在以下情境量測停頓：對 Docker 上的 Dovecot 初次同步數千封、AI 串流回應（本機假的 OpenAI 相容端點）、搜尋框連續輸入、清單快速捲動、開關獨立閱讀與撰寫視窗。
   - 整個程序樹（MailDesk 與它的瀏覽器元件子程序）的記憶體（私有位元組、工作集）與 CPU：啟動後閒置、開過 50 封之後、同步之後；閒置時 CPU 應接近 0。
   - 長時間執行（約 30 分鐘）：期間反覆模擬睡眠喚醒（找出 `SystemEvents.PowerModeChanged` 之後呼叫的同步入口，以測試掛鉤觸發，不讓這台電腦睡眠）與伺服器端斷線（測試伺服器的故障注入）；前後比較伺服器上的連線數、程序的控制代碼、GDI 與 USER 物件、受管理堆積（強制回收後）、變更集的訂閱數、視窗數、瀏覽器元件子程序數。持續增加的就是洩漏。
2. **調校**：未達標的項目找出原因（以追蹤或計時拆解，不猜）並修正；修正要有回歸測試或可重跑的量測。修不了的寫出分析與後續計畫。
3. **報告** `docs/notes/performance-r1.md`（允許你新增這一份文件）：機器、建置設定、資料量、同時的負載（量測時其他 Subagent 可能在建置，記錄當時的 CPU 使用率）、每項的中位數與 p95、未達標的分析。最終數字由 Main 在沒有其他負載時以你的工具重跑。

## 量測時的限制

- 允許你為了量測啟動 MailDesk（隔離的設定檔與 `--unattended`），但不要把視窗帶到前景、不要送出作業系統層級的輸入；以 UI Automation 的叫用與設值操作。不執行 E2E 的整個專案。
- 量測數字受同時的建置影響，回報中把負載寫清楚；不要為了等負載下降而反覆重跑。

## 你擁有的範圍

- `tools/MailDesk.PerfLab/` 與你新增的量測工具或 `tests/MailDesk.E2E.Tests/Performance/`
- `src/MailDesk.Desktop/Performance/`（停頓監測，新增），以及需要 Main 接上的 `Add…()` 註冊
- 調校需要的產品修改（範圍不限，但要最小、在回報中逐項列出檔案與原因）；**`src/MailDesk.Desktop/Program.cs` 屬於同時進行的封裝任務**，啟動順序的修改寫成建議，由 Main 整合
- `docs/notes/performance-r1.md`（新增）
- 你需要新的工具專案時，允許修改 `MailDesk.slnx` 與該專案的 csproj、鎖定檔（不要動既有的 csproj）

## 驗收條件

1. 量測工具可以重跑，五類量測（冷啟動、開信、搜尋、停頓、記憶體與 CPU）與長時間執行都有結果，量測條件完整記錄。
2. 冷啟動約 3 秒內可操作、開信 p95 300 毫秒內、搜尋 p95 500 毫秒內、沒有持續超過 100 毫秒的介面停頓；未達標者有分析與後續計畫。
3. 長時間執行沒有持續增加的資源；有的話修正或寫明原因。
4. 停頓監測預設關閉、開啟時不記錄內容，有測試。
5. Build、Format、架構測試與受影響專案的相關測試全部通過。
