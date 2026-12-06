namespace MailDesk.Core.Contacts;

/// <summary>
/// 本機聯絡人：各帳號的往來擷取（收件者歷史）加上手動建立的聯絡人，只存在這台電腦，不與任何通訊錄同步。
/// 所有方法都可以從任何執行緒呼叫；寫入完成之後才傳回。
/// </summary>
/// <remarks>
/// <para>
/// 清單以位址去重：同一個位址（不分大小寫）有手動聯絡人時只出現手動聯絡人；往來擷取的位址跨帳號合併為一列。
/// 一個位址最多屬於一個手動聯絡人，新增、編輯與匯入都維持這一點。
/// </para>
/// <para>
/// 往來擷取的項目唯讀，只能隱藏與取消隱藏；隱藏的位址不出現在清單（除非要求包含它們）與收件者的自動完成，
/// 收件者歷史本身不變。手動聯絡人不受隱藏影響。
/// </para>
/// </remarks>
public interface IContactBook
{
    /// <summary>手動聯絡人新增、修改、刪除、匯入，或位址隱藏與取消隱藏之後引發，在完成寫入的執行緒上；介面要自行轉到介面執行緒。</summary>
    event EventHandler? Changed;

    /// <summary>
    /// 聯絡人清單：依 <see cref="ContactSummary.Title"/>（目前文化、不分大小寫）、再依主要位址排列。
    /// </summary>
    /// <param name="search">搜尋文字（<see cref="ContactValidation.Matches"/>）；空白時不篩選。</param>
    /// <param name="includeHidden">也列出隱藏的往來擷取位址（<see cref="ContactSummary.IsHidden"/> 為真），供取消隱藏。</param>
    /// <param name="cancellationToken">取消讀取。</param>
    Task<IReadOnlyList<ContactSummary>> ListAsync(string search, bool includeHidden, CancellationToken cancellationToken = default);

    /// <summary>
    /// 一個項目的詳情：欄位、每個帳號的往來次數與近期往來的討論串（<see cref="ContactDetails.RecentThreads"/>）。
    /// </summary>
    /// <returns>
    /// 詳情；手動聯絡人已被刪除、或往來擷取的位址已不在任何帳號的收件者歷史中、或已有同位址的手動聯絡人時為 <see langword="null"/>。
    /// </returns>
    Task<ContactDetails?> GetDetailsAsync(ContactKey key, CancellationToken cancellationToken = default);

    /// <summary>新增一個手動聯絡人；欄位以 <see cref="ContactFields.Normalize"/> 的形式保存。</summary>
    /// <returns>新增的聯絡人。</returns>
    /// <exception cref="ContactValidationException">欄位不能保存（<see cref="ContactValidation.Validate"/> 的原因，或位址已屬於另一個手動聯絡人）；沒有寫入。</exception>
    Task<Contact> CreateAsync(ContactFields fields, CancellationToken cancellationToken = default);

    /// <summary>以新的欄位取代手動聯絡人的欄位。</summary>
    /// <returns>修改後的聯絡人。</returns>
    /// <exception cref="ContactValidationException">欄位不能保存；沒有寫入。</exception>
    /// <exception cref="KeyNotFoundException">聯絡人不存在（已被刪除）。</exception>
    Task<Contact> UpdateAsync(ContactId contact, ContactFields fields, CancellationToken cancellationToken = default);

    /// <summary>刪除手動聯絡人。它的位址如果在收件者歷史中，之後以往來擷取的項目出現。</summary>
    /// <returns>找到並刪除了聯絡人；已不存在時為 <see langword="false"/>。</returns>
    Task<bool> DeleteAsync(ContactId contact, CancellationToken cancellationToken = default);

    /// <summary>隱藏往來擷取的位址；已隱藏時不做任何事。</summary>
    /// <exception cref="ArgumentException">位址是空的。</exception>
    Task HideAsync(string address, CancellationToken cancellationToken = default);

    /// <summary>取消隱藏往來擷取的位址；沒有隱藏時不做任何事。</summary>
    /// <exception cref="ArgumentException">位址是空的。</exception>
    Task UnhideAsync(string address, CancellationToken cancellationToken = default);

    /// <summary>
    /// 匯入 vCard 3.0 或 4.0（也接受常見的 2.1 寫法）的基本欄位：<c>FN</c>、<c>N</c>、<c>EMAIL</c>、<c>TEL</c>、<c>ORG</c>、
    /// <c>TITLE</c>、<c>NOTE</c>；一個檔案可以有多張卡片，處理折行、跳脫、Quoted-Printable 與字元集。
    /// 卡片的任何位址已屬於某個手動聯絡人時合併到那個聯絡人（補上新的位址與電話，只填入原本空白的欄位，不覆寫既有的內容），
    /// 否則新增一個聯絡人；所以再次匯入同一個檔案不會建立重複。沒有合法位址的卡片略過。全部在一個交易中寫入。
    /// </summary>
    /// <param name="content">檔案的內容。有 BOM 時依 BOM 解碼；否則是合法的 UTF-8 時以 UTF-8 解碼，不是時以目前文化的 ANSI 字碼頁解碼；
    /// 屬性宣告的字元集優先。</param>
    /// <param name="cancellationToken">寫入開始之前取消時不寫入。</param>
    Task<ContactImportResult> ImportVCardAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default);

    /// <summary>
    /// 匯出為 vCard 3.0（UTF-8、CRLF、依 RFC 2426 跳脫與 75 個位元組折行），依清單的順序。
    /// 手動聯絡人匯出全部欄位；往來擷取的項目匯出名稱與位址。
    /// </summary>
    /// <param name="keys">要匯出的項目；<see langword="null"/> 時匯出清單中的全部（不含隱藏的位址）。已不存在的項目略過。</param>
    /// <param name="cancellationToken">取消讀取。</param>
    Task<ContactExport> ExportVCardAsync(IReadOnlyCollection<ContactKey>? keys, CancellationToken cancellationToken = default);
}
