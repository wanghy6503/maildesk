using MailDesk.Core.Settings;

namespace MailDesk.Presentation.Reading.Links;

/// <summary>連結確認的設定，保存在設定檔的 <see cref="TrustedLinkDomains.SectionName"/> 區段。</summary>
public sealed record LinkSettings
{
    /// <summary>使用者選擇「這個網域不再詢問」的網域（punycode、小寫）。只比對完全相同的主機名稱，不含子網域。</summary>
    public IReadOnlyList<string> TrustedDomains { get; init; } = [];
}

/// <summary>
/// 「這個網域不再詢問」的保存：連結確認加入，設定中心列出與移除。每次都從設定讀取，設定在其他地方被修改時立即生效。
/// </summary>
/// <remarks>整個程序一個實例時，<see cref="Changed"/> 讓閱讀區加入的網域立即出現在開著的設定中心。</remarks>
public sealed class TrustedLinkDomains(ISettingsStore store)
{
    public const string SectionName = "links";

    /// <summary>經由這個實例加入或移除網域之後引發，在呼叫的執行緒上。</summary>
    public event EventHandler? Changed;

    /// <summary>目前設為不再詢問的網域，依加入的順序。</summary>
    public IReadOnlyList<string> Domains => store.Read(SectionName, new LinkSettings()).TrustedDomains;

    /// <summary>網域已設為不再詢問。</summary>
    /// <param name="asciiDomain">punycode、小寫的主機名稱（<see cref="LinkTarget.AsciiDomain"/>）。</param>
    public bool Contains(string asciiDomain)
    {
        ArgumentNullException.ThrowIfNull(asciiDomain);
        return asciiDomain.Length > 0 && store.Read(SectionName, new LinkSettings()).TrustedDomains.Contains(asciiDomain, StringComparer.Ordinal);
    }

    /// <summary>把網域設為不再詢問；已經在清單中時不寫入。</summary>
    public void Add(string asciiDomain)
    {
        ArgumentException.ThrowIfNullOrEmpty(asciiDomain);
        LinkSettings settings = store.Read(SectionName, new LinkSettings());
        if (settings.TrustedDomains.Contains(asciiDomain, StringComparer.Ordinal))
        {
            return;
        }

        store.Write(SectionName, settings with { TrustedDomains = [.. settings.TrustedDomains, asciiDomain] });
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>移除網域：之後開啟這個網域的連結會再詢問。</summary>
    /// <returns>網域原本在清單中（有寫入）。</returns>
    public bool Remove(string asciiDomain)
    {
        ArgumentNullException.ThrowIfNull(asciiDomain);
        LinkSettings settings = store.Read(SectionName, new LinkSettings());
        if (!settings.TrustedDomains.Contains(asciiDomain, StringComparer.Ordinal))
        {
            return false;
        }

        store.Write(SectionName, settings with { TrustedDomains = [.. settings.TrustedDomains.Where(domain => !string.Equals(domain, asciiDomain, StringComparison.Ordinal))] });
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }
}
