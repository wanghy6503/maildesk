using System.Globalization;
using System.Text;

namespace MailDesk.PerfLab.Corpus;

internal sealed record MailMessage(
    long Id,
    int AccountId,
    int FolderId,
    long ReceivedAt,
    bool IsRead,
    string Subject,
    string Sender,
    string Recipients,
    string Body);

/// <summary>以已知比例植入的詞；用字刻意不出現在詞彙表中，命中數因此精確可控。</summary>
internal sealed record PlantedTerm(string Term, double Fraction);

/// <summary>
/// 決定性的合成郵件產生器：同一個種子與索引永遠產生同一封郵件，因此可以任意存取第 N 封，
/// 不必依序產生，也能在不同執行之間重現相同資料。
/// </summary>
internal sealed class MailCorpus
{
    public static readonly PlantedTerm[] PlantedTerms =
    [
        new("鑫", 0.01),
        new("麒麟", 0.001),
        new("琥珀", 0.01),
        new("翡翠", 0.10),
        new("鳳梨酥", 0.01),
        new("蝴蝶蘭", 0.001),
    ];

    public static readonly DateTimeOffset Start = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static readonly TimeSpan Span = TimeSpan.FromDays(1096);

    /// <summary>縮小範圍查詢使用的資料夾：第一個帳號的收件匣。</summary>
    public const int NarrowFolderId = 10;

    /// <summary>縮小範圍查詢使用的起始時間：資料最後 180 天。</summary>
    public static readonly long NarrowSince = (Start + Span - TimeSpan.FromDays(180)).ToUnixTimeSeconds();

    private static readonly double[] CumulativeWeights = BuildZipf(Vocabulary.ChineseWords.Length);

    private readonly int _seed;
    private readonly HashSet<int>[] _planted;

    public MailCorpus(int count, int seed)
    {
        EnsurePlantedTermsAreUnique();
        Count = count;
        _seed = seed;

        var picker = new Random(seed);
        _planted = new HashSet<int>[PlantedTerms.Length];
        for (int t = 0; t < PlantedTerms.Length; t++)
        {
            int wanted = (int)Math.Round(count * PlantedTerms[t].Fraction);
            _planted[t] = PickDistinct(picker, count, wanted);
        }
    }

    public int Count { get; }

    /// <summary>產生第 <paramref name="index"/> 封（從 0 起算，識別碼為索引加一）。索引超出語料數量時不植入詞。</summary>
    public MailMessage Create(int index)
    {
        var rng = new Random(unchecked((_seed * 1_000_003) + index));

        double accountRoll = rng.NextDouble();
        int accountId = accountRoll < 0.6 ? 1 : accountRoll < 0.9 ? 2 : 3;
        double folderRoll = rng.NextDouble();
        int folderOffset = folderRoll < 0.5 ? 0 : folderRoll < 0.65 ? 1 : folderRoll < 0.85 ? 2 : folderRoll < 0.95 ? 3 : 4;
        double slot = Span.TotalSeconds / Math.Max(Count, 1);
        long receivedAt = Start.ToUnixTimeSeconds() + (long)((index + rng.NextDouble()) * slot);

        (string senderName, string senderAddress) = Person(rng);
        string sender = $"{senderName} <{senderAddress}>";
        int recipientCount = 1 + (int)(4 * Math.Pow(rng.NextDouble(), 2));
        string recipients = string.Join(", ", Enumerable.Range(0, recipientCount).Select(_ =>
        {
            (string name, string address) = Person(rng);
            return $"{name} <{address}>";
        }));

        string subject = Subject(rng);
        string body = Body(rng, senderName);

        if (index < Count)
        {
            for (int t = 0; t < PlantedTerms.Length; t++)
            {
                if (_planted[t].Contains(index))
                {
                    body = Plant(rng, body, PlantedTerms[t].Term);
                }
            }
        }

        return new MailMessage(index + 1, accountId, (accountId * 10) + folderOffset, receivedAt, rng.NextDouble() < 0.8,
            subject, sender, recipients, body);
    }

    private static string Subject(Random rng)
    {
        var text = new StringBuilder();
        double prefixRoll = rng.NextDouble();
        if (prefixRoll < 0.4)
        {
            text.Append(Pick(rng, Vocabulary.SubjectPrefixes));
        }

        while (text.Length < 10 || (text.Length < 24 && rng.NextDouble() < 0.6))
        {
            AppendToken(rng, text, englishChance: 0.08, numberChance: 0.05);
        }

        if (rng.NextDouble() < 0.2)
        {
            text.Append(CultureInfo.InvariantCulture, $"（{rng.Next(1, 13)}/{rng.Next(1, 29):00}）");
        }

        return text.Length > 40 ? text.ToString(0, 40) : text.ToString();
    }

    private static string Body(Random rng, string senderName)
    {
        // 長度偏向短信件：中位數約 800 字，少數接近 3000 字
        int target = 200 + (int)(2800 * Math.Pow(rng.NextDouble(), 2.2));
        string signature = Signature(rng, senderName);

        var text = new StringBuilder(target + 200);
        string greeting = Pick(rng, Vocabulary.Greetings);
        text.Append(string.Format(CultureInfo.InvariantCulture, greeting,
            Pick(rng, Vocabulary.Surnames) + Pick(rng, Vocabulary.Titles), Pick(rng, Vocabulary.LatinNames)));
        text.Append("\n\n");

        int sentencesInParagraph = 0;
        while (text.Length < target - signature.Length)
        {
            Sentence(rng, text);
            if (++sentencesInParagraph >= 2 + rng.Next(4))
            {
                text.Append("\n\n");
                sentencesInParagraph = 0;
            }
        }

        if (text.Length + signature.Length > 3000)
        {
            text.Length = 3000 - signature.Length;
        }

        text.Append(signature);
        return text.ToString();
    }

    private static void Sentence(Random rng, StringBuilder text)
    {
        double special = rng.NextDouble();
        if (special < 0.02)
        {
            text.Append("請參考 ").Append(Url(rng)).Append(' ');
        }
        else if (special < 0.035)
        {
            text.Append("請寄至 ").Append(Address(rng)).Append(' ');
        }

        int words = 5 + rng.Next(10);
        int clause = 3 + rng.Next(4);
        for (int i = 0; i < words; i++)
        {
            AppendToken(rng, text, englishChance: 0.05, numberChance: 0.03);
            if (i > 0 && i % clause == 0 && i < words - 1)
            {
                text.Append(rng.NextDouble() < 0.9 ? '，' : '、');
            }
        }

        double end = rng.NextDouble();
        text.Append(end < 0.85 ? '。' : end < 0.93 ? '？' : '！');
    }

    private static void AppendToken(Random rng, StringBuilder text, double englishChance, double numberChance)
    {
        double roll = rng.NextDouble();
        if (roll < englishChance)
        {
            string word = Pick(rng, Vocabulary.EnglishWords);
            AppendLatin(rng, text, rng.NextDouble() < 0.03 ? ToFullWidth(word) : word);
        }
        else if (roll < englishChance + numberChance)
        {
            string number = NumberLike(rng);
            AppendLatin(rng, text, rng.NextDouble() < 0.05 ? ToFullWidth(number) : number);
        }
        else
        {
            text.Append(Vocabulary.ChineseWords[SampleZipf(rng)]);
        }
    }

    private static void AppendLatin(Random rng, StringBuilder text, string token)
    {
        // 台灣的中英混排一半有空白、一半直接相連（例如「Q3報價」）；兩個英數詞之間一定有空白
        bool spaced = rng.NextDouble() < 0.5 || (text.Length > 0 && IsLatinOrDigit(text[^1]));
        if (spaced && text.Length > 0 && text[^1] != ' ')
        {
            text.Append(' ');
        }

        text.Append(token);
        if (spaced)
        {
            text.Append(' ');
        }
    }

    private static string NumberLike(Random rng) => rng.Next(9) switch
    {
        0 => string.Create(CultureInfo.InvariantCulture, $"{rng.Next(2024, 2027)}/{rng.Next(1, 13):00}/{rng.Next(1, 29):00}"),
        1 => string.Create(CultureInfo.InvariantCulture, $"{rng.Next(1, 13)}/{rng.Next(1, 29):00}"),
        2 => string.Create(CultureInfo.InvariantCulture, $"{rng.Next(9, 18)}:{rng.Next(0, 4) * 15:00}"),
        3 => string.Create(CultureInfo.InvariantCulture, $"NT$ {rng.Next(100, 500_000):N0}"),
        4 => string.Create(CultureInfo.InvariantCulture, $"USD {rng.Next(10, 20_000):N0}"),
        5 => string.Create(CultureInfo.InvariantCulture, $"PO-{rng.Next(2024, 2027)}{rng.Next(0, 1_000_000):000000}"),
        6 => string.Create(CultureInfo.InvariantCulture, $"{(char)('A' + rng.Next(26))}{(char)('A' + rng.Next(26))}-{rng.Next(0, 100_000_000):00000000}"),
        7 => string.Create(CultureInfo.InvariantCulture, $"#{rng.Next(1000, 9999)}"),
        _ => rng.Next(1, 200).ToString(CultureInfo.InvariantCulture),
    };

    private static string Url(Random rng)
    {
        string domain = Pick(rng, ["example.com", "example.org", "example.net"]);
        return rng.Next(3) switch
        {
            0 => string.Create(CultureInfo.InvariantCulture, $"https://www.{domain}/docs/{rng.Next(1, 5000)}"),
            1 => string.Create(CultureInfo.InvariantCulture, $"https://drive.{domain}/s/{rng.Next():x8}"),
            _ => string.Create(CultureInfo.InvariantCulture, $"http://intranet.{domain}/form?id={rng.Next(1, 100_000)}"),
        };
    }

    private static (string Name, string Address) Person(Random rng)
    {
        if (rng.NextDouble() < 0.15)
        {
            return (Pick(rng, Vocabulary.Companies), $"{Pick(rng, Vocabulary.RoleMailboxes)}@{Pick(rng, Vocabulary.Domains)}");
        }

        string name = Pick(rng, Vocabulary.Surnames) + Pick(rng, Vocabulary.GivenNameCharacters)
            + (rng.NextDouble() < 0.85 ? Pick(rng, Vocabulary.GivenNameCharacters) : "");
        return (name, Address(rng));
    }

    private static string Address(Random rng)
    {
        string local = Pick(rng, Vocabulary.LatinNames) + (rng.NextDouble() < 0.5 ? "." + Pick(rng, Vocabulary.LatinNames) : "")
            + (rng.NextDouble() < 0.3 ? rng.Next(1, 100).ToString(CultureInfo.InvariantCulture) : "");
        return $"{local}@{Pick(rng, Vocabulary.Domains)}";
    }

    private static string Signature(Random rng, string senderName) =>
        string.Create(CultureInfo.InvariantCulture,
            $"\n\n{Pick(rng, Vocabulary.Closings)}\n{senderName}\n{Pick(rng, Vocabulary.Departments)} | {Pick(rng, Vocabulary.Companies)}\n分機 {rng.Next(1000, 9999)}\n");

    private static string Plant(Random rng, string body, string term)
    {
        string sentence = string.Format(CultureInfo.InvariantCulture, Pick(rng, Vocabulary.PlantTemplates), term);
        int boundary = body.IndexOf('。', rng.Next(body.Length / 2));
        int at = boundary < 0 ? 0 : boundary + 1;
        return body.Insert(at, sentence);
    }

    private static bool IsLatinOrDigit(char c) => char.IsAsciiLetterOrDigit(c) || c is >= '０' and <= '９' or >= 'Ａ' and <= 'Ｚ' or >= 'ａ' and <= 'ｚ';

    private static string ToFullWidth(string text) =>
        string.Concat(text.Select(c => c is >= '!' and <= '~' ? (char)(c + 0xFEE0) : c));

    private static T Pick<T>(Random rng, T[] items) => items[rng.Next(items.Length)];

    private static int SampleZipf(Random rng)
    {
        int index = Array.BinarySearch(CumulativeWeights, rng.NextDouble());
        return Math.Min(index < 0 ? ~index : index, CumulativeWeights.Length - 1);
    }

    private static double[] BuildZipf(int count)
    {
        // Zipf–Mandelbrot：排名 r 的權重為 1/(r+2.7)，前段不至於被單一虛詞壟斷，後段維持長尾
        double[] cumulative = new double[count];
        double sum = 0;
        for (int r = 0; r < count; r++)
        {
            sum += 1.0 / (r + 2.7);
            cumulative[r] = sum;
        }

        for (int r = 0; r < count; r++)
        {
            cumulative[r] /= sum;
        }

        return cumulative;
    }

    private static HashSet<int> PickDistinct(Random rng, int range, int wanted)
    {
        // 部分 Fisher–Yates：取出恰好 wanted 個不重複的索引
        int[] pool = [.. Enumerable.Range(0, range)];
        for (int i = 0; i < wanted; i++)
        {
            int j = rng.Next(i, range);
            (pool[i], pool[j]) = (pool[j], pool[i]);
        }

        return [.. pool.Take(wanted)];
    }

    private static void EnsurePlantedTermsAreUnique()
    {
        string everything = string.Concat(Vocabulary.ChineseWords.Concat(Vocabulary.Surnames).Concat(Vocabulary.GivenNameCharacters)
            .Concat(Vocabulary.Titles).Concat(Vocabulary.Companies).Concat(Vocabulary.Departments).Concat(Vocabulary.Greetings)
            .Concat(Vocabulary.Closings).Concat(Vocabulary.SubjectPrefixes).Concat(Vocabulary.PlantTemplates));
        foreach (PlantedTerm planted in PlantedTerms)
        {
            foreach (char c in planted.Term)
            {
                if (everything.Contains(c, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"Planted character '{c}' also appears in the vocabulary; its frequency would not be controlled.");
                }
            }
        }
    }
}
