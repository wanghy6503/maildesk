# 網頁區

- 日期：2026-12-01
- 元件：`src/MailDesk.DesignSystem/Web/`（`WebRegion`、`WebRegionEnvironmentOptions`、`WebAcceleratorKeyEventArgs`）
- 測試：`tests/MailDesk.WebView.Tests/WebRegion/`（真實瀏覽器與畫面像素）、`tests/MailDesk.DesignSystem.Tests/Web/`（不需要瀏覽器的部分）
- Gallery：`tools/MailDesk.Gallery/Pages/Web/WebRegionPage.xaml`（識別字 `web-region`）
- 背景與決策：[ADR-0012](../adr/0012-web-content-hosting-and-overlays.md)、[設計系統第 3.7 節](../design/DESIGN_SYSTEM.md#37-網頁內容中的色彩)

網頁區是閱讀區、獨立閱讀視窗與撰寫編輯器共用的承載元件。它封裝標準的 `WebView2` 控制項，負責以快照取代、把 tokens 傳給受信任的頁面，以及把瀏覽器回報的加速鍵交給呼叫端。內容政策（資源攔截、導航、下載、權限）不屬於它，由各自的主機加上。

## 使用方式

```xml
<web:WebRegion x:Name="Reader"
               AutomationProperties.AutomationId="ReadingPane"
               AutomationProperties.Name="郵件內容" />
```

```csharp
Reader.EnvironmentOptions = new WebRegionEnvironmentOptions(userDataFolder); // 載入前設定
Reader.Theme = themeService;                  // 不提供時不傳 tokens（顯示不可信內容的框架）
Reader.CoreWebView2Initialized += (_, _) =>   // 每次建立瀏覽器時觸發，在第一次載入內容之前
    ApplyContentPolicy(Reader.CoreWebView2!);
Reader.AcceleratorKeyPressed += OnBrowserShortcut;
Reader.NavigateToFolder("reader.maildesk.invalid", readerAssets, "index.html"); // 或 NavigateToString(html)
```

| 成員 | 說明 |
|------|------|
| `EnvironmentOptions` | 使用者資料資料夾與額外的瀏覽器參數。值相同的選項共用同一個環境（同一組瀏覽器程序）。`AdditionalBrowserArguments` 預設為 `DefaultBrowserArguments`（`--force-color-profile=srgb`，見「色彩管理」）；要加上其他參數時記得保留它 |
| `Theme` | 提供時，每份文件的 `DOMContentLoaded` 與主題服務的 `Changed` 時，把 `ThemeService.CssVariables` 全部設在根元素的行內樣式上，並把 `data-theme` 設為 `light`、`dark` 或 `high-contrast`。由主機執行指令碼，頁面不需要配合 |
| `NavigateToString(html)`、`NavigateToFolder(host, folder, path)` | 載入受信任的頁面。瀏覽器還沒建立時先記住，建立後載入；卸載後重新載入時也以這個內容重建 |
| `CoreWebView2`、`CoreWebView2Initialized` | 目前的瀏覽器，主機在初始化事件中加上內容政策 |
| `CoverAsync()`、`Uncover()`、`IsCovered` | `ICoverableRegion` 的實作；呼叫端不直接使用，經由 `OverlayCoordinator.For(window).CoverAsync()` |
| `FocusContent()`、`MoveFocusOutOfContent(direction)` | 把鍵盤焦點移進網頁內容，或移到前後相鄰的元素（與在頭尾按 Tab／Shift+Tab 相同） |
| `IsKeyboardFocusInContent`（唯讀相依屬性）、`ContentFocusChanged` | 鍵盤焦點是否在網頁內容中，以控制項的鍵盤輸入接收介面的 `HasFocusWithin` 判斷 |
| `AcceleratorKeyPressed` | 瀏覽器回報的加速鍵，帶 WPF 的 `Key` 與 `ModifierKeys`；設 `Handled = true` 時頁面收不到該按鍵、瀏覽器也不執行預設行為 |

## 生命週期

- 載入（`Loaded`）時建立瀏覽器、向所屬視窗的 `OverlayCoordinator` 登記並訂閱主題；卸載（`Unloaded`）時取消登記、取消訂閱並關閉瀏覽器。視窗關閉也會引發卸載。
- 重新載入時建立新的瀏覽器並載入最後一次要求的內容，**頁面狀態不保留**（例如編輯中的內容）。需要保留的畫面不要讓網頁區被卸載，例如導覽頁面設定 `NavigationCacheMode="Required"`。
- 初始化還在進行時被卸載，等初始化完成再關閉，否則完成後才建立的瀏覽器沒有人關閉。
- 同一個環境的最後一個網頁區關閉後瀏覽器程序結束；之後的網頁區重新建立環境。
- 只能在介面執行緒上使用。

## 以快照取代

- 被蓋住時以 `CapturePreviewAsync` 擷取目前的畫面，標上顯示器的像素密度後一個像素對一個像素地顯示在同一位置，並把即時控制項設為 `Hidden`（版面大小不變，頁面不接受輸入）。擷取完成時靜態畫面已經在畫面上，協調者才回傳。
- 尚未建立瀏覽器、尚未有內容（第一份文件的 `DOMContentLoaded` 之前）或擷取失敗時，以頁面底色 `Surface.Content` 填滿，絕不顯示上一次的快照。不以 `NavigationCompleted` 判斷：它要等圖片等資源都結束才觸發，頁面在那之前早已畫在畫面上，這段期間被蓋住會讓看得到的內容在遮罩下變成一塊底色（負載下的測試實際發生過）。
- 蓋住期間視窗變大時，快照維持原本的像素大小放在左上，其餘以頁面底色補滿；變小時裁掉右下。選擇不縮放，是因為縮放會讓文字模糊，而這段時間頁面上方本來就有遮罩。釋放後即時內容是新的尺寸。
- 重複呼叫 `CoverAsync` 回傳同一個工作；擷取期間被釋放時，擷取結果直接丟棄。
- 不對即時控制項套用透明度、變形或裁切；裁切只用在放快照的那一層。

已知限制：蓋住期間主題改變時，快照仍是舊主題的畫面（底色會更新）；釋放後即時內容立即是新主題。強制回應的介面開啟期間改變主題的情況很少，沒有額外處理。

## 焦點與按鍵

實測（WebView2 SDK 1.0.4370.26、Runtime 158.0.4370.45）與反組譯 WPF 控制項的結果：

- 標準控制項在瀏覽器回報加速鍵時，以 `RaiseEvent` 在**自己身上**引發 `PreviewKeyDown`，接著引發 `KeyDown`。路由事件因此仍會經過視窗：**視窗層級的 `PreviewKeyDown` 看得到加速鍵**（F6、Esc、帶修飾鍵的字母），看不到一般字母。網頁區的 `AcceleratorKeyPressed` 由控制項自己的 `PreviewKeyDown` 產生，所以祖先已經標為已處理的按鍵不會再觸發它，不會重複處理。
- 只轉送按下（`KeyDown` 與 `SystemKeyDown`），不轉送放開。
- **修飾鍵不能用 `Keyboard.Modifiers`**：按鍵送到瀏覽器時 WPF 的鍵盤裝置沒有更新，實測按住 Ctrl+Shift 時它回報 `None`。網頁區直接讀取執行緒的按鍵狀態（瀏覽器的子視窗與這個視窗共用同一份）。
- 處理常式執行期間瀏覽器程序被阻塞。要移動焦點或呼叫瀏覽器的功能，排到處理常式結束之後（例如 `Dispatcher.BeginInvoke`）。
- `FocusContent()` 讓焦點進入另一個程序的子視窗，WPF 的 `Focus()` 回傳值不代表結果，所以它只回傳「是否已要求」；結果看 `IsKeyboardFocusInContent`。
- 開發者工具協定的 `Input.dispatchKeyEvent` 會把按鍵送進頁面，瀏覽器也會執行預設行為（實測 F5 會重新載入），但**不會**引發控制器的加速鍵事件，無法用來測試這個事件。

測試的做法：把 `WM_KEYDOWN`／`WM_KEYUP` 直接投遞給測試視窗中瀏覽器自己的 `Chrome_WidgetWin_1` 子視窗。訊息只送到這一個視窗，不是系統層級的輸入模擬，不需要前景，也不會送到使用者的其他程式；修飾鍵以暫時改變測試執行緒的按鍵狀態表模擬。

| 測試 | 預設執行 | 驗證的內容 |
|------|----------|------------|
| `Accelerator_keys_reported_by_the_browser_raise_the_event_with_the_key_and_the_modifiers` | 是 | F6、Esc、Ctrl+Shift+P 觸發事件且按鍵與修飾鍵正確；一般字母 A 不觸發；視窗層級的 `PreviewKeyDown` 也看得到；視窗沒有成為前景。測試期間關閉瀏覽器的加速鍵預設行為，避免任何對話框 |
| `With_focus_in_the_page_a_handled_key_never_reaches_it_and_an_unhandled_key_keeps_the_browser_behaviour` | 否（`--explicit only`） | 焦點真的在頁面中：F6 已處理時頁面的 `keydown` 沒有被呼叫，沒有處理時有；F5 已處理時頁面沒有重新載入，沒有處理時重新載入；`FocusContent` 與 `MoveFocusOutOfContent` 讓 `IsKeyboardFocusInContent` 依序變為 true、false |

第二個測試需要讓瀏覽器真的取得鍵盤焦點，這會啟用測試視窗；實測系統允許時它會成為**前景視窗**（測試視窗在螢幕範圍之外，使用者這段時間打的字會送進它）。因此它標為明確執行，只在沒有人使用的桌面上執行：

```powershell
dotnet test --project tests/MailDesk.WebView.Tests -- --filter-method "*With_focus_in_the_page*" --explicit only
```

> 注意：未處理的 Ctrl+Shift+P 會開啟瀏覽器的系統列印對話框。測試只在關閉瀏覽器加速鍵的情況下送出帶修飾鍵的組合。

## 色彩管理

### 方法

- 測試視窗左邊是 WPF 色塊、右邊是網頁區，同一列使用同一個 token 或色碼，每列 40 DIP。
- 以 `PrintWindow`（只取用戶端區域、完整內容）請系統把測試視窗畫進記憶體，不讀取螢幕像素；連續兩次擷取相同才採用。
- 量測兩種瀏覽器參數：沒有任何色彩參數（瀏覽器預設），以及網頁區的預設 `--force-color-profile=srgb`。淺色、深色主題各一次。
- 同時量測網頁區被蓋住時的快照像素。
- 圖片：一張由 WPF 編碼、沒有色彩描述檔的 PNG（`#00C000`），在兩邊各顯示一次；另一張由瀏覽器以 Display P3 色彩空間的畫布編碼的 PNG（內含 Display P3 色彩描述檔，內容為 `color(display-p3 0 1 0)`），只在網頁中顯示。
- 執行：`tests/MailDesk.WebView.Tests/WebRegion/ColorManagementTests.cs`，結果寫在測試輸出目錄的 `evidence/web-region-colors.jsonl`。

環境：Windows 11 Pro 10.0.26300、3456×2160 顯示器、175% 縮放（`devicePixelRatio` 1.75）、有色彩管理、WebView2 Runtime 158.0.4370.45。

### 擷取本身是否忠實

所有 WPF 色塊擷取到的值都等於 token 值（下表「WPF」欄與「值」欄相同），所以兩邊的差異來自顯示，不是擷取。

### 量測值

淺色主題：

| 色彩 | 值 | WPF | 網頁（瀏覽器預設） | 快照（瀏覽器預設） | 網頁（網頁區預設） | 快照（網頁區預設） |
|------|----|-----|--------------------|--------------------|--------------------|--------------------|
| `Surface.Content` | `#FFFFFF` | `#FFFFFF` | `#FFFFFF` | `#FFFFFF` | `#FFFFFF` | `#FFFFFF` |
| `Surface.Window` | `#EEF1F5` | `#EEF1F5` | `#EFF1F5` | `#EEF2F6` | `#EEF1F5` | `#EEF1F5` |
| `Surface.Selected` | `#DCE8FC` | `#DCE8FC` | `#E1E8FA` | `#DDE9FC` | `#DCE8FC` | `#DCE8FC` |
| `Accent.Fill` | `#2257D6` | `#2257D6` | `#4658CF` | `#2257D6` | `#2257D6` | `#2257D6` |
| `Text.Primary` | `#161D29` | `#161D29` | `#191D28` | `#171C28` | `#161D29` | `#161D29` |
| CSS `#00C000` | `#00C000` | `#00C000` | `#69BD35` | `#19C109` | `#00C000` | `#00C000` |
| 無描述檔的 PNG `#00C000` | `#00C000` | `#00C000` | `#69BD35` | `#19C109` | `#00C000` | `#00C000` |
| Display P3 PNG（0, 1, 0） | — | — | `#61FE00` | `#00FF00` | `#00FF00` | `#00FF00` |

深色主題：

| 色彩 | 值 | WPF | 網頁（瀏覽器預設） | 快照（瀏覽器預設） | 網頁（網頁區預設） | 快照（網頁區預設） |
|------|----|-----|--------------------|--------------------|--------------------|--------------------|
| `Surface.Content` | `#1A1F27` | `#1A1F27` | `#1C1F26` | `#1A1F26` | `#1A1F27` | `#1A1F27` |
| `Surface.Window` | `#12161C` | `#12161C` | `#14161C` | `#13151C` | `#12161C` | `#12161C` |
| `Surface.Selected` | `#243B5E` | `#243B5E` | `#2F3B5B` | `#263B5D` | `#243B5E` | `#243B5E` |
| `Accent.Fill` | `#8BB5FF` | `#8BB5FF` | `#9EB5FA` | `#8BB6FF` | `#8BB5FF` | `#8BB5FF` |
| `Text.Primary` | `#F2F5F9` | `#F2F5F9` | `#F3F5F9` | `#F2F6FA` | `#F2F5F9` | `#F2F5F9` |
| CSS `#00C000` | `#00C000` | `#00C000` | `#69BD35` | `#19C109` | `#00C000` | `#00C000` |
| 無描述檔的 PNG `#00C000` | `#00C000` | `#00C000` | `#69BD35` | `#19C109` | `#00C000` | `#00C000` |
| Display P3 PNG（0, 1, 0） | — | — | `#61FE00` | `#00FF00` | `#00FF00` | `#00FF00` |

Gallery 示範頁的接縫（`--force-color-profile=srgb`）也逐一比對過：淺色、深色、高對比與遮罩開啟時，接縫兩邊相鄰像素的值完全相同。

### 結論

- **瀏覽器預設**會依顯示器的色彩描述檔轉換網頁內容，WPF 不轉換，兩邊不同：表面色差 1～5 個色階（`Surface.Selected` 淺色 `#DCE8FC` → `#E1E8FA`），強調色差很多（`#2257D6` → `#4658CF`），飽和的綠色重現了先前的 `#00C000` → `#69BD35`。另外，瀏覽器預設下的**快照與即時畫面也不同**（快照接近未轉換的值），遮罩開啟與關閉的瞬間顏色會跳動。
- **`--force-color-profile=srgb`** 讓瀏覽器把輸出視為 sRGB、不再轉換到顯示器的色彩空間。所有量測的 token、CSS 色碼與沒有描述檔的圖片，網頁與 WPF 的像素值完全相同，快照也與即時畫面完全相同（覆蓋層的測試逐像素比對 1050×840 個像素，沒有差異）。**這個參數設為網頁區選項的預設值**。
- 這是 Chromium 的參數，以 `AdditionalBrowserArguments` 傳入，實測在 Runtime 158.0.4370.45 有效；升級 Runtime 時由上面的測試重新確認。

### 對圖片的影響

- 沒有色彩描述檔的圖片（多數郵件圖片）與 CSS 顏色一樣被當作 sRGB 直接輸出，顯示結果與 WPF 中的同一張圖片相同。
- 帶色彩描述檔的圖片仍然會被轉換，但目標是 sRGB 而不是顯示器的色域：Display P3 的純綠在瀏覽器預設下顯示為 `#61FE00`（轉到顯示器的色域），在網頁區預設下被限制成 sRGB 的 `#00FF00`。也就是**廣色域圖片會失去超出 sRGB 的飽和度**，在廣色域顯示器上看起來比在瀏覽器中略淡。郵件以 sRGB 圖片為主，這個代價可以接受。
- CSS 的廣色域色彩（例如 `color(display-p3 …)`）同樣被限制在 sRGB。

### 限制

- 只在這一台顯示器（有色彩管理、175% 縮放）與 Runtime 158.0.4370.45 上驗證。沒有色彩管理的顯示器上兩種設定應該相同；HDR 顯示器、其他色彩描述檔與多螢幕沒有驗證。
- 量測的是 `PrintWindow` 取得的視窗內容。系統若在合成到螢幕時另外做色彩轉換，會同時作用在 WPF 與網頁兩邊；這個量測看不到螢幕上的最終值（依規定不從螢幕擷取）。

## 測試

| 位置 | 執行方式 | 內容 |
|------|----------|------|
| `tests/MailDesk.DesignSystem.Tests/Web/` | `check.ps1 -Check Test` | 沒有瀏覽器時蓋住以底色填滿、重複呼叫沒有額外效果、焦點方法不做任何事 |
| `tests/MailDesk.WebView.Tests/WebRegion/` | `check.ps1 -Check Web` | 蓋住前沒有內容時顯示底色；頁面已顯示但仍在載入時蓋住得到快照；遮罩讓快照變暗且與即時畫面一致；快照逐像素等於即時畫面；連續 10 輪蓋住、釋放、改變內容；蓋住期間改變視窗大小；tokens 套用與主題切換；色彩管理的量測；加速鍵；卸載與重新載入；相同選項共用瀏覽器 |

瀏覽器測試的視窗顯示在螢幕範圍之外，不取得焦點、不在工作列上；為了讓不在螢幕上的視窗照常繪製，測試額外加上關閉遮蔽偵測與背景節流的參數（與色彩無關）。每個測試結束時關閉視窗，確認這個視窗啟動的瀏覽器程序全部結束、使用者資料資料夾可以刪除。證據檔與截圖在測試輸出目錄的 `evidence/` 之下（`web-region-*.jsonl`、`web-region/*.png`）。

## Gallery

`web-region` 頁面宣告 `CaptureFromWindow`，左邊是 WPF 面板、右邊是網頁區，橫跨接縫的色帶（頁首帶、選取帶、內容、底部強調色條）使用相同的 token。「開啟遮罩與面板」經由覆蓋層協調者蓋住網頁區後顯示遮罩，Esc 或「關閉」釋放。

批次輸出需要「一般」與「遮罩開啟」兩個畫面，Gallery 的外框因此加了一個頁面可以選擇實作的介面 `IGalleryExportStates`（`ExportStates`、`ShowExportStateAsync(state)`）：每組外觀設定套用之後依序切換到每個狀態再截圖，第一個狀態的檔名不變，其餘加上 `_狀態名稱`，例如 `web-region_dark_standard_100_overlay.png`。這個頁面也用它等待網頁內容載入並套用目前主題。

```powershell
dotnet run --project tools/MailDesk.Gallery -- --export artifacts/gallery --page web-region --theme light,dark,high-contrast
```

Gallery 的網頁區使用暫存資料夾下的 `MailDesk.Gallery/WebView` 作為使用者資料資料夾。
