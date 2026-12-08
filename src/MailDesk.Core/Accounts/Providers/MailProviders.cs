using System.Collections.Frozen;

namespace MailDesk.Core.Accounts.Providers;

/// <summary>內建的供應者描述表。只是本機資料：查詢不連線、不查 DNS，也不向任何第三方服務送出網域或位址。</summary>
/// <remarks>
/// 伺服器值是供應者公開說明的預設，尚未以真實帳號驗證；網域只列供應者自己提供給使用者的位址網域。
/// 自訂網域託管在 Google 或 Microsoft 時無法由網域判斷，由使用者在介面中選擇供應者。
/// </remarks>
public static class MailProviders
{
    /// <summary>Gmail 與 Google Workspace；以 Google 的 OAuth 登入。</summary>
    public static MailProviderDescriptor Google { get; } = new(
        "google",
        "Google",
        AuthenticationMethod.OAuth2,
        OAuthProvider.Google,
        requiresAppPassword: false,
        new ServerEndpoint("imap.gmail.com", 993, ConnectionSecurity.SslOnConnect),
        new ServerEndpoint("smtp.gmail.com", 465, ConnectionSecurity.SslOnConnect),
        UserNameForm.FullAddress,
        ["gmail.com", "googlemail.com"])
    {
        // Google 的 CalDAV 以 OAuth 存取；主體的網址是這個起點加上行事曆的識別碼（主要行事曆是帳號位址）與 user
        CalendarServer = new Uri("https://apidata.googleusercontent.com/caldav/v2/"),
    };

    /// <summary>Outlook.com（含 Hotmail、Live、MSN）與 Microsoft 365；以 Microsoft 的 OAuth 登入。</summary>
    /// <remarks>Microsoft 365 的寄信伺服器只提供 STARTTLS。</remarks>
    public static MailProviderDescriptor Microsoft { get; } = new(
        "microsoft",
        "Microsoft",
        AuthenticationMethod.OAuth2,
        OAuthProvider.Microsoft,
        requiresAppPassword: false,
        new ServerEndpoint("outlook.office365.com", 993, ConnectionSecurity.SslOnConnect),
        new ServerEndpoint("smtp.office365.com", 587, ConnectionSecurity.StartTls),
        UserNameForm.FullAddress,
        [
            "outlook.com", "outlook.com.ar", "outlook.com.au", "outlook.at", "outlook.be", "outlook.com.br", "outlook.cl",
            "outlook.cz", "outlook.dk", "outlook.fr", "outlook.de", "outlook.com.gr", "outlook.co.id", "outlook.ie",
            "outlook.it", "outlook.hu", "outlook.jp", "outlook.kr", "outlook.lv", "outlook.my", "outlook.co.nz",
            "outlook.com.pe", "outlook.ph", "outlook.pt", "outlook.sa", "outlook.sg", "outlook.sk", "outlook.es",
            "outlook.co.th", "outlook.com.tr", "outlook.com.vn",
            "hotmail.com", "hotmail.co.uk", "hotmail.fr", "hotmail.de", "hotmail.be", "hotmail.com.ar", "hotmail.es",
            "hotmail.com.mx",
            "live.com", "live.fr", "live.de", "live.be", "live.com.ar", "live.com.mx", "live.co.uk",
            "msn.com",
        ]);

    /// <summary>iCloud 郵件；以應用程式專用密碼登入。</summary>
    /// <remarks>寄信伺服器只提供 STARTTLS。收信伺服器也接受 @ 之前的部分，這裡統一使用寄信伺服器要求的完整位址。</remarks>
    public static MailProviderDescriptor ICloud { get; } = new(
        "icloud",
        "iCloud",
        AuthenticationMethod.Password,
        oAuthProvider: null,
        requiresAppPassword: true,
        new ServerEndpoint("imap.mail.me.com", 993, ConnectionSecurity.SslOnConnect),
        new ServerEndpoint("smtp.mail.me.com", 587, ConnectionSecurity.StartTls),
        UserNameForm.FullAddress,
        ["icloud.com", "me.com", "mac.com"])
    {
        ContactsServer = new Uri("https://contacts.icloud.com/"),
        CalendarServer = new Uri("https://caldav.icloud.com/"),
    };

    /// <summary>Yahoo 郵件；以應用程式密碼登入。</summary>
    /// <remarks><c>yahoo.co.jp</c> 是另一家公司經營的服務，伺服器不同，不屬於這個描述。</remarks>
    public static MailProviderDescriptor Yahoo { get; } = new(
        "yahoo",
        "Yahoo",
        AuthenticationMethod.Password,
        oAuthProvider: null,
        requiresAppPassword: true,
        new ServerEndpoint("imap.mail.yahoo.com", 993, ConnectionSecurity.SslOnConnect),
        new ServerEndpoint("smtp.mail.yahoo.com", 465, ConnectionSecurity.SslOnConnect),
        UserNameForm.FullAddress,
        [
            "yahoo.com", "ymail.com", "rocketmail.com",
            "yahoo.com.tw", "yahoo.com.hk", "yahoo.com.sg", "yahoo.com.my", "yahoo.com.ph", "yahoo.com.vn", "yahoo.co.id",
            "yahoo.co.in", "yahoo.co.th", "yahoo.com.au", "yahoo.co.nz",
            "yahoo.co.uk", "yahoo.fr", "yahoo.de", "yahoo.it", "yahoo.es", "yahoo.ie",
            "yahoo.ca", "yahoo.com.br", "yahoo.com.mx", "yahoo.com.ar",
        ])
    {
        // Yahoo 已不提供 CardDAV，只有 CalDAV
        CalendarServer = new Uri("https://caldav.calendar.yahoo.com/"),
    };

    /// <summary>Fastmail；以應用程式密碼登入。網域是 Fastmail 提供給使用者選擇的位址網域。</summary>
    public static MailProviderDescriptor Fastmail { get; } = new(
        "fastmail",
        "Fastmail",
        AuthenticationMethod.Password,
        oAuthProvider: null,
        requiresAppPassword: true,
        new ServerEndpoint("imap.fastmail.com", 993, ConnectionSecurity.SslOnConnect),
        new ServerEndpoint("smtp.fastmail.com", 465, ConnectionSecurity.SslOnConnect),
        UserNameForm.FullAddress,
        [
            "fastmail.com", "fastmail.fm", "fastmail.ca", "fastmail.cn", "fastmail.com.au", "fastmail.co.uk", "fastmail.de",
            "fastmail.es", "fastmail.fr", "fastmail.im", "fastmail.in", "fastmail.jp", "fastmail.mx", "fastmail.net",
            "fastmail.nl", "fastmail.org", "fastmail.se", "fastmail.to", "fastmail.tw", "fastmail.uk", "fastmail.us",
            "123mail.org", "150mail.com", "150ml.com", "16mail.com", "2-mail.com", "4email.net", "50mail.com",
            "airpost.net", "aliencamel.com", "allmail.net", "bestmail.us", "cluemail.com", "elitemail.org",
            "emailcorner.net", "emailengine.net", "emailengine.org", "emailgroups.net", "emailplus.org", "emailuser.net",
            "eml.cc", "f-m.fm", "fast-email.com", "fast-mail.org", "fastem.com", "fastemail.us", "fastemailer.com",
            "fastest.cc", "fastimap.com", "fastmailbox.net", "fastmessaging.com", "fea.st", "fmail.co.uk", "fmailbox.com",
            "fmgirl.com", "fmguy.com", "foobox.com", "foobox.net", "ftml.net", "h-mail.us", "hailmail.net",
            "imap-mail.com", "imap.cc", "imapmail.org", "immerbox.com", "immermail.com", "inoutbox.com",
            "internet-e-mail.com", "internet-mail.org", "internetemails.net", "internetmailing.net", "jetemail.net",
            "justemail.net", "letterboxes.org", "lifetimeaddress.com", "mail-central.com", "mail-page.com", "mailas.com",
            "mailbolt.com", "mailc.net", "mailcan.com", "mailforce.net", "mailhaven.com", "mailingaddress.org",
            "mailite.com", "mailmight.com", "mailnew.com", "mailsent.net", "mailservice.ms", "mailup.net",
            "mailworks.org", "mailzone.com", "ml1.net", "mm.st", "myfastmail.com", "mymacmail.com", "nospammail.net",
            "onepost.net", "ownmail.net", "penguinmail.com", "permanentmail.com", "petml.com", "pobox.com",
            "postinbox.com", "postpro.net", "proinbox.com", "promessage.com", "realemail.net", "reallyfast.biz",
            "reallyfast.info", "rushpost.com", "sent.as", "sent.at", "sent.com", "siemprebox.com", "siempremail.com",
            "speedpost.net", "speedymail.org", "ssl-mail.com", "swift-mail.com", "the-fastest.net", "the-quickest.com",
            "theinternetemail.com", "veribox.net", "veryfast.biz", "veryspeedy.net", "warpmail.net", "xsmail.com",
            "yepmail.net", "your-mail.com",
        ])
    {
        ContactsServer = new Uri("https://carddav.fastmail.com/"),
        CalendarServer = new Uri("https://caldav.fastmail.com/"),
    };

    /// <summary>所有內建描述，依介面列出的順序。</summary>
    public static IReadOnlyList<MailProviderDescriptor> All { get; } = Array.AsReadOnly(new[] { Google, Microsoft, ICloud, Yahoo, Fastmail });

    // 建立索引時重複的識別或網域會擲出例外，所以「每個網域只屬於一個描述」在型別初始化時就被保證
    private static readonly FrozenDictionary<string, MailProviderDescriptor> ById =
        All.ToFrozenDictionary(provider => provider.Id, StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, MailProviderDescriptor> ByDomain =
        All.SelectMany(provider => provider.Domains, (provider, domain) => (domain, provider))
            .ToFrozenDictionary(entry => entry.domain, entry => entry.provider, StringComparer.Ordinal);

    /// <summary>以識別找內建描述，例如讀回設定中保存的供應者。</summary>
    /// <param name="id">描述的識別；比對是精確相等（區分大小寫）。</param>
    /// <returns>找到的描述；沒有時為 <see langword="null"/>。</returns>
    public static MailProviderDescriptor? FindById(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return ById.GetValueOrDefault(id);
    }

    /// <summary>以電子郵件網域找內建描述。</summary>
    /// <param name="asciiDomain">
    /// 已正規化的網域：小寫 ASCII（國際化網域先轉成 ASCII 形式）。比對是精確相等，子網域不屬於上層網域的描述。
    /// 由使用者輸入的位址請改用 <see cref="ProviderAutofill.TrySuggest"/>，它負責正規化。
    /// </param>
    /// <returns>網域所屬的描述；沒有時為 <see langword="null"/>。</returns>
    public static MailProviderDescriptor? FindByDomain(string asciiDomain)
    {
        ArgumentNullException.ThrowIfNull(asciiDomain);
        return ByDomain.GetValueOrDefault(asciiDomain);
    }
}
