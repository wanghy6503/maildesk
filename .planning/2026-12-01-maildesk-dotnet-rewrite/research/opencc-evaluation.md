# P08-01 前置調查：OpenCC 轉換引擎的選擇

- 日期：2026-12-06
- 範圍：比較「官方 OpenCC（自行由釘選的原始碼建置，以 C API 呼叫）」與「NuGet 上的受管理實作 OpenCCNET 1.1.0」，看它們在 `s2tw`（台灣字形）與 `s2twp`（台灣字形與常用詞彙）上與官方命令列工具的一致程度，並比較封裝成本與維護性。
- 指令稿、語料與比較摘要：[`opencc/`](opencc/)。建置產物、下載的原始碼與套件、完整的轉換輸出都留在暫存目錄，沒有放進存放庫。

## 1. 結論與建議

**建議採用官方 OpenCC 1.4.2（標籤 `ver.1.4.2`，commit `025f371dc76b598d77384fbdab90c937471844d8`），由釘選的原始碼自行建置 x64 DLL，透過 C API（`opencc_open_w`、`opencc_convert_utf8`）呼叫。不採用 OpenCCNET。**

| 判斷依據 | 官方 OpenCC（C API） | OpenCCNET 1.1.0（預設 Jieba 分詞） | OpenCCNET 1.1.0（最大匹配模式） |
|---|---|---|---|
| 與官方命令列工具逐句一致率：`s2tw` | **100.00%**（2,572／2,572） | 93.35%（2,401） | 97.86%（2,517） |
| 與官方命令列工具逐句一致率：`s2twp` | **100.00%**（2,572／2,572） | 83.86%（2,157） | 91.76%（2,360） |
| 字典版本 | 1.4.2（2026-08-22） | OpenCC commit `eb495cd`（2025-08-23）的快照，缺 1.3.0 之後的字典與設定結構 | 同左 |
| 暖機後逐行轉換（字元／秒，中位數） | 約 3.4 百萬 | 約 0.50 百萬 | 約 0.64～0.76 百萬 |
| 建立轉換器 | 約 95 ms | 約 430～520 ms | 約 40 ms |
| 建立後增加的私有記憶體 | 約 87 MB（官方設定檔）；字典攤平後約 12 MB（見 6.3） | 約 72 MB | 約 18 MB |
| 隨附檔案大小 | 約 2 MB（DLL＋字典） | 約 20 MB（其中 Jieba 資源 17.2 MB） | 同左 |
| 字典損毀時 | 一律在建立時回報錯誤，沒有當機 | 文字字典損毀或為空時**照常載入**，輸出默默走樣 | 同左 |
| 相依套件的已知弱點 | 無（靜態連結後只相依 `KERNEL32.dll`） | Newtonsoft.Json 12.0.3（High）、System.Drawing.Common 4.7.0（Critical） | 同左 |
| 上游維護 | 2026 年 6 個發行版；1.4.2 之後仍有 43 個 commit | 單人維護；最後發行 2025-11-15；2026-04 的修補弱點 PR 至今無回應 | 同左 |

理由：

1. **一致性是 P08-01 的驗收條件，官方方案在兩個設定都是 100%**；OpenCCNET 即使改用最大匹配模式，`s2twp` 仍有 8.2% 的句子不同，而且差異的來源（舊字典與跨分詞段的匹配演算法）無法靠設定消除——把 OpenCCNET 的字典交給官方引擎跑，`s2twp` 仍有 93 句與 OpenCCNET 不同（見 4.3）。
2. OpenCCNET 的預設模式（Jieba）讓一致率再降 4.5～7.9 個百分點，並帶進 17 MB 的分詞資源與兩個有已知弱點的間接相依；專案要求建置零警告，必須額外釘選間接相依才能使用。
3. 原生方案的封裝成本可控：一支可重跑的 PowerShell 指令稿約 1.5 分鐘建置完成，產物在同一路徑下可逐位元組重現；自建的字典與官方發行包的 `.ocd2` 逐位元組相同。
4. 原生方案的風險集中在呼叫端，都有明確的對策（見 7.2）：只用 `opencc_open_w`、建立前以雜湊核對字典（避免字典缺檔時落到目前目錄等後備路徑）、輸入先去掉 NUL、不把 `opencc_error()` 的訊息原樣寫進日誌。

**同時建議 ADR 一併決定：**

- 建置採靜態連結 C/C++ 執行階段（`/MT`）與 `/Brepro`：DLL 只相依 `KERNEL32.dll`，不必隨附 VC++ 可轉散發套件；同一路徑重複建置的雜湊相同（已驗證兩次建置皆為 `00db15c9…eb69`）。
- 考慮採用「建置期把字典群組攤平成單一字典」的設定（6.3）：輸出與官方設定逐位元組相同、私有記憶體從約 87 MB 降到約 12 MB、建立時間從約 100～230 ms 降到約 50～80 ms，代價是單執行緒吞吐量約減半（仍高於 OpenCCNET）。每次升級字典都要通過 `gen-dicts.mjs check-flat` 與黃金樣本 100% 兩道關卡。
- 不論採用哪個引擎，網址、信箱與路徑裡的漢字都會被轉換（例如 `https://zh.example.org/wiki/软件` → `…/wiki/軟體`），MailDesk 自己的保護規則（O02）仍然必要。

## 2. 方法

1. **官方命令列工具（黃金樣本）**：使用官方 GitHub 發行頁的 `OpenCC-1.4.2-windows-x64-portable.zip`（SHA-256 `dab0142f…05f1`，執行檔有 SignPath Foundation 的 Authenticode 簽章，驗證有效），以其 `share/opencc/s2tw.json`、`s2twp.json` 轉換語料。
2. **官方 C API（候選一）**：自行由 `ver.1.4.2` 的原始碼建置 `opencc.dll` 與字典（第 5 節），以一個 .NET 11 主控台量測工具透過函式指標呼叫 `opencc_open_w`／`opencc_convert_utf8`，**逐行**轉換。
3. **OpenCCNET（候選二）**：同一個量測工具參考 NuGet 套件 `OpenCCNET` 1.1.0，呼叫 `ZhConverter.HansToTW(text, false)`（相當於 `s2tw`）與 `HansToTW(text, true)`（相當於 `s2twp`）。預設的 Jieba 分詞與最大匹配模式（`SegmentMode.MaxMatch`）都量。
4. **原因分類**：另以官方引擎載入 OpenCCNET 內附的字典與 OpenCC 1.1 時代的轉換鏈（`opencc-netdict`），逐句比對四份輸出，把差異分成「字典版本」「演算法」「分詞（Jieba）」三類（4.3）。
5. **其他量測**：每個引擎與設定各在獨立程序中執行 5 次取中位數；執行緒安全、邊界輸入、路徑與損毀情境另外量測。

比較時忽略行尾的 CR；一致的定義是整句逐字相同。

## 3. 環境

| 項目 | 值 |
|---|---|
| OS／硬體 | Windows 11 Pro 10.0.26300；i7-11800H（16 個邏輯處理器）、64 GB |
| 工具鏈 | Visual Studio Enterprise 2022 17.14（MSVC 19.44.35229、VC 工具 14.44.35207）、VS 內附 CMake 3.31.6-msvc6、Windows SDK 10.0.26100 |
| 執行環境 | .NET SDK 11.0.100（量測工具 `net11.0`、x64）、Node v24.22.1、PowerShell 7.6 |
| 注意 | 量測時這台桌面電腦同時有其他工作（量測中途觀察到 CPU 使用率約 63%），絕對數字有明顯起伏；各方案在同一次執行中交錯執行，**請以相對比例解讀**。 |

## 4. 黃金樣本比較

### 4.1 語料

[`opencc/corpus/corpus.txt`](opencc/corpus/corpus.txt)（每行一句，共 **2,572 句、68,329 字**），由 [`opencc/make-corpus.mjs`](opencc/make-corpus.mjs) 以固定亂數種子產生，可重現；每行的類別與來源在 [`opencc/corpus/corpus-meta.tsv`](opencc/corpus/corpus-meta.tsv)。不含任何真實郵件或個人資料：人名只用歷史人物、公眾已知的外國人名譯名與虛構姓名，網址與信箱只用 `example.com`、`example.org`、`example.net`、`.example` 等保留網域與文件用的 IP 位址。

| 類別 | 句數 | 內容 |
|---|---:|---|
| 日常用語 `daily` | 310 | 自撰句子與組合句 |
| 科技詞 `tech` | 379 | 軟體、記憶體、滑鼠、印表機、資訊、網路、程式、預設、伺服器、資料庫等 |
| 地名與人名 `names` | 270 | 兩岸與世界地名、國名譯名（意大利、新西兰、老挝…）、歷史人物、外國人名譯名、含擴充 B 區字的人名（赵孟𫖯、周𫖮） |
| 一簡對多繁 `ambiguous` | 601 | 发、后、里、干、面、只、台、云、系、复各 16～25 個詞，另有范、征、松、冲、斗、历、钟、余、制、尽、准、卷、板、志、获、签、汇、采等 |
| 標點與全形符號 `punct` | 126 | 全形與半形標點、引號巢狀、全形英數、特殊符號、表情符號 |
| 中英混排 `mixed` | 212 | 產品名、協定、程式語言與簡體中文混排 |
| 網址與電子郵件 `url-email` | 125 | 含漢字路徑的網址、國際化網域、信箱、Windows 與 Unix 路徑、IPv6 |
| 數字與日期 `numbers-dates` | 166 | 阿拉伯與中文數字、日期時間、金額、百分比、版本號 |
| 長段落 `long` | 85 | 25 段自撰長段落＋60 段由前述句子拼成的段落 |
| OpenCC 測試案例 `opencc-testcases` | 142 | OpenCC `test/testcases/testcases.json` 中有 `s2*` 預期值的輸入（Apache-2.0） |
| 美國憲法 `us-constitution` | 156 | OpenCC `test/golden/input/us_constitution_zhs.txt`；譯者為美國國務院，美國聯邦政府著作屬公有領域，檔案隨 OpenCC 以 Apache-2.0 散布 |

### 4.2 逐句一致率

整體（[`opencc/results/summary.json`](opencc/results/summary.json)）：

| 輸出 | `s2tw` | `s2twp` |
|---|---:|---:|
| 自建的命令列工具（與黃金樣本同版本字典） | 100.00% | 100.00% |
| **官方 C API（自建 DLL）** | **100.00%** | **100.00%** |
| OpenCCNET，Jieba（預設） | 93.35% | 83.86% |
| OpenCCNET，最大匹配 | 97.86% | 91.76% |
| 官方引擎＋OpenCCNET 的字典（分析用） | 97.86% | 93.16% |

各類別（%）：

| 類別 | C API s2tw／s2twp | Jieba s2tw | Jieba s2twp | 最大匹配 s2tw | 最大匹配 s2twp |
|---|---:|---:|---:|---:|---:|
| 日常用語 | 100／100 | 91.61 | 91.61 | 100 | 100 |
| 科技詞 | 100／100 | 97.36 | 67.55 | 100 | 88.92 |
| 地名與人名 | 100／100 | 97.41 | 94.07 | 100 | 96.67 |
| 一簡對多繁 | 100／100 | 96.84 | 96.34 | 99.83 | 99.17 |
| 標點與全形符號 | 100／100 | 98.41 | 95.24 | 100 | 98.41 |
| 中英混排 | 100／100 | 97.64 | 83.02 | 100 | 90.09 |
| 網址與電子郵件 | 100／100 | 96.80 | 90.40 | 100 | 97.60 |
| 數字與日期 | 100／100 | 98.80 | 95.18 | 100 | 98.19 |
| 長段落 | 100／100 | 69.41 | 40.00 | 98.82 | 70.59 |
| OpenCC 測試案例 | 100／100 | 57.04 | 35.21 | 62.68 | 40.85 |
| 美國憲法 | 100／100 | 94.23 | 85.26 | 100 | 88.46 |

組合句的用詞較常見，所以日常、科技等類別的一致率偏高；OpenCC 測試案例專挑難例，最能看出字典版本的差距。長段落一句很長，只要一處不同就算不一致。

### 4.3 不一致的原因分類

判斷規則（[`opencc/classify.mjs`](opencc/classify.mjs)，逐句）：

- **字典版本**：最大匹配與黃金樣本不同，但「官方引擎＋OpenCCNET 字典」與最大匹配相同——同一份字典下兩個引擎結果相同，差異來自字典內容與設定結構（缺 `TWVariantsPhrases`、`STPhrases_GeneratedFromRegionalPhrases`、CJK 相容字正規化）。
- **演算法**：最大匹配與黃金樣本不同，但「官方引擎＋OpenCCNET 字典」等於黃金樣本。OpenCC 先以 STPhrases 分詞一次，之後每一段轉換都不跨越分詞邊界；OpenCCNET 的最大匹配對整段文字逐段貪婪匹配，會跨越邊界。
- **分詞（Jieba）**：Jieba 模式與最大匹配模式結果不同。Jieba 模式只在「整個 Jieba 詞」剛好是字典鍵時才用詞組，否則逐字轉換。

| 輸出 | 字典版本 | 演算法 | 字典＋演算法 | 分詞（Jieba） | 分詞＋字典 | 分詞＋演算法 | 分詞＋字典＋演算法 | 合計 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| 最大匹配 `s2tw` | 55 | 0 | 0 | — | — | — | — | 55 |
| 最大匹配 `s2twp` | 144 | 61 | 7 | — | — | — | — | 212 |
| Jieba `s2tw` | 40 | 0 | 0 | 118 | 13 | 0 | 0 | 171 |
| Jieba `s2twp` | 88 | 36 | 1 | 225 | 42 | 17 | 6 | 415 |

`s2tw` 只差在字典（最大匹配與「官方引擎＋OpenCCNET 字典」逐句完全相同，0 句不同）；`s2twp` 兩者有 93 句不同，也就是說即使換成同一份字典，OpenCCNET 的演算法仍會造成差異；地區詞彙這一段最容易跨越分詞邊界。逐句明細：[`opencc/results/causes.*.tsv`](opencc/results/)。

### 4.4 不一致的例子（24 例）

「品質」一欄是對台灣用語的判斷，僅供參考——**黃金樣本不等於正確答案**，官方輸出也有怪處，見例 15～19、22。

| # | 設定 | 行 | 輸入（簡體） | 官方（黃金樣本） | OpenCCNET | 原因 | 品質 |
|---|---|---:|---|---|---|---|---|
| 1 | 兩者 | 42 | 火车晚点了四十分钟 | 四十分**鐘** | 四十分**鍾**（Jieba） | 分詞（Jieba） | 官方正確 |
| 2 | 兩者 | 74 | 上周五阴天了 | 上**週**五 | 上**周**五（Jieba） | 分詞（Jieba） | 官方正確 |
| 3 | 兩者 | 90 | 现在松了一口气 | **鬆**了一口氣 | **松**了一口氣（Jieba） | 分詞（Jieba） | 官方正確 |
| 4 | s2twp | 1716 | 我用NuGet打开了这个默认设置 | 打開了這個**預設設定** | 開啟了這個**默認設置**（Jieba） | 分詞＋演算法 | 官方較好（「默認設置」未轉成台灣用語） |
| 5 | 兩者 | 2279 | 抑制胚胎发育 | 胚胎**發**育 | 胚胎**髮**育 | 字典版本 | 官方正確（OpenCCNET 錯成頭髮的髮） |
| 6 | 兩者 | 2204 | 从毛细到宽面一共有九种 | 寬**麵** | 寬**面** | 字典版本 | 官方正確 |
| 7 | s2tw | 1214 | 关于复盘的问题 | **復**盤 | **覆**盤 | 字典版本（1.4.2 新增「复盘→復盤」） | 依上游定案 |
| 8 | s2tw | 2306 | 这周复习 那周开会 若干周后 | 這**週** 那**週** 若干**週**後 | 這周 那周 若干周後 | 字典版本（1.4.2 #1428） | 官方正確 |
| 9 | s2tw | 2303 | 刚构式桥梁 鼻梁 顶梁柱 | 橋**梁** 鼻**梁** 頂**梁**柱 | 橋**樑** 鼻**樑** 頂**樑**柱 | 字典版本（1.4.2 梁／樑） | 皆可（教育部標準字為「梁」） |
| 10 | s2tw | 2301 | 自干五 扇风 呼扇 | 自**乾**五 **搧**風 呼**搧** | 自**幹**五 扇風 呼扇 | 字典版本 | 依上游定案 |
| 11 | s2tw | 2324 | 调制解调器 | 調**製**解調 | 調**制**解調 | 字典版本 | 官方正確 |
| 12 | s2twp | 346 | 服务器的内存条需要再加两根 | 記憶體**模組** | 記憶體**條**（最大匹配）／**內存條**（Jieba） | 字典版本（1.4.2 #1475） | 官方正確 |
| 13 | s2twp | 731 等 | 德彪西、肖邦、勋伯格、瓦格纳 | **德布西**、**蕭邦**、**荀白克**、**華格納** | 德彪西、肖邦、勳伯格、瓦格納 | 字典版本 | 官方正確（台灣譯名） |
| 14 | s2twp | 342 | 粘贴到文本编辑器里 | **文本**編輯器 | **文字**編輯器 | 字典版本（舊 TWPhrasesIT 有「文本→文字」，新版已移除） | 皆可 |
| 15 | s2twp | 369 | U盘坏了，打印出来的文件全是乱码 | 壞了，**打印**出來 | 壞了，**列印**出來 | 演算法 | **OpenCCNET 較好** |
| 16 | s2twp | 318 | 这台笔记本电脑的硬盘 | 這**檯筆記本電腦** | 這檯**筆記型電腦**（最大匹配）／這**臺筆記型電腦**（Jieba） | 演算法 | **OpenCCNET 較好** |
| 17 | s2twp | 319 | 请把文件保存到U盘里带给我 | **U盤**裡 | **隨身碟**裡 | 演算法 | **OpenCCNET 較好** |
| 18 | s2twp | 338 | 命令行窗口里输入的命令 | 命令列**窗口**裡 | 命令列**視窗**裡 | 演算法 | **OpenCCNET 較好** |
| 19 | s2twp | 1592 | 混在全角里 | 混在**全角里** | 混在**全形**里（最大匹配）／**全形裡**（Jieba） | 演算法 | **OpenCCNET 較好** |
| 20 | s2twp | 1334 | 提到了卜算子 | **卜算子** | 卜**運算元**（最大匹配） | 演算法（跨段匹配到「算子→運算元」） | 官方正確 |
| 21 | s2twp | 2347 | 低级别产品 | 低**級別** | 低**階別**（最大匹配） | 演算法（跨段匹配到「低級→低階」） | 官方正確 |
| 22 | s2twp | 1967 | 请把像素发到 user01@… | **像素髮**到 | **畫素髮**到（最大匹配）／畫素**發**到（Jieba） | 演算法 | 官方與最大匹配都把「發」錯成「髮」；Jieba 碰巧正確 |
| 23 | 兩者 | 16 | 别着急，慢慢来 | **彆**著急 | **別**著急（Jieba） | 分詞（Jieba） | **OpenCCNET 較好** |
| 24 | s2twp | 1902 | 维基页面 https://zh.example.org/wiki/软件 | `…/wiki/軟體` | `…/wiki/軟體` | 兩者相同 | 兩者都改了網址，需要 MailDesk 保護 |

觀察：

- OpenCCNET 的差異多數是**舊字典**（例 5、6、8、11、12、13）或 **Jieba 分詞**（例 1～4）造成的錯字。字典類的錯誤在官方方案隨上游升級就會消失，在 OpenCCNET 則要等維護者同步；分詞類的錯誤是 Jieba 模式的結構性問題。
- 演算法差異好壞參半：跨分詞段匹配修正了一些官方的漏轉（例 15～19），也產生官方刻意避免的誤轉（例 20、21）。官方的設計是「先分詞、段內轉換」，再以 `STPhrases_GeneratedFromRegionalPhrases` 補足地區詞的分詞；官方的漏轉應回報上游或以 MailDesk 的保護詞／覆寫表處理，而不是換引擎。
- 例 22、23 說明官方輸出也有錯。採用官方方案代表「與上游一致、跟著上游修正」，不代表沒有錯。

## 5. 官方 OpenCC：建置與 API

### 5.1 取得與建置

- 來源：<https://github.com/BYVoid/OpenCC>，最新穩定版 `ver.1.4.2`（2026-08-22 發行），commit `025f371dc76b598d77384fbdab90c937471844d8`。授權 Apache-2.0。
- 指令稿（皆可重跑，參數為路徑）：
  1. [`opencc/fetch-sources.ps1`](opencc/fetch-sources.ps1)：`git clone --depth 1 --branch ver.1.4.2` 到新建的空目錄並核對 commit；下載官方可攜包、資源包、OpenCCNET 的 nupkg 到各自的空目錄並核對 SHA-256。
  2. [`opencc/build-opencc-native.ps1`](opencc/build-opencc-native.ps1)：以 vswhere 找到 VS 內附的 CMake，產生 `Visual Studio 17 2022`／`x64` 專案，只建 `libopencc`、`opencc`、`opencc_dict` 三個目標；字典以 `opencc_dict` 編譯，兩份衍生字典以 [`opencc/gen-dicts.mjs`](opencc/gen-dicts.mjs) 產生；最後收集成 `stage/`，寫出含大小、SHA-256、相依 DLL、C API 匯出的 `manifest.json`，並與官方發行包逐檔比對。選項 `-StaticCrt`（`/MT`）、`-Deterministic`（`/Brepro`）。
  3. [`opencc/run-comparison.ps1`](opencc/run-comparison.ps1)：建置量測工具、產生語料與黃金樣本、執行全部比較並寫出摘要。
  4. [`opencc/experiment-merged-dict.ps1`](opencc/experiment-merged-dict.ps1)：字典攤平的記憶體實驗（6.3）。
- **Python 相依**：OpenCC 的 `data/CMakeLists.txt` 以 `find_package(Python3 REQUIRED)` 執行 `reverse.py`、`extract_tofu_risk.py`、`generate_st_phrases_from_regional_phrases.py` 產生衍生字典，官方 CI 也依賴 runner 上的 Python。這台開發機不執行 Python，因此以 CMake 相依提供者（[`opencc/cmake/no-python-provider.cmake`](opencc/cmake/no-python-provider.cmake)）攔截這次搜尋、不建 `Dictionaries` 目標，改以 Node 重寫 `s2tw`／`s2twp` 需要的兩個產生器。**產生的 `TSCharactersExt` 與 `STPhrases_GeneratedFromRegionalPhrases` 與官方資源包的詞條完全相同，編譯後的 `.ocd2` 與官方可攜包逐位元組相同**（`manifest.json` 的 `verification`）。CI 若有 Python，也可以直接用官方的完整建置。
- **`/utf-8`**：原始碼註解含 UTF-8 中文，在 cp950 系統上不加此旗標會出現 C4819；雙位元組字碼頁可能吞掉註解結尾的換行而改變程式，因此一律加上。
- 乾淨建置約 1.5 分鐘（含字典）。

### 5.2 產物

`/MD` 建置（比較時使用）與 `/MT`＋`/Brepro` 建置（建議）：

| 檔案 | `/MD` 位元組 | `/MT`＋`/Brepro` 位元組 | 說明 |
|---|---:|---:|---|
| `bin/opencc.dll` | 668,160 | 912,384 | C API 所在；`/MT` 版 SHA-256 `00db15c954b41ad5ca05b4fed590a7cc12b6e3e381ad382621704a4d79c6eb69`，兩次建置相同 |
| `bin/opencc.exe` | 179,200 | 436,736 | 命令列工具（建置與驗證用，不隨產品發行） |
| `bin/opencc_dict.exe` | 104,960 | 289,792 | 字典編譯工具（建置用） |
| `share/opencc/STPhrases.ocd2` | 927,077 | 同左 | 詞組（49,238 條） |
| `share/opencc/STCharacters.ocd2` | 45,879 | 同左 | 單字（4,012 條） |
| `share/opencc/STPhrases_GeneratedFromRegionalPhrases.ocd2` | 19,885 | 同左 | 衍生詞組（555 條） |
| `share/opencc/TWPhrases.ocd2` | 24,015 | 同左 | 台灣詞彙（818 條，`s2twp` 用） |
| `share/opencc/TWVariants.ocd2`／`TWVariantsPhrases.ocd2` | 4,623／4,407 | 同左 | 台灣字形 |
| `share/opencc/CJK_Compatibility_Ideographs.ocd2` | 13,843 | 同左 | CJK 相容字正規化 |
| `share/opencc/s2tw.json`／`s2twp.json` | 1,209／1,286 | 同左 | 設定檔（官方可攜包為 CRLF，內容相同） |

隨產品發行的只有 DLL、7 個 `.ocd2`、2 個 JSON，合計約 1.95 MB。

- **相依的執行階段**：`/MD` 版相依 `MSVCP140.dll`、`VCRUNTIME140.dll`、`VCRUNTIME140_1.dll` 與 UCRT（`api-ms-win-crt-*`）。self-contained 的 .NET 不包含 `MSVCP140.dll`，Windows 也不保證預裝 VC++ 可轉散發套件，因此建議 `/MT`：靜態連結後只相依 `KERNEL32.dll`，輸出與黃金樣本仍 100% 相同。官方可攜包的 `opencc.exe` 是靜態連結 libopencc、動態連結 CRT，**不含 DLL**，所以 MailDesk 必須自行建置 DLL。
- **字典格式與位置**：`.ocd2` 是 marisa-trie 的二進位映像（依主機位元組序寫出；Windows 的 x64、x86、ARM64 都是小端序，可共用），設定檔是 JSON。字典以設定檔所在目錄為第一個搜尋位置。找不到時依序搜尋：目前目錄 `.`、執行檔目錄與其 `../share/opencc`、DLL 目錄與其 `../share/opencc`、編譯時寫入的 `PKGDATADIR`（`<CMAKE_INSTALL_PREFIX>/share/opencc`；指令稿的 prefix 預設為 `C:/Program Files/MailDesk/opencc`）。**後備路徑包含目前目錄**：實測刪掉設定檔旁的 `STPhrases.ocd2` 後，若目前目錄有同名檔就會載入它（7.2 的對策）。
- 內建的字典快取以「路徑＋修改時間＋大小」為鍵、以互斥鎖保護；同一程序中第二次建立相同設定的轉換器只要 2～3 ms。

### 5.3 C API

標頭 `src/opencc.h`；DLL 匯出 7 個函式（`dumpbin /exports`）：

| 函式 | 行為 | MailDesk 的用法 |
|---|---|---|
| `opencc_t opencc_open_w(const wchar_t* config)` | 以 UTF-16 路徑建立轉換器；失敗傳回 `(opencc_t)-1` | **使用**；傳入設定檔的絕對路徑 |
| `opencc_t opencc_open(const char* config)` | Windows 上以 **ANSI 字碼頁（CP_ACP）** 解讀路徑 | 不使用（中文使用者名稱的路徑可能無法表示） |
| `char* opencc_convert_utf8(opencc_t, const char* in, size_t len)` | 傳回新配置的 UTF-8 字串；失敗傳回 `NULL`；`len` 為 `(size_t)-1` 時讀到 NUL | **使用**；以實際位元組長度傳入 |
| `void opencc_convert_utf8_free(char*)` | 釋放上者的結果 | **使用** |
| `size_t opencc_convert_utf8_to_buffer(opencc_t, const char*, size_t, char* out)` | 寫入呼叫端的緩衝區，內部以 `strcpy`，不檢查大小 | 不使用 |
| `int opencc_close(opencc_t)` | 釋放，傳回 0 | **使用** |
| `const char* opencc_error(void)` | 最近一次錯誤的訊息；存在一個全域 `std::string`，標頭註明「唯一不具執行緒安全的函式」 | 只在建立失敗時讀取，且不原樣寫入日誌 |

錯誤回報：C API 只攔截 `std::runtime_error`（OpenCC 的例外會先轉成它），以傳回值表示失敗、以 `opencc_error()` 取訊息；其他 C++ 例外（例如記憶體不足的 `std::bad_alloc`）會穿過 C 邊界而終止程序，實測中沒有遇到。訊息可能含**完整檔案路徑與建置機器上的原始碼路徑**（marisa 的斷言訊息），不合法 UTF-8 的訊息甚至含**輸入文字本身**；設定檔不符合 schema 時，DLL 會把警告寫到 stderr。

**執行緒安全**：`Converter::Convert` 是 const；字典查詢使用 `thread_local` 的 marisa agent 與匹配快取，字典與匹配表的共用快取有互斥鎖保護。實測同一個轉換器同時給 8 個執行緒各轉 5 輪語料，共 102,880 次轉換，**0 次結果不同、0 次例外**（[`parallel.json`](opencc/results/parallel.json)）。只有 `opencc_error()` 不具執行緒安全，因此建議在啟動時於單一執行緒建立轉換器，之後只做轉換。

## 6. 其他量測

### 6.1 效能與記憶體

各在獨立程序中執行 5 次的中位數（[`perf.json`](opencc/results/perf.json)；語料 68,346 個 UTF-16 字元）。冷＝建立後第一次處理整份語料（含 JIT 與字典分頁載入）；暖＝之後逐行處理五次的中位數；整段＝整份語料合成一個字串；記憶體增加＝建立後私有記憶體減去建立前（程序基準約 8 MB）。

| 方案 | 設定 | 建立 ms | 第二個轉換器 ms | 冷 字元／秒 | 暖（逐行）字元／秒 | 整段 字元／秒 | 建立後記憶體增加 MB | 轉換後私有 MB | 受管理堆積 MB |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|
| 官方 C API | s2tw | 99.5 | 2.2 | 2,893,320 | 3,368,491 | 5,304,109 | 86.5 | 104.2 | 0.6 |
| 官方 C API | s2twp | 92.6 | 2.5 | 2,841,345 | 3,480,116 | 4,653,621 | 87.6 | 104.9 | 0.6 |
| OpenCCNET Jieba | s2tw | 430.3 | 32.2 | 437,699 | 497,485 | 504,233 | 71.5 | 90.3 | 45.1 |
| OpenCCNET Jieba | s2twp | 516.9 | 15.9 | 342,012 | 496,455 | 548,595 | 71.5 | 91.6 | 45.1 |
| OpenCCNET 最大匹配 | s2tw | 40.6 | 14.0 | 617,959 | 761,492 | 1,150,411 | 18.2 | 44.5 | 10.6 |
| OpenCCNET 最大匹配 | s2twp | 37.1 | 16.8 | 513,710 | 642,879 | 829,087 | 18.1 | 44.7 | 10.6 |

- 官方方案的暖機吞吐量約為 OpenCCNET 的 4.4～7 倍。一封 20,000 字的郵件約 6 ms。
- 8 執行緒共用一個轉換器的總吞吐量：官方約 390 萬、Jieba 約 75 萬、最大匹配約 120 萬字元／秒（機器同時有其他負載，平行加速不明顯）。
- 540 萬字元（UTF-8 約 16 MB）的單一字串，官方 C API 一次轉完（三次執行分別約 1.1、3.5、4.1 秒，視當時負載）。
- 官方方案的記憶體主要來自 1.4.2 為字典群組建立的匹配表（以空間換速度）：只建 `t2s`（沒有 union 群組）時只增加約 4 MB；`s2tw` 與 `s2twp` 同時建立共用同一份表，合計約 87 MB；關閉後釋放。

### 6.2 路徑、缺漏與損毀

每個情境複製一份乾淨的檔案後破壞，在獨立程序中建立轉換器並轉換「她的头发很长，皇后后来发现内存不够，鼠标也坏了。」（[`opencc/robustness.ps1`](opencc/robustness.ps1)、[`robustness.json`](opencc/results/robustness.json)）：

| 情境 | 官方 C API | OpenCCNET |
|---|---|---|
| 安裝路徑含中文與空白（`路徑 測試\使用者 王小明\OpenCC 資料`） | 正常（`opencc_open_w`） | 正常 |
| 缺 `STPhrases` | `opencc_open_w` 傳回 -1，訊息列出所有搜尋過的路徑 | `FileNotFoundException` |
| 缺 `STPhrases`，但**目前目錄**有同名檔 | **成功並載入目前目錄的檔案** | 不適用（只找指定目錄） |
| 字典截斷一半 | 錯誤：`valueTotalLength exceeds file size` | **成功**（只剩一半詞條） |
| 字典整檔隨機位元組 | 錯誤：`Invalid OpenCC dictionary header` | **成功，輸出變成「頭發」「皇後」** |
| 字典為空檔 | 錯誤：`Invalid OpenCC dictionary header` | **成功，輸出變成「頭發」「皇後」** |
| 字典標頭完整、內容零星損毀（STPhrases、TWVariants） | 錯誤：marisa 結構檢查失敗 | 未測（文字格式無結構可檢查） |
| 設定檔 JSON 截斷／不支援的字典類型 | 錯誤：`Error parsing JSON`／`Unknown dictionary type`（後者另把 schema 警告寫到 stderr） | 不適用（無設定檔） |
| 缺設定檔 | 錯誤：`…s2twp.json not found or not accessible.` | 不適用 |
| 缺 `opencc.dll` | `DllNotFoundException`（由 .NET 載入時拋出） | 不適用 |
| 缺 `JiebaResource\dict.txt` | 不適用 | **成功、不回報錯誤**；本句輸出正確，但分詞已改變（探索時以另一句測試，「默認設置」變成「預設設定」、「印表機」變成「打印機」） |
| `JiebaResource\prob_emit.json` 損毀 | 不適用 | `TypeInitializationException`：`JiebaSegmenter` 型別在該程序中永久不可用，無法重試 |

兩個方案都沒有讓程序當機。官方方案能偵測結構損毀，但若損毀剛好維持結構正確（例如只改了值的位元組），仍會載入錯誤內容；兩個方案都應在啟動時以 SHA-256 核對字典。

### 6.3 字典攤平（記憶體實驗）

OpenCC 對「字典群組」會另建匹配表，對單一字典則走快速路徑。`s2tw`／`s2twp` 有一個 union 群組（STPhrases＋衍生詞組）與兩個 short_circuit 群組。[`experiment-merged-dict.ps1`](opencc/experiment-merged-dict.ps1) 在建置期把它們合併成單一字典（[`merged-dict.json`](opencc/results/merged-dict.json)）：

| 設定 | 變更 | 與黃金樣本 | 建立 ms | 建立後記憶體增加 MB |
|---|---|---|---:|---:|
| s2tw original | 官方設定 | 逐位元組相同 | 231 | 86.0 |
| s2tw merged | 只合併 union 群組 | 逐位元組相同 | 134 | 49.3 |
| s2tw flat | 三個群組都攤平 | 逐位元組相同 | 59 | 11.6 |
| s2twp original | 官方設定 | 逐位元組相同 | 230 | 87.2 |
| s2twp merged | 只合併 union 群組 | 逐位元組相同 | 130 | 50.5 |
| s2twp flat | 三個群組都攤平 | 逐位元組相同 | 53 | 12.1 |

- 等價性：union 取「最長、等長取第一份」，合併時同鍵以 STPhrases 為準，必然等價。short_circuit 取「第一份有匹配的字典」，攤平後取「最長」，兩者只在「後面字典的鍵以前面字典的鍵為前綴」或「同鍵」時不同；`gen-dicts.mjs check-flat` 對 1.4.2 的字典檢查結果為 0 例。
- 代價：s2twp 交錯各跑 5 次，flat 的單執行緒吞吐量約為 original 的一半（同一次執行中暖機逐行 297,362 對 601,459 字元／秒；機器負載較低時另測約 136 萬對 232 萬），仍高於 OpenCCNET；字典檔多約 1 MB（分詞用的合併詞組與轉換用的合併字典各一份）。

### 6.4 原生 C API 的邊界輸入

（[`edge.json`](opencc/results/edge.json)）

| 輸入 | 結果 |
|---|---|
| 空字串（長度 0） | 成功，空字串 |
| 內嵌 NUL（`发展\0后来`，以長度傳入） | 成功，但呼叫端只拿得到 `發展`：結果以 NUL 結尾、API 不傳回長度 |
| 不合法的 UTF-8（單獨的 `0xFF`、截斷的三位元組序列） | 失敗，整句傳回 `NULL`，訊息含輸入文字 |
| CESU 形式的代理對、在多位元組字元中間截斷的長度 | 成功，該處變成 U+FFFD |
| 擴充 B 區漢字（赵孟𫖯） | 成功：趙孟頫 |
| 組合字元與 ZWJ 表情符號 | 成功，原樣保留 |

.NET 字串以 `Encoding.UTF8` 編碼時不會產生不合法的 UTF-8（單獨的代理字元會變成 U+FFFD），所以只要呼叫端先去掉 NUL（或以 NUL 切段）即可。

### 6.5 x64 以外的架構

- 官方 CI（`msvc.yml`）建置並測試 Win32（x86），ARM64 只做編譯（`libopencc`、`opencc`、`opencc_dict`）。這台機器的 VS 沒有安裝 ARM64 建置工具（`bin\Hostx64\arm64\cl.exe` 不存在），未建置；建置指令稿接受 `-Architecture ARM64|Win32`，只建二進位檔，字典與 x64 共用（皆為小端序）。
- 依專案的平台決策，ARM64 不在驗收範圍；Windows on ARM 以 x64 模擬執行 MailDesk 時會一併載入 x64 的 DLL，不需要另建。
- OpenCCNET 是 `netstandard2.0`、AnyCPU 的受管理組件，任何架構都可直接執行。

## 7. 封裝成本與維護性

### 7.1 比較

| 項目 | 官方 OpenCC（自建） | OpenCCNET 1.1.0 |
|---|---|---|
| 授權 | Apache-2.0；內含 marisa-trie（BSD-2-Clause 或 LGPL-2.1-or-later，擇一）、RapidJSON（MIT）。皆與 GPL-3.0-or-later 相容 | Apache-2.0（nuspec 要求接受授權）；jieba.NET（MIT）、Newtonsoft.Json（MIT）、System.*（MIT）。皆相容 |
| 加入建置的東西 | 下載與建置指令稿、CMake 相依提供者、Node 字典產生器；建置機需要 VS 的 C++ 工作負載；產物雜湊清單（`manifest.json`） | 一行 `PackageReference`；但須以集中版本管理釘選兩個有弱點的間接相依（Newtonsoft.Json 13.x、System.Drawing.Common 的修補版），且這些版本組合未經上游測試 |
| 隨附大小 | 約 2 MB | 約 20 MB（字典 1.05 MB、Jieba 資源 17.24 MB、10 個組件 1.79 MB）；nupkg 12.86 MB |
| 可重現性 | `/Brepro` 下同一路徑重複建置逐位元組相同；字典與官方發行包逐位元組相同，可交叉核對 | NuGet 套件有簽章，內容固定 |
| 程式介面 | C API；可同時建立多個獨立的轉換器（不同設定或不同字典版本） | 靜態全域狀態（`ZhConverter`、`ZhSegment`、`ZhDictionary`），`Initialize` 會覆蓋全域設定；預設的字典目錄是相對路徑 `Dictionary`，會隨目前目錄改變 |
| 字典更新流程 | 改標籤與 commit → `fetch-sources.ps1` → `build-opencc-native.ps1`（自動與官方發行包比對）→ 黃金樣本必須 100% → 審視新舊版本在語料上的輸出差異 → 更新第三方聲明、雜湊與快取版本鍵 | 只能等維護者同步；或自行替換文字字典，但檔案結構停在舊版（`TWPhrasesIT/Name/Other`），新版的 `TWVariantsPhrases`、衍生詞組與正規化無法表達 |
| 上游狀態 | 2026 年發行 1.3.0、1.3.1、1.3.2、1.4.0、1.4.1、1.4.2；1.4.2 之後到 2026-12-05 又有 43 個 commit（含 `s2twp` 修正）；2026-09-01 起合併 32 個 PR、關閉 17 個 issue（同期新開 18 個）；開放中的 issue 55 個；Windows 發行物有 Authenticode 簽章 | 單一維護者、88 顆星；13 個版本，2022-05 到 2025-03 之間近三年沒有發行；最後發行 2025-11-15（約 13 個月前），2026 年沒有任何 commit；「適配 ocd2」的 issue 自 2024-07 未處理、「程序设计未轉成程式設計」自 2023-02 未處理；2026-04 提出以 AOTba 取代 jieba.NET 以修補弱點的 PR 至今沒有回應 |
| 相依弱點 | 無 | Newtonsoft.Json 12.0.3：GHSA-5crp-9r3c-p9vr（High）；System.Drawing.Common 4.7.0：GHSA-rxg9-xrhp-64gj（Critical）；還原時產生 NU1903／NU1904 警告 |

### 7.2 採用原生方案的風險與對策

| 風險 | 對策 |
|---|---|
| 字典缺檔時落到目前目錄、執行檔目錄、`PKGDATADIR` 等後備路徑，可能載入被放置的檔案 | 建立轉換器前，依建置時產生的 SHA-256 清單核對設定檔與全部字典都存在且相符；`PKGDATADIR` 設成只有系統管理員可寫入的位置 |
| `opencc_error()` 不具執行緒安全，訊息含路徑或郵件內容 | 在單一執行緒建立轉換器；日誌只記錄錯誤類型與字典版本，不記錄原文 |
| 內嵌 NUL 讓結果被截斷 | 轉換前去掉 NUL 或以 NUL 切段 |
| 非 `runtime_error` 的 C++ 例外會終止程序 | 不在轉換中途配置超大字串（例如以段落為單位）；轉換失敗時回退顯示原文（與「關閉轉換時行為不變」的要求一致） |
| 建置鏈較長、需要 C++ 工作負載 | 本次的指令稿可直接搬進建置流程；產物與雜湊固定後，日常開發不必重建 |
| 上游字典頻繁更新，顯示結果隨之改變 | 字典版本納入快取鍵與索引版本（O05）；升級時以語料比較新舊輸出並記錄 |
| 官方輸出的個別錯誤（例 22、23 與 4.4 的演算法類例子） | 由 MailDesk 的保護詞／覆寫表處理，並回報上游 |
| 字典群組的匹配表佔約 87 MB | 採用 6.3 的攤平設定（約 12 MB），或只在使用者開啟轉換時才建立轉換器 |

### 7.3 不建議的其他做法

- **OpenCCNET 的最大匹配模式**：一致率仍只有 91.76%（`s2twp`），且演算法差異無法靠換字典消除。
- **以 C# 重寫 OpenCC 的演算法並讀取官方字典**：可以去掉原生 DLL，但要自行維持與上游演算法、設定結構（union／short_circuit、正規化、衍生詞組）的一致；本次比較顯示演算法細節足以造成數十句差異，維護成本高於建置一個 DLL。

## 8. 重現步驟

```powershell
$root = "$env:TEMP\maildesk-opencc-eval-final"
pwsh fetch-sources.ps1 -EvalRoot $root
pwsh build-opencc-native.ps1 -SourceDir $root\src\opencc -WorkDir $root\native `
  -OfficialResourcesDir $root\x-resources -OfficialShareDir $root\x-portable\share\opencc
pwsh run-comparison.ps1 -EvalRoot $root -Runs 5
pwsh experiment-merged-dict.ps1 -EvalRoot $root
# 建議的發行建置：另建一個工作目錄
pwsh build-opencc-native.ps1 -SourceDir $root\src\opencc -WorkDir $root\native-mt -StaticCrt -Deterministic
```

（在 [`opencc/`](opencc/) 目錄下執行。量測工具的 NuGet 套件還原到 `$root\nuget-packages`，不使用使用者的全域套件目錄。）

## 9. 檔案清單

| 路徑 | 內容 |
|---|---|
| [`opencc/fetch-sources.ps1`](opencc/fetch-sources.ps1) | 下載並核對上游原始碼與套件 |
| [`opencc/build-opencc-native.ps1`](opencc/build-opencc-native.ps1) | 建置官方 DLL、命令列工具與字典 |
| [`opencc/cmake/no-python-provider.cmake`](opencc/cmake/no-python-provider.cmake) | 攔截 OpenCC 建置中的 Python 搜尋 |
| [`opencc/gen-dicts.mjs`](opencc/gen-dicts.mjs) | 衍生字典產生器（Node 版）、字典合併、攤平等價檢查 |
| [`opencc/make-corpus.mjs`](opencc/make-corpus.mjs) | 語料產生器 |
| [`opencc/corpus/`](opencc/corpus/) | 語料與每行的類別、來源 |
| [`opencc/harness/`](opencc/harness/) | .NET 11 量測工具（convert、parallel、open、memory、edge） |
| [`opencc/run-comparison.ps1`](opencc/run-comparison.ps1) | 執行全部比較 |
| [`opencc/compare.mjs`](opencc/compare.mjs)、[`opencc/classify.mjs`](opencc/classify.mjs) | 一致率與原因分類 |
| [`opencc/robustness.ps1`](opencc/robustness.ps1) | 路徑、缺漏與損毀情境 |
| [`opencc/experiment-merged-dict.ps1`](opencc/experiment-merged-dict.ps1) | 字典攤平實驗 |
| [`opencc/results/`](opencc/results/) | `summary.json`、`classification.json`、`causes.*.tsv`、`perf.json`、`parallel.json`、`robustness.json`、`edge.json`、`merged-dict.json`、`environment.json` |

## 10. 調查中遇到的問題

- **官方建置需要 Python**：見 5.1。以 CMake 相依提供者與 Node 版產生器解決，並以官方發行包逐位元組驗證；正式建置流程可二選一（Node 版或在 CI 使用 Python）。
- **cp950 下的 C4819**：見 5.1，以 `/utf-8` 解決。
- **官方可攜包沒有 DLL**：可攜包的 `opencc.exe` 靜態連結 libopencc，無法直接取得已簽章的官方 DLL，只能自建（自建 DLL 沒有簽章，隨 MailDesk 的簽章流程處理）。
- **MSVC 預設建置不可重現**：兩次 `/MD` 建置的 `opencc.dll` 雜湊不同；加上 `/Brepro` 後同一路徑重複建置相同。建置路徑會出現在 DLL 的錯誤訊息裡（marisa 的斷言），換路徑建置雜湊也會不同，雜湊清單應在發行建置時產生。
- **量測雜訊**：這台桌面電腦量測時有其他負載，絕對吞吐量在不同時段相差可達 4 倍；所有比較都在同一次執行中交錯進行，結論只依相對比例。
- **工具 shell 的 NuGet 來源**：使用者層級的 NuGet 設定只有 Visual Studio 離線來源，暫存目錄中的量測工具需要自己的 `nuget.config`（只列 nuget.org）才能還原。
- **ARM64 工具組未安裝**：只記錄、未建置（6.5）。
- **黃金樣本本身有錯**：例如「這檯筆記本電腦」「打印出來」「彆著急」「像素髮到」。依驗收條件仍以官方輸出為準，品質判斷另列於 4.4。
