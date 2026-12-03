using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Protocols.Imap;

namespace MailDesk.Infrastructure.Sync;

/// <summary>同步執行者的三種連線。</summary>
public enum ImapConnectionPurpose
{
    /// <summary>命令連線：同步的所有步驟；下載連線無法建立時也執行下載。</summary>
    Command,

    /// <summary>IDLE 連線：只在收件匣（使用標籤的帳號為所有郵件）上 IDLE，只發出通知。</summary>
    Idle,

    /// <summary>下載連線：內文與附件的下載；需要時建立，閒置一段時間後關閉。</summary>
    Download,
}

/// <summary>建立同步執行者使用的 IMAP 連線。</summary>
public interface IImapSessionFactory
{
    /// <summary>連線到 <paramref name="settings"/> 的收信伺服器並完成驗證；失敗的方式與 <see cref="ImapConnector.ConnectAsync"/> 相同。</summary>
    /// <param name="settings">帳號的連線設定。</param>
    /// <param name="purpose">連線的用途；預設的實作不區分，只供診斷與測試。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="MailErrorException">無法建立連線。</exception>
    Task<ImapSession> ConnectAsync(AccountConnectionSettings settings, ImapConnectionPurpose purpose, CancellationToken cancellationToken);
}

/// <summary>以 <see cref="ImapConnector"/> 建立連線。</summary>
public sealed class ImapSessionFactory : IImapSessionFactory
{
    private readonly ImapConnector _connector;

    public ImapSessionFactory(ImapConnector connector)
    {
        ArgumentNullException.ThrowIfNull(connector);
        _connector = connector;
    }

    public Task<ImapSession> ConnectAsync(AccountConnectionSettings settings, ImapConnectionPurpose purpose, CancellationToken cancellationToken) =>
        _connector.ConnectAsync(settings, cancellationToken);
}
