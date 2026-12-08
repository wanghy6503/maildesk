using System.Globalization;
using System.IO.Pipes;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>應用程式經控制通道回報的行程內數字；取得不到的項目是 -1。</summary>
internal sealed record PerfStats(long ManagedBytes, int Gen0, int Gen1, int Gen2, int ChangeSetSubscriptions, int Windows, long Stalls, long LongestStallMilliseconds)
{
    public static PerfStats Parse(string reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        Dictionary<string, string> values = reply
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .Where(pair => pair.Length == 2)
            .ToDictionary(pair => pair[0], pair => pair[1], StringComparer.Ordinal);
        long Number(string name) =>
            values.TryGetValue(name, out string? text) && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed) ? parsed : -1;
        return new PerfStats(
            Number("managedBytes"),
            (int)Number("gen0"),
            (int)Number("gen1"),
            (int)Number("gen2"),
            (int)Number("changeSetSubscriptions"),
            (int)Number("windows"),
            Number("stalls"),
            Number("longestStallMs"));
    }

    public object ToRecord() => new
    {
        managedMegabytes = Math.Round(ManagedBytes / 1024d / 1024d, 1),
        gen0 = Gen0,
        gen1 = Gen1,
        gen2 = Gen2,
        changeSetSubscriptions = ChangeSetSubscriptions,
        windows = Windows,
        stalls = Stalls,
        longestStallMilliseconds = LongestStallMilliseconds,
    };
}

/// <summary>
/// 連到應用程式的量測控制通道（具名管道）。通道只在啟動時設定了管道名稱的環境變數時存在，
/// 所以只有量測啟動的執行個體有它。每個命令一行，回覆也是一行。
/// </summary>
internal sealed class PerfControl : IDisposable
{
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(30);

    private readonly NamedPipeClientStream _pipe;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;

    private PerfControl(NamedPipeClientStream pipe)
    {
        _pipe = pipe;
        _reader = new StreamReader(pipe, leaveOpen: true);
        _writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
    }

    /// <summary>為一次啟動產生的管道名稱。</summary>
    public static string NewPipeName() => "maildesk-perf-" + Guid.NewGuid().ToString("N");

    public static PerfControl Connect(string pipeName, TimeSpan timeout)
    {
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            pipe.Connect((int)timeout.TotalMilliseconds);
            return new PerfControl(pipe);
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }

    /// <summary>設定停頓記錄要附上的標籤。</summary>
    public void Activity(string name) => Send("activity " + name);

    /// <summary>觸發系統從睡眠恢復時走的同一條路（不讓這台電腦睡眠）。</summary>
    public void Resume() => Send("resume");

    public PerfStats Stats() => PerfStats.Parse(Send("stats"));

    public string Send(string command)
    {
        _writer.WriteLine(command);
        string reply = _reader.ReadLineAsync().WaitAsync(ReplyTimeout).GetAwaiter().GetResult()
            ?? throw new InvalidOperationException($"The measurement control channel closed while answering '{command}'.");
        if (reply.StartsWith("error", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"The measurement control channel refused '{command}': {reply}");
        }

        return reply;
    }

    public void Dispose()
    {
        _reader.Dispose();
        _writer.Dispose();
        _pipe.Dispose();
    }
}
