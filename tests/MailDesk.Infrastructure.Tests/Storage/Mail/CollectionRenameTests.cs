using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Mail;

/// <summary>集合更名之後的路徑、下層的路徑與識別碼。</summary>
public sealed class CollectionRenameTests
{
    [Fact]
    public async Task Renaming_updates_the_collection_and_every_collection_below_it()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId work = await fixture.CollectionAsync(account, "Work");
        FolderId year = await fixture.CollectionAsync(account, "Work/2024");
        FolderId quarter = await fixture.CollectionAsync(account, "Work/2024/Q1");
        FolderId other = await fixture.CollectionAsync(account, "Workshop");

        await fixture.WriteAsync(t => fixture.Store.RenameCollection(t, work, "Projects"));

        Assert.Equal("Projects", Path(fixture, work));
        Assert.Equal("Projects/2024", Path(fixture, year));
        Assert.Equal("Projects/2024/Q1", Path(fixture, quarter));

        // 只是名稱開頭相同的集合不是下層
        Assert.Equal("Workshop", Path(fixture, other));
        fixture.AssertConsistent();
    }

    /// <summary>識別碼不變，所以日誌中以它為資料夾、目的地或標籤的操作不受影響。</summary>
    [Fact]
    public async Task Renaming_keeps_the_identifier_and_the_messages_in_the_collection()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId work = await fixture.CollectionAsync(account, "Work");
        StoredMessage stored = await fixture.DeliverAsync(account, work, TestMail.Message("one@example.com"), uid: 7);

        await fixture.WriteAsync(t => fixture.Store.RenameCollection(t, work, "Projects"));

        Assert.Equal(work.Value, fixture.Scalar<long>("SELECT id FROM folder WHERE account_id = @a AND path = 'Projects'", new { a = account.Value }));
        Assert.Equal(
            stored.Id.Value,
            fixture.Scalar<long>("SELECT message_id FROM placement WHERE folder_id = @f", new { f = work.Value }));
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Renaming_publishes_a_structure_change_for_the_collection_and_its_children()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId work = await fixture.CollectionAsync(account, "Work");
        FolderId year = await fixture.CollectionAsync(account, "Work/2024");

        await fixture.WriteAsync(t => fixture.Store.RenameCollection(t, work, "Projects"));

        ChangeSet set = fixture.LastChanges;
        Assert.Equal(
            [new FolderChange(work, account, FolderChangeKind.Structure), new FolderChange(year, account, FolderChangeKind.Structure)],
            set.Folders.OrderBy(f => f.Folder.Value));
    }

    [Fact]
    public async Task Renaming_to_the_same_path_changes_nothing()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId work = await fixture.CollectionAsync(account, "Work");

        int published = fixture.Storage.Published.Count;
        await fixture.WriteAsync(t => fixture.Store.RenameCollection(t, work, "Work"));

        Assert.Equal("Work", Path(fixture, work));
        Assert.Equal(published, fixture.Storage.Published.Count);
    }

    [Fact]
    public async Task Renaming_onto_an_existing_path_of_the_same_account_is_rejected()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId work = await fixture.CollectionAsync(account, "Work");
        await fixture.CollectionAsync(account, "Archive 2024");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.WriteAsync(t => fixture.Store.RenameCollection(t, work, "Archive 2024")));
    }

    /// <summary>檢視集合（星號、所有郵件）不在伺服器上，沒有可以更名的路徑。</summary>
    [Fact]
    public async Task A_view_collection_cannot_be_renamed()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        (FolderId starred, _) = fixture.Views(account);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.WriteAsync(t => fixture.Store.RenameCollection(t, starred, "Favourites")));
    }

    /// <summary>標籤的更名與資料夾相同；下層的標籤也跟著改。</summary>
    [Fact]
    public async Task Renaming_a_label_also_renames_the_labels_below_it()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync(usesLabels: true);
        FolderId parent = await fixture.CollectionAsync(account, "Clients", CollectionRole.General, CollectionKind.Label);
        FolderId child = await fixture.CollectionAsync(account, "Clients/Acme", CollectionRole.General, CollectionKind.Label);

        await fixture.WriteAsync(t => fixture.Store.RenameCollection(t, parent, "Customers"));

        Assert.Equal("Customers", Path(fixture, parent));
        Assert.Equal("Customers/Acme", Path(fixture, child));
    }

    private static string Path(MailFixture fixture, FolderId collection) =>
        fixture.Scalar<string>("SELECT path FROM folder WHERE id = @id", new { id = collection.Value });
}
