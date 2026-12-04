namespace MailDesk.Presentation.Reading;

/// <summary>
/// 附件寫到磁碟與交給系統開啟：外觀層實作，閱讀區只決定「要存什麼、存去哪一類位置」。
/// </summary>
/// <remarks>
/// <para>
/// 寫入的實作必須：確認完整路徑在目的地資料夾之內、同名時加上編號而不覆寫，並在寫完之後加上
/// 網際網路區域的來源標記。寫到一半被取消或失敗時不留下檔案。
/// </para>
/// <para>所有方法都在介面執行緒上呼叫。</para>
/// </remarks>
public interface IAttachmentFiles
{
    /// <summary>讓使用者選擇另存新檔的位置；取消時為 <see langword="null"/>。</summary>
    /// <param name="suggestedName">建議的檔名，已經過淨化。</param>
    string? ChooseSaveFile(string suggestedName);

    /// <summary>讓使用者選擇「全部另存」的資料夾；取消時為 <see langword="null"/>。</summary>
    string? ChooseSaveFolder();

    /// <summary>開啟用的暫存資料夾（設定檔目錄之下，隨機名稱）；啟動時清掉超過一天的。</summary>
    string CreateOpenFolder();

    /// <summary>
    /// 在 <paramref name="folder"/> 中以 <paramref name="fileName"/> 建立檔案並寫入；同名時加上編號。
    /// </summary>
    /// <returns>實際寫入的完整路徑。</returns>
    Task<string> WriteAsync(string folder, string fileName, Func<Stream, CancellationToken, Task> write, CancellationToken cancellationToken);

    /// <summary>以指定的完整路徑寫入（另存新檔已經選好位置）。</summary>
    Task WriteToAsync(string path, Func<Stream, CancellationToken, Task> write, CancellationToken cancellationToken);

    /// <summary>以系統的預設程式開啟一個檔案路徑，不經過命令列直譯；成功交給系統時為 <see langword="true"/>。</summary>
    bool Open(string path);
}
