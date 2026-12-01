namespace MailDesk.Infrastructure.SampleData;

/// <summary>範例資料中的一位聯絡人。名稱與位址全部虛構，位址只使用保留給文件與測試的網域。</summary>
internal sealed record SamplePerson(string? Name, string Address);

/// <summary>範例討論串的主題：主旨、第一封郵件的內文與可選的附件。</summary>
internal sealed record SampleTopic(string Subject, string Body, string? Attachment = null);

/// <summary>範例郵件的文字。這些是資料，不是介面文字，因此直接寫在程式中而不放進資源檔。</summary>
internal static class SampleContent
{
    public static readonly IReadOnlyList<SamplePerson> ChinesePeople =
    [
        new("張郁庭", "yuting.chang@example.com"),
        new("黃柏翰", "bohan.huang@example.com"),
        new("吳品妍", "pinyan.wu@example.org"),
        new("蔡承恩", "chengen.tsai@example.com"),
        new("許書瑋", "shuwei.hsu@example.net"),
        new("鄭雅筑", "yachu.cheng@example.com"),
        new("謝孟哲", "mengche.hsieh@example.org"),
        new("周芷瑄", "chihhsuan.chou@example.com"),
        new("葉冠廷", "kuanting.yeh@example.net"),
        new("劉宗翰", "tsunghan.liu@example.com"),
        new("羅心怡", "hsini.lo@example.org"),
        new("晨曦設計工作室", "hello@studio.example.com"),
        new("鷺洲物流客服中心", "service@logistics.example.net"),
        new("松濤社區管理委員會", "committee@example.org"),
    ];

    public static readonly IReadOnlyList<SamplePerson> EnglishPeople =
    [
        new("Morgan Hale", "morgan.hale@example.com"),
        new("Priya Raman", "priya@example.net"),
        new("Lukas Brenner", "lukas.brenner@example.org"),
        new("Akiko Tanabe", "akiko.t@example.com"),
        new("Harborlight Analytics", "digest@harborlight.example.com"),
        new("Fernhill Print Co.", "orders@fernhill.example.org"),
        new(null, "billing-notifications@example.net"),
    ];

    /// <summary>很長的顯示名稱，用來展示截斷。</summary>
    public static readonly SamplePerson LongNamePerson =
        new("國際業務暨客戶成功部門專案協調窗口 歐陽詠晴（Wing-Ching Ouyang）", "wingching.ouyang@example.com");

    /// <summary>沒有顯示名稱的寄件者，清單改用位址。</summary>
    public static readonly SamplePerson AddressOnlyPerson = new(null, "no-reply@notify.example.org");

    public static readonly IReadOnlyList<SampleTopic> ChineseTopics =
    [
        new("週會議程與上週待辦追蹤", "各位好，附上本週週會議程，請在週三前補充各自負責項目的進度。\n上週的待辦事項有兩項尚未結案，會議中一併討論。", "週會議程.pdf"),
        new("官網改版：首頁視覺第二輪回饋", "首頁主視覺的配色已依上次討論調整，請協助確認行動版的排版。\n若沒有其他意見，週五會交付切版。", "首頁設計稿_v2.png"),
        new("行動 App 2.3 版測試回報", "這次測試共發現 12 個問題，其中 3 個屬於阻擋發布的等級，詳細清單如附件。\n請各負責人在明天中午前回覆預計修正的時間。", "測試回報.xlsx"),
        new("十二月份報帳提醒", "提醒大家本月報帳截止日為 25 日，逾期的單據將併入下個月處理。\n電子發票請記得填寫統一編號。"),
        new("合約草案請過目", "附件是修訂後的合約草案，第 4 條付款條件已依法務意見調整。\n請於週四前回覆是否同意這個版本。", "合約草案_v3.docx"),
        new("客戶拜訪紀錄（台中）", "今天拜訪的重點整理如下：對方希望在第一季導入試用，預算由採購部統一處理。\n下次會議預計安排在下個月初。"),
        new("伺服器維護通知", "本週六凌晨 2:00 至 5:00 進行例行維護，期間內部系統將暫停服務。\n如有緊急需求請聯絡值班同仁。"),
        new("新進同仁報到資料", "下週一有兩位新同仁報到，請協助準備電腦與帳號權限。\n座位安排在 7 樓靠窗的區域。"),
        new("會議室預約異動", "原訂週四下午的 3A 會議室改到 5B，時間不變。\n投影設備已請總務先行測試。"),
        new("家庭旅遊行程討論", "我把京都的行程初稿放在共用文件了，大家看看有沒有想加的景點。\n機票價格這兩週比較便宜，建議早點決定。"),
        new("電梯保養公告", "本社區電梯將於下週二上午進行年度保養，造成不便敬請見諒。\n保養期間請改走樓梯，並注意長者與孩童安全。"),
        new("電費帳單已出帳", "您本期的電費帳單已出帳，應繳金額為 NT$1,286，繳費期限為本月 28 日。\n可使用超商、轉帳或信用卡繳費。"),
        new("媽媽生日禮物", "我看到一款按摩枕評價不錯，大家要不要一起合買？\n價格大約三千元，平分的話每人不到一千。"),
        new("讀書會：下次討論的章節", "下次讀書會討論第五章到第七章，輪到品妍準備導讀。\n地點一樣在老地方的咖啡廳。"),
        new("包裹配送通知", "您的包裹已由鷺洲物流配送中，預計明天下午送達。\n如需更改配送時段，請回覆此郵件。"),
        new("年度健康檢查報告", "您的年度健康檢查報告已完成，可於線上服務專區查看。\n部分項目建議三個月後追蹤。", "健康檢查報告.pdf"),
        new("週末爬山集合時間", "週六早上七點在捷運站一號出口集合，記得帶水和雨具。\n預計下午兩點前下山。"),
        new("年度預算規劃（初稿）", "附件為明年度的預算規劃初稿，請各部門主管於月底前回覆意見。\n人事費用的部分仍待財務長確認。", "年度預算_初稿.xlsx"),
        new("設計稿交付時程", "插畫的部分需要多兩個工作天，整體交付日期改到下週三。\n造成不便還請見諒。"),
        new("面試安排確認", "應徵前端工程師的候選人面試時間訂在週四上午十點，地點在 7 樓小會議室。\n請面試官事先閱讀履歷。", "履歷_前端工程師.pdf"),
        new("系統權限申請", "我需要開通報表系統的檢視權限，申請單已送出，再麻煩協助核准。\n謝謝！"),
        new("下午茶團購", "今天下午茶團購蛋糕，想加購的請在三點前登記。\n有草莓、芋頭與巧克力三種口味。"),
        new("房租續約", "房東來信詢問明年是否續約，租金維持不變。\n我傾向續約，你覺得呢？"),
        new("保險理賠進度", "您申請的理賠案件已進入審核階段，預計五個工作天內完成。\n如需補件將另行通知。"),
        new("報價單修正", "第二項的單價有誤，正確金額應為每套 NT$3,500，已更新附件。\n其餘品項不變。", "報價單_修正版.pdf"),
        new("專案進度報告（第 48 週）", "本週完成登入流程與通知設定，下週預計開始整合付款模組。\n目前進度符合排程。"),
        new("停車位抽籤結果", "明年度停車位抽籤結果已公布，請至管理室確認。\n未中籤的住戶可登記候補。"),
        new("尾牙抽獎名單確認", "附件為尾牙抽獎的名單，請確認自己的名字與部門是否正確。\n有誤請在週五前告知人資。", "尾牙抽獎名單.xlsx"),
        new("課程講義下載", "上課講義已上傳到雲端資料夾，請自行下載。\n下週請先預習第三章。"),
        new("Q4 OKR 檢討 meeting notes", "今天的 OKR 檢討重點：KR2 達成率 85%，KR3 需要調整 scope。\n下季的目標草案請在月底前提出。"),
    ];

    public static readonly IReadOnlyList<SampleTopic> EnglishTopics =
    [
        new("Quarterly roadmap review", "Hi team, sharing the draft roadmap for next quarter.\nPlease leave comments by Friday so we can finalise it next week.", "roadmap-draft.pdf"),
        new("Your invoice is ready", "Your invoice for November is now available.\nThe total due is $240.00 and payment is due in 14 days.", "invoice-november.pdf"),
        new("Weekly analytics digest", "Here is your weekly summary: sessions up 8%, bounce rate down 2%.\nTop page this week: the pricing overview."),
        new("Print proof for the brochure", "Attached is the final proof.\nPlease confirm the paper stock before we go to press on Monday.", "brochure-proof.pdf"),
        new("Coffee chat next week?", "Would love to catch up about the side project.\nDoes Tuesday afternoon work for you?"),
        new("Re: API rate limit 調整與 SLA 說明", "We can raise the limit to 600 requests per minute.\n另外 SLA 文件已更新，請參考第 3 節。"),
        new("Your order has shipped", "Good news! Your order is on its way and should arrive in 3–5 business days.\nYou can track the parcel from your account page."),
        new("Password changed", "The password for your account was changed.\nIf this wasn't you, reset it immediately from the security page."),
        new("Contribution guidelines", "Thanks for your interest in contributing!\nBefore opening a pull request, please read the guide and run the tests locally."),
        new("Design review notes", "Notes from today's design review are below.\nWe agreed to simplify the onboarding flow to three steps."),
        new("Release checklist for v1.4", "Here is the checklist for the upcoming release.\nPlease tick off your items before Thursday's go/no-go call.", "release-checklist.md"),
        new("Thank you for registering", "Thanks for registering for the workshop.\nThe joining link will be sent one day before the event."),
    ];

    public static readonly IReadOnlyList<string> ChineseReplies =
    [
        "好的，收到，謝謝！",
        "我這邊沒有問題，可以照這個版本進行。",
        "補充一點：時間可能需要再往後延一天。",
        "已確認，附件的數字也核對過了。",
        "這部分我明天上午處理完再回報。",
        "了解，我會轉達給團隊。",
        "可以的話希望能提早到週三。",
        "謝謝說明，我再跟主管確認一下。",
    ];

    public static readonly IReadOnlyList<string> EnglishReplies =
    [
        "Thanks, that works for me.",
        "Looks good. One small comment inline below.",
        "Could we move this to next week?",
        "Confirmed — I've updated the document.",
        "I'll take a look this afternoon and get back to you.",
        "Great, thanks for the quick turnaround!",
    ];

    public const string ChineseDraft = "（草稿）我再確認一下細節，晚點回覆。";

    public const string EnglishDraft = "(Draft) Let me double-check the numbers before replying.";
}
