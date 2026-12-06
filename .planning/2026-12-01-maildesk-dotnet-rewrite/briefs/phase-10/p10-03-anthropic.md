# P10-03 Anthropic 配接器

- **Effort**：high　**依賴**：P10-01（`src/MailDesk.Core/Ai/AiModelClient.cs`）
- **先讀**：`briefs/phase-10/common.md`；規格 11.2（第 3 點的 Anthropic 部分）、11.3 第 2 與 6 點、11.4 第 4 點；ADR-0019 第 1 ～ 2 點；`src/MailDesk.Core/Ai/AiModelClient.cs`（你實作的介面與事件的語意，特別是「沒有收到結束訊號就不補上結束事件」與 `AiOpaqueContent`）。**先以 Skill 工具載入 `claude-api` 技能**，讀它的 `csharp/claude-api/README.md`、`streaming.md`、`tool-use.md`，以及技能說明中關於 `claude-opus-5-5`、`claude-haiku-5-5` 的思考、推理強度、拒絕與 `stop_details`、拒絕時的伺服器改用（`fallbacks`）、結構化輸出、強制工具選擇的限制。OpenAI 相容配接器（P10-04）若已整合，可以參考它的測試寫法；它的假伺服器在 `tests/MailDesk.ProtocolTesting/Ai/`。

## 範圍

1. **套件**：使用官方的 `Anthropic` NuGet 套件（查詢 NuGet 上目前的最新正式版並釘選確切版本）。**允許你修改** `Directory.Packages.props`、`src/MailDesk.Infrastructure/MailDesk.Infrastructure.csproj` 與受影響的 `packages.lock.json` 來加入它（`dotnet restore --force-evaluate` 更新鎖定檔）；在回報中列出版本、授權與它帶進來的間接相依（Main 會更新第三方聲明）。
2. **配接器**（Infrastructure `Ai/Providers/Anthropic`，實作 `IAiProviderAdapter`，`Kind` 是 `Anthropic`）：每次呼叫以連線的基底網址與金鑰建立用戶端（測試以本機的假端點作為基底網址）；**SDK 的重試設為 0**（閘道統一重試）、逾時交給閘道（不要讓 SDK 的逾時比閘道的整體逾時更短）、使用自己的 `HttpClient`（`AllowAutoRedirect = false`）。
3. **請求的對應**：`Instructions` → `system`；使用者文字、工具結果（`tool_result`，含 `is_error`）；助手訊息**含有 `AiOpaqueContent`（Anthropic）時原樣送回那些內容區塊**（思考區塊與它的簽章不得改變），否則由文字與工具呼叫建立；工具（自訂工具，`input_schema` 來自 JSON）；輸出上限；推理強度只在 `Effort` 有值時送（對應到 SDK 的 `OutputConfig.Effort`）；結構化輸出只在宣告能力且要求 JSON 時送（`OutputConfig.Format`）。**不送**取樣參數、停用思考、思考預算、強制的工具選擇。`RefusalFallback` 為是時依技能文件開啟拒絕時的伺服器改用（`fallbacks` 的 `"default"` 形式與它的 beta 標頭；需要 beta 端點時可以全部呼叫都走 beta 端點，只維護一套對應）。
4. **串流的對應**：文字增量 → `AiTextDelta`；工具呼叫的參數增量累積，在該內容區塊結束時產生 `AiToolCallRequested`；`message_delta` 的用量 → `AiUsageReported`；**收到訊息結束事件時**產生 `AiResponseCompleted`：結束原因（`end_turn`、`stop_sequence` → `EndTurn`；`tool_use` → `ToolUse`；`max_tokens`、`model_context_window_exceeded` → `MaxTokens`；`refusal` → `Refusal`，類別取自 `stop_details`；`pause_turn` 與其他 → `Other`）、實際回答的模型、助手訊息（文字、工具呼叫，加上**完整內容區塊的 `AiOpaqueContent`**，供下一輪原樣送回）。串流的錯誤事件與中途斷線依契約擲出，不產生結束事件。不開啟 `eager_input_streaming`（只在區塊結束時產生完整的工具呼叫，不需要），但仍不信任參數：呼叫端會驗證。
5. **錯誤的對應**：SDK 的例外（依技能的 `shared/error-codes.md` 的型別）與 HTTP 狀態碼 → `AiFailureKind`（401、403、400 與內容過長、404、429 與 `retry-after`、500、529 與 503 的過載、連線錯誤、3xx 轉址）；**訊息不含回應內容與金鑰**。
6. **模型清單**：Models API 的 `id` 與顯示名稱。
7. **可重用的 Anthropic 假端點**：在 `tests/MailDesk.ProtocolTesting/Ai/` 新增可以編寫 SSE 事件序列、錯誤事件、中途切斷、錯誤碼、轉址並記錄請求本文的假伺服器（若 P10-04 的假伺服器已整合，擴充或共用它的基礎）。

## 不要做

- 閘道、佇列、重試、設定與範本（P10-02）、OpenAI 相容（P10-04）、任何介面；token 計數的 API（閘道以保守的估計檢查預算）。

## 允許修改的共用檔案

- 上述的套件加入；`tests/MailDesk.ProtocolTesting/Ai/`；相依注入在你的範圍內提供 `AddAnthropicAdapter()`（或相近的名稱）。

## 驗收

- 以假端點驗證每種結束原因、拒絕的類別、用量（含沒有用量的情形）、工具呼叫的參數跨多個增量、文字串流、取消、訊息結束之前斷線不產生結束事件、串流中的錯誤事件。
- 請求本文的檢查：沒有取樣參數與思考的停用或預算；推理強度、結構化輸出、工具、拒絕時的伺服器改用只在設定時出現；助手的不透明內容原樣送回（逐位元組比對思考區塊與簽章）。
- 3xx 不跟隨並以 `Redirected` 失敗；SDK 沒有自行重試（429 時假端點只收到一次請求）。
- 程式中使用的 SDK 型別與方法都出自技能文件或套件本身（在回報中列出你依據的文件段落；以編譯錯誤修正的名稱也列出）。
- `pwsh scripts/check.ps1 -Check Build,Format`、架構測試、Infrastructure 中你新增的測試通過。
