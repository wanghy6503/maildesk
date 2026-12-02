# Gallery

`tools/MailDesk.Gallery` 是設計系統的展示與截圖工具。它只參考 `MailDesk.DesignSystem`，與應用程式一樣只合併設計系統的入口字典，並以同一個主題服務切換外觀，所以 Gallery 看到的就是應用程式會看到的樣子。

## 互動式使用

```powershell
dotnet run --project tools/MailDesk.Gallery
```

左側是依分類分組的頁面清單，右側是頁面內容。上方可以切換主題（跟隨系統、淺色、深色、高對比）、強調色來源（MailDesk 藍、系統強調色）、密度（標準、緊密）與字級（90% 到 150%），切換後目前的頁面即時更新，不重新建立。

## 新增頁面

頁面以反射探索，不需要任何註冊檔。在 `tools/MailDesk.Gallery/Pages/<你的資料夾>/` 新增一個 `UserControl`，加上 `GalleryPage` 屬性：

```csharp
[GalleryPage("mail-row", "郵件元件", "郵件列", Order = 300)]
public partial class MailRowPage
{
    public MailRowPage() => InitializeComponent();
}
```

| 參數 | 說明 |
|------|------|
| 識別字（第一個參數） | 穩定的頁面識別字，用在截圖檔名與 `--page` 篩選。只能是小寫英文字母、數字與連字號，整個 Gallery 中不可重複 |
| 分類 | 左側清單的分組名稱 |
| 標題 | 左側清單中的頁面名稱 |
| `Order` | 排序。同一分類的頁面依 `Order` 排列；分類之間依該分類中最小的 `Order` 排列。各分類使用不重疊的區間（例如基礎 100 起、基礎控制項 200 起、郵件元件 300 起、回饋元件 400 起） |
| `CaptureFromWindow` | 截圖時擷取整個 Gallery 視窗，而不是離屏繪製頁面。含網頁內容（WebView2 是獨立的子視窗，離屏繪製看不到）的頁面必須設為 `true` |

### 多個截圖狀態

頁面需要在多個畫面狀態下各截一張圖（例如遮罩開啟前後），或截圖前要等非同步工作完成（例如網頁內容載入），就實作 `IGalleryExportStates`：

```csharp
public partial class WebRegionPage : IGalleryExportStates
{
    public IReadOnlyList<string> ExportStates { get; } = ["normal", "overlay"];

    public async Task ShowExportStateAsync(string state)
    {
        // 切換到指定的狀態；回傳的工作完成時畫面已經可以截圖。不要移動鍵盤焦點，否則 Gallery 視窗會取得焦點
    }
}
```

完整的例子是 `tools/MailDesk.Gallery/Pages/Web/WebRegionPage.xaml.cs`。

- 每組外觀設定套用之後，輸出流程依序以每個狀態呼叫 `ShowExportStateAsync`，工作完成後才截圖。
- 第一個狀態的檔名與一般頁面相同，其餘狀態在檔名最後加上 `_狀態名稱`，例如 `web-region_dark_standard_100_overlay.png`。
- 狀態名稱只能是小寫英文字母、數字與連字號。
- 互動式使用時不會呼叫這個介面。

規則：

- 頁面必須是非抽象、有公開無參數建構函式的 `UserControl`。設定錯誤（型別不對、識別字格式不對或重複）時 Gallery 直接無法啟動並列出問題。
- 顏色、字型、間距一律以 `DynamicResource` 參考 `Md.*` 的 token，不寫色碼或尺寸；只有這樣切換外觀時頁面才會即時更新。
- 只能以程式計算的內容（例如顯示目前的色值）要訂閱 `App.Theme.Changed`，並在頁面卸載時取消訂閱。
- 頁面背景由 Gallery 提供（`Surface.Content`），頁面本身不設定背景。
- 每個元件把它的所有狀態（一般、滑過、按下、選取、鍵盤焦點、停用、忙碌、錯誤）並排顯示在同一頁，截圖才能一次審查。

## 輸出截圖

```powershell
# 全部頁面，淺色與深色、標準密度、字級 100%
dotnet run --project tools/MailDesk.Gallery -- --export artifacts/gallery
```

每個選項都可以用逗號列出多個值，輸出的是所有組合：

| 選項 | 值 | 預設 |
|------|----|------|
| `--export <目錄>` | 輸出目錄（相對路徑以目前目錄為準），放在 `artifacts/` 之下，不簽入 | 必要 |
| `--theme` | `system`、`light`、`dark`、`high-contrast` | `light,dark` |
| `--density` | `standard`、`compact` | `standard` |
| `--font-scale` | `90`、`100`、`115`、`130`、`150` | `100` |
| `--accent` | `maildesk`、`system` | `maildesk` |
| `--page` | 頁面識別字 | 全部頁面 |

```powershell
# 例：三種主題、兩種密度、標準與最大字級
dotnet run --project tools/MailDesk.Gallery -- --export artifacts/gallery --theme light,dark,high-contrast --density standard,compact --font-scale 100,150

# 例：只輸出一個頁面，使用系統強調色
dotnet run --project tools/MailDesk.Gallery -- --export artifacts/gallery --page foundations-wpf-ui-controls --accent system
```

檔名是 `<頁面識別字>_<主題>_<密度>_<字級百分比>.png`，使用系統強調色時再加上 `_system-accent`，例如 `foundations-colors_dark_compact_150.png`。

結束代碼：全部成功為 0；任何頁面失敗為 1，失敗的頁面與原因以 `FAILED` 開頭寫到標準錯誤；選項錯誤為 2。成功輸出的每個檔案路徑寫到標準輸出。

### 輸出方式

- 每個頁面只建立一次，再逐一套用每一組外觀設定後截圖，所以截圖同時證明頁面會隨設定即時更新。
- 一般頁面以離屏繪製輸出頁面容器的完整內容，內容超過視窗高度時也是完整的；像素密度與螢幕相同。
- 標示 `CaptureFromWindow` 的頁面請系統把 Gallery 視窗畫進記憶體（`PrintWindow` 加上完整內容旗標），包含子視窗，結果只有 Gallery 自己的視窗。
- **絕不從螢幕擷取畫面。** 輸出期間視窗會出現在螢幕上但不取得焦點、不設為最上層，也不送出任何輸入，不影響正在使用電腦的人。
- 離屏繪製看不到 Mica；頁面背景是不透明的內容表面，不受影響。
