using MailDesk.Core.Accounts;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;

namespace MailDesk.Infrastructure.Protocols.Imap;

/// <summary>遠端搜尋的命令：在開啟的資料夾以任意條件搜尋 UID。</summary>
public sealed partial class ImapSession
{
    /// <summary>
    /// 在開啟的資料夾執行 <c>UID SEARCH &lt;條件&gt;</c>（伺服器有 ESEARCH 時是 <c>UID SEARCH RETURN (ALL)</c>）。
    /// 條件含有非 ASCII 的文字時，MailKit 加上 <c>CHARSET UTF-8</c>（已啟用 UTF8=ACCEPT 時直接以 UTF-8 送出）。
    /// 使用標籤的帳號可以用 <see cref="SearchQuery.GMailRawSearch"/> 送出 <c>X-GM-RAW</c>。
    /// </summary>
    /// <remarks>
    /// 伺服器以 <c>NO [BADCHARSET]</c> 拒絕 UTF-8 時，MailKit 會自動以 US-ASCII 再送一次，非 ASCII 的字元在那裡已經變成問號，
    /// 結果是另一個查詢；所以這次搜尋中看到 <c>[BADCHARSET]</c> 就捨棄結果，回報不支援。
    /// </remarks>
    /// <param name="query">搜尋條件。</param>
    /// <param name="cancellationToken">取消；命令進行中取消會中斷連線。</param>
    /// <returns>
    /// 符合的 UID，由大到小、不重複。伺服器回應 <c>[MESSAGELIMIT]</c> 時是它實際搜尋的部分，不另外標示：
    /// 遠端搜尋只用結果決定要把哪些郵件帶進本機，少了一部分不會造成錯誤的推論。
    /// </returns>
    /// <exception cref="MailErrorException">
    /// 失敗；伺服器不支援 UTF-8 字元集時是帶有 <c>[BADCHARSET]</c> 回應碼的 <see cref="MailErrorReason.CommandRejected"/>
    /// （以 <see cref="ImapErrorClassifier.HasResponseCode"/> 判斷），連線仍然可以使用。
    /// </exception>
    /// <exception cref="InvalidOperationException">沒有開啟資料夾。</exception>
    public Task<IReadOnlyList<uint>> SearchAsync(SearchQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        IMailFolder folder = RequireFolder();
        return RunAsync<IReadOnlyList<uint>>(
            ImapOperation.Search,
            async ct =>
            {
                IList<UniqueId> found;
                try
                {
                    found = await folder.SearchAsync(query, ct);
                }
                catch (ImapCommandException) when (_observer.Saw(BadCharset))
                {
                    throw UnsupportedCharset();
                }

                if (_observer.Saw(BadCharset))
                {
                    throw UnsupportedCharset();
                }

                return [.. found.Where(uid => uid.IsValid).Select(uid => uid.Id).Distinct().OrderDescending()];
            },
            cancellationToken);
    }

    private const string BadCharset = "BADCHARSET";

    private static MailErrorException UnsupportedCharset() =>
        new(ImapErrorClassifier.ClassifyResponse(ImapOperation.Search, bad: false, [BadCharset]));
}
