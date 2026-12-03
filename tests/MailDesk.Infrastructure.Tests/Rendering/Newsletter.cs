using System.Globalization;
using System.Text;

namespace MailDesk.Infrastructure.Tests.Rendering;

/// <summary>
/// 產生約 1 MB 的電子報：表格版型、大量的行內樣式、遠端圖片、連結、按鈕、媒體查詢與追蹤像素，接近行銷郵件的實際結構。
/// </summary>
internal static class Newsletter
{
    public static string Generate(int targetLength = 1_000_000)
    {
        var html = new StringBuilder(targetLength + 4096);
        html.Append("""
            <!DOCTYPE html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width">
            <title>Weekly digest</title>
            <style type="text/css">
            body { margin: 0; padding: 0; -webkit-text-size-adjust: 100%; -ms-text-size-adjust: 100%; }
            table, td { border-collapse: collapse; mso-table-lspace: 0pt; mso-table-rspace: 0pt; }
            img { border: 0; height: auto; line-height: 100%; outline: none; text-decoration: none; }
            .story h2 a { color: #111111 !important; text-decoration: none; }
            .btn a:hover { background-color: #0a4fd6 !important; }
            @media only screen and (max-width: 620px) {
              .container { width: 100% !important; }
              .story { padding: 12px !important; }
              .hero { background-image: url("https://cdn.example.com/hero-small.jpg") !important; }
            }
            </style></head>
            <body bgcolor="#eef1f5" style="margin:0;padding:0;background-color:#eef1f5;">
            <table role="presentation" class="container" width="600" align="center" cellpadding="0" cellspacing="0" bgcolor="#ffffff" style="margin:0 auto;background-color:#ffffff;">
            <tr><td class="hero" background="https://cdn.example.com/hero.jpg" style="background:url('https://cdn.example.com/hero.jpg') center / cover no-repeat #0b2340;padding:48px 24px;color:#ffffff;font-family:Helvetica,Arial,sans-serif;">
            <h1 style="margin:0;font-size:32px;line-height:38px;">The weekly digest</h1></td></tr>
            """);
        for (int i = 0; html.Length < targetLength - 2000; i++)
        {
            html.AppendFormat(CultureInfo.InvariantCulture, """
                <tr><td class="story" style="padding:16px 24px;font-family:Helvetica,Arial,sans-serif;font-size:16px;line-height:24px;color:#333333;border-bottom:1px solid #e5e7eb;">
                <a href="https://click.example.net/r/{0}?u=abc123&amp;m=w" style="color:#0b5fff;text-decoration:none;"><img src="https://cdn.example.com/img/{0}.jpg" width="552" height="276" alt="Story {0}" style="display:block;width:100%;max-width:552px;height:auto;border:0;"></a>
                <h2 style="margin:16px 0 8px;font-size:22px;line-height:28px;color:#111111;font-weight:bold;"><a href="https://click.example.net/r/{0}h" style="color:#111111;text-decoration:none;">Story headline number {0}: what changed this week</a></h2>
                <p style="margin:0 0 12px;">Lorem ipsum dolor sit amet, consectetur adipiscing elit, sed do eiusmod tempor incididunt ut labore et dolore magna aliqua. Ut enim ad minim veniam, quis nostrud exercitation ullamco laboris nisi ut aliquip ex ea commodo consequat. More at www.example.com/stories/{0} or write to editor@example.com.</p>
                <table role="presentation" cellpadding="0" cellspacing="0" class="btn"><tr><td align="center" bgcolor="#0b5fff" style="border-radius:4px;background-color:#0b5fff;"><a href="https://click.example.net/r/{0}b" target="_blank" style="display:inline-block;padding:10px 18px;font-size:14px;color:#ffffff;font-weight:bold;text-decoration:none;border-radius:4px;">Read the story</a></td></tr></table>
                </td></tr>
                """, i);
        }

        html.Append("""
            <tr><td align="center" style="padding:24px;font-family:Helvetica,Arial,sans-serif;font-size:12px;color:#888888;">
            You are receiving this because you subscribed. <a href="https://news.example.com/unsubscribe" style="color:#888888;">Unsubscribe</a></td></tr>
            </table>
            <img src="https://news.example.com/open/abc.gif" width="1" height="1" alt="" style="display:block;">
            </body></html>
            """);
        return html.ToString();
    }
}
