using MailDesk.Core.Reading;
using MailDesk.Core.Settings;

namespace MailDesk.Infrastructure.Storage.Reading;

/// <summary>遠端內容放行的設定，保存在設定檔的 <see cref="SettingsRemoteContentAllowList.SectionName"/> 區段。</summary>
public sealed record RemoteContentSettings
{
    /// <summary>使用者選擇「一律顯示來自這個寄件者的遠端內容」的位址（小寫）。</summary>
    public IReadOnlyList<string> AllowedSenders { get; init; } = [];
}

/// <summary>
/// 以設定檔保存放行的寄件者。選擇設定檔而不是郵件資料庫的理由：放行是使用者的偏好而不是郵件資料，
/// 它要在範例資料模式（沒有郵件資料庫）中也能運作，而且管理介面與連結的「不再詢問」放在同一處讀寫。
/// </summary>
/// <remarks>每次都從設定讀取，設定在其他地方被修改（例如設定頁移除一個寄件者）時立即生效。</remarks>
public sealed class SettingsRemoteContentAllowList : IRemoteContentAllowList, IRemoteContentAllowListEntries
{
    public const string SectionName = "remoteContent";

    private readonly ISettingsStore _store;

    public SettingsRemoteContentAllowList(ISettingsStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    /// <inheritdoc/>
    public event EventHandler? Changed;

    /// <inheritdoc/>
    public IReadOnlyList<string> AllowedSenders => Read().AllowedSenders;

    /// <inheritdoc/>
    public bool Allows(string? senderAddress)
    {
        string key = Normalize(senderAddress);
        return key.Length > 0 && Read().AllowedSenders.Contains(key, StringComparer.Ordinal);
    }

    /// <inheritdoc/>
    public void Allow(string senderAddress)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(senderAddress);
        string key = Normalize(senderAddress);
        RemoteContentSettings settings = Read();
        if (settings.AllowedSenders.Contains(key, StringComparer.Ordinal))
        {
            return;
        }

        _store.Write(SectionName, settings with { AllowedSenders = [.. settings.AllowedSenders, key] });
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc/>
    public bool Remove(string senderAddress)
    {
        ArgumentNullException.ThrowIfNull(senderAddress);
        string key = Normalize(senderAddress);
        RemoteContentSettings settings = Read();
        if (key.Length == 0 || !settings.AllowedSenders.Contains(key, StringComparer.Ordinal))
        {
            return false;
        }

        _store.Write(SectionName, settings with { AllowedSenders = [.. settings.AllowedSenders.Where(sender => !string.Equals(sender, key, StringComparison.Ordinal))] });
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private static string Normalize(string? address) => (address ?? string.Empty).Trim().ToLowerInvariant();

    private RemoteContentSettings Read() => _store.Read(SectionName, new RemoteContentSettings());
}
