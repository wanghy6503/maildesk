-- 稍後處理與未回覆提醒：只存在這台電腦，不同步到伺服器；伺服器上的郵件與討論串的成員關係都不因它們改變。
-- 兩者的到期都是本機排程（種類 snooze 與 reminder，擁有者的識別碼分別是討論串與提醒的識別碼）。
-- 時間一律是 UTC 的 Unix 毫秒；布林值是 0 或 1；字串常值只用單引號。

-- 稍後處理：每個討論串最多一列。稍後處理中的討論串從收件匣與統一收件匣的清單與計數中隱藏，
-- 並恰好有一個等待中的喚回排程（由寫入的程式維持）。喚回之後保留這一列：排序時間在使用者開啟之前
-- 讓討論串在收件匣中排在喚回時刻的位置，開啟之後清除。
CREATE TABLE snooze (
    thread_id       INTEGER PRIMARY KEY REFERENCES thread (id) ON DELETE CASCADE,
    account_id      INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    -- snoozed：稍後處理中；woken：已喚回
    state           TEXT    NOT NULL CHECK (state IN ('snoozed', 'woken')),
    -- 喚回時間（使用者選擇的時間）
    wake_at         INTEGER NOT NULL,
    -- 最近一次稍後處理的時間
    snoozed_at      INTEGER NOT NULL,
    -- 喚回的原因：due 是準時到期，late 是睡眠或關機跨過喚回時間而在啟動或恢復時才喚回，reply 是收到別人的新郵件
    woken_reason    TEXT    CHECK (woken_reason IN ('due', 'late', 'reply')),
    woken_at        INTEGER,
    -- 喚回後在收件匣與統一收件匣中的排序時間；使用者開啟討論串之後清除
    sort_at         INTEGER,
    -- 同步寫入了別人寄來的新郵件，等待提早喚回（在那個交易之後由稍後處理的服務以另一個交易喚回）
    reply_pending   INTEGER NOT NULL DEFAULT 0 CHECK (reply_pending IN (0, 1)),
    CHECK ((state = 'woken') = (woken_reason IS NOT NULL)),
    CHECK ((state = 'woken') = (woken_at IS NOT NULL)),
    CHECK (state = 'woken' OR sort_at IS NULL),
    CHECK (state = 'snoozed' OR reply_pending = 0)
) STRICT;

-- 「稍後處理」檢視依喚回時間排列
CREATE INDEX snooze_by_wake ON snooze (state, wake_at, thread_id);
CREATE INDEX snooze_by_account ON snooze (account_id);

-- 未回覆提醒：對最後一封是自己寄出的討論串設定；收到別人在自己那封郵件之後的郵件時自動取消（已回覆），
-- 期限到了而沒有回覆時觸發。等待中的提醒恰好有一個等待中的期限排程（由寫入的程式維持）。
CREATE TABLE reminder (
    id                 INTEGER PRIMARY KEY AUTOINCREMENT,
    thread_id          INTEGER NOT NULL REFERENCES thread (id) ON DELETE CASCADE,
    account_id         INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    -- 自己寄出的那封郵件的 Message-ID 標頭；判斷「之後的回覆」以它為起點
    header_message_id  TEXT    NOT NULL CHECK (length(header_message_id) > 0),
    -- 期限
    due_at             INTEGER NOT NULL,
    -- pending：等待；fired：已觸發；replied：已回覆（自動取消）；cancelled：使用者取消
    state              TEXT    NOT NULL DEFAULT 'pending' CHECK (state IN ('pending', 'fired', 'replied', 'cancelled')),
    -- 觸發的時間；觸發之後才收到回覆時保留
    fired_at           INTEGER,
    -- 使用者按了「已看過」：清除已觸發的提醒的需要處理與排序，提醒本身保留
    seen               INTEGER NOT NULL DEFAULT 0 CHECK (seen IN (0, 1)),
    created_at         INTEGER NOT NULL,
    CHECK (state <> 'fired' OR fired_at IS NOT NULL),
    CHECK (seen = 0 OR fired_at IS NOT NULL)
) STRICT;

CREATE INDEX reminder_by_thread ON reminder (thread_id);
CREATE INDEX reminder_by_account ON reminder (account_id);
CREATE INDEX reminder_by_state ON reminder (state, fired_at);
