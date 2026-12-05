# P08-07 轉換引擎封裝（OpenCC）

- **Effort**：high　**依賴**：P08-01（ADR-0017 已定案採官方 OpenCC 1.4.2）
- **先讀**：`briefs/phase-08/common.md`；規格 12.1、12.2、12.5、12.10、12.11；ADR-0017 第 8、9 點；前置調查 `research/opencc-evaluation.md`（第 1、5、6、7 節）與 `research/opencc/` 的 `build-opencc-native.ps1`、`gen-dicts.mjs`、`experiment-merged-dict.ps1`、`fetch-sources.ps1`、`robustness.ps1`、`corpus/`。

## 範圍

1. **建置工具（`tools/opencc/`）**：把前置調查的指令稿整理成可以重跑的正式工具：
   - 取得釘選的原始碼（標籤 `ver.1.4.2`、commit `025f371dc76b598d77384fbdab90c937471844d8`，下載後核對 commit），以 Visual Studio 內附的 CMake 與 MSVC 建置 x64 的 `opencc.dll`（`/MT`、`/Brepro`，只相依 `KERNEL32.dll`）與建置用的 `opencc_dict.exe`。
   - 以攤平工具把 `s2tw`、`s2twp` 的字典群組攤平成單一字典（輸出與官方設定逐位元組相同；攤平前執行等價檢查 `check-flat`，有任何例外就失敗）。
   - 產生清單 `manifest.json`：OpenCC 版本、標籤、commit、建置參數、工具鏈版本、每個隨附檔案的 SHA-256 與大小、引擎版本（版本加建置參數的雜湊）與字典版本（全部字典與設定檔雜湊的組合）。
   - 輸出到 `third_party/opencc/`（只放隨附的檔案：DLL、攤平後的字典與兩個設定檔、`manifest.json`、OpenCC 的 `LICENSE`，以及靜態連結進 DLL 的元件的授權檔）。不放命令列工具、下載的原始碼與中間產物。
   - 說明檔 `tools/opencc/README.md`：前置需求、步驟、升級 OpenCC 時要做的事（重建、等價檢查、黃金樣本、更新清單與第三方聲明）。
2. **黃金樣本**：語料使用前置調查的 `corpus/corpus.txt`（自撰、可重現，附產生它的指令稿與來源說明）。期望輸出以**官方命令列工具**（官方發行頁的 `OpenCC-1.4.2-windows-x64-portable.zip`，核對 SHA-256 與 Authenticode 簽章）的 `s2tw.json`、`s2twp.json` 產生，連同語料一起放進測試專案（例如 `tests/MailDesk.Infrastructure.Tests/Conversion/Golden/`），並在 `tools/opencc/` 提供重新產生它們的指令稿。
3. **Core 的抽象（`src/MailDesk.Core/Conversion/`）**：
   - `ChineseConversionMode`：`Off`、`TaiwanCharacters`（`s2tw`）、`TaiwanPhrases`（`s2twp`）。
   - 轉換服務的介面（例如 `IChineseConverter`）：狀態（未載入、可用、無法使用與原因的類型）、引擎版本與字典版本、以模式轉換一段文字（無法使用時傳回原文並標示沒有轉換）、重試。載入是延遲的：第一次以非 `Off` 的模式轉換時才載入；只以 `Off` 使用時從不載入 DLL。
   - 文字層的保護（12.5 第 1 ～ 4 點中與 HTML 無關的部分）：網址、電子郵件位址、檔案路徑；含日文假名的段落；保護詞清單（以原文比對、最長優先）；切成保護段與可轉換段、只轉換可轉換段後依序接回。提供給清單的主旨與摘要、純文字閱讀與搜尋的正規化使用（P08-08、P08-09）。HTML 的元素與屬性規則（`code`、`pre`、`translate`、`lang`、屬性）不在本任務（P08-08）。
4. **Infrastructure 的實作（`src/MailDesk.Infrastructure/Conversion/`）**：
   - 以 `LibraryImport` 呼叫 `opencc_open_w`、`opencc_convert_utf8`、`opencc_convert_utf8_free`、`opencc_close`、`opencc_error`；`SafeHandle` 管理轉換器（無效值是 `(opencc_t)-1`）。
   - 從應用程式目錄下的 `opencc` 子目錄載入（明確的完整路徑，`NativeLibrary` 的載入不搜尋其他位置）；建立轉換器前依 `manifest.json` 核對每個檔案的存在與雜湊，不符時不呼叫 OpenCC，狀態為無法使用。
   - 在單一背景執行緒建立轉換器（`opencc_error` 不具執行緒安全，只在建立失敗時於鎖內讀取，訊息不寫入日誌）；建立後允許多執行緒同時轉換。
   - 輸入去掉 NUL；以段落為單位、每次不超過 64 KB 的 UTF-8 傳入，超過時在段落或字元邊界切開；回傳的記憶體以 `opencc_convert_utf8_free` 釋放（不交給字串封送處理自動釋放）。
   - 任何失敗傳回原文；日誌只記錄原因的類型、引擎與字典版本。
   - 提供 `AddChineseConversion()` 註冊方法。

## 允許修改的共用檔案

- `src/MailDesk.Infrastructure/MailDesk.Infrastructure.csproj`：`AllowUnsafeBlocks`（`LibraryImport` 需要）與把 `third_party/opencc/` 的隨附檔案複製到輸出目錄的 `opencc` 子目錄（確認桌面程式與測試專案的輸出都會有）。
- `THIRD_PARTY_NOTICES.md`：加入 OpenCC 與靜態連結的元件（依實際連結的內容：例如 marisa-trie、rapidjson、darts-clone 等，以建置時的原始碼為準）。
- `.gitattributes`：若需要把 `third_party/opencc/` 的檔案標為二進位。

## 驗收

- 黃金樣本：封裝後的 `s2tw`、`s2twp` 對語料逐句與官方命令列工具的輸出 100% 一致。
- 清單：`third_party/opencc/` 的檔案與 `manifest.json` 的雜湊一致（測試）；建置工具重跑後產物的雜湊相同（在回報中附兩次建置的雜湊）。
- 可靠性（O04）：安裝路徑含中文與空白時可以載入；缺少字典、字典被竄改（雜湊不符）、缺少設定檔、缺少 DLL 時狀態為無法使用、傳回原文、不呼叫 OpenCC、不當機；`Off` 模式從不載入 DLL（測試可以觀察到）；建立失敗後不自動重試、重試可以恢復。
- 邊界：空字串、內嵌 NUL、超過 64 KB 的輸入、擴充 B 區漢字、組合字元與表情符號；8 個執行緒同時轉換結果一致。
- 保護：網址、位址、路徑、日文假名、保護詞（最長優先、跨保護段的詞彙不轉換）的表格化測試。
- 日誌不含 OpenCC 的錯誤訊息原文與輸入文字。
- `pwsh scripts/check.ps1 -Check Build,Format`、架構測試、你新增的測試通過。

## 回報時另外列出

- 隨附檔案的總大小、轉換器建立的時間與記憶體（大略即可）、單執行緒與多執行緒的吞吐量。
- 第三方聲明加入的元件與授權。
