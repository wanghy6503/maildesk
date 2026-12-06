-- 未回覆提醒的補充：已觸發的提醒在收件匣中的排序、撰寫時設定而等待寄出的提醒，以及維持不變條件的索引與觸發程序。
-- 只存在這台電腦，不同步到伺服器。時間一律是 UTC 的 Unix 毫秒；字串常值只用單引號。

-- 已觸發、使用者還沒開啟也還沒按「已看過」的提醒，讓討論串在收件匣與統一收件匣中排在觸發時刻的位置；
-- 開啟之後或按了「已看過」時清除，需要處理則只由「已看過」清除
ALTER TABLE reminder ADD COLUMN sort_at INTEGER CHECK (sort_at IS NULL OR (state = 'fired' AND seen = 0));

-- 一個討論串最多一個有效（等待中或已觸發）的提醒；設定新的提醒時取代舊的
CREATE UNIQUE INDEX reminder_active_by_thread ON reminder (thread_id) WHERE state IN ('pending', 'fired');

-- 期限排程（種類 reminder）的擁有者是提醒，但排程沒有外鍵。提醒被刪除時（取消提醒，以及討論串或帳號被刪除的串聯刪除）
-- 一併刪除它的期限排程，排程不會比擁有者活得久
CREATE TRIGGER reminder_deletes_schedules AFTER DELETE ON reminder
BEGIN
    DELETE FROM schedule WHERE kind = 'reminder' AND owner_id = OLD.id;
END;

-- 撰寫時「若沒有回覆就提醒我」：在凍結的交易中記錄，寄送被伺服器接受時才生效（記下接受的時間並算出期限）。
-- 生效之後，寄出的郵件出現在這台電腦（寄件副本同步下來）、或回覆的來源郵件仍在時，由提醒的服務建立提醒並刪除這一列。
-- 寄送在接受之前被刪除（返回草稿、捨棄、帳號被移除）時這一列跟著刪除，所以寄送失敗或返回草稿不會留下提醒。
CREATE TABLE reminder_request (
    -- 寄送的識別碼（寄送的識別碼不會重複使用）。沒有外鍵：寄送在接受之後仍會因保留期限被刪除，
    -- 那時這一列可能還在等寄件副本同步下來
    submission_id      INTEGER PRIMARY KEY,
    account_id         INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    -- 寄出的郵件的 Message-ID，與郵件的 Message-ID 欄位相同的形式（不含角括號）
    header_message_id  TEXT    NOT NULL CHECK (length(header_message_id) > 0),
    -- 回覆的來源郵件：寄件副本同步下來之前，以它的討論串作為提醒的討論串；新信與轉寄沒有
    source_message_id  INTEGER REFERENCES message (id) ON DELETE SET NULL,
    -- 期限的指定：寄送被接受之後經過的毫秒數，或使用者自訂的時間（due_at）；接受之後 due_at 一定有值
    delay_ms           INTEGER CHECK (delay_ms > 0),
    due_at             INTEGER,
    created_at         INTEGER NOT NULL,
    -- 寄送被伺服器接受的時間；接受之前為 NULL
    accepted_at        INTEGER,
    CHECK (delay_ms IS NOT NULL OR due_at IS NOT NULL),
    CHECK (accepted_at IS NULL OR due_at IS NOT NULL)
) STRICT;

-- 提醒的服務只讀取已生效的要求
CREATE INDEX reminder_request_by_accepted ON reminder_request (account_id, header_message_id) WHERE accepted_at IS NOT NULL;

-- 寄送被接受（不論是寄送工作者、核對找到還是使用者確認已寄出）：要求在同一個交易中生效
CREATE TRIGGER submission_accepts_reminder_request AFTER UPDATE OF state ON submission
WHEN NEW.state = 'accepted' AND OLD.state <> 'accepted'
BEGIN
    UPDATE reminder_request
    SET accepted_at = NEW.accepted_at, due_at = coalesce(due_at, NEW.accepted_at + delay_ms)
    WHERE submission_id = NEW.id AND accepted_at IS NULL;
END;

-- 寄送在接受之前被刪除：不建立提醒
CREATE TRIGGER submission_deletes_reminder_request AFTER DELETE ON submission
BEGIN
    DELETE FROM reminder_request WHERE submission_id = OLD.id AND accepted_at IS NULL;
END;
