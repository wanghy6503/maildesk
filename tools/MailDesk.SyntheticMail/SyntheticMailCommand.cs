using System.Globalization;

namespace MailDesk.SyntheticMail;

/// <summary>命令列：解析參數、檢查設定檔目錄、產生資料並印出摘要。</summary>
public static class SyntheticMailCommand
{
    public const int Succeeded = 0;

    public const int Failed = 1;

    /// <summary>參數錯誤，或設定檔目錄已有資料而沒有要求覆寫。</summary>
    public const int Refused = 2;

    public const string Usage =
        "Usage: MailDesk.SyntheticMail --profile <directory> [--messages 10000] [--accounts 3] [--seed 1] "
        + "[--origin 2026-12-01T00:00:00Z] [--overwrite] [--digest]";

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        SyntheticMailOptions options;
        bool digest;
        try
        {
            (options, digest) = Parse(args);
        }
        catch (Exception e) when (e is ArgumentException or FormatException or OverflowException)
        {
            error.WriteLine(e.Message);
            error.WriteLine(Usage);
            return Refused;
        }

        if (SyntheticMailGenerator.FindProfileConflict(options.ProfileDirectory, options.Overwrite) is { } conflict)
        {
            error.WriteLine(conflict);
            return Refused;
        }

        output.WriteLine(Invariant(
            $"Generating {options.MessageCount:N0} messages in {options.AccountCount} accounts (seed {options.Seed}, origin {options.Origin:O}) into {Path.GetFullPath(options.ProfileDirectory)}"));
        int step = Math.Max(options.MessageCount / 10, 1);
        int reported = 0;
        var progress = new SynchronousProgress(written =>
        {
            if (written - reported >= step || written == options.MessageCount)
            {
                reported = written;
                output.WriteLine(Invariant($"  {written:N0} / {options.MessageCount:N0}"));
            }
        });

        SyntheticMailResult result;
        try
        {
            result = await SyntheticMailGenerator.GenerateAsync(options, progress, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            error.WriteLine("Canceled; the profile directory is incomplete.");
            return Failed;
        }

        double[] sorted = [.. result.TransactionMilliseconds.Order()];
        output.WriteLine(Invariant(
            $"Wrote {result.Messages:N0} messages ({result.Placements:N0} copies, {result.Threads:N0} threads) in {sorted.Length:N0} transactions: {result.Elapsed.TotalSeconds:F1} s, {result.Messages / Math.Max(result.Elapsed.TotalSeconds, 0.001):N0} messages/s, transaction p50 {Percentile(sorted, 0.50):F1} ms, p95 {Percentile(sorted, 0.95):F1} ms"));
        output.WriteLine(Invariant($"Content: {result.ContentFiles:N0} files, {result.ContentBytes / 1024d / 1024d:F1} MB"));
        output.WriteLine("Database: " + result.Profile.DatabaseFile);
        if (digest)
        {
            output.WriteLine("Digest: " + ProfileDigest.Compute(result.Profile.Root));
        }

        return Succeeded;
    }

    private static (SyntheticMailOptions Options, bool Digest) Parse(string[] args)
    {
        string? profile = null;
        var options = new SyntheticMailOptions { ProfileDirectory = "." };
        bool digest = false;
        for (int i = 0; i < args.Length; i++)
        {
            string name = args[i];
            switch (name)
            {
                case "--profile":
                    profile = Value(args, ref i);
                    break;
                case "--messages":
                    options = options with { MessageCount = int.Parse(Value(args, ref i), NumberStyles.Integer, CultureInfo.InvariantCulture) };
                    break;
                case "--accounts":
                    options = options with { AccountCount = int.Parse(Value(args, ref i), NumberStyles.Integer, CultureInfo.InvariantCulture) };
                    break;
                case "--seed":
                    options = options with { Seed = int.Parse(Value(args, ref i), NumberStyles.Integer, CultureInfo.InvariantCulture) };
                    break;
                case "--origin":
                    options = options with
                    {
                        Origin = DateTimeOffset.Parse(Value(args, ref i), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUniversalTime(),
                    };
                    break;
                case "--overwrite":
                    options = options with { Overwrite = true };
                    break;
                case "--digest":
                    digest = true;
                    break;
                default:
                    throw new ArgumentException($"Unknown argument '{name}'.");
            }
        }

        if (string.IsNullOrWhiteSpace(profile))
        {
            throw new ArgumentException("--profile is required.");
        }

        options = options with { ProfileDirectory = profile };
        options.Validate();
        return (options, digest);
    }

    private static string Value(string[] args, ref int index) =>
        index + 1 < args.Length ? args[++index] : throw new ArgumentException($"{args[index]} needs a value.");

    private static double Percentile(double[] sorted, double fraction) =>
        sorted.Length == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(fraction * sorted.Length) - 1, 0, sorted.Length - 1)];

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    /// <summary>在回報的執行緒上直接呼叫的進度；<see cref="Progress{T}"/> 會排到執行緒集區，輸出順序不固定。</summary>
    private sealed class SynchronousProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }
}
