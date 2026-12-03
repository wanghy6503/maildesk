using System.Text.Json.Serialization;

namespace MailDesk.Core.Accounts;

/// <summary>
/// 讀取一個機密的結果：<see cref="SecretFound"/>、<see cref="SecretMissing"/> 或 <see cref="SecretUndecryptable"/>。
/// 三者都是常態結果，不以例外表達：機密可能尚未建立或已刪除，也可能因為換了 Windows 使用者、換了電腦或檔案損毀而解不開。
/// </summary>
/// <remarks>任何結果的 <see cref="object.ToString"/> 都不含機密的值。</remarks>
public abstract class SecretReadResult
{
    private protected SecretReadResult()
    {
    }
}

/// <summary>機密存在且解得開。</summary>
public sealed class SecretFound : SecretReadResult
{
    public SecretFound(string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        Value = value;
    }

    /// <summary>機密的明文。只交給需要它的連線或驗證程式碼，不寫入日誌、例外訊息或任何檔案；序列化時一律略過。</summary>
    [JsonIgnore]
    public string Value { get; }

    /// <summary>只說明結果的種類；值絕不經由字串格式化流出。</summary>
    public override string ToString() => nameof(SecretFound);
}

/// <summary>沒有這個機密。</summary>
public sealed class SecretMissing : SecretReadResult
{
    private SecretMissing()
    {
    }

    public static SecretMissing Instance { get; } = new();

    public override string ToString() => nameof(SecretMissing);
}

/// <summary>
/// 機密的檔案存在但解不開。帳號因此需要使用者重新驗證；在那之前檔案原封不動，
/// 只有重新驗證成功後的明確取代，或移除帳號時的刪除，才會改變它。
/// </summary>
public sealed class SecretUndecryptable : SecretReadResult
{
    private SecretUndecryptable()
    {
    }

    public static SecretUndecryptable Instance { get; } = new();

    public override string ToString() => nameof(SecretUndecryptable);
}
