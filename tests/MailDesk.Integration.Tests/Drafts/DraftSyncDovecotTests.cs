using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Drafts.Sync;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Integration.Tests.Mime;
using MailDesk.Integration.Tests.Sync;
using MailKit;

namespace MailDesk.Integration.Tests.Drafts;

/// <summary>
/// 草稿與 Dovecot 草稿資料夾的同步：上傳與取代（只送 UID EXPUNGE）、其他用戶端的刪除、同時修改時保留兩個版本（衝突副本）、
/// 採用其他用戶端的版本、捨棄與寄出之後刪除伺服器副本（只刪草稿，不刪寄件備份中同一個 Message-ID 的郵件），以及不支援的帳號。
/// 其他用戶端以另一條直接連到 Dovecot 的連線模擬。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed class DraftSyncDovecotTests(DovecotFixture fixture)
{
    [Fact]
    public async Task An_uploaded_draft_is_replaced_by_its_next_revision_with_uid_expunge_and_never_a_bare_expunge()
    {
        await using DraftHarness harness = await DraftHarness.CreateAsync(fixture);
        await harness.StartAndSyncAsync();

        DraftId draft = await harness.CreateDraftAsync("Quarterly plan", "First version");
        await harness.WaitForSyncedAsync(draft);
        ServerDraft first = Assert.Single(await harness.ServerAsync());
        DraftSyncRow uploaded = await harness.RowAsync(draft);
        Assert.Equal((uploaded.Header, (long?)uploaded.Revision, "Quarterly plan"), (first.MessageId, first.Revision, first.Subject));
        Assert.Equal(MessageFlags.Seen | MessageFlags.Draft, first.Flags & (MessageFlags.Seen | MessageFlags.Draft | MessageFlags.Deleted));
        Assert.Equal("carol@example.net", first.Bcc);
        Assert.Equal((long)first.Uid, uploaded.Record!.Uid);

        long second = await harness.SaveAsync(draft, "Quarterly plan", "Second version");
        await harness.WaitForSyncedAsync(draft);
        await harness.WaitForNoTombstonesAsync();

        ServerDraft latest = Assert.Single(await harness.ServerAsync());
        Assert.Equal(second, latest.Revision);
        Assert.NotEqual(first.Uid, latest.Uid);
        IReadOnlyList<string> commands = harness.Sync.Commands();
        Assert.Equal(2, commands.Count(c => c.StartsWith("APPEND Drafts (", StringComparison.Ordinal) && c.Contains("\\Draft", StringComparison.Ordinal) && c.Contains("\\Seen", StringComparison.Ordinal)));
        Assert.Contains($"UID STORE {first.Uid} +FLAGS.SILENT (\\Deleted)", commands);
        Assert.Contains($"UID EXPUNGE {first.Uid}", commands);
        harness.Sync.AssertBareExpunges();

        // 伺服器上的副本被本機草稿取代：草稿資料夾只有一個討論串（本機草稿郵件）
        await harness.SyncNowAsync();
        Assert.Equal(1L, await harness.DraftsFolderThreadsAsync());
        Assert.Equal(DraftServerState.Synced, (await harness.StateAsync(draft))!.Server.State);
        await harness.Sync.AssertConsistentAsync();
    }

    [Fact]
    public async Task A_synced_closed_draft_whose_copy_another_client_deleted_is_deleted_here()
    {
        await using DraftHarness harness = await DraftHarness.CreateAsync(fixture);
        await harness.StartAndSyncAsync();
        DraftId draft = await harness.CreateDraftAsync("To be deleted elsewhere", "Body");
        await harness.WaitForSyncedAsync(draft);
        ServerDraft copy = Assert.Single(await harness.ServerAsync());

        await harness.DeleteAsOtherClientAsync([copy.Uid]);
        await harness.SyncNowAsync();

        await harness.WaitUntilAsync(async () => await harness.FindRowAsync(draft) is null, "the draft to be deleted here");
        Assert.Empty(await harness.ServerAsync());
        Assert.Equal(0L, await harness.DraftsFolderThreadsAsync());
        harness.Sync.AssertBareExpunges();
    }

    [Fact]
    public async Task An_open_draft_whose_copy_another_client_deleted_is_kept_and_uploaded_again()
    {
        await using DraftHarness harness = await DraftHarness.CreateAsync(fixture);
        await harness.StartAndSyncAsync();
        DraftId draft = await harness.CreateDraftAsync("Still being written", "Body");
        await harness.WaitForSyncedAsync(draft);
        ServerDraft copy = Assert.Single(await harness.ServerAsync());
        await harness.OpenAsync(draft);

        await harness.DeleteAsOtherClientAsync([copy.Uid]);
        await harness.SyncNowAsync();
        await harness.WaitUntilAsync(async () => (await harness.RowAsync(draft)).Record?.Uid != copy.Uid, "the record of the deleted copy to be cleared or replaced");

        // 撰寫檢視關閉之後立即重新上傳
        await harness.CloseAsync(draft);
        await harness.WaitForSyncedAsync(draft);
        ServerDraft again = Assert.Single(await harness.ServerAsync());
        Assert.Equal((await harness.RowAsync(draft)).Revision, again.Revision);
        Assert.NotEqual(copy.Uid, again.Uid);
    }

    [Fact]
    public async Task A_draft_with_unsynced_changes_whose_copy_another_client_deleted_is_uploaded_again()
    {
        await using DraftHarness harness = await DraftHarness.CreateAsync(fixture);
        await harness.StartAndSyncAsync();
        DraftId draft = await harness.CreateDraftAsync("Edited here", "Body");
        await harness.WaitForSyncedAsync(draft);
        ServerDraft copy = Assert.Single(await harness.ServerAsync());

        // 撰寫檢視開著、剛保存：30 秒內不上傳，所以這個修訂還沒有同步
        await harness.OpenAsync(draft);
        long edited = await harness.SaveAsync(draft, "Edited here", "Unsynced change");
        await harness.DeleteAsOtherClientAsync([copy.Uid]);
        await harness.SyncNowAsync();
        await harness.WaitUntilAsync(async () => (await harness.RowAsync(draft)).Record is null, "the record of the deleted copy to be cleared");

        await harness.CloseAsync(draft);
        await harness.WaitForSyncedAsync(draft);
        ServerDraft again = Assert.Single(await harness.ServerAsync());
        Assert.Equal(edited, again.Revision);
    }

    /// <summary>
    /// 本機修改與另一個用戶端同時修改同一份草稿：同步之後兩個版本都在本機（原本的草稿與衝突副本），
    /// 伺服器上最後有兩份各自的草稿；開啟中的原本的草稿的內容與修訂不變。
    /// </summary>
    [Fact]
    public async Task Concurrent_changes_here_and_in_another_client_keep_both_versions_here_and_on_the_server()
    {
        await using DraftHarness harness = await DraftHarness.CreateAsync(fixture);
        await harness.StartAndSyncAsync();
        DraftId original = await harness.CreateDraftAsync("Original subject", "Original body");
        await harness.WaitForSyncedAsync(original);
        ServerDraft uploaded = Assert.Single(await harness.ServerAsync());
        await harness.OpenAsync(original);
        long local = await harness.SaveAsync(original, "Local subject", "Local body");

        // 另一個用戶端附加同一個 Message-ID 的新版本並刪除舊的
        await harness.AppendAsOtherClientAsync(uploaded.MessageId!, "Remote subject", "Remote body");
        await harness.DeleteAsOtherClientAsync([uploaded.Uid]);
        await harness.SyncNowAsync();

        DraftSyncRow conflict = await ConflictCopyAsync(harness, original);
        DraftEditState kept = (await harness.StateAsync(original))!;
        Assert.Equal(("Local subject", local, DraftState.Editing), (kept.Subject, kept.Revision, kept.State));
        DraftEditState copy = (await harness.StateAsync(conflict.Id))!;
        Assert.Equal((original, "Remote subject", false), (copy.ConflictOf, copy.Subject, copy.IsPristine));
        Assert.Contains("Remote body", copy.ImportHtml, StringComparison.Ordinal);
        Assert.NotEqual(kept.MessageIdHeader, copy.MessageIdHeader);

        // 原本的草稿關閉之後上傳；兩份草稿各自在伺服器上
        await harness.CloseAsync(original);
        await harness.WaitForSyncedAsync(original);
        await harness.WaitForSyncedAsync(conflict.Id);
        await harness.WaitForNoTombstonesAsync();
        IReadOnlyList<ServerDraft> server = await harness.ServerAsync();
        string header = (await harness.RowAsync(original)).Header;
        Assert.Equal(2, server.Count);
        Assert.Contains(server, d => d.MessageId == header && d.Revision == local && d.Subject == "Local subject");
        Assert.Contains(server, d => d.MessageId == conflict.Header && d.Subject == "Remote subject");
        harness.Sync.AssertBareExpunges();
    }

    [Fact]
    public async Task An_open_synced_draft_is_never_overwritten_by_another_clients_version()
    {
        await using DraftHarness harness = await DraftHarness.CreateAsync(fixture);
        await harness.StartAndSyncAsync();
        DraftId original = await harness.CreateDraftAsync("Open here", "Body here");
        await harness.WaitForSyncedAsync(original);
        ServerDraft uploaded = Assert.Single(await harness.ServerAsync());
        long revision = (await harness.RowAsync(original)).Revision;
        await harness.OpenAsync(original);

        await harness.AppendAsOtherClientAsync(uploaded.MessageId!, "Changed elsewhere", "Body elsewhere");
        await harness.DeleteAsOtherClientAsync([uploaded.Uid]);
        await harness.SyncNowAsync();

        DraftSyncRow conflict = await ConflictCopyAsync(harness, original);
        DraftEditState kept = (await harness.StateAsync(original))!;
        Assert.Equal(("Open here", revision), (kept.Subject, kept.Revision));
        Assert.Equal("Changed elsewhere", (await harness.StateAsync(conflict.Id))!.Subject);

        await harness.CloseAsync(original);
        await harness.WaitForSyncedAsync(original);
        await harness.WaitForSyncedAsync(conflict.Id);
        await harness.WaitForNoTombstonesAsync();
        Assert.Equal(2, (await harness.ServerAsync()).Count);
    }

    [Fact]
    public async Task A_synced_closed_draft_adopts_another_clients_version()
    {
        await using DraftHarness harness = await DraftHarness.CreateAsync(fixture);
        await harness.StartAndSyncAsync();
        DraftId draft = await harness.CreateDraftAsync("Written here", "Body here");
        await harness.WaitForSyncedAsync(draft);
        ServerDraft uploaded = Assert.Single(await harness.ServerAsync());
        long revision = (await harness.RowAsync(draft)).Revision;

        UniqueId remote = await harness.AppendAsOtherClientAsync(uploaded.MessageId!, "Rewritten elsewhere", "Body elsewhere");
        await harness.DeleteAsOtherClientAsync([uploaded.Uid]);
        await harness.SyncNowAsync();

        await harness.WaitUntilAsync(async () => (await harness.StateAsync(draft))?.Subject == "Rewritten elsewhere", "the draft to adopt the other version");
        DraftEditState adopted = (await harness.StateAsync(draft))!;
        Assert.Equal((revision + 1, DraftServerState.Synced), (adopted.Revision, adopted.Server.State));
        Assert.Contains("Body elsewhere", adopted.ImportHtml, StringComparison.Ordinal);
        Assert.Equal((long)remote.Id, (await harness.RowAsync(draft)).Record!.Uid);
        await harness.WaitForNoTombstonesAsync();
        Assert.DoesNotContain(await harness.RowsAsync(), row => row.Id != draft);

        // 採用的版本就是伺服器上的那一份，不再上傳
        ServerDraft only = Assert.Single(await harness.ServerAsync());
        Assert.Equal(remote.Id, only.Uid);
    }

    [Fact]
    public async Task A_draft_another_client_created_and_adopted_here_replaces_its_server_copy_when_edited()
    {
        await using DraftHarness harness = await DraftHarness.CreateAsync(fixture);
        await harness.StartAndSyncAsync();
        UniqueId remote = await harness.AppendAsOtherClientAsync("<from-elsewhere@example.com>", "Started elsewhere", "Remote body");
        await harness.SyncNowAsync();
        FolderId drafts = await harness.Sync.FolderAsync("Drafts");
        long epoch = (await harness.Sync.QueryAsync<long>("SELECT uid_validity FROM folder_sync WHERE folder_id = @Folder", new { Folder = drafts.Value })).Single();

        // 採用（撰寫檢視的「繼續編輯」）：沿用它的 Message-ID，伺服器副本記為那一份、視為已同步
        DraftId adopted = await harness.AdoptAsync("<from-elsewhere@example.com>", new DraftRemoteCopy(drafts, epoch, remote.Id, null));
        Assert.Equal(DraftServerState.Synced, (await harness.StateAsync(adopted))!.Server.State);
        long edited = await harness.SaveAsync(adopted, "Continued here", "Local body");

        await harness.WaitForSyncedAsync(adopted);
        await harness.WaitForNoTombstonesAsync();
        ServerDraft only = Assert.Single(await harness.ServerAsync());
        Assert.Equal(("from-elsewhere@example.com", (long?)edited, "Continued here"), (only.MessageId, only.Revision, only.Subject));
        Assert.NotEqual(remote.Id, only.Uid);
        harness.Sync.AssertBareExpunges();
    }

    [Fact]
    public async Task Ten_seconds_after_a_discard_its_copies_in_drafts_are_deleted_but_not_the_sent_message_with_the_same_id()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using DraftHarness harness = await DraftHarness.CreateAsync(fixture, clock);
        await harness.StartAndSyncAsync();
        DraftId draft = await harness.CreateDraftAsync("Will be discarded", "Body");
        await harness.WaitForSyncedAsync(draft);
        string messageId = Assert.Single(await harness.ServerAsync()).MessageId!;

        Assert.True(await harness.DiscardAsync(draft));

        // 復原的時間內：另一個用戶端又存了一份同一個 Message-ID 的草稿，寄件備份中也有寄出的同一封郵件
        await harness.AppendAsOtherClientAsync(messageId, "Saved elsewhere", "Other copy");
        await harness.AppendAsOtherClientAsync(messageId, "Will be discarded", "Sent", folderPath: "Sent", draft: false);
        await harness.SyncNowAsync();
        Assert.Equal(2, (await harness.ServerAsync()).Count);
        Assert.Equal(0L, await harness.DraftsFolderThreadsAsync());

        clock.Advance(DraftStore.UndoWindow);
        await harness.WaitForNoTombstonesAsync(TimeSpan.FromSeconds(1));

        Assert.Empty(await harness.ServerAsync());
        ServerDraft sent = Assert.Single(await harness.ServerAsync("Sent"));
        Assert.Equal(messageId, sent.MessageId);
        Assert.Null(await harness.FindRowAsync(draft));
        harness.Sync.AssertBareExpunges();
        await harness.SyncNowAsync();
        await harness.Sync.AssertConsistentAsync();
    }

    [Fact]
    public async Task After_the_draft_is_sent_its_server_copy_is_deleted()
    {
        await using DraftHarness harness = await DraftHarness.CreateAsync(fixture);
        await harness.StartAndSyncAsync();
        DraftId draft = await harness.CreateDraftAsync("Sending now", "Body");
        await harness.WaitForSyncedAsync(draft);
        Assert.Single(await harness.ServerAsync());

        await harness.SubmitAndSendAsync(draft);

        await harness.WaitForNoTombstonesAsync();
        Assert.Empty(await harness.ServerAsync());
        harness.Sync.AssertBareExpunges();
    }

    [Fact]
    public async Task Without_uidplus_drafts_stay_on_this_computer_and_nothing_is_appended()
    {
        await using DraftHarness harness = await DraftHarness.CreateAsync(fixture, hideCapabilities: ["UIDPLUS"]);
        await harness.StartAndSyncAsync();

        DraftId draft = await harness.CreateDraftAsync("Local only", "Body");

        await harness.WaitUntilAsync(async () => (await harness.RowAsync(draft)).RemoteState == "unsupported", "the draft to be kept only here");
        Assert.Equal(DraftServerState.LocalOnly, (await harness.StateAsync(draft))!.Server.State);
        await harness.SyncNowAsync();
        Assert.Empty(await harness.ServerAsync());
        Assert.DoesNotContain(harness.Sync.Commands(), c => c.StartsWith("APPEND", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_a_drafts_folder_drafts_stay_here_until_one_is_assigned_again()
    {
        await using DraftHarness harness = await DraftHarness.CreateAsync(fixture);
        await harness.StartAndSyncAsync();
        FolderId drafts = await harness.Sync.FolderAsync("Drafts");
        await harness.AssignRoleAsync(drafts, CollectionRole.General);

        DraftId draft = await harness.CreateDraftAsync("No drafts folder", "Body");
        await harness.WaitUntilAsync(async () => (await harness.RowAsync(draft)).RemoteState == "unsupported", "the draft to be kept only here");
        Assert.Empty(await harness.ServerAsync());

        await harness.AssignRoleAsync(drafts, CollectionRole.Drafts);
        await harness.SyncNowAsync();
        await harness.WaitForSyncedAsync(draft);
        Assert.Equal((await harness.RowAsync(draft)).Revision, Assert.Single(await harness.ServerAsync()).Revision);
    }

    /// <summary>等到原本的草稿有一份衝突副本、而且別人的副本都已從伺服器刪除。</summary>
    private static async Task<DraftSyncRow> ConflictCopyAsync(DraftHarness harness, DraftId original)
    {
        DraftId? found = null;
        await harness.WaitUntilAsync(
            async () =>
            {
                foreach (DraftSyncRow row in await harness.RowsAsync())
                {
                    if (row.IsEditing && row.Id != original && (await harness.StateAsync(row.Id))?.ConflictOf == original)
                    {
                        found = row.Id;
                        return true;
                    }
                }

                return false;
            },
            "a conflict copy of the original draft");
        return await harness.RowAsync(found!.Value);
    }
}
