# OpenCC 的建置工具

MailDesk 的台灣繁體顯示使用官方 OpenCC，由釘選的原始碼自行建置。這個目錄的指令稿產生 [`third_party/opencc/`](../../third_party/opencc/) 的全部內容與黃金樣本；產物隨原始碼提交，日常建置、持續整合與使用者的電腦都不建置引擎。

| 產物 | 內容 |
|------|------|
| `opencc.dll` | x64、Release，靜態連結 C/C++ 執行階段（`/MT`），只相依 `KERNEL32.dll` |
| `STPhrasesMerged.ocd2`、`STFlat.ocd2`、`TWFlat.ocd2`、`TWPFlat.ocd2`、`CJK_Compatibility_Ideographs.ocd2` | 攤平後的字典 |
| `s2tw.json`、`s2twp.json` | 使用攤平字典的設定檔 |
| `LICENSE`、`licenses/` | OpenCC 的授權，以及編進 DLL 的 marisa-trie、darts-clone、RapidJSON 的授權 |
| `manifest.json` | 清單：版本、commit、建置參數、工具鏈、每個檔案的大小與 SHA-256、引擎版本、字典版本 |

建置用的命令列工具（`opencc.exe`、`opencc_dict.exe`）、下載的原始碼與中間檔都不進入 `third_party/opencc/`。

## 前置需求

- Windows x64、PowerShell 7、git，以及可以連到 GitHub 的網路。
- Visual Studio 2022（17.14 驗證過）與「使用 C++ 的桌面開發」工作負載（VC x64 工具）。CMake 使用 Visual Studio 內附的版本（`Common7\IDE\CommonExtensions\Microsoft\CMake`），不需要另外安裝或加入 PATH；指令稿以 `vswhere` 找到它。
- Node.js（v24 驗證過）。OpenCC 官方的字典建置需要 Python，這裡以 `gen-dicts.mjs` 重寫了需要的兩個產生器，不需要 Python。

## 步驟

下載物一律視為不可信資料：`-WorkRoot` 與 `-WorkDir` 都要是存放庫以外的暫存目錄，指令稿會在其中為每份下載物建立自己的空目錄，路徑以引數傳入，不在下載的目錄中執行本存放庫的指令稿。

```powershell
$root = "$env:TEMP\maildesk-opencc"

# 1. 取得原始碼（核對 commit）與官方可攜包（核對 SHA-256 與 Authenticode 簽章）
pwsh tools/opencc/fetch-sources.ps1 -WorkRoot $root

# 2. 只有語料或 OpenCC 版本改變時才需要：重新產生語料與黃金樣本
pwsh tools/opencc/make-golden.ps1 -SourceDir $root\src\opencc -PortableDir $root\x-portable

# 3. 建置並寫到 third_party/opencc（先清空）
pwsh tools/opencc/build-opencc.ps1 -SourceDir $root\src\opencc -PortableDir $root\x-portable -WorkDir $root\build

# 4. 驗證
dotnet test --project tests/MailDesk.Infrastructure.Tests --filter-namespace "*Conversion*"
```

乾淨建置約 2 分鐘。`build-opencc.ps1` 依序檢查下列項目，任何一項不符就失敗、不寫出產物：

1. 原始碼的 HEAD 是 [`opencc-pin.json`](opencc-pin.json) 的 commit，工作樹沒有變更。
2. 產物中不含原始碼目錄與工作目錄的路徑。
3. 自建的每個 `.ocd2`（含兩份由 Node 產生的衍生字典）與官方可攜包的同名檔案逐位元組相同；官方設定檔與可攜包的設定檔內容相同（可攜包是 CRLF 行尾）。
4. `gen-dicts.mjs check-flat`：把 `short_circuit` 群組攤平成單一字典不會改變結果（0 個例外）。
5. 以建置出的命令列工具轉換黃金樣本的語料：官方設定與攤平設定的輸出逐位元組相同，而且等於黃金樣本。
6. DLL 只相依 `KERNEL32.dll`。

## 建置參數與可重現性

- `/MT`：DLL 不相依 `MSVCP140.dll` 與 `VCRUNTIME140*.dll`，不必隨附或要求安裝 VC++ 可轉散發套件。
- `/Brepro`（編譯與連結）：同一工具鏈的重複建置產生相同的位元組。
- `/d1trimfile:<原始碼目錄>\`：marisa 與 darts-clone 的錯誤訊息以 `__FILE__` 記錄原始碼位置，這個選項把它們改成相對路徑，產物因此不含建置機器的目錄（例如使用者名稱），換目錄建置的雜湊也相同。
- `/utf-8`：原始碼的註解含 UTF-8 中文，在 cp950 的系統上不加會出現 C4819，雙位元組字碼頁甚至可能吞掉註解結尾的換行而改變程式。
- `CMAKE_INSTALL_PREFIX=C:/Program Files/MailDesk/opencc`：會編進 DLL 成為 OpenCC 找不到字典時的最後一個後備位置，選一個只有系統管理員可寫入的路徑。MailDesk 在建立轉換器前核對每個字典都存在，正常情況下不會走到後備位置。
- 只建 `libopencc`、`opencc`、`opencc_dict` 三個目標；`cmake/no-python-provider.cmake` 攔截 OpenCC 對 Python 的搜尋，不建官方的 `Dictionaries` 目標。

不同版本的 MSVC 或 Windows SDK 會產生不同的 DLL；清單的 `toolchain` 記錄了建置時的版本，要重現相同的雜湊需要相同的工具鏈。

## 字典的攤平

OpenCC 對「字典群組」會在記憶體中另建匹配表，對單一字典則走快速路徑。官方的 `s2tw`、`s2twp` 各有一個 `union` 群組（`STPhrases` 加衍生詞組）與兩個 `short_circuit` 群組，建立後的私有記憶體約 87 MB；攤平成單一字典後約 12 MB，建立的時間也較短，代價是單執行緒的吞吐量約減半。

| 攤平的字典 | 來源（依序合併，同一個鍵以先出現者為準） | 用途 |
|------------|------------------------------------------|------|
| `STPhrasesMerged` | `STPhrases`、`STPhrases_GeneratedFromRegionalPhrases` | 分詞 |
| `STFlat` | `STPhrases`、`STPhrases_GeneratedFromRegionalPhrases`、`STCharacters` | 第一段轉換 |
| `TWFlat` | `TWVariantsPhrases`、`TWVariants` | `s2tw` 的第二段 |
| `TWPFlat` | `TWPhrases`、`TWVariantsPhrases`、`TWVariants` | `s2twp` 的第二段 |

等價的理由：`union` 取各字典中最長的匹配、等長時取第一份，與「先出現者為準」的合併相同；`short_circuit` 取第一份有匹配的字典，攤平後取所有字典中最長的匹配，兩者只在後面字典的鍵以前面字典的鍵為真前綴（或同鍵）時可能不同，`check-flat` 檢查的就是這件事。

## 清單

`manifest.json` 的主要欄位：

| 欄位 | 意思 |
|------|------|
| `opencc` | 版本、標籤、commit 與來源 |
| `engineVersion` | 引擎版本：OpenCC 版本加上 `build` 物件（壓縮的 JSON）的 SHA-256 前 12 位 |
| `dictionaryVersion` | 字典版本：OpenCC 版本加上「每個字典與設定檔一行 `路徑<Tab>SHA-256<LF>`，依路徑的序數排序」的 SHA-256 前 16 位 |
| `library`、`configs` | DLL 與兩個設定檔的檔名 |
| `build`、`toolchain` | 建置參數（原始碼路徑以 `<source>` 表示）與工具鏈的版本 |
| `libraryDependents`、`libraryExports` | DLL 相依的 DLL 與匯出的 C API（`dumpbin`） |
| `files` | 每個隨附檔案的路徑、角色（`library`、`config`、`dictionary`、`license`）、大小與 SHA-256，依路徑的序數排序 |

應用程式在建立轉換器前核對 `license` 以外每個檔案的大小與雜湊。引擎與字典的版本是衍生內容快取與搜尋變體的版本的一部分，升級後舊的快取與變體自然失效。

## 黃金樣本

`tests/MailDesk.Infrastructure.Tests/Conversion/Golden/` 中的 `corpus.txt`（每行一句，2,572 句）是語料，`expected-s2tw.txt`、`expected-s2twp.txt` 是官方 Windows 可攜包的命令列工具以官方 `s2tw.json`、`s2twp.json` 轉換語料的輸出（去掉 CR）。封裝後的轉換必須逐句與它們相同。黃金樣本代表「與官方一致」，不代表每一句都是正確的台灣用語。

語料由 [`make-corpus.mjs`](make-corpus.mjs) 以固定的亂數種子產生，可以重現；每行的類別與來源在 `corpus-meta.tsv`。來源：

- `self`：自行撰寫的句子，以及以固定種子組合的句子（日常用語、科技詞、地名與人名、一簡對多繁、標點與全形符號、中英混排、網址與電子郵件、數字與日期、長段落）。人名只用歷史人物、公眾已知的外國人名譯名與虛構姓名；網址與信箱只用 `example.com`、`example.org`、`example.net` 等保留網域與文件用的 IP 位址。不含任何真實郵件或個人資料。
- `opencc-testcases`：OpenCC 原始碼 `test/testcases/testcases.json` 中有簡轉繁期望值的輸入（Apache-2.0）。
- `us-constitution`：OpenCC 原始碼 `test/golden/input/us_constitution_zhs.txt`（美國憲法的簡體中文譯文，譯者為美國國務院，屬公有領域，隨 OpenCC 以 Apache-2.0 散布）。

## 升級 OpenCC

1. 修改 [`opencc-pin.json`](opencc-pin.json)：版本、標籤、commit，以及新版官方可攜包的網址與 SHA-256（自行下載後計算，並確認 `bin\opencc.exe` 的 Authenticode 簽章有效）。
2. 執行 `fetch-sources.ps1`。若 OpenCC 隨附的 marisa-trie、darts-clone 或 RapidJSON 的目錄名稱（版本）改變，更新 `build-opencc.ps1` 中授權檔的路徑；RapidJSON 的著作權聲明改變時更新 [`licenses/rapidjson.txt`](licenses/rapidjson.txt)。若 `s2tw.json`、`s2twp.json` 的結構改變（新增或移除字典、群組），依新的結構調整 `build-opencc.ps1` 的攤平與 `check-flat` 的群組。
3. 執行 `make-golden.ps1` 重新產生黃金樣本，並以 `git diff` 審視新舊版本在語料上的輸出差異（字典修正、新增的詞彙），必要時記錄需要以保護詞處理的變化。
4. 執行 `build-opencc.ps1`。全部檢查都必須通過：`check-flat` 有例外時攤平不再等價，不可以略過，應改為保留該群組或回報上游。
5. 執行轉換的測試（黃金樣本 100% 一致、清單與檔案一致、可靠性）。
6. 更新 [`THIRD_PARTY_NOTICES.md`](../../THIRD_PARTY_NOTICES.md) 的版本、commit、DLL 雜湊、建置參數與內含元件的版本。
7. 提交 `tools/opencc/`、`third_party/opencc/` 與黃金樣本。引擎或字典版本改變後，衍生內容快取與搜尋變體會依新版本重建。

## 檔案

| 檔案 | 內容 |
|------|------|
| [`opencc-pin.json`](opencc-pin.json) | 釘選的版本、標籤、commit 與官方可攜包的雜湊 |
| [`fetch-sources.ps1`](fetch-sources.ps1) | 下載並核對原始碼與官方可攜包 |
| [`build-opencc.ps1`](build-opencc.ps1) | 建置、比對、攤平、等價檢查、寫出 `third_party/opencc/` 與清單 |
| [`make-golden.ps1`](make-golden.ps1) | 重新產生語料與黃金樣本 |
| [`make-corpus.mjs`](make-corpus.mjs) | 語料產生器 |
| [`gen-dicts.mjs`](gen-dicts.mjs) | 衍生字典的產生器（Node 版）、字典合併與攤平的等價檢查 |
| [`cmake/no-python-provider.cmake`](cmake/no-python-provider.cmake) | 攔截 OpenCC 建置中的 Python 搜尋 |
| [`licenses/rapidjson.txt`](licenses/rapidjson.txt) | RapidJSON 的授權（OpenCC 隨附的 RapidJSON 沒有授權檔） |
