// OpenCC 候選方案的量測工具。每次執行只量一個引擎與一個設定，讓記憶體數字不互相干擾。
//
//   convert  --engine <native|openccnet-jieba|openccnet-maxmatch> --config <s2tw|s2twp> --in <語料> --out <輸出>
//            [--native-dll <opencc.dll>] [--native-share <share/opencc>] [--dict <Dictionary>] [--jieba <JiebaResource>]
//            逐行轉換並輸出；以 JSON 印出建立時間、冷與暖的吞吐量、記憶體。
//   parallel 同上，另加 --threads <n>：同一個轉換器同時被 n 個執行緒使用，與單執行緒結果逐行比對。
//   open     只建立轉換器（用來測試路徑、缺字典、字典損毀），轉換一句後印出結果或錯誤。
//   memory   --native-dll <dll> --configs <設定檔1;設定檔2;...>：依序建立多個原生轉換器，記錄每一步的記憶體。
//   edge     原生 C API 的邊界輸入：空字串、內嵌 NUL、不合法的 UTF-8、長度參數截斷、超長輸入。

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using OpenCCNET;

Console.OutputEncoding = new UTF8Encoding(false);
var options = ParseArgs(args);
var command = args.Length > 0 ? args[0] : "";
var json = new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

try
{
    object result = command switch
    {
        "convert" => RunConvert(options),
        "parallel" => RunParallel(options),
        "open" => RunOpen(options),
        "edge" => RunEdge(options),
        "memory" => RunMemory(options),
        _ => throw new ArgumentException("command must be convert, parallel, open or edge"),
    };
    Console.WriteLine(JsonSerializer.Serialize(result, json));
    return 0;
}
catch (Exception ex)
{
    Console.WriteLine(JsonSerializer.Serialize(new { error = ex.GetType().FullName, message = ex.Message, inner = ex.InnerException?.Message }, json));
    return 3;
}

static Dictionary<string, string> ParseArgs(string[] args)
{
    var d = new Dictionary<string, string>();
    for (var i = 1; i + 1 < args.Length; i += 2) d[args[i].TrimStart('-')] = args[i + 1];
    return d;
}

static IConverter CreateEngine(Dictionary<string, string> o, out double createMs, out double loadLibraryMs)
{
    var engine = o["engine"];
    var config = o["config"];
    var sw = Stopwatch.StartNew();
    loadLibraryMs = 0;
    IConverter converter;
    if (engine == "native")
    {
        NativeOpenCc.Load(o["native-dll"]);
        loadLibraryMs = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        var configPath = o.TryGetValue("native-config", out var explicitConfig) ? explicitConfig : Path.Combine(o["native-share"], config + ".json");
        converter = new NativeConverter(configPath);
    }
    else
    {
        var mode = engine == "openccnet-maxmatch" ? SegmentMode.MaxMatch : SegmentMode.Jieba;
        ZhConverter.Initialize(o["dict"], o["jieba"], false, mode);
        converter = new OpenCcNetConverter(config == "s2twp");
    }
    createMs = sw.Elapsed.TotalMilliseconds;
    return converter;
}

static object Memory()
{
    using var p = Process.GetCurrentProcess();
    p.Refresh();
    return new
    {
        workingSetMB = Math.Round(p.WorkingSet64 / 1048576.0, 1),
        privateMB = Math.Round(p.PrivateMemorySize64 / 1048576.0, 1),
        managedHeapMB = Math.Round(GC.GetTotalMemory(true) / 1048576.0, 1),
    };
}

static object RunConvert(Dictionary<string, string> o)
{
    var lines = File.ReadAllLines(o["in"], Encoding.UTF8);
    var chars = lines.Sum(l => l.Length);
    var memBefore = Memory();
    var converter = CreateEngine(o, out var createMs, out var loadMs);
    var memAfterCreate = Memory();

    // 冷：建立後第一次完整處理語料（含 JIT、字典分頁載入、快取暖機）
    var output = new string[lines.Length];
    var sw = Stopwatch.StartNew();
    for (var i = 0; i < lines.Length; i++) output[i] = converter.Convert(lines[i]);
    var coldMs = sw.Elapsed.TotalMilliseconds;
    File.WriteAllLines(o["out"], output, new UTF8Encoding(false));

    // 暖：再逐行處理五次取中位數
    var warm = new List<double>();
    for (var round = 0; round < 5; round++)
    {
        sw.Restart();
        for (var i = 0; i < lines.Length; i++) converter.Convert(lines[i]);
        warm.Add(sw.Elapsed.TotalMilliseconds);
    }
    warm.Sort();
    var warmMs = warm[2];

    // 整份語料當成一個字串轉換（長文字的情況），取三次中位數
    var whole = string.Join("\n", lines);
    var wholeTimes = new List<double>();
    string wholeOut = "";
    for (var round = 0; round < 3; round++)
    {
        sw.Restart();
        wholeOut = converter.Convert(whole);
        wholeTimes.Add(sw.Elapsed.TotalMilliseconds);
    }
    wholeTimes.Sort();
    var wholeMatchesLines = wholeOut == string.Join("\n", output);
    var memAfterConvert = Memory();

    // 第二個轉換器的建立時間（同一程序內，字典檔已在檔案快取中）
    var sw2 = Stopwatch.StartNew();
    var second = o["engine"] == "native" ? (IConverter)new NativeConverter(o.TryGetValue("native-config", out var c) ? c : Path.Combine(o["native-share"], o["config"] + ".json")) : null;
    if (second is null)
    {
        ZhConverter.Initialize(o["dict"], o["jieba"], false, o["engine"] == "openccnet-maxmatch" ? SegmentMode.MaxMatch : SegmentMode.Jieba);
    }
    var secondCreateMs = sw2.Elapsed.TotalMilliseconds;
    var memAfterSecond = Memory();
    second?.Dispose();
    converter.Dispose();

    return new
    {
        engine = o["engine"],
        config = o["config"],
        lines = lines.Length,
        utf16Chars = chars,
        loadLibraryMs = Math.Round(loadMs, 2),
        createMs = Math.Round(createMs, 1),
        secondCreateMs = Math.Round(secondCreateMs, 1),
        coldMs = Math.Round(coldMs, 1),
        coldCharsPerSec = Math.Round(chars / (coldMs / 1000)),
        warmPerLineMs = Math.Round(warmMs, 1),
        warmPerLineCharsPerSec = Math.Round(chars / (warmMs / 1000)),
        wholeTextMs = Math.Round(wholeTimes[1], 1),
        wholeTextCharsPerSec = Math.Round(whole.Length / (wholeTimes[1] / 1000)),
        wholeTextEqualsLineByLine = wholeMatchesLines,
        memBefore,
        memAfterCreate,
        memAfterConvert,
        memAfterSecondConverter = memAfterSecond,
    };
}

static object RunParallel(Dictionary<string, string> o)
{
    var lines = File.ReadAllLines(o["in"], Encoding.UTF8);
    var threads = int.Parse(o.GetValueOrDefault("threads", "8"));
    var rounds = int.Parse(o.GetValueOrDefault("rounds", "5"));
    var converter = CreateEngine(o, out _, out _);
    var baseline = lines.Select(converter.Convert).ToArray();

    long mismatches = 0, exceptions = 0, conversions = 0;
    var examples = new List<string>();
    var sw = Stopwatch.StartNew();
    var workers = Enumerable.Range(0, threads).Select(t => new Thread(() =>
    {
        for (var r = 0; r < rounds; r++)
        {
            for (var k = 0; k < lines.Length; k++)
            {
                var i = (k + t * 977 + r * 131) % lines.Length;
                try
                {
                    var got = converter.Convert(lines[i]);
                    Interlocked.Increment(ref conversions);
                    if (got != baseline[i])
                    {
                        Interlocked.Increment(ref mismatches);
                        lock (examples) if (examples.Count < 5) examples.Add($"line {i + 1}: {got}");
                    }
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref exceptions);
                    lock (examples) if (examples.Count < 5) examples.Add($"line {i + 1}: {ex.GetType().Name}: {ex.Message}");
                }
            }
        }
    })).ToList();
    workers.ForEach(w => w.Start());
    workers.ForEach(w => w.Join());
    var elapsed = sw.Elapsed.TotalMilliseconds;
    var chars = (double)lines.Sum(l => l.Length) * threads * rounds;
    converter.Dispose();
    return new
    {
        engine = o["engine"],
        config = o["config"],
        threads,
        rounds,
        conversions,
        mismatches,
        exceptions,
        examples,
        elapsedMs = Math.Round(elapsed, 1),
        aggregateCharsPerSec = Math.Round(chars / (elapsed / 1000)),
    };
}

static object RunOpen(Dictionary<string, string> o)
{
    var converter = CreateEngine(o, out var createMs, out _);
    var sample = o.GetValueOrDefault("text", "我们发现这个软件的默认设置需要修改，鼠标和打印机都连不上网络。");
    var converted = converter.Convert(sample);
    converter.Dispose();
    return new { ok = true, createMs = Math.Round(createMs, 1), input = sample, output = converted };
}

static object RunMemory(Dictionary<string, string> o)
{
    NativeOpenCc.Load(o["native-dll"]);
    var steps = new List<object> { new { step = "載入 DLL 後", memory = Memory() } };
    var converters = new List<NativeConverter>();
    foreach (var config in o["configs"].Split(';'))
    {
        var sw = Stopwatch.StartNew();
        var c = new NativeConverter(config);
        c.Convert("我们发现这个软件的默认设置需要修改。");
        converters.Add(c);
        steps.Add(new { step = "建立 " + Path.GetFileName(config), createMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1), memory = Memory() });
    }
    converters.ForEach(c => c.Dispose());
    steps.Add(new { step = "全部關閉後", memory = Memory() });
    return steps;
}

static object RunEdge(Dictionary<string, string> o)
{
    NativeOpenCc.Load(o["native-dll"]);
    using var c = new NativeConverter(Path.Combine(o["native-share"], "s2twp.json"));
    var cases = new List<object>();
    void Case(string name, byte[] bytes, nuint length)
    {
        var r = c.ConvertBytes(bytes, length);
        cases.Add(new { name, inputHex = Convert.ToHexString(bytes.Take(24).ToArray()), length = length == nuint.MaxValue ? "-1 (NUL 結尾)" : length.ToString(), r.ok, r.output, outputHex = r.output is null ? null : Convert.ToHexString(Encoding.UTF8.GetBytes(r.output).Take(24).ToArray()), r.error });
    }
    var u = (string s) => Encoding.UTF8.GetBytes(s);
    Case("空字串", [0], 0);
    Case("內嵌 NUL（以長度傳入）", [.. u("发展"), 0, .. u("后来")], 12);
    Case("內嵌 NUL（以 -1 傳入，到 NUL 為止）", [.. u("发展"), 0, .. u("后来"), 0], nuint.MaxValue);
    Case("不合法的 UTF-8：單獨的 0xFF", [.. u("软件"), 0xFF, .. u("鼠标")], 13);
    Case("不合法的 UTF-8：截斷的三位元組序列", [.. u("软件"), 0xE4, 0xB8, .. u("鼠标")], 14);
    Case("不合法的 UTF-8：代理對編碼（CESU）", [.. u("内存"), 0xED, 0xA0, 0xBD, 0xED, 0xB8, 0x80], 12);
    Case("長度在多位元組字元中間截斷", u("软件开发"), 4);
    Case("只有 ASCII", u("hello, world 12345"), (nuint)u("hello, world 12345").Length);
    Case("擴充 B 區漢字", u("赵孟𫖯写的字"), (nuint)u("赵孟𫖯写的字").Length);
    Case("組合字元與表情符號", u("咖啡☕️和面包🍞👨‍👩‍👧"), (nuint)u("咖啡☕️和面包🍞👨‍👩‍👧").Length);
    var big = string.Concat(Enumerable.Repeat("我们发现这个软件的默认设置需要修改。", 300_000));
    var sw = Stopwatch.StartNew();
    var bigOut = c.Convert(big);
    cases.Add(new { name = "540 萬字元的單一字串", inputChars = big.Length, outputChars = bigOut.Length, ms = Math.Round(sw.Elapsed.TotalMilliseconds) });
    return cases;
}

interface IConverter : IDisposable
{
    string Convert(string text);
}

sealed class OpenCcNetConverter(bool phrases) : IConverter
{
    public string Convert(string text) => ZhConverter.HansToTW(text, phrases);
    public void Dispose() { }
}

sealed unsafe class NativeConverter : IConverter
{
    private nint handle;

    public NativeConverter(string configPath)
    {
        handle = NativeOpenCc.Open(configPath);
        if (handle == -1)
        {
            throw new InvalidOperationException("opencc_open_w 失敗：" + NativeOpenCc.LastError());
        }
    }

    public string Convert(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var r = ConvertBytes(bytes, (nuint)bytes.Length);
        return r.ok ? r.output! : throw new InvalidOperationException("opencc_convert_utf8 失敗：" + r.error);
    }

    public (bool ok, string? output, string? error) ConvertBytes(byte[] bytes, nuint length)
    {
        fixed (byte* p = bytes)
        {
            var result = NativeOpenCc.ConvertUtf8(handle, p, length);
            if (result == 0) return (false, null, NativeOpenCc.LastError());
            try { return (true, Marshal.PtrToStringUTF8(result), null); }
            finally { NativeOpenCc.Free(result); }
        }
    }

    public void Dispose()
    {
        if (handle != 0 && handle != -1) NativeOpenCc.Close(handle);
        handle = 0;
    }
}

static unsafe class NativeOpenCc
{
    private static delegate* unmanaged[Cdecl]<char*, nint> open;
    private static delegate* unmanaged[Cdecl]<nint, byte*, nuint, nint> convert;
    private static delegate* unmanaged[Cdecl]<nint, void> free;
    private static delegate* unmanaged[Cdecl]<nint, int> close;
    private static delegate* unmanaged[Cdecl]<nint> error;

    public static void Load(string dllPath)
    {
        if (open != null) return;
        var lib = NativeLibrary.Load(Path.GetFullPath(dllPath));
        open = (delegate* unmanaged[Cdecl]<char*, nint>)NativeLibrary.GetExport(lib, "opencc_open_w");
        convert = (delegate* unmanaged[Cdecl]<nint, byte*, nuint, nint>)NativeLibrary.GetExport(lib, "opencc_convert_utf8");
        free = (delegate* unmanaged[Cdecl]<nint, void>)NativeLibrary.GetExport(lib, "opencc_convert_utf8_free");
        close = (delegate* unmanaged[Cdecl]<nint, int>)NativeLibrary.GetExport(lib, "opencc_close");
        error = (delegate* unmanaged[Cdecl]<nint>)NativeLibrary.GetExport(lib, "opencc_error");
    }

    public static nint Open(string path)
    {
        fixed (char* p = path) return open(p);
    }

    public static nint ConvertUtf8(nint h, byte* input, nuint length) => convert(h, input, length);
    public static void Free(nint p) => free(p);
    public static int Close(nint h) => close(h);
    public static string LastError() => Marshal.PtrToStringUTF8(error()) ?? "";
}
