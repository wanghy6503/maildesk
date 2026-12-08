# P13-02 vCard 引擎（Effort：high）

先讀 `briefs/phase-13/common.md`。

## 目標

建立聯絡人的完整欄位模型與 vCard 3.0／4.0 的保留式讀寫：解析成逐行的模型、對應到欄位、只改動變更的欄位地寫回、產生新卡片、讀寫以資源表示的群組卡片。下一批的「通訊錄儲存與同步協調」（P13-03a）與介面（P13-05）都建立在你的型別上。

## 規格

第 16.3 節（欄位）、16.4（原文與保留式寫回）、16.10 第 2 點（CardDAV 群組的兩種形式）、10.6 第 3 點（R1 的匯入匯出規則，必須繼續成立）。

## 獨佔的範圍

- `src/MailDesk.Core/Contacts/`：新增檔案（完整欄位模型）；可以為既有的 `ContactFields` 加上與新模型互轉的方法，但**不改變既有型別的公開成員的意義**（R1 的介面與儲存仍使用 `ContactFields`，由 P13-03a 與 P13-05 替換）。
- `src/MailDesk.Infrastructure/Contacts/VCard/`（新資料夾）；既有的 `src/MailDesk.Infrastructure/Contacts/VCardReader.cs`、`VCardWriter.cs` 可以改為以新的引擎實作，但它們的公開行為（`StorageContactBook` 的匯入與匯出使用）不變。
- 測試：`tests/MailDesk.Core.Tests/Contacts/`、`tests/MailDesk.Infrastructure.Tests/Contacts/VCard/`（新）；既有的 `VCardTests`、`ContactTransferTests` 必須繼續通過。
- 不改 `StorageContactBook`、資料庫、介面。

## 要做的事

1. **欄位模型**（Core，不可變的 record，值相等）：規格 16.3 第 1 點的每個欄位。建議的形狀（可以調整，回報時說明）：`ContactCard`（`DisplayName`、`ContactName Name`（前綴、名、中間名、姓、後綴）、`Nickname`、`IReadOnlyList<ContactEmail>`（`Address`、`ContactEmailKind`）、`IReadOnlyList<ContactPhone>`（`Number`、`ContactPhoneKind`）、`IReadOnlyList<ContactPostalAddress>`（街道、城市、州或省、郵遞區號、國家、種類）、`IReadOnlyList<string> Urls`、`Organization`、`Department`、`JobTitle`、`ContactBirthday?`（年份可以沒有）、`Note`、`HasPhoto`）。
   - `Normalize()`（16.3 第 3 點）。
   - 16.3 第 2 點的顯示名稱推導（依傳入的文化決定中文或西式的順序；不讀目前的執行緒文化）。
   - **變更的欄位**：一個旗標列舉 `ContactCardFields`（每個欄位一個旗標）與 `ContactCard.ChangedFields(ContactCard other)`；以及「在另一份欄位上套用指定欄位的值」`ContactCard.With(ContactCard source, ContactCardFields fields)`。P13-03a 以這兩個實作 16.9 第 2、4 點（合併、衝突時重新套用）。
   - 與 `ContactFields` 互轉（R1 的六個欄位對應到新模型；反向時多出的欄位丟棄）。
2. **逐行模型**（Infrastructure）：`VCardDocument`——解析出版本與屬性的序列，每個屬性保留群組前綴、名稱、參數（名稱與值的原文）、值的原文；處理折行、跳脫、Quoted-Printable、字元集與 10.6 第 3 點的編碼備援（沿用既有讀取器的作法）。輸出時沒有被修改的屬性逐字輸出原本的行（含原本的折行方式可以改為 75 位元組重新折行，但內容不變）。一個檔案多張卡片時可以分開。
3. **對應與寫回**：
   - `Read(document) → ContactCard`（加上 `UID`、是否為群組卡片、群組成員）。
   - `Apply(document, ContactCard before, ContactCard after) → document`：只改動 `before` 與 `after` 不同的欄位對應的屬性；規則見 16.4 第 2 點（保留未知參數、刪除值時刪除整個屬性與只屬於它的群組前綴的伴隨屬性、`FN` 與 `N` 的同步、`VERSION` 緊接 `BEGIN`、維持原文的版本、CRLF、75 位元組折行不切斷字元）。
   - `Create(ContactCard, version) → text`：帶 `UID`（以注入的亂數來源產生 UUID，測試可以固定）與 `PRODID:-//MailDesk//Contacts//EN`。
   - 3.0 與 4.0 的差異：`TYPE` 參數的寫法、`BDAY` 沒有年份的寫法（3.0 用 `--MMDD` 或 Apple 的 `X-APPLE-OMIT-YEAR`，讀兩者；寫入時 4.0 用 `--MMDD`、3.0 用 `X-APPLE-OMIT-YEAR=1604` 與 `1604-MM-DD`，若你查證後有更好的相容寫法在回報中說明）、`KIND`。
4. **群組卡片**：讀寫 vCard 4 的 `KIND:group` 加 `MEMBER:urn:uuid:<UID>`，以及 Apple 的 `X-ADDRESSBOOKSERVER-KIND:group` 加 `X-ADDRESSBOOKSERVER-MEMBER:urn:uuid:<UID>`：取得名稱與成員的 `UID`；改名、加入與移出成員時保留其他屬性；新的群組卡片以指定的形式產生。
5. **無法解讀**：輸入超過 1 MB、沒有 `BEGIN:VCARD`／`END:VCARD`、或結構錯誤時傳回明確的失敗結果（不擲出未分類的例外），讓呼叫端依 16.4 第 4 點保留原文。

## 驗收條件

- 往返測試（解析後不修改直接輸出，內容逐屬性相等）：3.0 與 4.0、多值屬性（多個 `EMAIL`、`TEL`、`ADR`）、群組前綴與 `X-ABLabel`、未知屬性與參數、`PHOTO`（內嵌與網址）、`CATEGORIES`、折行（含多位元組字元的邊界）、跳脫（`\,`、`\;`、`\n`）、Quoted-Printable 與字元集（2.1 的寫法）。
- 寫回測試：每一種欄位的新增、修改、刪除只改動對應的屬性，其他行不變（以「輸出的屬性清單只差預期的幾行」斷言）；刪除帶群組前綴的位址時伴隨的 `X-ABLabel` 一起刪除；修改有未知參數的電話保留參數。
- 新卡片與群組卡片的產生與讀回；兩種群組形式的讀取與修改。
- 欄位模型：正規化、顯示名稱的推導（中文與英文）、`ChangedFields` 與 `With` 的表格化測試、與 `ContactFields` 的互轉。
- 既有的 `VCardTests`、`ContactTransferTests` 通過；架構測試通過。
- 指令：`dotnet test --project tests/MailDesk.Core.Tests --filter-namespace "*Contacts*"`、`dotnet test --project tests/MailDesk.Infrastructure.Tests --filter-namespace "*Contacts*"`、架構測試、`check.ps1 -Check Build,Format`。
