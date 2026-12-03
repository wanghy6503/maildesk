using System.Globalization;
using System.Net;
using System.Text;
using MailDesk.Core.Mailbox;

namespace MailDesk.SyntheticMail;

/// <summary>一封郵件的內文：純文字、HTML（沒有時為 <see langword="null"/>）與摘要。</summary>
internal sealed record RenderedBody(string Plain, string? Html, string Snippet);

/// <summary>
/// 產生主旨與內文。內文由郵件自己的亂數決定，寫入時才產生；回覆與轉寄引用上一封郵件自己寫的文字，
/// 以同一個種子重新產生，不必把任何內文留在記憶體中。
/// </summary>
internal static class MessageText
{
    /// <summary>摘要取內文開頭的字數；儲存的上限更長，這裡取接近清單能顯示的長度。</summary>
    private const int SnippetLength = 200;

    /// <summary>引用上一封郵件時最多引用的字數。</summary>
    private const int QuoteLength = 1_200;

    public static string Subject(Random random, bool english)
    {
        var text = new StringBuilder();
        if (random.NextDouble() < 0.12)
        {
            text.Append(Vocabulary.SubjectTags[random.Next(Vocabulary.SubjectTags.Length)]);
        }

        if (english)
        {
            int words = 3 + random.Next(7);
            for (int i = 0; i < words; i++)
            {
                string word = Pick(random, Vocabulary.EnglishWords);
                text.Append(i == 0 ? char.ToUpperInvariant(word[0]) + word[1..] : " " + word);
            }
        }
        else
        {
            int target = 6 + random.Next(16);
            int start = text.Length;
            while (text.Length - start < target)
            {
                if (random.NextDouble() < 0.1)
                {
                    text.Append(' ').Append(Pick(random, Vocabulary.EnglishWords)).Append(' ');
                }
                else
                {
                    text.Append(Pick(random, Vocabulary.ChineseWords));
                }
            }
        }

        if (random.NextDouble() < 0.15)
        {
            text.Append(CultureInfo.InvariantCulture, $" ({random.Next(1, 13)}/{random.Next(1, 29)})");
        }

        return text.ToString().Trim();
    }

    public static RenderedBody Render(PlannedMessage message, int seed)
    {
        var random = new Random(Seed(seed, message.Index, salt: 2));
        string own = OwnText(message, seed);
        string greeting = Greeting(random, message);
        string closing = message.English
            ? Pick(random, Vocabulary.EnglishClosings)
            : Pick(random, Vocabulary.ChineseClosings);
        string signature = Signature(random, message);

        var plain = new StringBuilder();
        if (greeting.Length > 0)
        {
            plain.Append(greeting).Append("\n\n");
        }

        plain.Append(own).Append("\n\n");
        if (message.Kind is not (MessageKind.Newsletter or MessageKind.Notification))
        {
            plain.Append(closing).Append('\n').Append(signature).Append('\n');
        }

        string? quote = null;
        string? quoteHeader = null;
        if (message.Parent is { } parent)
        {
            quote = OwnText(parent, seed);
            if (quote.Length > QuoteLength)
            {
                quote = quote[..QuoteLength] + "…";
            }

            quoteHeader = QuoteHeader(message, parent);
            plain.Append('\n').Append(quoteHeader).Append('\n');
            foreach (string line in quote.Split('\n'))
            {
                plain.Append(message.Kind == MessageKind.Forward ? string.Empty : "> ").Append(line).Append('\n');
            }
        }

        string snippet = Collapse(greeting + " " + own);
        if (snippet.Length > SnippetLength)
        {
            snippet = snippet[..SnippetLength];
        }

        string? html = message.Body switch
        {
            BodyShape.Plain => null,
            BodyShape.Newsletter => NewsletterHtml(random, message, own),
            _ => ConversationHtml(message, greeting, own, closing, signature, quoteHeader, quote),
        };
        return new RenderedBody(plain.ToString(), html, snippet);
    }

    /// <summary>郵件自己寫的文字（不含問候、署名與引用），只由郵件的序號與種子決定。</summary>
    private static string OwnText(PlannedMessage message, int seed)
    {
        var random = new Random(Seed(seed, message.Index, salt: 1));
        var text = new StringBuilder(message.TextLength + 64);
        while (text.Length < message.TextLength)
        {
            if (text.Length > 0)
            {
                text.Append("\n\n");
            }

            int sentences = 1 + random.Next(4);
            for (int s = 0; s < sentences; s++)
            {
                if (message.English)
                {
                    EnglishSentence(random, text);
                }
                else
                {
                    ChineseSentence(random, text);
                }
            }
        }

        return text.ToString();
    }

    private static void ChineseSentence(Random random, StringBuilder text)
    {
        int words = 4 + random.Next(11);
        for (int i = 0; i < words; i++)
        {
            double roll = random.NextDouble();
            if (roll < 0.05)
            {
                text.Append(' ').Append(Pick(random, Vocabulary.EnglishWords)).Append(' ');
            }
            else if (roll < 0.07)
            {
                text.Append(Detail(random));
            }
            else
            {
                text.Append(Pick(random, Vocabulary.ChineseWords));
            }

            if (i > 0 && i < words - 1 && random.NextDouble() < 0.12)
            {
                text.Append('，');
            }
        }

        text.Append(random.NextDouble() < 0.1 ? '？' : '。');
    }

    private static void EnglishSentence(Random random, StringBuilder text)
    {
        if (text.Length > 0 && text[^1] != '\n')
        {
            text.Append(' ');
        }

        int words = 6 + random.Next(11);
        for (int i = 0; i < words; i++)
        {
            string word = random.NextDouble() < 0.03 ? Detail(random) : Pick(random, Vocabulary.EnglishWords);
            text.Append(i == 0 ? char.ToUpperInvariant(word[0]) + word[1..] : " " + word);
        }

        text.Append(random.NextDouble() < 0.1 ? '?' : '.');
    }

    /// <summary>訂單號碼、金額、日期等數字資料，讓全文搜尋有英數混合的內容可以比對。</summary>
    private static string Detail(Random random) => random.Next(4) switch
    {
        0 => string.Create(CultureInfo.InvariantCulture, $"PO-{2024 + random.Next(3)}-{random.Next(10_000, 99_999)}"),
        1 => string.Create(CultureInfo.InvariantCulture, $"NT${random.Next(1, 500) * 100:N0}"),
        2 => string.Create(CultureInfo.InvariantCulture, $"{random.Next(1, 13)}/{random.Next(1, 29)}"),
        _ => string.Create(CultureInfo.InvariantCulture, $"https://www.example.com/d/{random.Next(100_000, 999_999)}"),
    };

    private static string Greeting(Random random, PlannedMessage message)
    {
        if (message.Kind is MessageKind.Newsletter or MessageKind.Notification)
        {
            return string.Empty;
        }

        EmailAddress? to = message.Header.Addresses.To.Count > 0 ? message.Header.Addresses.To[0] : null;
        string name = to?.DisplayName ?? to?.Address.Split('@')[0] ?? string.Empty;
        string pattern = message.English ? Pick(random, Vocabulary.EnglishGreetings) : Pick(random, Vocabulary.ChineseGreetings);
        return string.Format(CultureInfo.InvariantCulture, pattern, name);
    }

    private static string Signature(Random random, PlannedMessage message)
    {
        EmailAddress from = message.From;
        string name = from.DisplayName ?? from.Address;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{name}\n{Pick(random, Vocabulary.Departments)} | {Pick(random, Vocabulary.Companies)}\n分機 {random.Next(100, 9999)} | {from.Address}");
    }

    private static string QuoteHeader(PlannedMessage message, PlannedMessage parent)
    {
        EmailAddress from = parent.From;
        string sender = from.DisplayName is null ? from.Address : $"{from.DisplayName} <{from.Address}>";
        string date = parent.ReceivedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        if (message.Kind == MessageKind.Forward)
        {
            return string.Create(CultureInfo.InvariantCulture, $"---------- Forwarded message ----------\nFrom: {sender}\nDate: {date}\nSubject: {parent.Header.Subject}\n");
        }

        return message.English ? $"On {date}, {sender} wrote:" : $"{sender} 於 {date} 寫道：";
    }

    private static string ConversationHtml(PlannedMessage message, string greeting, string own, string closing, string signature, string? quoteHeader, string? quote)
    {
        var html = new StringBuilder(own.Length * 2 + 1_500);
        html.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><style>body{font-family:'Microsoft JhengHei',Arial,sans-serif;font-size:14px;color:#222}")
            .Append("p{margin:0 0 12px}.signature td{font-size:12px;color:#666;padding:2px 8px}</style></head><body><div class=\"content\">\n");
        if (greeting.Length > 0)
        {
            html.Append("<p>").Append(Encode(greeting)).Append("</p>\n");
        }

        foreach (string paragraph in own.Split("\n\n"))
        {
            html.Append("<p>").Append(Encode(paragraph)).Append("</p>\n");
        }

        if (message.InlineImage is not null)
        {
            html.Append("<p><img src=\"cid:").Append(message.InlineImage).Append("\" width=\"480\" alt=\"\"></p>\n");
        }

        html.Append("<p>").Append(Encode(closing)).Append("</p>\n<table class=\"signature\" cellpadding=\"0\" cellspacing=\"0\">");
        foreach (string line in signature.Split('\n'))
        {
            html.Append("<tr><td>").Append(Encode(line)).Append("</td></tr>");
        }

        html.Append("</table>\n");
        if (quote is not null)
        {
            html.Append("<div class=\"quote\"><p>").Append(Encode(quoteHeader!).Replace("\n", "<br>", StringComparison.Ordinal)).Append("</p>")
                .Append("<blockquote style=\"margin:0 0 0 .8ex;border-left:1px solid #ccc;padding-left:1ex\">");
            foreach (string paragraph in quote.Split("\n\n"))
            {
                html.Append("<p>").Append(Encode(paragraph)).Append("</p>");
            }

            html.Append("</blockquote></div>\n");
        }

        html.Append("</div></body></html>\n");
        return html.ToString();
    }

    /// <summary>電子報：表格版面、行內樣式、圖片與連結，重複段落直到達到目標大小。</summary>
    private static string NewsletterHtml(Random random, PlannedMessage message, string intro)
    {
        string title = message.From.DisplayName ?? message.From.Address;
        var html = new StringBuilder(message.HtmlLength + 4_096);
        html.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>")
            .Append(Encode(message.Header.Subject)).Append("</title></head>\n")
            .Append("<body style=\"margin:0;padding:0;background:#f4f4f4\"><table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"background:#f4f4f4\"><tr><td align=\"center\">\n")
            .Append("<table role=\"presentation\" width=\"600\" cellpadding=\"0\" cellspacing=\"0\" style=\"background:#ffffff;font-family:Arial,'Microsoft JhengHei',sans-serif\">\n")
            .Append("<tr><td style=\"padding:24px;background:#1f4e79;color:#ffffff;font-size:22px;font-weight:bold\">").Append(Encode(title)).Append("</td></tr>\n")
            .Append("<tr><td style=\"padding:16px 24px;font-size:15px;line-height:1.6;color:#333\">").Append(Encode(intro).Replace("\n\n", "<br><br>", StringComparison.Ordinal)).Append("</td></tr>\n");
        int section = 0;
        while (html.Length < message.HtmlLength)
        {
            section++;
            string heading = Subject(random, message.English);
            var paragraph = new StringBuilder();
            int sentences = 2 + random.Next(4);
            for (int s = 0; s < sentences; s++)
            {
                if (message.English)
                {
                    EnglishSentence(random, paragraph);
                }
                else
                {
                    ChineseSentence(random, paragraph);
                }
            }

            int article = random.Next(100_000, 999_999);
            html.Append(CultureInfo.InvariantCulture, $"<tr><td style=\"padding:20px 24px;border-top:1px solid #e5e5e5\">")
                .Append(CultureInfo.InvariantCulture, $"<img src=\"https://www.example.com/images/{article}.jpg\" width=\"552\" height=\"240\" alt=\"\" style=\"display:block;border:0;width:100%;height:auto\">")
                .Append("<h2 style=\"margin:16px 0 8px;font-size:18px;color:#1f4e79\">").Append(Encode(heading)).Append("</h2>")
                .Append("<p style=\"margin:0 0 12px;font-size:15px;line-height:1.6;color:#333\">").Append(Encode(paragraph.ToString())).Append("</p>")
                .Append(CultureInfo.InvariantCulture, $"<a href=\"https://www.example.com/article/{article}?utm_source=newsletter&amp;utm_medium=email&amp;utm_campaign=issue{section}\" ")
                .Append("style=\"display:inline-block;padding:8px 16px;background:#1f4e79;color:#ffffff;text-decoration:none;border-radius:4px\">")
                .Append(message.English ? "Read more" : "閱讀更多").Append("</a></td></tr>\n");
        }

        html.Append("<tr><td style=\"padding:24px;font-size:12px;color:#888;text-align:center\">")
            .Append(message.English ? "You are receiving this email because you subscribed." : "您收到這封郵件是因為您訂閱了電子報。")
            .Append(" <a href=\"https://www.example.com/unsubscribe\" style=\"color:#888\">")
            .Append(message.English ? "Unsubscribe" : "取消訂閱").Append("</a></td></tr>\n</table></td></tr></table></body></html>\n");
        return html.ToString();
    }

    private static string Encode(string text) => WebUtility.HtmlEncode(text);

    /// <summary>把連續的空白與換行合併成一個空白，作為摘要。</summary>
    private static string Collapse(string text) => string.Join(' ', text.Split((char[])[' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries));

    /// <summary>以 Zipf 式的偏斜抽詞：排名越前的詞越常出現。</summary>
    private static string Pick(Random random, string[] words) => words[(int)(words.Length * Math.Pow(random.NextDouble(), 2.2))];

    /// <summary>由資料集的種子、郵件序號與用途組合出郵件專屬的種子；不使用每次執行都不同的雜湊。</summary>
    private static int Seed(int seed, int index, int salt) => unchecked((seed * 1_000_003) + (index * 31) + salt);
}
