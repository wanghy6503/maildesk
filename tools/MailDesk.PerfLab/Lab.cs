using System.Globalization;
using MailDesk.PerfLab.Corpus;
using MailDesk.PerfLab.Storage;

namespace MailDesk.PerfLab;

/// <summary>一個具名的量測情境。情境依清單順序執行，後面的情境可以使用前面情境建好的資料集。</summary>
internal sealed record Scenario(string Name, string Title, Action<LabContext, ReportSection> Run);

internal sealed record LabOptions(IReadOnlyList<int> Sizes, bool Full, int Seed)
{
    public const string Usage = "Usage: MailDesk.PerfLab [--full] [--sizes 10000,100000] [--seed 20261201]";

    /// <summary>預設執行只在這個規模以下建立完整 trigram 索引；它是最慢的索引，十萬封就要三分鐘以上，放不進預設的時間預算。</summary>
    public const int DefaultFullTrigramLimit = 10_000;

    /// <summary>
    /// 預設：一萬與十萬封、精簡的重複次數，整體約三分鐘內完成；建議的索引在兩個規模都量，
    /// 完整 trigram 這個被比較的替代方案只在一萬封量。--full 在所有規模量所有變體並加長量測。
    /// </summary>
    public static LabOptions Parse(string[] args)
    {
        var options = new LabOptions([10_000, 100_000], Full: false, Seed: 20261201);
        for (int i = 0; i < args.Length; i++)
        {
            options = args[i] switch
            {
                "--full" => options with { Full = true },
                "--sizes" when i + 1 < args.Length => options with
                {
                    Sizes = [.. args[++i].Split(',').Select(s => int.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture))],
                },
                "--seed" when i + 1 < args.Length => options with { Seed = int.Parse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture) },
                _ => throw new ArgumentException($"Unknown argument '{args[i]}'. {Usage}"),
            };
        }

        return options;
    }

    public bool IncludesFullTrigram(int size) => Full || size <= DefaultFullTrigramLimit;
}

/// <summary>由建置情境產生、供後續情境共用的資料庫與其正確答案。</summary>
internal sealed class Dataset(int size, string path, MailCorpus corpus, GroundTruth truth)
{
    public int Size { get; } = size;

    public string Path { get; } = path;

    public MailCorpus Corpus { get; } = corpus;

    public GroundTruth Truth { get; } = truth;

    public bool HasTrigram { get; set; }

    public bool HasTrigramDetailNone { get; set; }

    /// <summary>下一封新郵件使用的語料索引；超出語料數量的索引不會植入詞，不影響已知的命中數。</summary>
    public int NextIndex { get; set; } = size;

    public MailMessage NewMessage() => Corpus.Create(NextIndex++);
}

internal sealed class LabContext(LabOptions options, string workDirectory)
{
    public LabOptions Options { get; } = options;

    public string WorkDirectory { get; } = workDirectory;

    public Dictionary<int, Dataset> Datasets { get; } = [];

    public Dataset Dataset(int size) => Datasets.TryGetValue(size, out Dataset? dataset)
        ? dataset
        : throw new InvalidOperationException($"Dataset of {size} messages has not been built; the index build scenario must run first.");

    public static void Progress(string message) =>
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[{DateTime.Now:HH:mm:ss}] {message}"));
}
