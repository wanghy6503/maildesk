using MailDesk.Core.Settings;

namespace MailDesk.Presentation.Reading.Links;

/// <summary>連結確認的設定，保存在設定檔的 <see cref="TrustedLinkDomains.SectionName"/> 區段。</summary>
public sealed record LinkSettings
{
    /// <summary>使用者選擇「這個網域不再詢問」的網域（punycode、小寫）。只比對完全相同的主機名稱，不含子網域。</summary>
    public IReadOnlyList<string> TrustedDomains { get; init; } = [];
}

/// <summary>「這個網域不再詢問」的保存。每次都從設定讀取，設定在其他地方被修改（例如設定頁移除一個網域）時立即生效。</summary>
public sealed class TrustedLinkDomains(ISettingsStore store)
{
    public const string SectionName = "links";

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
    }
}
