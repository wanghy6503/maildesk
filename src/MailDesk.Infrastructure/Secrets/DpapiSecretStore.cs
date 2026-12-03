using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Profiles;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Secrets;

/// <summary>
/// 以 Windows DPAPI（目前使用者範圍）逐項加密的機密：每個機密是設定檔目錄 <c>secrets</c> 子目錄中的
/// <c>&lt;識別碼&gt;.bin</c> 一個檔案，目錄在第一次寫入時才建立。
/// </summary>
/// <remarks>
/// <para>
/// 加密的熵值包含識別碼，所以檔案被改名成另一個識別碼就解不開，一個機密不能被冒充成另一個。
/// 寫入先完整寫好同目錄的暫存檔並寫到磁碟，再以單一的改名換上：程序在任何時間點中斷，
/// 機密檔案不是舊的完整內容就是新的完整內容，殘留的暫存檔不影響讀取。
/// </para>
/// <para>
/// 只有 Windows 提供 DPAPI。這個型別標示為 Windows 專屬，在其他平台建構時擲出 <see cref="PlatformNotSupportedException"/>。
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed partial class DpapiSecretStore : ISecretStore
{
    private const string SecretExtension = ".bin";
    private const string TemporaryExtension = ".tmp";

    /// <summary>熵值的固定前綴，讓這裡的密文不能被其他同樣使用 DPAPI 的用途解開，反之亦然。</summary>
    private const string EntropyPrefix = "MailDesk secret ";

    /// <summary>取代機密檔案被拒絕時的重試間隔，合計不到一秒。</summary>
    private static readonly TimeSpan[] ReplaceRetryDelays =
    [
        TimeSpan.FromMilliseconds(25), TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(400),
    ];

    /// <summary>無法編碼或解碼時擲出例外，而不是悄悄換成替代字元改變了機密。</summary>
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly Lock _gate = new();
    private readonly string _directory;
    private readonly ILogger _logger;

    /// <exception cref="PlatformNotSupportedException">不是在 Windows 上執行。</exception>
    public DpapiSecretStore(ProfileLayout profile, ILogger<DpapiSecretStore> logger)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(logger);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Secrets are protected with Windows DPAPI, which is available only on Windows.");
        }

        _directory = profile.SecretsDirectory;
        _logger = logger;
    }

    public SecretId Create(string value)
    {
        SecretId id = SecretId.New();
        byte[] protectedBytes = Protect(id, value);
        lock (_gate)
        {
            Write(id, protectedBytes, overwrite: false);
        }

        SecretCreated(_logger, id.LogPrefix);
        return id;
    }

    public SecretReadResult Read(SecretId id)
    {
        byte[] protectedBytes;
        try
        {
            protectedBytes = File.ReadAllBytes(SecretPath(id));
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return SecretMissing.Instance;
        }

        byte[] plain;
        try
        {
            plain = ProtectedData.Unprotect(protectedBytes, Entropy(id), DataProtectionScope.CurrentUser);
        }
        catch (CryptographicException)
        {
            // 換了 Windows 使用者或電腦、檔案被改名或損毀：檔案保持原狀，交給使用者重新驗證
            DecryptionFailed(_logger, id.LogPrefix, "decryption-failed");
            return SecretUndecryptable.Instance;
        }

        try
        {
            if (plain.Length == 0)
            {
                DecryptionFailed(_logger, id.LogPrefix, "empty-content");
                return SecretUndecryptable.Instance;
            }

            return new SecretFound(StrictUtf8.GetString(plain));
        }
        catch (DecoderFallbackException)
        {
            DecryptionFailed(_logger, id.LogPrefix, "not-text");
            return SecretUndecryptable.Instance;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public void Replace(SecretId id, string value)
    {
        byte[] protectedBytes = Protect(id, value);
        lock (_gate)
        {
            Write(id, protectedBytes, overwrite: true);
        }

        SecretReplaced(_logger, id.LogPrefix);
    }

    public void Delete(SecretId id)
    {
        lock (_gate)
        {
            try
            {
                File.Delete(SecretPath(id));

                // 寫入中斷留下的暫存檔也一併清掉，移除帳號之後不留下任何屬於它的檔案
                File.Delete(TemporaryPath(id));
            }
            catch (DirectoryNotFoundException)
            {
                return;
            }
        }

        SecretDeleted(_logger, id.LogPrefix);
    }

    private static byte[] Protect(SecretId id, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        byte[] plain;
        try
        {
            plain = StrictUtf8.GetBytes(value);
        }
        catch (EncoderFallbackException)
        {
            // 不附上原本的例外：它的訊息會引用無法編碼的字元，也就是機密的一部分
            throw new ArgumentException("The secret is not valid Unicode text.", nameof(value));
        }

        try
        {
            return ProtectedData.Protect(plain, Entropy(id), DataProtectionScope.CurrentUser);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private static byte[] Entropy(SecretId id) => Encoding.UTF8.GetBytes(EntropyPrefix + id.Value);

    /// <summary>
    /// 先把密文完整寫入暫存檔並寫到磁碟，再改名為機密檔案。建立時不覆寫既有的檔案；
    /// 取代時，防毒軟體、搜尋索引或同步工具短暫開著檔案而拒絕取代的情形短暫重試，持續被佔用才把失敗交給呼叫端。
    /// </summary>
    private void Write(SecretId id, byte[] protectedBytes, bool overwrite)
    {
        Directory.CreateDirectory(_directory);
        string temporary = TemporaryPath(id);
        string target = SecretPath(id);
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(protectedBytes);
            stream.Flush(flushToDisk: true);
        }

        try
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(temporary, target, overwrite);
                    return;
                }
                catch (Exception exception) when (overwrite && (exception is IOException or UnauthorizedAccessException) && attempt < ReplaceRetryDelays.Length)
                {
                    Thread.Sleep(ReplaceRetryDelays[attempt]);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            WriteFailed(_logger, id.LogPrefix, exception.GetType().Name);
            File.Delete(temporary);
            throw;
        }
    }

    private string SecretPath(SecretId id) => Path.Combine(_directory, id.Value + SecretExtension);

    private string TemporaryPath(SecretId id) => Path.Combine(_directory, id.Value + TemporaryExtension);

    [LoggerMessage(Level = LogLevel.Information, Message = "Secret {SecretPrefix} created")]
    private static partial void SecretCreated(ILogger logger, string secretPrefix);

    [LoggerMessage(Level = LogLevel.Information, Message = "Secret {SecretPrefix} replaced")]
    private static partial void SecretReplaced(ILogger logger, string secretPrefix);

    [LoggerMessage(Level = LogLevel.Information, Message = "Secret {SecretPrefix} deleted")]
    private static partial void SecretDeleted(ILogger logger, string secretPrefix);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Secret {SecretPrefix} could not be decrypted ({Category}); the account needs to be signed in again")]
    private static partial void DecryptionFailed(ILogger logger, string secretPrefix, string category);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Secret {SecretPrefix} could not be written ({Category}); the previous content is unchanged")]
    private static partial void WriteFailed(ILogger logger, string secretPrefix, string category);
}
