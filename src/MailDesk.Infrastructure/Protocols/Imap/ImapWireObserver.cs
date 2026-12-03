using System.Globalization;
using System.Text;
using MailKit;

namespace MailDesk.Infrastructure.Protocols.Imap;

/// <summary>伺服器的一個狀態回應（OK、NO、BAD、BYE、PREAUTH）與它的回應碼原子。</summary>
/// <param name="Tagged">是命令的結果（tagged），不是未經請求的 <c>*</c> 回應。</param>
/// <param name="Status">狀態，大寫。</param>
/// <param name="Code">回應碼的原子，大寫，例如 <c>MESSAGELIMIT</c>；沒有回應碼時為 <see langword="null"/>。</param>
internal readonly record struct ObservedStatus(bool Tagged, string Status, string? Code);

/// <summary>
/// 觀察 IMAP 連線上伺服器送來的原始資料，取得 MailKit 沒有公開的資訊：歡迎訊息，以及每個狀態回應的回應碼。
/// MailKit 不公開成功（OK）回應的回應碼，也不公開驗證失敗的回應碼，但部分結果（<c>[MESSAGELIMIT]</c>）與
/// 驗證失敗的種類（<c>[AUTHENTICATIONFAILED]</c>、<c>[UNAVAILABLE]</c>）都靠它們分辨。這裡只解讀回應的結構
/// （tag、狀態與方括號中的原子），不解讀給人看的文字。literal 的內容依宣告的長度略過，不會被誤認為回應。
/// 同時把資料轉交給協定紀錄（開啟時）。
/// </summary>
internal sealed class ImapWireObserver(IProtocolLogger? protocolLog) : IProtocolLogger
{
    /// <summary>每個回應只需要開頭來判斷是不是狀態回應；tag、狀態與回應碼原子都很短。</summary>
    private const int HeadLength = 160;

    private readonly Lock _lock = new();
    private readonly List<ObservedStatus> _statuses = [];
    private readonly List<byte> _head = new(HeadLength);
    private long _literalRemaining;
    private string? _greeting;

    // 行尾的 literal 宣告（{n}）以逐位元組的狀態辨識：-1 表示目前不在宣告中，否則是已讀到的長度
    private long _declared = -1;
    private bool _declarationClosed;

    public IAuthenticationSecretDetector? AuthenticationSecretDetector
    {
        get => protocolLog?.AuthenticationSecretDetector;
        set
        {
            if (protocolLog is not null)
            {
                protocolLog.AuthenticationSecretDetector = value;
            }
        }
    }

    /// <summary>伺服器的第一個回應；還沒收到時為 <see langword="null"/>。</summary>
    public string? Greeting
    {
        get
        {
            lock (_lock)
            {
                return _greeting;
            }
        }
    }

    /// <summary>開始一個命令之前呼叫：清除之前看到的狀態回應。</summary>
    public void BeginCommand()
    {
        lock (_lock)
        {
            _statuses.Clear();
        }
    }

    /// <summary>從上一次 <see cref="BeginCommand"/> 以來，是否有狀態回應帶著指定的回應碼。</summary>
    public bool Saw(string code)
    {
        lock (_lock)
        {
            return _statuses.Any(s => string.Equals(s.Code, code, StringComparison.Ordinal));
        }
    }

    /// <summary>從上一次 <see cref="BeginCommand"/> 以來，所有帶回應碼的 NO、BAD 與命令結果的回應碼，依收到的順序。</summary>
    public IReadOnlyList<string> FailureCodes()
    {
        lock (_lock)
        {
            return [.. _statuses.Where(s => s.Code is not null && (s.Tagged || s.Status is "NO" or "BAD")).Select(s => s.Code!)];
        }
    }

    public void LogConnect(Uri uri) => protocolLog?.LogConnect(uri);

    public void LogClient(byte[] buffer, int offset, int count) => protocolLog?.LogClient(buffer, offset, count);

    public void LogServer(byte[] buffer, int offset, int count)
    {
        protocolLog?.LogServer(buffer, offset, count);
        lock (_lock)
        {
            Observe(buffer.AsSpan(offset, count));
        }
    }

    public void Dispose() => protocolLog?.Dispose();

    private void Observe(ReadOnlySpan<byte> data)
    {
        int index = 0;
        while (index < data.Length)
        {
            if (_literalRemaining > 0)
            {
                int skip = (int)Math.Min(_literalRemaining, data.Length - index);
                _literalRemaining -= skip;
                index += skip;
                continue;
            }

            byte value = data[index++];
            if (value != (byte)'\n')
            {
                if (_head.Count < HeadLength)
                {
                    _head.Add(value);
                }

                TrackDeclaration(value);
                continue;
            }

            // 行尾宣告了 literal：接下來的位元組是內容，內容之後同一個回應繼續，所以行首保留
            long literal = _declarationClosed ? _declared : -1;
            _declared = -1;
            _declarationClosed = false;
            if (literal >= 0)
            {
                _literalRemaining = literal;
                continue;
            }

            CompleteResponse();
        }
    }

    /// <summary>追蹤行尾的 <c>{n}</c>（後面可以接 CR）；之後出現任何其他位元組都讓宣告失效，所以只採用在行尾的宣告。</summary>
    private void TrackDeclaration(byte value)
    {
        if (value == (byte)'{')
        {
            _declared = 0;
            _declarationClosed = false;
        }
        else if (_declared >= 0 && !_declarationClosed && value is >= (byte)'0' and <= (byte)'9' && _declared < long.MaxValue / 10)
        {
            _declared = (_declared * 10) + (value - '0');
        }
        else if (_declared >= 0 && !_declarationClosed && value == (byte)'}')
        {
            _declarationClosed = true;
        }
        else if (!(_declarationClosed && value == (byte)'\r'))
        {
            _declared = -1;
            _declarationClosed = false;
        }
    }

    private void CompleteResponse()
    {
        string line = Encoding.Latin1.GetString([.. _head]).TrimEnd('\r');
        _head.Clear();
        _greeting ??= line;

        string[] parts = line.Split(' ', 3);
        if (parts.Length < 2 || parts[0] == "+")
        {
            return;
        }

        string status = parts[1].ToUpperInvariant();
        if (status is not ("OK" or "NO" or "BAD" or "BYE" or "PREAUTH"))
        {
            return;
        }

        string? code = null;
        if (parts.Length == 3 && parts[2].StartsWith('['))
        {
            int end = parts[2].IndexOfAny([' ', ']']);
            if (end > 1)
            {
                code = parts[2][1..end].ToUpper(CultureInfo.InvariantCulture);
            }
        }

        _statuses.Add(new ObservedStatus(parts[0] != "*", status, code));
    }
}
