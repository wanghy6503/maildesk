-- 本機排程：送出前倒數、延後寄送，之後的稍後處理與未回覆提醒。應用程式沒有執行或睡眠而錯過的排程
-- 標為已錯過、等待使用者處理，不自動補做。
-- 時間一律是 UTC 的 Unix 毫秒；字串常值只用單引號。

CREATE TABLE schedule (
    id          INTEGER PRIMARY KEY AUTOINCREMENT,
    -- 之後的功能會加入新的種類，所以不限定值
    kind        TEXT    NOT NULL CHECK (length(kind) > 0),
    -- 擁有者的識別碼（例如寄送的識別碼），由種類決定它指向哪一張表
    owner_id    INTEGER NOT NULL,
    due_at      INTEGER NOT NULL,
    state       TEXT    NOT NULL DEFAULT 'pending' CHECK (state IN ('pending', 'fired', 'missed', 'cancelled')),
    created_at  INTEGER NOT NULL,
    fired_at    INTEGER,
    CHECK ((state IN ('fired', 'missed')) = (fired_at IS NOT NULL))
) STRICT;

CREATE INDEX schedule_by_due ON schedule (due_at) WHERE state = 'pending';
CREATE INDEX schedule_by_owner ON schedule (kind, owner_id);
