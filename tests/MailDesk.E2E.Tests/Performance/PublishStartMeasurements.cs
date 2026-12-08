using System.Diagnostics;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>
/// 自足式發行有沒有預先編譯的冷啟動差異，供封裝決定預設值。發行的參數與發行指令稿相同（只有預先編譯的開關不同），
/// 兩種輸出都發行到建置輸出的 <c>perf/publish</c>，不修改存放庫的發行設定。只在明確要求時執行；發行本身要數分鐘。
/// </summary>
[Collection(PerfSerial.Name)]
public sealed class PublishStartMeasurements
{
    private const int Launches = 5;
    private const string Evidence = "publish-cold-start.jsonl";

    private static readonly TimeSpan PublishTimeout = TimeSpan.FromMinutes(20);

    [Fact(Explicit = true)]
    public void Self_contained_publishing_with_and_without_ahead_of_time_compilation_is_compared()
    {
        string root = PerfCorpus.RepositoryRoot();
        string profile = Path.Combine(Path.GetTempPath(), "MailDesk.Perf", "publish-" + Guid.NewGuid().ToString("N"));
        PerfCorpus.Prepare(profile);
        MachineLoad load = MachineLoad.Start();
        try
        {
            var variants = new List<object>();
            foreach ((string name, bool readyToRun) in new[] { ("readyToRun", true), ("jitOnly", false) })
            {
                string output = Path.Combine(BuildOutput.ArtifactsPath, "perf", "publish", name);
                Publish(root, output, readyToRun);
                string executable = Path.Combine(output, "MailDesk.exe");
                Assert.True(File.Exists(executable), "The publish output has no MailDesk.exe: " + output);

                // 剛發行完的第一次啟動要把新的檔案讀進系統快取，比之後的每一次都慢很多；先啟動一次不計入，兩個變體才公平
                ColdStartProbe.Measure(executable, profile);

                var window = new List<double>();
                var interactive = new List<double>();
                var started = new List<double>();
                for (int launch = 0; launch < Launches; launch++)
                {
                    ColdStart measured = ColdStartProbe.Measure(executable, profile);
                    window.Add(measured.Window);
                    interactive.Add(measured.Interactive);
                    started.Add(measured.ShellStarted);
                    load.Observe();
                }

                variants.Add(new
                {
                    variant = name,
                    readyToRun,
                    sizeMegabytes = Math.Round(Size(output) / 1024d / 1024d, 1),
                    files = Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length,
                    shellStartedMilliseconds = PerfSummary.Of(started),
                    mainWindowMilliseconds = PerfSummary.Of(window),
                    interactiveMilliseconds = PerfSummary.Of(interactive),
                    samples = interactive.Select(value => Math.Round(value, 1)),
                });
            }

            PerfReport.Append(Evidence, new
            {
                check = "self-contained publish cold start",
                environment = PerfReport.Environment(),
                load = load.ToRecord(),
                corpus = new { messages = PerfCorpus.MessageCount, accounts = PerfCorpus.AccountCount },
                launchesPerVariant = Launches,
                variants,
            });

            Assert.Equal(2, variants.Count);
        }
        finally
        {
            PerfFiles.Delete(profile);
        }
    }

    private static void Publish(string repositoryRoot, string output, bool readyToRun)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = repositoryRoot,
        };
        foreach (string argument in new[]
        {
            "publish", Path.Combine(repositoryRoot, "src", "MailDesk.Desktop"),
            "-c", "Release", "-r", "win-x64", "--self-contained",
            "-p:PublishReadyToRun=" + (readyToRun ? "true" : "false"),

            // 與發行指令稿相同：偵錯符號不隨產品散布
            "-p:DebugType=none",
            "-o", output,
        })
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Process.Start returned no process for the publish.");
        Task<string> error = process.StandardError.ReadToEndAsync();
        Task<string> output2 = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(PublishTimeout))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"Publishing did not finish within {PublishTimeout.TotalMinutes:0} minutes.");
        }

        process.WaitForExit();
        Assert.True(
            process.ExitCode == 0,
            $"Publishing exited with code {process.ExitCode}: {error.GetAwaiter().GetResult()}{output2.GetAwaiter().GetResult()}");
    }

    private static long Size(string directory) =>
        Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length);
}
