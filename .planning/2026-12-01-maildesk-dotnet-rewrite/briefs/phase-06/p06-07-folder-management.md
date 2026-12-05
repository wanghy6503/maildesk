# P06-07 資料夾與標籤管理（建議 Effort：high）

先讀 `briefs/phase-06/common.md`（共同規則與 Wave 3 的分工）、`briefs/phase-06/w2-wave1-api.md` 與 `briefs/phase-06/w3-wave2-api.md`，再讀本說明。

## 目標

實作規格 6.14（資料夾與標籤管理的全部七點）、6.7 第 5 點（全部標為已讀）、6.15 命令表的 `folder.*` 與第 1 點、第 3、4 點的「建立『名稱』並移動」與「建立並套用」列、第 7 點的資料夾窗格右鍵選單、第 15 點中刪除資料夾與清空的確認。建立、更名、刪除需要連線，由帳號的同步執行者立即執行，不進操作日誌、不能復原；指定用途只改本機；清空與全部標為已讀是日誌中的操作。

## 範圍（只修改這些）

- **Core**：新檔 `src/MailDesk.Core/Operations/FolderManagement.cs`（或同目錄的幾個新檔）：介面層使用的服務介面（建議名稱 `IFolderManagement`）、可用性需要的事實、不可用的原因列舉、純邏輯的可用性判斷與名稱檢查。這是你定義的新契約，文件註解要寫清楚每個方法的前置條件、成功時的狀態與失敗的方式（哪些以例外、哪些以結果表示）。
- **Infrastructure**：
  - `Protocols/Imap/`：新檔（建議 `ImapSession.Folders.cs`）的 CREATE、RENAME、DELETE 與建立之後取得單一資料夾的 LIST；`ImapErrorClassifier` 加入這些命令的回應碼（`[ALREADYEXISTS]`、`[NONEXISTENT]`、`[CANNOT]`、`[NOPERM]` 等）。
  - `Sync/`：執行者立即執行的資料夾命令（建議新檔 `AccountSyncActor.Folders.cs`）與到達它的入口（`IAccountSyncActor` 加一個方法、監督者以帳號找到執行者）。只在接上入口所需的地方修改 `AccountSyncActor.cs` 的迴圈；不改 `AccountSyncActor.Operations.cs`。
  - `Storage/Mail/`：集合的更名（建議 `MailStore.RenameCollection`：更新該集合與所有下層同種類集合的路徑，識別碼不變），放在 `MailStore.Collections.cs` 或新的部分類別檔。
  - `IFolderManagement` 的實作與它的 `Add…()` 註冊方法（建議放在 `Infrastructure/Folders/` 或 `Storage/Operations/` 的新檔）。清空與全部標為已讀以 `OperationLog` 寫入批次與操作；全部標為已讀需要策略時，可以在 `MailOperations` 加一個內部方法重用它的事實讀取與策略（最小修改，回報中說明）。
- **Presentation**：新目錄 `src/MailDesk.Presentation/Folders/`（命令的執行者與可用性、名稱輸入、指定用途、清空與刪除的確認、全部標為已讀的回饋、資料夾窗格的右鍵選單）；`Commands/CommandIds.cs`、`CommandStrings*.resx`、`ShortcutTemplates.cs` 加入 `folder.*`；`Operations/MovePickerViewModel.cs`、`LabelPickerViewModel.cs`（與它們的 View）加入建立列。介面文字放在新的 `FolderManagementStrings*.resx`。
- **Desktop**：資料夾窗格的右鍵選單與命令的作用對象（`FolderPaneView`）、名稱輸入與指定用途的覆蓋介面、接線。
- **測試**：`tests/MailDesk.Core.Tests`、`tests/MailDesk.Infrastructure.Tests`（`Protocols/`、`Storage/`、`Sync/` 的新檔）、`tests/MailDesk.Integration.Tests/Folders/`（新）、`tests/MailDesk.Presentation.Tests`。

## 要點

1. **立即執行**（6.14 第 1 點）：建立、更名、刪除由同步執行者在命令連線上執行，排在操作日誌之後、同步的步驟之前；介面等待結果並顯示進度。帳號不是同步中或已同步時不可用，原因是帳號的狀態（沿用 `AccountStatusText` 的說法）。執行中連線中斷或逾時：結果不明，回報失敗並排定列出資料夾，讓下一次 LIST 決定實際的狀態（不自動重做）。
2. **建立**（6.14 第 2 點）：最上層或某個資料夾之下；名稱不得為空、不得含帳號的分隔字元、不得與同一層的項目相同（不分大小寫）。完整路徑是上層路徑加分隔字元加名稱，最上層時加上個人命名空間的前綴（`ImapSession` 已讀取 `PersonalNamespaces`）。`CREATE` 成功後以 LIST 取得伺服器實際的名稱與屬性，在一個交易中新增集合（使用標籤的帳號為標籤，沿用 `FolderClassifier` 與 `MailStore.UpsertCollection`）。伺服器回應已經存在時，列出資料夾後視同成功並傳回那個集合。
3. **更名**（第 3 點）：只改最後一段名稱，規則同建立；`RENAME` 成功後在一個交易中更新該集合與所有下層集合的路徑，識別碼不變，所以日誌中以它為來源、目的地或標籤的操作不受影響（要有測試：更名之後，以它為目的地的等待中搬移仍然完成）。收件匣與有角色的資料夾不能更名。伺服器在更名後改變了 UIDVALIDITY 時，交給下一次同步的世代重設處理，不另外處理。
4. **刪除**（第 4 點）：有角色的、有下層資料夾的、或是未結束操作的來源、目的地或標籤的，不能刪除，原因分別說明（最後一項要讀日誌，介面在開啟確認之前查詢；服務在執行前再檢查一次）。確認對話框說明其中的郵件會從伺服器上刪除（使用標籤的帳號：郵件只去掉這個標籤）。`DELETE` 成功後依 4.9 第 5 點以 `MailStore.DeleteCollection` 刪除集合。
5. **指定用途**（第 5 點）：不使用標籤的帳號為寄件備份、草稿、封存、垃圾郵件、垃圾桶指定資料夾或取消指定，只改本機（`MailStore.AssignRole`，原本持有該角色的集合改為一般）。**取消指定**（Wave 3 開始前定案）：該資料夾改為一般、角色來源維持使用者指定，所以之後的偵測不會把角色還給它（使用者說了「這不是寄件備份」）。收件匣不能指定；使用標籤的帳號不能指定（命令不可用並說明原因）。**驗收重點：使用者指定的角色不被之後的同步覆蓋**（以 Dovecot 的特殊用途屬性測試：指定、重新列出資料夾、角色不變）。
6. **清空**（第 6 點）：只有垃圾桶與垃圾郵件；清空資料夾的操作（`EmptyFolderIntent`，上界是檢查點的下一個 UID 減一，目標是上界以內的已確認副本），批次的動作名稱是 `EmptyFolder`、來源是使用者、不能復原；需要確認（6.15 第 15 點）；可以在離線時排入；資料夾沒有同步檢查點或沒有郵件時不可用。
7. **全部標為已讀**（6.7 第 5 點）：作用對象是資料夾窗格的項目（資料夾、標籤或跨帳號檢視）；集合中每封本機已知的未讀郵件依 6.7 第 1 點標為已讀，跨帳號檢視作用在範圍內每個帳號的對應集合；一個批次、可以復原（`IUndoHistory.Push(MailActionKind.MarkRead, outcome)`），回饋沿用 P06-06 的短暫通知。量測：一萬封郵件的資料庫中有 2,000 個未讀討論串時寫入交易的耗時，記錄在回報中。
8. **選擇器的建立列**（6.15 第 3、4 點）：移動選擇器輸入的名稱與作用對象帳號中的任何項目都不相同時，最後一列是「建立『名稱』並移動」：在最上層建立（需要連線），成功後移動；標籤選擇器同樣有「建立並套用」（建立標籤，成功後加上）。帳號不能建立時這一列停用並說明原因；建立失敗時選擇器保持開啟、就地顯示錯誤。全程可用鍵盤操作。
9. **命令**（6.15 命令表與第 1 點）：`folder.markAllRead`、`folder.create`（Outlook 範本 Ctrl+Shift+E；作用對象是帳號節點時建立在最上層）、`folder.rename`（F2）、`folder.delete`（Delete，在導覽作用域遮蔽視窗作用域的 `mail.delete`）、`folder.empty`、`folder.assignRole`。作用對象是資料夾窗格的項目（2.6）；可用性與原因由 Core 的純邏輯判斷，命令列、右鍵選單與命令面板顯示同一個原因。
10. **資料夾窗格的右鍵選單**（6.15 第 7 點）：全部標為已讀；新增資料夾、重新命名、刪除資料夾；清空（垃圾桶、垃圾郵件）；指定用途。帳號節點只有新增資料夾（建立在最上層），跨帳號檢視只有全部標為已讀；對這種項目不適用的命令不顯示，適用但目前不可用的停用並可取得原因。右鍵選單鍵與 Shift+F10 可以開啟（P06-06 修正過清單右鍵選單打不開的問題，資料夾窗格要避免同樣的錯誤：直接處理開啟事件並開啟選單）。
11. **回饋與錯誤**：名稱的驗證錯誤就地顯示在輸入旁（2.8）；伺服器的失敗在對話框中就地顯示原因並允許修改後重試，不只靠短暫通知；成功時以短暫通知說明（例如「已建立資料夾」），朗讀沿用 `IAnnouncer`。日誌只記錄帳號代碼與資料夾識別碼，不記錄資料夾名稱與路徑。

## 驗收條件

1. **對 Dovecot 的整合測試**（經由同步執行者，斷言伺服器與資料庫）：建立最上層與巢狀資料夾；伺服器回應已經存在視同成功；更名更新下層的路徑、識別碼不變、以它為目的地的等待中搬移在更名後仍然完成；刪除；有角色、有下層、被未結束操作使用的資料夾不能刪除；**使用者指定的角色在重新列出資料夾之後不被覆蓋**、取消指定之後偵測也不還給它；清空只刪除上界以內的郵件、整個過程沒有一般 EXPUNGE（有 UIDPLUS 時）；全部標為已讀與它的復原；帳號不是同步中或已同步時不執行任何命令。
2. 重播測試或工作階段層的測試：CREATE、RENAME、DELETE 的命令與 `[ALREADYEXISTS]`、`[NONEXISTENT]`、`NO` 等回應的分類；使用標籤的帳號建立的是標籤。
3. Core 的表格化測試：每個命令在每種資料夾（收件匣、各種角色、一般、標籤、有下層、跨帳號檢視、帳號節點）與帳號狀態下的可用性與原因；名稱檢查。
4. Presentation 測試：`folder.*` 命令的定義、範本、可用性與原因；Delete 在導覽作用域遮蔽 `mail.delete`；名稱輸入、刪除與清空的確認（預設按鈕是取消、按鈕文字說明結果）、指定用途；選擇器的建立列（出現的條件、停用的原因、失敗時保持開啟）；資料夾窗格的右鍵選單項目與鍵盤開啟；全程可用鍵盤操作。
5. `Build,Format`、架構測試、`MailDesk.Core.Tests`、`MailDesk.Infrastructure.Tests` 的相關命名空間、`MailDesk.Presentation.Tests`、`MailDesk.Integration.Tests` 的 `Folders`、`Operations`、`Sync` 全部通過。
6. 回報中列出整合後要寫的桌面端對端情境（例如以右鍵選單建立、更名、刪除資料夾並斷言 Dovecot；移動選擇器的「建立並移動」）。

## 注意

- 規格 6.14 第 1 點說資料夾命令不進入日誌：不要為了離線排入而把它們寫進 `operation`。
- 同步的列出資料夾（`FolderListingWriter`）不改；建立之後的寫入沿用 `UpsertCollection`，讓之後的 LIST 認得同一個路徑。
- Gmail 無法以 Dovecot 測試標籤；標籤的建立、更名、刪除以重播測試與工作階段層的測試涵蓋，並在回報中標明未以真實 Gmail 驗證。
