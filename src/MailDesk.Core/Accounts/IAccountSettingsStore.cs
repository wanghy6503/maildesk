using System.Diagnostics.CodeAnalysis;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Accounts;

/// <summary>讀取帳號連線設定的結果種類。</summary>
public enum AccountSettingsStatus
{
    /// <summary>設定可以使用。</summary>
    Loaded,

    /// <summary>帳號還沒有寫入過連線設定。</summary>
    NotConfigured,

    /// <summary>內容無法解讀：格式損毀、缺少欄位，或有這個版本不認得的值。</summary>
    Unreadable,

    /// <summary>由較新版本的應用程式寫入，這個版本無法安全地解讀。</summary>
    NewerVersion,

    /// <summary>沒有這個帳號。</summary>
    AccountNotFound,
}

/// <summary>讀取帳號連線設定的結果。無法使用的設定以結果表達，不以例外表達；原本的內容不因讀取而改變。</summary>
public sealed record AccountSettingsReadResult
{
    private AccountSettingsReadResult(AccountSettingsStatus status, AccountConnectionSettings? settings)
    {
        Status = status;
        Settings = settings;
    }

    public AccountSettingsStatus Status { get; }

    /// <summary>只在 <see cref="Status"/> 是 <see cref="AccountSettingsStatus.Loaded"/> 時有值。</summary>
    public AccountConnectionSettings? Settings { get; }

    [MemberNotNullWhen(true, nameof(Settings))]
    public bool IsLoaded => Status == AccountSettingsStatus.Loaded;

    /// <summary>帳號存在但設定無法使用：使用者要重新設定這個帳號才能連線。</summary>
    public bool NeedsReconfiguration =>
        Status is AccountSettingsStatus.NotConfigured or AccountSettingsStatus.Unreadable or AccountSettingsStatus.NewerVersion;

    public static AccountSettingsReadResult Loaded(AccountConnectionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new AccountSettingsReadResult(AccountSettingsStatus.Loaded, settings);
    }

    /// <summary>不含設定的結果。</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="status"/> 是 <see cref="AccountSettingsStatus.Loaded"/>。</exception>
    public static AccountSettingsReadResult Unavailable(AccountSettingsStatus status) =>
        status == AccountSettingsStatus.Loaded || !Enum.IsDefined(status)
            ? throw new ArgumentOutOfRangeException(nameof(status), "A loaded result needs its settings.")
            : new AccountSettingsReadResult(status, null);
}

/// <summary>帳號連線設定的讀寫。帳號的建立與刪除不在這裡。</summary>
public interface IAccountSettingsStore
{
    /// <summary>讀取帳號的連線設定。</summary>
    Task<AccountSettingsReadResult> ReadAsync(AccountId account, CancellationToken cancellationToken = default);

    /// <summary>以 <paramref name="settings"/> 取代帳號的連線設定。</summary>
    /// <returns>帳號不存在時為 <see langword="false"/>，這時不寫入任何東西。</returns>
    Task<bool> WriteAsync(AccountId account, AccountConnectionSettings settings, CancellationToken cancellationToken = default);

    /// <summary>
    /// 帳號設定參照的所有機密，供移除帳號時在刪除帳號之前清除它們。設定無法解讀時，
    /// 仍盡量從原始內容中找出看得出來的參照，以免移除帳號後留下機密。帳號不存在時是空集合。
    /// </summary>
    Task<IReadOnlySet<SecretId>> ListSecretsAsync(AccountId account, CancellationToken cancellationToken = default);
}
