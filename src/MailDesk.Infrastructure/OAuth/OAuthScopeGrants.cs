using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Contacts.Sync;

namespace MailDesk.Infrastructure.OAuth;

/// <summary>
/// 帳號已授予的 OAuth 範圍的保存。各種範圍存在使用它的區段：通訊錄的在通訊錄設定、行事曆的在行事曆設定，
/// 都不放在連線設定中（重新授權時連線設定整份重寫）。關閉同步不撤銷授權，所以已授予的範圍在關閉後保留。
/// </summary>
public interface IOAuthScopeGrants
{
    /// <summary><paramref name="kind"/> 已授予的範圍；帳號不存在或那個區段沒有登錄時是空的。郵件的範圍不在這裡保存。</summary>
    Task<IReadOnlyList<string>> ReadAsync(AccountId account, OAuthScopeKind kind, CancellationToken cancellationToken);

    /// <summary>以 <paramref name="scopes"/> 取代 <paramref name="kind"/> 已授予的範圍。</summary>
    /// <returns>帳號不存在、或那個區段沒有登錄時為 <see langword="false"/>。</returns>
    Task<bool> SaveAsync(AccountId account, OAuthScopeKind kind, IReadOnlyList<string> scopes, CancellationToken cancellationToken);
}

/// <summary>
/// <see cref="IOAuthScopeGrants"/> 的實作：通訊錄經由 <see cref="ContactSyncCoordinator"/>、行事曆經由 <see cref="CalendarStore"/>。
/// 兩者都是選用的：沒有登錄通訊錄同步或行事曆同步的組合中，那種範圍讀到的是空的，保存回報失敗。
/// </summary>
public sealed class OAuthScopeGrants : IOAuthScopeGrants
{
    private readonly ContactSyncCoordinator? _contacts;
    private readonly CalendarStore? _calendar;

    public OAuthScopeGrants(ContactSyncCoordinator? contacts, CalendarStore? calendar)
    {
        _contacts = contacts;
        _calendar = calendar;
    }

    public async Task<IReadOnlyList<string>> ReadAsync(AccountId account, OAuthScopeKind kind, CancellationToken cancellationToken) => kind switch
    {
        OAuthScopeKind.Contacts when _contacts is not null => (await _contacts.GetSettingsAsync(account, cancellationToken).ConfigureAwait(false))?.GrantedScopes ?? [],
        OAuthScopeKind.Calendar when _calendar is not null => (await _calendar.GetSettingsAsync(account, cancellationToken).ConfigureAwait(false))?.GrantedScopes ?? [],
        _ => [],
    };

    public Task<bool> SaveAsync(AccountId account, OAuthScopeKind kind, IReadOnlyList<string> scopes, CancellationToken cancellationToken) => kind switch
    {
        OAuthScopeKind.Contacts when _contacts is not null => _contacts.SetGrantedScopesAsync(account, scopes, cancellationToken),
        OAuthScopeKind.Calendar when _calendar is not null => _calendar.SetGrantedScopesAsync(account, scopes, cancellationToken),
        _ => Task.FromResult(false),
    };
}
