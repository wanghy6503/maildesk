using System.Diagnostics;
using MailDesk.Core.Tests.Sync.Model;

namespace MailDesk.Core.Tests.Sync;

/// <summary>
/// 模型伺服器的隨機變異測試：記憶體內的 IMAP 模型與本機副本，以測試用的執行迴圈依規劃執行步驟、以套用函式寫入結果。
/// 隨機穿插新信、刪除、旗標變更、重建資料夾（世代改變）、不完整的回應、抓取途中斷線，以及步驟之間與交易之間的當機。
/// 每個步驟寫入後與每個當機的時間點檢查：不誤刪、不漏信（已同步範圍中伺服器的郵件都有副本）、副本都屬於檢查點的世代、已同步範圍只擴大、MODSEQ 的意義；
/// 停止變異後再執行有限的幾輪，本機的副本與旗標和伺服器完全一致。種子固定；失敗時印出種子、能力與步驟。
/// </summary>
internal static class ModelScenarios
{
    public const int SeedsPerProfile = 12;
    public const int RoundsPerSeed = 40;

    public static TheoryData<bool, bool, bool, bool> Profiles(bool withQuirk)
    {
        var data = new TheoryData<bool, bool, bool, bool>();
        foreach (bool esearch in new[] { false, true })
        {
            foreach (bool limited in new[] { false, true })
            {
                foreach (bool reportsUidNext in new[] { true, false })
                {
                    foreach (bool quirk in withQuirk ? new[] { false, true } : new[] { false })
                    {
                        data.Add(esearch, limited, reportsUidNext, quirk);
                    }
                }
            }
        }

        return data;
    }

    public static void Run(int regime, ModelProfile profile)
    {
        int profileIndex = (regime * 16) + (profile.ESearch ? 8 : 0) + (profile.MessageLimit is null ? 0 : 4) + (profile.ReportsUidNext ? 0 : 2) + (profile.ModSeqQuirk ? 1 : 0);
        var stopwatch = Stopwatch.StartNew();
        int steps = 0;
        for (int i = 0; i < SeedsPerProfile; i++)
        {
            var runner = new ModelSyncRunner((profileIndex * 1000) + i, profile);
            runner.Run(RoundsPerSeed);
            steps += runner.AppliedSteps;
        }

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"{profile}: {SeedsPerProfile} seeds x {RoundsPerSeed} rounds, {steps} applied steps, {stopwatch.ElapsedMilliseconds} ms");
    }
}

public sealed class SyncPlannerModelQResyncTests
{
    public static TheoryData<bool, bool, bool, bool> Profiles => ModelScenarios.Profiles(withQuirk: true);

    [Theory]
    [MemberData(nameof(Profiles))]
    public void With_qresync_random_mutations_never_lose_or_wrongly_remove_mail_and_converge(bool esearch, bool limited, bool reportsUidNext, bool quirk) =>
        ModelScenarios.Run(0, new ModelProfile(QResync: true, CondStore: true, esearch, limited ? 300u : null, reportsUidNext, quirk));
}

public sealed class SyncPlannerModelCondStoreTests
{
    public static TheoryData<bool, bool, bool, bool> Profiles => ModelScenarios.Profiles(withQuirk: true);

    [Theory]
    [MemberData(nameof(Profiles))]
    public void With_condstore_only_random_mutations_never_lose_or_wrongly_remove_mail_and_converge(bool esearch, bool limited, bool reportsUidNext, bool quirk) =>
        ModelScenarios.Run(1, new ModelProfile(QResync: false, CondStore: true, esearch, limited ? 300u : null, reportsUidNext, quirk));
}

public sealed class SyncPlannerModelPlainTests
{
    public static TheoryData<bool, bool, bool, bool> Profiles => ModelScenarios.Profiles(withQuirk: false);

    [Theory]
    [MemberData(nameof(Profiles))]
    public void Without_qresync_or_condstore_random_mutations_never_lose_or_wrongly_remove_mail_and_converge(bool esearch, bool limited, bool reportsUidNext, bool quirk) =>
        ModelScenarios.Run(2, new ModelProfile(QResync: false, CondStore: false, esearch, limited ? 300u : null, reportsUidNext, quirk));
}
