using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Sending;

namespace MailDesk.Infrastructure.Tests.Sending;

/// <summary>
/// 隨機的操作序列（建立、命令、排程觸發與錯過、開始提交與每一種結果、啟動時的復原、時間前進、返回草稿後再次凍結）
/// 每一步之後檢查跨資料表的不變條件：排程中的寄送恰好有一個等待中的寄送排程、等待中的寄送排程只屬於排程中的寄送、
/// 寄送排程不比寄送活得久、已提交的草稿恰好被一筆未接受的寄送參照、未接受的寄送參照的草稿都是已提交。
/// </summary>
public sealed class SubmissionInvariantTests : IDisposable
{
    private const int Steps = 120;

    private readonly SendingFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Random_operations_keep_schedules_and_drafts_consistent_with_the_submissions(int seed)
    {
        var random = new Random(seed);
        AccountId account = await _fixture.AddAccountAsync();
        IdentityId identity = await _fixture.AccountIdentityAsync(account);
        var submissions = new List<SubmissionId>();
        var drafts = new List<DraftId>();
        var visited = new HashSet<string>();

        for (int step = 0; step < Steps; step++)
        {
            int operation = random.Next(14);
            SubmissionId? target = submissions.Count == 0 ? null : submissions[random.Next(submissions.Count)];
            switch (operation)
            {
                case 0:
                    DraftId draft = await _fixture.AddDraftAsync(account, identity);
                    drafts.Add(draft);
                    submissions.Add(await _fixture.CreateAsync(WithTiming(SendingFixture.Request(account, identity, draft), random)));
                    break;
                case 1:
                    // 返回草稿或捨棄之後回到編輯中的草稿可以再次凍結
                    DraftId? editing = await EditingDraftAsync(drafts);
                    if (editing is { } reopened)
                    {
                        submissions.Add(await _fixture.CreateAsync(WithTiming(SendingFixture.Request(account, identity, reopened), random)));
                    }

                    break;
                case 2 when target is { } id:
                    await _fixture.Service.SendNowAsync(id, Token);
                    break;
                case 3 when target is { } id:
                    await _fixture.Service.ReturnToDraftAsync(id, Token);
                    break;
                case 4 when target is { } id:
                    await _fixture.Service.RescheduleAsync(id, _fixture.Time.Now.AddMinutes(random.Next(1, 120)), Token);
                    break;
                case 5 when target is { } id:
                    await _fixture.Service.RetryAsync(id, Token);
                    break;
                case 6 when target is { } id:
                    await _fixture.Service.DiscardAsync(id, Token);
                    break;
                case 7 when target is { } id:
                    await (random.Next(2) == 0 ? _fixture.Service.ConfirmSentAsync(id, Token) : _fixture.Service.ResendAsync(id, Token));
                    break;
                case 8 when target is { } id:
                    await _fixture.FireScheduleAsync(id, missed: random.Next(4) == 0);
                    break;
                case 9 when target is { } id:
                    await _fixture.Service.BeginAsync(id, Token);
                    break;
                case 10 when target is { } id:
                    await _fixture.Service.RecordResultAsync(id, RandomResult(random));
                    break;
                case 11:
                    await _fixture.Service.RecoverInterruptedAsync(Token);
                    break;
                case 12:
                    _fixture.Time.Advance(TimeSpan.FromMinutes(random.Next(1, 90)));
                    break;
                case 13:
                    await _fixture.WriteAsync(t => _fixture.Store.PurgeFinished(t, _fixture.Time.Now));
                    break;
            }

            await AssertConsistentAsync(step);
            visited.UnionWith(await _fixture.QueryAsync<string>("SELECT DISTINCT state FROM submission"));
        }

        // 序列要走過大部分的狀態，檢查才有意義
        Assert.True(visited.Count >= 5, $"Only visited {string.Join(", ", visited)}");
    }

    private static NewSubmission WithTiming(NewSubmission request, Random random) => random.Next(3) switch
    {
        0 => request,
        1 => request with { Countdown = TimeSpan.FromSeconds(5) },
        _ => request with { SendAt = SendingFixture.Start.AddYears(1) },
    };

    private static SubmissionResult RandomResult(Random random)
    {
        var error = new SubmissionError("Network", "Unreachable", null);
        return random.Next(6) switch
        {
            0 => new SubmissionAccepted("250 OK"),
            1 => new SubmissionRetryableFailure(error),
            2 => new SubmissionRetryableFailure(error, NetworkUnavailable: true),
            3 => new SubmissionPermanentFailure(SubmissionAttentionReason.ServerRejected, error, [], null),
            4 => new SubmissionAuthenticationFailure(error),
            _ => new SubmissionOutcomeUnknown(error),
        };
    }

    private async Task<DraftId?> EditingDraftAsync(List<DraftId> drafts)
    {
        foreach (DraftId draft in drafts)
        {
            if (await _fixture.ScalarAsync<string?>("SELECT state FROM draft WHERE id = @id", new { id = draft.Value }) == "editing")
            {
                return draft;
            }
        }

        return null;
    }

    private async Task AssertConsistentAsync(int step)
    {
        var problems = new List<string>();
        await CountAsync(
            problems,
            "a scheduled submission without exactly one pending schedule",
            """
            SELECT count(*) FROM submission s
            WHERE s.state = 'scheduled'
              AND (SELECT count(*) FROM schedule c WHERE c.kind = 'send' AND c.owner_id = s.id AND c.state = 'pending') <> 1
            """);
        await CountAsync(
            problems,
            "a pending send schedule of a submission that is not scheduled",
            """
            SELECT count(*) FROM schedule c
            WHERE c.kind = 'send' AND c.state = 'pending'
              AND NOT EXISTS (SELECT 1 FROM submission s WHERE s.id = c.owner_id AND s.state = 'scheduled')
            """);
        await CountAsync(
            problems,
            "a send schedule that outlived its submission",
            "SELECT count(*) FROM schedule c WHERE c.kind = 'send' AND NOT EXISTS (SELECT 1 FROM submission s WHERE s.id = c.owner_id)");
        await CountAsync(
            problems,
            "a submitted draft not referenced by exactly one open submission",
            """
            SELECT count(*) FROM draft d
            WHERE d.state = 'submitted'
              AND (SELECT count(*) FROM submission s WHERE s.draft_id = d.id AND s.state <> 'accepted') <> 1
            """);
        await CountAsync(
            problems,
            "an open submission whose draft is not submitted",
            """
            SELECT count(*) FROM submission s
            WHERE s.state <> 'accepted'
              AND NOT EXISTS (SELECT 1 FROM draft d WHERE d.id = s.draft_id AND d.state = 'submitted')
            """);
        Assert.True(problems.Count == 0, $"After step {step}: {string.Join("; ", problems)}");
    }

    private async Task CountAsync(List<string> problems, string description, string sql)
    {
        long count = await _fixture.ScalarAsync<long>(sql);
        if (count > 0)
        {
            problems.Add($"{count} × {description}");
        }
    }
}
