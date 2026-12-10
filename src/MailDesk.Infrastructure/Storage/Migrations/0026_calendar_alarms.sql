-- 行事曆提醒的記錄：每一次發生的每一個觸發時間通知過了沒有，以及使用者按了「稍後提醒」之後要再提醒的時間。
-- 重新啟動與重新計算都以這裡判斷，同一個觸發時間只通知一次；事件被移動而觸發時間改變時是新的一列。
-- 提醒是本機的狀態，不放進備份：行事曆刪除時（帳號移除、伺服器上的行事曆消失、備份的修剪）一併刪除。
-- 時間一律是 UTC 的 Unix 毫秒；字串常值只用單引號。

-- occurrence 是那一次發生的識別（系列中原本的開始，確切的時刻以 UTC 表示）；不重複的事件是空字串，
-- 唯一索引才能擋下重複（NULL 在唯一索引中互不相等）。
-- state 為 fired（已通知）或 snoozed（稍後提醒，snoozed_until 是再提醒的時刻）。
-- starts_at 與 ends_at 是那一次發生的開始與結束：稍後提醒以開始找回那一次發生，記錄在結束一段時間之後清除。
CREATE TABLE calendar_alarm (
    id             INTEGER PRIMARY KEY AUTOINCREMENT,
    calendar_id    INTEGER NOT NULL REFERENCES calendar (id) ON DELETE CASCADE,
    uid            TEXT    NOT NULL CHECK (length(uid) > 0),
    occurrence     TEXT    NOT NULL DEFAULT '',
    trigger_at     INTEGER NOT NULL,
    state          TEXT    NOT NULL CHECK (state IN ('fired', 'snoozed')),
    snoozed_until  INTEGER,
    starts_at      INTEGER NOT NULL,
    ends_at        INTEGER NOT NULL CHECK (ends_at >= starts_at),
    updated_at     INTEGER NOT NULL,
    CHECK ((state = 'snoozed') = (snoozed_until IS NOT NULL))
) STRICT;

CREATE UNIQUE INDEX calendar_alarm_by_trigger ON calendar_alarm (calendar_id, uid, occurrence, trigger_at);
CREATE INDEX calendar_alarm_by_end ON calendar_alarm (ends_at);
CREATE INDEX calendar_alarm_by_snooze ON calendar_alarm (snoozed_until) WHERE snoozed_until IS NOT NULL;
