using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MailDesk.Core.Ai;
using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Ai.Gateway;

/// <summary>
/// 結果快取的鍵：下列內容的 SHA-256（小寫十六進位）——動作、提示詞版本、輸出選項、供應者、模型設定檔與版本、
/// 來源郵件依序的識別碼與內容雜湊，選取文字另加它的雜湊。每個欄位以長度前綴編碼，不同的欄位組合不會得到相同的位元組。
/// 只有郵件與選取文字的來源有鍵。
/// </summary>
internal static class AiCacheKey
{
    /// <summary>計算鍵；來源不能快取時為 <see langword="null"/>。</summary>
    public static string? Compute(AiAction action, string promptVersion, string outputOptions, AiProviderId provider, AiModelProfileId profile, int version, AiTaskSource source)
    {
        IReadOnlyList<AiSourceMessage> messages;
        string? selection = null;
        switch (source)
        {
            case AiTaskSource.MessagesSource fromMessages:
                messages = fromMessages.Messages;
                break;
            case AiTaskSource.SelectionSource fromSelection:
                messages = [fromSelection.Message];
                selection = fromSelection.SelectionHash;
                break;
            default:
                return null;
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Append(hash, "maildesk-ai-result/1");
        Append(hash, AiCodes.Action(action));
        Append(hash, promptVersion);
        Append(hash, outputOptions);
        Append(hash, provider.Value);
        Append(hash, profile.Value);
        Append(hash, version.ToString(CultureInfo.InvariantCulture));
        Append(hash, messages.Count.ToString(CultureInfo.InvariantCulture));
        foreach (AiSourceMessage message in messages)
        {
            Append(hash, message.Message.Value.ToString(CultureInfo.InvariantCulture));
            Append(hash, message.ContentHash);
        }

        Append(hash, selection is null ? "-" : "+");
        if (selection is not null)
        {
            Append(hash, selection);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>來源郵件（快取的結果隨它們刪除）；不能快取的來源是空的。</summary>
    public static IReadOnlyList<MessageId> SourceMessages(AiTaskSource source) => source switch
    {
        AiTaskSource.MessagesSource fromMessages => [.. fromMessages.Messages.Select(m => m.Message)],
        AiTaskSource.SelectionSource fromSelection => [fromSelection.Message.Message],
        _ => [],
    };

    private static void Append(IncrementalHash hash, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, bytes.Length);
        hash.AppendData(length);
        hash.AppendData(bytes);
    }
}
