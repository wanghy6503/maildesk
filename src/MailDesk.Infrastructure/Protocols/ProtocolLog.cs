using System.Globalization;
using System.Text;
using MailKit;

namespace MailDesk.Infrastructure.Protocols;

/// <summary>
/// 協定紀錄：把連線上往來的原始資料寫到一個檔案，供開發與問題診斷。預設不存在；命令列診斷以參數開啟時建立一個，
/// 註冊進相依注入容器，之後建立的每一條 IMAP 與 SMTP 連線都寫入它，每行標示連線與方向。
/// 驗證的內容（密碼、權杖）以遮罩取代；同一個方向連續的資料只記錄前 <see cref="MaxBytesPerRun"/> 位元組，
/// 之後記一行略過的位元組數，所以郵件內容與大量的摘要不會整份寫進檔案。
/// </summary>
public sealed class ProtocolLog : IDisposable
{
    /// <summary>同一個方向連續的資料最多記錄的位元組數。</summary>
    public const int MaxBytesPerRun = 4096;

    private readonly Stream _stream;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _lock = new();
    private int _connectionCount;
    private bool _disposed;

    /// <summary>寫入 <paramref name="stream"/>；釋放時一併釋放它。</summary>
    public ProtocolLog(Stream stream, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _stream = stream;
        _timeProvider = timeProvider;
    }

    /// <summary>開啟（或接續寫入）<paramref name="path"/>。</summary>
    public static ProtocolLog Open(string path, TimeProvider timeProvider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new ProtocolLog(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read), timeProvider);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _stream.Dispose();
        }
    }

    /// <summary>為一條新的連線建立紀錄器；<paramref name="protocol"/> 是行首標示的協定名稱，例如 <c>imap</c>。</summary>
    internal IProtocolLogger CreateConnection(string protocol) =>
        new ConnectionLogger(this, string.Create(CultureInfo.InvariantCulture, $"{protocol}-{Interlocked.Increment(ref _connectionCount)}"));

    private void Write(byte[] bytes)
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _stream.Write(bytes);
            _stream.Flush();
        }
    }

    private string Timestamp() =>
        _timeProvider.GetUtcNow().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>一條連線的紀錄器。MailKit 從讀寫連線的執行緒呼叫它，同一條連線同時只有一個命令，但仍以鎖保護狀態。</summary>
    private sealed class ConnectionLogger(ProtocolLog log, string label) : IProtocolLogger
    {
        private static readonly byte[] SecretMask = Encoding.ASCII.GetBytes("********");

        private readonly Lock _lock = new();
        private bool _clientRun;
        private bool _hasRun;
        private bool _midline;
        private long _runBytes;
        private long _omittedBytes;

        public IAuthenticationSecretDetector? AuthenticationSecretDetector { get; set; }

        public void LogConnect(Uri uri)
        {
            ArgumentNullException.ThrowIfNull(uri);
            lock (_lock)
            {
                EndRun();
                log.Write(Encoding.UTF8.GetBytes($"{log.Timestamp()} {label} connected to {uri}\r\n"));
            }
        }

        public void LogClient(byte[] buffer, int offset, int count) => Log(true, buffer, offset, count);

        public void LogServer(byte[] buffer, int offset, int count) => Log(false, buffer, offset, count);

        public void Dispose()
        {
            lock (_lock)
            {
                EndRun();
            }
        }

        private void Log(bool client, byte[] buffer, int offset, int count)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            ArgumentOutOfRangeException.ThrowIfNegative(count);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(offset + count, buffer.Length);
            lock (_lock)
            {
                if (!_hasRun || client != _clientRun)
                {
                    EndRun();
                    _hasRun = true;
                    _clientRun = client;
                }

                // 用戶端的資料一律交給遮罩偵測器，即使超過記錄的上限：偵測器依序追蹤驗證命令的狀態，漏看一段就會判斷錯誤
                byte[] data = client ? MaskSecrets(buffer, offset, count) : buffer.AsSpan(offset, count).ToArray();
                long allowed = Math.Max(0, MaxBytesPerRun - _runBytes);
                int logged = (int)Math.Min(allowed, data.Length);
                WriteLines(data.AsSpan(0, logged));
                _runBytes += data.Length;
                _omittedBytes += data.Length - logged;
            }
        }

        private byte[] MaskSecrets(byte[] buffer, int offset, int count)
        {
            IAuthenticationSecretDetector? detector = AuthenticationSecretDetector;
            if (detector is null)
            {
                return buffer.AsSpan(offset, count).ToArray();
            }

            var output = new List<byte>(count);
            int end = offset + count;
            int index = offset;
            while (index < end)
            {
                int start = index;
                while (index < end && buffer[index] != (byte)'\n')
                {
                    index++;
                }

                if (index < end)
                {
                    index++;
                }

                int position = start;
                foreach (AuthenticationSecret secret in detector.DetectSecrets(buffer, start, index - start))
                {
                    if (secret.StartIndex > position)
                    {
                        output.AddRange(buffer.AsSpan(position, secret.StartIndex - position));
                    }

                    output.AddRange(SecretMask);
                    position = secret.StartIndex + secret.Length;
                }

                if (index > position)
                {
                    output.AddRange(buffer.AsSpan(position, index - position));
                }
            }

            return [.. output];
        }

        private void WriteLines(ReadOnlySpan<byte> data)
        {
            if (data.IsEmpty)
            {
                return;
            }

            var output = new List<byte>(data.Length + 64);
            int index = 0;
            while (index < data.Length)
            {
                if (!_midline)
                {
                    output.AddRange(Encoding.ASCII.GetBytes($"{log.Timestamp()} {label} {(_clientRun ? "C" : "S")}: "));
                }

                int newline = data[index..].IndexOf((byte)'\n');
                int length = newline < 0 ? data.Length - index : newline + 1;
                output.AddRange(data.Slice(index, length));
                _midline = newline < 0;
                index += length;
            }

            log.Write([.. output]);
        }

        /// <summary>結束目前方向的連續資料：補上未完成的行，並記錄略過的位元組數。</summary>
        private void EndRun()
        {
            if (_midline)
            {
                log.Write("\r\n"u8.ToArray());
                _midline = false;
            }

            if (_omittedBytes > 0)
            {
                string line = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{log.Timestamp()} {label} {(_clientRun ? "C" : "S")}: [{_omittedBytes} more byte(s) not logged]\r\n");
                log.Write(Encoding.ASCII.GetBytes(line));
            }

            _runBytes = 0;
            _omittedBytes = 0;
        }
    }
}
