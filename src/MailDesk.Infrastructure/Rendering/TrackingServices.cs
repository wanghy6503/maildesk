namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 內建的追蹤服務清單：郵件中來自這些主機（或它們的子網域）的遠端圖片視為追蹤像素，對所有寄件者移除，放行遠端內容之後也移除。
/// 只列出用來記錄開信或點擊、不用來提供一般圖片的主機，避免誤刪電子報的圖片。
/// </summary>
internal static class TrackingServices
{
    public static readonly string[] Hosts =
    [
        "mailtrack.io",
        "t.yesware.com",
        "track.mixmax.com",
        "bananatag.com",
        "getnotify.com",
        "mailfoogae.appspot.com",
        "t.hubspotemail.net",
        "r.superhuman.com",
        "bowtie.mailbutler.io",
        "list-manage.com",
        "ct.sendgrid.net",
        "mandrillapp.com",
        "pstmrk.it",
        "mjt.lu",
        "exct.net",
        "rs6.net",
        "emltrk.com",
        "customeriomail.com",
        "klclick.com",
        "google-analytics.com",
        "doubleclick.net",
    ];
}
