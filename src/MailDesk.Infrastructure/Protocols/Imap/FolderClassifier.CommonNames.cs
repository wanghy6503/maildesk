using System.Collections.Frozen;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Protocols.Imap;

// 伺服器上常見的資料夾名稱，用來比對沒有 SPECIAL-USE 屬性的伺服器回報的名稱。這是伺服器資料，不是介面文字，
// 所以各語言的名稱直接寫在這裡、不放資源檔；這個檔案只放這張表，介面文字的檢查因此可以單獨略過它。
public static partial class FolderClassifier
{
    private static FrozenDictionary<string, CollectionRole> BuildCommonNames()
    {
        var names = new Dictionary<string, CollectionRole>(StringComparer.Ordinal);
        void Add(CollectionRole role, params string[] values)
        {
            foreach (string value in values)
            {
                names.Add(value, role);
            }
        }

        // 每一組依序是：英文；繁體中文；簡體中文；日文；韓文；德文；法文；西班牙文；葡萄牙文；義大利文；荷蘭文；俄文；波蘭文；瑞典文；丹麥文與挪威文；芬蘭文；土耳其文
        Add(
            CollectionRole.Sent,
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
            "gönderilmiş öğeler", "gönderilenler");
        Add(
            CollectionRole.Drafts,
            "drafts", "draft",
            "草稿", "草稿匣", "草稿夾",
            "草稿箱",
            "下書き",
            "임시보관함",
            "entwürfe",
            "brouillons",
            "borradores",
            "rascunhos",
            "bozze",
            "concepten",
            "черновики",
            "kopie robocze",
            "utkast",
            "kladder", "udkast",
            "luonnokset",
            "taslaklar");
        Add(
            CollectionRole.Trash,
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
            "çöp kutusu");
        Add(
            CollectionRole.Junk,
            "junk", "junk e-mail", "junk email", "junk mail", "spam", "bulk mail",
            "垃圾郵件",
            "垃圾邮件",
            "迷惑メール",
            "스팸", "스팸메일함",
            "junk-e-mail",
            "courrier indésirable", "pourriel",
            "correo no deseado",
            "lixo eletrônico",
            "posta indesiderata",
            "ongewenste e-mail",
            "спам", "нежелательная почта",
            "wiadomości-śmieci",
            "skräppost",
            "uønsket e-post", "uønsket post",
            "roskaposti",
            "istenmeyen e-posta");
        Add(
            CollectionRole.Archive,
            "archive", "archives", "archived",
            "封存", "已封存",
            "归档", "存档",
            "アーカイブ",
            "보관", "보관함",
            "archiv",
            "archivo",
            "arquivo",
            "archivio",
            "archief",
            "архив",
            "archiwum",
            "arkiv",
            "arkisto",
            "arşiv");
        return names.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
