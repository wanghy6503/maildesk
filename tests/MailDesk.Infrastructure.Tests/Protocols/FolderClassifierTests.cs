using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Mail;
using MailKit;

namespace MailDesk.Infrastructure.Tests.Protocols;

public sealed class FolderClassifierTests
{
    /// <summary>常見名稱表的完整內容：表有任何增減都要在這裡一併修改，名稱與角色的對應因此被固定。</summary>
    private static readonly (CollectionRole Role, string[] Names)[] ExpectedNames =
    [
        (CollectionRole.Sent,
        [
            "sent", "sent items", "sent messages", "sent mail", "sent-mail",
            "寄件備份", "已傳送", "已傳送郵件", "已傳送的郵件", "已發送", "已發送郵件",
            "已发送", "已发送邮件", "已发邮件",
            "送信済み", "送信済みメール", "送信済みアイテム",
            "보낸편지함", "보낸 편지함",
            "gesendet", "gesendete objekte", "gesendete elemente",
            "envoyés", "éléments envoyés", "messages envoyés",
            "enviados", "elementos enviados",
            "itens enviados", "mensagens enviadas",
            "inviata", "posta inviata", "elementi inviati",
            "verzonden", "verzonden items",
            "отправленные",
            "wysłane", "elementy wysłane",
            "skickat", "skickade objekt",
            "sendt", "sendte elementer", "sendte",
            "lähetetyt",
            "gönderilmiş öğeler", "gönderilenler",
        ]),
        (CollectionRole.Drafts,
        [
            "drafts", "draft", "草稿", "草稿匣", "草稿夾", "草稿箱", "下書き", "임시보관함", "entwürfe", "brouillons", "borradores",
            "rascunhos", "bozze", "concepten", "черновики", "kopie robocze", "utkast", "kladder", "udkast", "luonnokset", "taslaklar",
        ]),
        (CollectionRole.Trash,
        [
            "trash", "deleted", "deleted items", "deleted messages", "bin",
            "垃圾桶", "已刪除", "已刪除郵件", "已刪除的郵件", "刪除的郵件",
            "已删除", "已删除邮件", "垃圾箱", "废件箱",
            "ゴミ箱", "削除済みアイテム", "削除済みメール",
            "휴지통",
            "papierkorb", "gelöscht", "gelöschte objekte", "gelöschte elemente",
            "corbeille", "éléments supprimés",
            "papelera", "elementos eliminados",
            "lixeira", "lixo", "itens excluídos",
            "cestino", "posta eliminata", "elementi eliminati",
            "prullenbak", "verwijderde items",
            "корзина", "удаленные",
            "kosz", "elementy usunięte",
            "papperskorgen", "borttagna objekt",
            "papirkurv", "slettede elementer", "slettet post",
            "roskakori",
            "çöp kutusu",
        ]),
        (CollectionRole.Junk,
        [
            "junk", "junk e-mail", "junk email", "junk mail", "spam", "bulk mail",
            "垃圾郵件", "垃圾邮件", "迷惑メール", "스팸", "스팸메일함", "junk-e-mail", "courrier indésirable", "pourriel",
            "correo no deseado", "lixo eletrônico", "posta indesiderata", "ongewenste e-mail", "спам", "нежелательная почта",
            "wiadomości-śmieci", "skräppost", "uønsket e-post", "uønsket post", "roskaposti", "istenmeyen e-posta",
        ]),
        (CollectionRole.Archive,
        [
            "archive", "archives", "archived", "封存", "已封存", "归档", "存档", "アーカイブ", "보관", "보관함",
            "archiv", "archivo", "arquivo", "archivio", "archief", "архив", "archiwum", "arkiv", "arkisto", "arşiv",
        ]),
    ];

    public static TheoryData<string, FolderAttributes, string, FolderTreatment, CollectionRole> FolderAccounts => new()
    {
        { "INBOX", FolderAttributes.None, "", FolderTreatment.Synced, CollectionRole.Inbox },
        { "inbox", FolderAttributes.None, "", FolderTreatment.Synced, CollectionRole.Inbox },
        { "Drafts", FolderAttributes.Drafts, "", FolderTreatment.Synced, CollectionRole.Drafts },
        { "Sent", FolderAttributes.Sent, "", FolderTreatment.Synced, CollectionRole.Sent },
        { "Archive", FolderAttributes.Archive, "", FolderTreatment.Synced, CollectionRole.Archive },
        { "Junk", FolderAttributes.Junk, "", FolderTreatment.Synced, CollectionRole.Junk },
        { "Trash", FolderAttributes.Trash, "", FolderTreatment.Synced, CollectionRole.Trash },

        // SPECIAL-USE 優先於名稱
        { "Papierkorb", FolderAttributes.Sent, "", FolderTreatment.Synced, CollectionRole.Sent },

        // 沒有 SPECIAL-USE 時依名稱：去掉命名空間的前綴、不分大小寫，只比對最上層
        { "Sent Items", FolderAttributes.None, "", FolderTreatment.Synced, CollectionRole.Sent },
        { "INBOX.Sent", FolderAttributes.None, "INBOX.", FolderTreatment.Synced, CollectionRole.Sent },
        { "inbox.Trash", FolderAttributes.None, "INBOX.", FolderTreatment.Synced, CollectionRole.Trash },
        { "已傳送的郵件", FolderAttributes.None, "", FolderTreatment.Synced, CollectionRole.Sent },
        { "垃圾郵件", FolderAttributes.HasNoChildren, "", FolderTreatment.Synced, CollectionRole.Junk },
        { "Deleted Items", FolderAttributes.None, "", FolderTreatment.Synced, CollectionRole.Trash },
        { "Archive/2024", FolderAttributes.None, "", FolderTreatment.Synced, CollectionRole.General },
        { "Clients", FolderAttributes.None, "", FolderTreatment.Synced, CollectionRole.General },

        // 不使用標籤的帳號：\All 與 \Flagged 是虛擬資料夾，不建立
        { "All Mail", FolderAttributes.All, "", FolderTreatment.Ignored, CollectionRole.General },
        { "Starred", FolderAttributes.Flagged, "", FolderTreatment.Ignored, CollectionRole.General },
        { "Important", FolderAttributes.Important, "", FolderTreatment.Synced, CollectionRole.General },
    };

    public static TheoryData<string, FolderAttributes, FolderTreatment, CollectionRole, GmailSystemLabel?> LabelAccounts => new()
    {
        { "INBOX", FolderAttributes.HasNoChildren, FolderTreatment.Label, CollectionRole.Inbox, GmailSystemLabel.Inbox },
        { "[Gmail]/All Mail", FolderAttributes.All, FolderTreatment.Synced, CollectionRole.All, null },
        { "[Gmail]/Spam", FolderAttributes.Junk, FolderTreatment.Synced, CollectionRole.Junk, null },
        { "[Gmail]/Trash", FolderAttributes.Trash, FolderTreatment.Synced, CollectionRole.Trash, null },
        { "[Gmail]/Sent Mail", FolderAttributes.Sent, FolderTreatment.Label, CollectionRole.Sent, GmailSystemLabel.Sent },
        { "[Gmail]/Drafts", FolderAttributes.Drafts, FolderTreatment.Label, CollectionRole.Drafts, GmailSystemLabel.Drafts },
        { "[Gmail]/Important", FolderAttributes.Important, FolderTreatment.Label, CollectionRole.General, GmailSystemLabel.Important },
        { "[Gmail]/Starred", FolderAttributes.Flagged, FolderTreatment.Ignored, CollectionRole.General, null },
        { "Receipts", FolderAttributes.None, FolderTreatment.Label, CollectionRole.General, null },

        // 使用者的標籤即使與常見名稱相同也只是一般的標籤
        { "Sent", FolderAttributes.None, FolderTreatment.Label, CollectionRole.General, null },
        { "專案/北區", FolderAttributes.None, FolderTreatment.Label, CollectionRole.General, null },
    };

    public static TheoryData<string, CollectionRole> CommonNameEntries()
    {
        var data = new TheoryData<string, CollectionRole>();
        foreach ((CollectionRole role, string[] names) in ExpectedNames)
        {
            foreach (string name in names)
            {
                data.Add(name, role);
            }
        }

        return data;
    }

    [Fact]
    public void The_common_name_table_contains_exactly_the_expected_entries()
    {
        Dictionary<string, CollectionRole> expected = ExpectedNames
            .SelectMany(group => group.Names.Select(name => (name, group.Role)))
            .ToDictionary(entry => entry.name, entry => entry.Role, StringComparer.Ordinal);

        Assert.Equal(expected.Count, FolderClassifier.CommonNames.Count);
        Assert.All(FolderClassifier.CommonNames, entry => Assert.Equal(expected[entry.Key], entry.Value));
        Assert.All(FolderClassifier.CommonNames.Keys, name => Assert.Equal(name.ToLowerInvariant(), name));
    }

    [Theory]
    [MemberData(nameof(CommonNameEntries))]
    public void Each_common_name_maps_to_its_role_regardless_of_case(string name, CollectionRole role)
    {
        Assert.Equal(role, FolderClassifier.RoleFromName(name, string.Empty));
        Assert.Equal(role, FolderClassifier.RoleFromName(name.ToUpperInvariant(), string.Empty));
        Assert.Equal(role, FolderClassifier.RoleFromName("INBOX/" + name, "INBOX/"));
    }

    [Theory]
    [MemberData(nameof(FolderAccounts))]
    public void Accounts_without_labels_sync_every_selectable_folder_except_virtual_ones(
        string path, FolderAttributes attributes, string prefix, FolderTreatment treatment, CollectionRole role)
    {
        FolderClassification classification = FolderClassifier.Classify(path, attributes, prefix, usesLabels: false);

        Assert.Equal(treatment, classification.Treatment);
        Assert.Equal(role, classification.Role);
        Assert.Null(classification.SystemLabel);
    }

    [Theory]
    [MemberData(nameof(LabelAccounts))]
    public void Accounts_with_labels_sync_only_all_mail_spam_and_trash(
        string path, FolderAttributes attributes, FolderTreatment treatment, CollectionRole role, GmailSystemLabel? systemLabel)
    {
        FolderClassification classification = FolderClassifier.Classify(path, attributes, string.Empty, usesLabels: true);

        Assert.Equal(treatment, classification.Treatment);
        Assert.Equal(role, classification.Role);
        Assert.Equal(systemLabel, classification.SystemLabel);
    }
}
