# P07-06 收件者欄位

- **Effort**：high　**依賴**：P02-04（`RecipientChip`，已完成）、P04-08（收件者歷史，已完成）、P07-04（位址的解析與驗證，已整合；API 摘要見 `w2-api.md`）
- **先讀**：`common.md`、`w2-api.md`、規格 7.10 第 1 點（欄位的顯示與收起）、7.11、7.13 的 R20、R21、8.2 第 1 點（不合法與非 ASCII 的位址）；規格 2.5（焦點）、2.6 按鍵的解析第 1、2 點（組字與文字輸入）；`docs/design/DESIGN_SYSTEM.md` 中收件者標記的段落；`src/MailDesk.DesignSystem/Mail/RecipientChip.cs` 與 `Recipient.xaml`；`src/MailDesk.Infrastructure/Storage/Recipients/RecipientHistoryReader.cs`。

## 目標

撰寫檢視中收件者、副本、密件副本使用的收件者欄位：WPF 控制項、它的 ViewModel、三個欄位之間的協調（唯一、拖曳移動），以及依往來頻率排名的自動完成。

## 範圍（獨佔）

- `src/MailDesk.Presentation/Compose/Recipients/**`（新建）：欄位與三欄協調的 ViewModel、自動完成的 ViewModel、資源檔 `RecipientStrings`。
- `src/MailDesk.Core/Compose/Recipients/**`（新建）：自動完成的來源介面（例如 `IRecipientSuggestions.FindAsync(帳號, 前綴, 數量)`）。
- `src/MailDesk.Infrastructure/Storage/Recipients/**`：只新增實作上述介面的配接器（包裝既有的 `IRecipientHistoryReader`）與註冊方法；不改既有的類別。
- `src/MailDesk.DesignSystem/Mail/**`：只新增收件者輸入控制項需要的樣式與元件（例如 `RecipientInput` 的範本），以及對 `RecipientChip` 向後相容的增加（例如不合法狀態的樣式）；Gallery 頁面加一頁展示各種狀態（`tools/MailDesk.Gallery`，只新增頁面）。
- `src/MailDesk.Desktop/Compose/Recipients/**`（新建）：控制項的轉接（按鍵、拖放、剪貼簿、彈出的自動完成清單，彈出層的作法依 ADR-0012，因為撰寫檢視中有 WebView2）。
- 測試：`tests/MailDesk.Presentation.Tests/Compose/Recipients/**`、`tests/MailDesk.DesignSystem.Tests/**`（控制項）、`tests/MailDesk.Infrastructure.Tests/Storage/Recipients/**`（只新增配接器的測試）。

## 內容

依規格 7.11 第 1 ～ 7 點：位址標記、斷詞、解析（使用 P07-04 的解析器）、跨欄位唯一與拖曳移動、鍵盤編修、自動完成（帳號是草稿目前的帳號；身分為空時跨所有帳號查詢並合併、依排名分數排序、同一位址只出現一次）、UI Automation。另外：

1. 欄位的 ViewModel 公開位址清單（加入、移除、取代、整欄設定）與變動事件，撰寫的 ViewModel（P07-07）用它讀寫草稿；變動事件分出「使用者的修改」（使草稿成為已修改）與「程式設定」。
2. 副本與密件副本的顯示與收起（規格 7.10 第 1 點）由三欄協調的 ViewModel 提供狀態（是否顯示、展開命令、清空後 Backspace 收起）。
3. 組字期間：不斷詞、不開啟自動完成、Enter 與 Tab 交給輸入法（WPF 的 TextBox 在組字中的事件判斷，參考既有的按鍵解析如何得知組字狀態）。
4. 貼上：剪貼簿的文字依解析加入多個標記；應用程式內複製的標記（自訂的剪貼簿格式加文字）保留名稱。
5. 不合法的標記以錯誤樣式與朗讀表達，不只用顏色（加圖示或文字）。

## 驗收條件

- ViewModel 測試：斷詞（`,`、`;`、合法位址後的空白、Enter、Tab、失去焦點）、解析（四種格式、混合分隔字元、無法解析的片段成為不合法的標記）、去重（同一欄與跨欄位，不分大小寫）、拖曳移動（從一欄移到另一欄、不複製）、鍵盤（Backspace 選取再刪除、左右移動選取、Shift 延伸、Delete、F2 編輯並拆成多個）、組字期間不斷詞、自動完成（排名、去重偏好有名稱者、排除已在草稿中的位址、上下鍵與 Enter、Esc 關閉、兩個字元或一個中日韓字元才查詢、過時的查詢結果不覆蓋較新的輸入）。
- 控制項測試：UI Automation 的名稱、角色與叫用、移除的模式；標記的朗讀；不合法狀態不只用顏色。
- Gallery 頁面在淺色、深色、高對比與兩種密度下的截圖（用既有的 Gallery 截圖指令，它只擷取 Gallery 視窗自己的畫面；不需要前景時才執行，需要時在回報中列出指令由 Main 執行）。
- 你打算的端對端情境（鍵盤與貼上操作）列在回報中，由 Main 在整合後執行。
- 相關測試、`Build,Format`、架構測試通過。

## 禁止事項

- 不在平行階段執行桌面端對端測試、不送出作業系統層級的輸入。
- 不修改既有的收件者歷史計算。
