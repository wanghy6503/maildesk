# P10-04 OpenAI 相容配接器（含 Ollama 的範本）

- **Effort**：high　**依賴**：P10-01（`src/MailDesk.Core/Ai/AiModelClient.cs`）
- **先讀**：`briefs/phase-10/common.md`；規格 11.2（第 1 ～ 3 點）、11.3 第 2 與 6 點、11.4 第 4 點；ADR-0019 第 1 ～ 2 點；`src/MailDesk.Core/Ai/AiModelClient.cs`（你實作的介面與事件的語意，特別是「沒有收到結束訊號就不補上結束事件」）。現有程式：測試用的本機伺服器的寫法（`tests/MailDesk.ProtocolTesting`）、`HttpClient` 在專案中的既有用法（遠端圖片與一鍵退訂的處理常式）。

## 範圍

1. **配接器**（Infrastructure `Ai/Providers/OpenAiCompatible`，實作 `IAiProviderAdapter`，`Kind` 是 `OpenAiCompatible`）。不使用 OpenAI 或其他 AI 的 SDK：以 `HttpClient`（`SocketsHttpHandler`，`AllowAutoRedirect = false`、連線池的生命週期有上限）與 `System.Text.Json` 實作最小契約。
2. **請求**（`POST {基底}/chat/completions`）：`model`、`messages`（固定指令是第一則 `system`；助手的工具呼叫以 `tool_calls`；工具結果以 `role: "tool"` 與 `tool_call_id`；其他配接器的 `AiOpaqueContent` 忽略）、`stream`（依能力）、輸出上限（依 `TokenLimitField`）、`response_format`（只在宣告結構化輸出時：`json_schema`、`strict: true`）、`tools`（只在宣告工具呼叫且請求有工具時）、`stream_options.include_usage`（只在串流且宣告回報用量時）。**不送任何其他參數**（取樣參數、`tool_choice`、`effort` 都不送）。有金鑰時送 `Authorization: Bearer`。基底網址是 `http` 而主機不是回送位址時拒絕送出（防禦性的再次檢查）。
3. **SSE 解析**（獨立、可以單獨測試的類別）：以位元組讀取並以 UTF-8 解碼，**多位元組字元跨區塊時不損壞**；`\n`、`\r\n`、`\r` 三種換行；同一個事件的多行 `data:`；註解行（`:` 開頭）與其他欄位忽略；空的增量不產生事件；`data: [DONE]` 結束。
4. **回應的對應**：
   - 文字增量 → `AiTextDelta`；工具呼叫的增量依 `index` 累積，收齊後（遇到結束原因時）產生 `AiToolCallRequested`；`usage` → `AiUsageReported`（欄位不存在時是 `null`）。
   - `finish_reason`：`stop` → `EndTurn`、`length` → `MaxTokens`、`tool_calls` 與 `function_call` → `ToolUse`、`content_filter` → `ContentFilter`、其他 → `Other`。收到結束原因且串流正常結束（`[DONE]` 或連線在結束原因之後關閉）時產生 `AiResponseCompleted`（助手訊息含全部文字與工具呼叫，`ResponseModel` 取回應的 `model`）；**收到 `[DONE]` 卻從未收到結束原因時以 `Other` 結束；連線在結束原因之前中斷時不產生 `AiResponseCompleted`**，而是以 `Network` 擲出（之前的事件已產生）。
   - 串流中的錯誤物件（`data: {"error": {...}}`）以對應的種類擲出。
   - 沒有宣告串流時送一般請求，解析完整的 JSON 後依序產生同樣的事件。
5. **錯誤的對應**（`AiModelException`）：3xx → `Redirected`（附目標的來源，不跟隨）；400（`context_length_exceeded` 等代碼 → `ContextTooLong`，其他 → `InvalidRequest`）；401 → `Authentication`；403 → `PermissionDenied`；404 → `ModelNotFound`；413 → `ContextTooLong`；429 → `RateLimited`（`retry-after` 秒數或 HTTP 日期）；500、502、504 → `ServerError`；503、529 → `Overloaded`（含 `retry-after`）；連線與 TLS 錯誤 → `Network`；JSON 或 SSE 無法解析 → `InvalidResponse`。帶伺服器的錯誤類型代碼，**訊息不含回應的內容**。
6. **模型清單**：`GET {基底}/models` → `data[].id`；404、405、501 → `NotSupported`；其他失敗擲出。
7. **可重用的測試用假端點**：在 `tests/MailDesk.ProtocolTesting` 新增 `Ai/` 資料夾，提供可以編寫行為的 OpenAI 相容假伺服器（綁 `127.0.0.1` 的隨機連接埠）：指定每個區塊的位元組與延遲、在任意位元組切斷、回傳錯誤碼與標頭、轉址、記錄收到的請求本文。之後的情境與紅隊測試會沿用它，請寫好文件註解。

## 不要做

- 閘道、佇列、重試（閘道負責，P10-02）、設定與範本（P10-02）、Anthropic（P10-03）、任何介面。

## 允許修改的共用檔案

- `tests/MailDesk.ProtocolTesting` 新增 `Ai/` 資料夾；相依注入在你的範圍內提供 `AddOpenAiCompatibleAdapter()`（或相近的名稱）。

## 驗收

- A01：模型清單不支援時傳回 `NotSupported`，手動填寫的模型識別碼仍可正常呼叫。
- A02：沒有宣告結構化輸出、工具或用量時，請求本文中沒有對應的欄位（以假伺服器記錄的請求驗證）；回應沒有 `usage` 時用量是未知；錯誤回應帶可理解的種類與伺服器的錯誤類型。
- A03：中文與表情符號的 UTF-8 位元組在每一個可能的位置被切開時文字都正確（逐位元組切割的測試）；三種換行；多行資料；空增量；取消時以 `OperationCanceledException` 結束且不產生結束事件；結束原因之前斷線不產生結束事件；`[DONE]` 之前已有結束原因時正常結束。
- A07：3xx 不跟隨並以 `Redirected` 失敗，假伺服器的轉址目標沒有收到任何請求（以第二個假伺服器驗證）。
- 工具呼叫的增量累積（多個工具、參數分散在多個區塊）；一般請求（非串流）的路徑。
- `pwsh scripts/check.ps1 -Check Build,Format`、架構測試、Infrastructure 中你新增的測試通過。
