namespace MailDesk.SyntheticMail;

/// <summary>
/// 合成郵件使用的詞彙。清單順序就是頻率排名：越前面的詞抽中機率越高，讓少數常用詞大量出現、多數詞很少出現。
/// 全部是台灣常見的辦公與生活用語，不含任何真實人名、公司或聯絡資料；網域只用保留給範例的網域。
/// </summary>
internal static class Vocabulary
{
    public static readonly string[] ChineseWords =
    [
        "的", "了", "在", "是", "和", "與", "及", "也", "就", "都", "請", "已", "將", "會", "有", "我們", "您", "這個",
        "目前", "已經", "尚未", "需要", "可以", "是否", "相關", "以下", "所有", "其他", "另外", "因此", "同時", "之後",
        "麻煩", "謝謝", "感謝", "確認", "回覆", "提供", "協助", "處理", "安排", "討論", "通知", "提醒", "更新", "附件",
        "會議", "時間", "資料", "問題", "說明", "客戶", "專案", "進度", "今天", "明天", "本週", "下週", "報價", "發票",
        "合約", "預算", "廠商", "採購", "訂單", "出貨", "交期", "付款", "請款", "驗收", "規格", "需求", "測試", "上線",
        "版本", "系統", "主管", "同仁", "部門", "財務", "業務", "行銷", "研發", "簡報", "議程", "檔案", "連結", "表單",
        "流程", "文件", "公告", "活動", "結果", "數據", "報表", "費用", "重要", "緊急", "最新", "正式", "初步", "詳細",
        "預計", "大約", "收到", "了解", "沒問題", "好的", "非常", "根據", "針對", "透過", "關於", "包括",
        "報價單", "伺服器", "資料庫", "備份", "權限", "帳號", "簽核", "人資", "法務", "行政", "教育訓練", "績效",
        "請假", "加班", "出差", "報帳", "收據", "統一編號", "會議室", "視訊", "會議記錄", "雲端", "共用資料夾", "月報",
        "週報", "營收", "毛利", "成本", "單價", "折扣", "運費", "庫存", "倉庫", "物流", "樣品", "型號", "料號", "保固",
        "維修", "客服", "退貨", "品質", "工程師", "設計", "介面", "功能", "程式", "錯誤", "修正", "部署", "環境", "網路",
        "資安", "授權", "軟體", "設備", "筆電", "印表機", "行事曆", "邀請", "決議", "待辦事項", "負責人", "截止日",
        "里程碑", "風險", "變更", "申請", "核准", "退回", "補件", "追蹤", "聯繫", "準備", "完成", "延後", "取消", "評估",
        "規劃", "執行", "彙整", "寄送", "審核", "調整", "提交", "上傳", "下載", "設定", "安裝", "轉寄", "副本", "信件",
        "週一", "週三", "週五", "月底", "年底", "上午", "下午", "盡快", "台北", "新竹", "台中", "高雄", "內湖", "竹科",
        "不好意思", "抱歉", "辛苦了", "敬請", "煩請", "大家好", "特別", "至少", "仍然", "尤其", "或者", "雖然",
        "採購單", "請購單", "估價", "議價", "招標", "保證金", "外包", "顧問", "經銷商", "展覽", "型錄", "優惠", "方案",
        "續約", "試用", "導入", "操作手冊", "使用者", "管理員", "工單", "巡檢", "認證", "稽核", "個資", "同意書", "公文",
        "簽呈", "到職", "薪資", "獎金", "勞保", "健保", "特休", "補休", "交接", "代理人", "分機", "訪客", "與會者",
        "主持人", "摘要", "重點", "結論", "建議", "回饋", "滿意度", "改善", "優化", "目標", "策略", "時程", "人力",
        "分工", "協調", "共識", "憑證", "網域", "停機", "異常", "告警", "監控", "效能", "負載", "延遲", "演練", "釣魚郵件",
        "弱點", "雙因素驗證", "群組", "聯絡人", "潛在客戶", "商機", "拜訪", "簽約", "付款條件", "月結", "訂金", "匯率",
        "電子發票", "對帳單", "明細", "結算", "盤點", "差異", "分析", "交通費", "住宿費", "高鐵", "機票", "飯店", "行程",
        "餐廳", "訂位", "聚餐", "下午茶", "旅遊", "健檢", "颱風假", "消防", "搬遷", "座位", "識別證", "門禁卡",
        "請參考附件", "如有任何問題請隨時與我聯繫", "謝謝您的協助", "麻煩您確認", "收到請回覆", "會議時間調整",
        "請準時出席", "請於期限內完成", "詳如附件", "感謝各位的配合", "造成不便敬請見諒", "請協助轉知", "特此通知",
        "先跟您確認一下", "想跟您討論", "不知道您是否方便", "我們這邊會盡快處理", "後續有任何進度會再通知",
        "麻煩幫忙看一下", "再請您撥冗", "依照公司規定", "經主管核准後", "完成後請回報",
    ];

    public static readonly string[] EnglishWords =
    [
        "the", "and", "to", "of", "for", "on", "with", "please", "we", "you", "this", "that", "is", "will", "can",
        "meeting", "invoice", "deadline", "update", "review", "schedule", "report", "budget", "proposal", "contract",
        "project", "release", "version", "server", "backup", "account", "dashboard", "feedback", "follow-up", "agenda",
        "minutes", "quotation", "order", "shipment", "payment", "receipt", "approval", "draft", "final", "urgent", "FYI",
        "ASAP", "PO", "KPI", "OKR", "SOP", "Q1", "Q2", "Q3", "Q4", "Excel", "PDF", "link", "demo", "kickoff", "sprint",
        "roadmap", "milestone", "OK", "thanks", "attached", "below", "next", "week", "team", "customer", "issue",
        "status", "plan", "confirm", "share", "check", "details", "timeline", "launch", "travel", "booking",
    ];

    public static readonly (string Character, string Latin)[] Surnames =
    [
        ("陳", "chen"), ("林", "lin"), ("黃", "huang"), ("張", "chang"), ("李", "lee"), ("王", "wang"), ("吳", "wu"),
        ("劉", "liu"), ("蔡", "tsai"), ("楊", "yang"), ("許", "hsu"), ("鄭", "cheng"), ("謝", "hsieh"), ("郭", "kuo"),
        ("洪", "hung"), ("曾", "tseng"), ("邱", "chiu"), ("廖", "liao"), ("賴", "lai"), ("周", "chou"),
    ];

    public static readonly string[] GivenNameCharacters =
    [
        "怡", "君", "志", "明", "雅", "婷", "家", "豪", "俊", "傑", "淑", "芬", "美", "玲", "建", "宏", "宗", "翰", "佩",
        "珊", "冠", "宇", "柏", "彥", "詩", "涵", "承", "恩", "欣", "妤", "育", "誠", "嘉", "偉", "子", "晴", "品", "妍",
    ];

    public static readonly string[] EnglishGivenNames =
    [
        "amy", "kevin", "jason", "vivian", "eric", "grace", "ivy", "peter", "sandy", "tony", "winnie", "alex", "irene",
        "james", "joyce", "ken", "lisa", "mark", "nina", "oscar", "ryan", "sharon", "teresa", "vincent", "wendy",
    ];

    public static readonly string[] Domains =
    [
        "example.com", "example.org", "example.net", "mail.example.com", "corp.example.net", "vendor.example.org",
    ];

    public static readonly string[] ServiceMailboxes = ["service", "noreply", "billing", "it-support", "hr", "notify"];

    public static readonly string[] Newsletters =
    [
        "每週科技新聞", "產業動態月報", "會員專屬優惠", "Product Weekly", "Engineering Digest", "旅遊情報", "線上課程精選",
    ];

    public static readonly string[] Departments = ["業務部", "財務部", "資訊部", "人資部", "研發中心", "採購課", "行政處"];

    public static readonly string[] Companies = ["範例科技股份有限公司", "示範國際有限公司", "測試資訊股份有限公司"];

    public static readonly string[] ChineseGreetings = ["您好：", "各位同仁好：", "大家好，", "{0}您好：", "{0}，"];

    public static readonly string[] EnglishGreetings = ["Hi {0},", "Dear {0},", "Hello team,", "Hi all,"];

    public static readonly string[] ChineseClosings = ["謝謝！", "敬祝 順心", "順頌商祺", "感謝您的協助。", "以上，謝謝。"];

    public static readonly string[] EnglishClosings = ["Thanks,", "Best regards,", "Cheers,", "Kind regards,"];

    public static readonly string[] SubjectTags = ["【通知】", "【重要】", "[外部] ", "[Action required] ", "【會議】"];

    public static readonly string[] AttachmentNames =
    [
        "報價單.pdf", "會議記錄.docx", "專案時程.xlsx", "合約草稿.pdf", "invoice.pdf", "screenshot.png", "photo.jpg",
        "規格說明書.pdf", "budget-2026.xlsx", "slides.pptx", "收據.jpg", "設計稿.zip",
    ];
}
