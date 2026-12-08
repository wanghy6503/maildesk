using System.Net.Http.Headers;
using System.Text;

namespace MailDesk.Infrastructure.Dav;

/// <summary>
/// DAV 請求的驗證。每個通過來源檢查的請求都向它要一次驗證標頭，所以 access token 更新之後，下一個請求就使用新的權杖；
/// 伺服器拒絕時（401）由呼叫端決定是否取得新的權杖再試。<see cref="ToString"/> 不輸出任何帳密。
/// </summary>
public abstract class DavAuthentication
{
    /// <summary>以使用者名稱與密碼（或應用程式密碼）做 HTTP Basic 驗證。</summary>
    /// <exception cref="ArgumentException">使用者名稱是空的或含有冒號（Basic 驗證無法表示）。</exception>
    public static DavAuthentication Basic(string userName, string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(userName);
        ArgumentNullException.ThrowIfNull(password);
        if (userName.Contains(':', StringComparison.Ordinal))
        {
            throw new ArgumentException("A user name for Basic authentication cannot contain a colon.", nameof(userName));
        }

        return new BasicAuthentication(Convert.ToBase64String(Encoding.UTF8.GetBytes(userName + ":" + password)));
    }

    /// <summary>以 access token 做 Bearer 驗證；<paramref name="accessToken"/> 在每個請求之前呼叫，由呼叫端快取與刷新。</summary>
    public static DavAuthentication Bearer(Func<CancellationToken, ValueTask<string>> accessToken)
    {
        ArgumentNullException.ThrowIfNull(accessToken);
        return new BearerAuthentication(accessToken);
    }

    /// <summary>這個請求使用的驗證標頭。</summary>
    public abstract ValueTask<AuthenticationHeaderValue> GetHeaderAsync(CancellationToken cancellationToken);

    public override string ToString() => "DAV authentication";

    private sealed class BasicAuthentication(string encoded) : DavAuthentication
    {
        public override ValueTask<AuthenticationHeaderValue> GetHeaderAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(new AuthenticationHeaderValue("Basic", encoded));
    }

    private sealed class BearerAuthentication(Func<CancellationToken, ValueTask<string>> accessToken) : DavAuthentication
    {
        public override async ValueTask<AuthenticationHeaderValue> GetHeaderAsync(CancellationToken cancellationToken)
        {
            string token = await accessToken(cancellationToken);
            if (string.IsNullOrEmpty(token))
            {
                throw new InvalidOperationException("The access token provider returned an empty token.");
            }

            return new AuthenticationHeaderValue("Bearer", token);
        }
    }
}
