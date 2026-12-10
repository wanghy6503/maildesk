-- 行事曆的編輯：待送出的意圖加入建立（create）、修改（edit）、刪除（delete）、分割（split）、復原與重做（restore），
-- 需要處理的原因加入已分歧（diverged）；分割記錄步驟與剩下的部分的資源；資源加入本機已刪除的標示；
-- 以及確認寫入時記錄的要寄的邀請。時間一律是 UTC 的 Unix 毫秒；布林值是 0 或 1；字串常值只用單引號。

-- 待送出的意圖：檢查條件不能修改，所以以新的定義重建資料表、複製既有的列（加入行事曆與寫回回覆狀態的意圖原樣保留）。
-- 沒有其他資料表參照它，刪除舊表不會串聯影響其他資料。
CREATE TABLE calendar_change_rebuilt (
    id                   INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id           INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    calendar_id          INTEGER REFERENCES calendar (id) ON DELETE SET NULL,
    resource_id          INTEGER REFERENCES calendar_resource (id) ON DELETE SET NULL,
    kind                 TEXT    NOT NULL CHECK (kind IN ('add', 'answer', 'create', 'edit', 'delete', 'split', 'restore')),
    -- 依種類區分的內容（JSON）
    payload              TEXT    NOT NULL,
    -- 建立意圖時資源的版本（診斷用）；新資源沒有
    base_etag            TEXT,
    -- 分割的步驟：0 是剩下的部分還沒有建立，1 是已經建立、接著截止原系列；其他種類一律是 0
    step                 INTEGER NOT NULL DEFAULT 0 CHECK (step IN (0, 1)),
    -- 相關的資源：分割的剩下的部分（建立意圖時就有本機內容與網址）；其他種類沒有
    related_resource_id  INTEGER REFERENCES calendar_resource (id) ON DELETE SET NULL,
    state                TEXT    NOT NULL CHECK (state IN ('pending', 'attention')),
    attempts             INTEGER NOT NULL DEFAULT 0 CHECK (attempts >= 0),
    last_error           TEXT,
    attention_reason     TEXT    CHECK (attention_reason IN (
                             'unsafe_content', 'not_attendee', 'different_event', 'not_writable',
                             'copy_deleted', 'calendar_deleted', 'rejected', 'conflicts', 'diverged')),
    -- 已分歧時，他人改成不同的值而與這筆修改衝突的欄位（JSON 字串陣列）；事件或那一次已不存在時是空陣列
    diverged_fields      TEXT    CHECK (diverged_fields IS NULL OR (json_valid(diverged_fields) AND json_type(diverged_fields) = 'array')),
    attention_at         INTEGER,
    created_at           INTEGER NOT NULL,
    CHECK ((state = 'attention') = (attention_reason IS NOT NULL)),
    CHECK ((attention_reason IS NULL) = (attention_at IS NULL)),
    CHECK ((attention_reason IS 'diverged') = (diverged_fields IS NOT NULL)),
    CHECK (kind = 'split' OR (step = 0 AND related_resource_id IS NULL))
) STRICT;

INSERT INTO calendar_change_rebuilt (id, account_id, calendar_id, resource_id, kind, payload, base_etag, state, attempts, last_error, attention_reason, attention_at, created_at)
SELECT id, account_id, calendar_id, resource_id, kind, payload, base_etag, state, attempts, last_error, attention_reason, attention_at, created_at
FROM calendar_change;

-- 識別碼不重新使用：沿用原本的遞增序號
INSERT INTO sqlite_sequence (name, seq)
SELECT 'calendar_change_rebuilt', 0
WHERE NOT EXISTS (SELECT 1 FROM sqlite_sequence WHERE name = 'calendar_change_rebuilt');
UPDATE sqlite_sequence
SET seq = max(seq, coalesce((SELECT seq FROM sqlite_sequence WHERE name = 'calendar_change'), 0))
WHERE name = 'calendar_change_rebuilt';

DROP TABLE calendar_change;
ALTER TABLE calendar_change_rebuilt RENAME TO calendar_change;

CREATE INDEX calendar_change_by_account ON calendar_change (account_id, state, id);
CREATE INDEX calendar_change_by_calendar ON calendar_change (calendar_id);
CREATE INDEX calendar_change_by_resource ON calendar_change (resource_id);
CREATE INDEX calendar_change_by_related ON calendar_change (related_resource_id) WHERE related_resource_id IS NOT NULL;

-- 本機已刪除：待送出的刪除讓資源在本機沒有事件元件。顯示的內容由伺服器的原文與待送出的意圖投影而來，
-- 同步取回的新版本也經過同樣的投影，所以不會讓它重新出現；刪除被放棄或已分歧時投影不再刪除，資源恢復顯示
ALTER TABLE calendar_resource ADD COLUMN local_deleted INTEGER NOT NULL DEFAULT 0 CHECK (local_deleted IN (0, 1));

-- 還沒有版本也沒有本機內容的資源只能是本機已刪除的（建立之後在送出之前就刪除，兩筆意圖都還要依序送出）。
-- 只放寬檢查條件、不改變資料的格式，所以直接改寫資料表的定義，不重建資料表：重建在外鍵開啟時會讓刪除舊表串聯刪除
-- 事件元件、並把意圖的參照設為空的。RESET 關閉可寫入並讓這條連線重新讀取 schema，同一個移轉交易中之後的敘述就看到新的定義；
-- 移轉時沒有其他連線。既有的列本機已刪除的標示都是 0，原本的條件仍然成立
PRAGMA writable_schema = ON;
UPDATE sqlite_schema
SET sql = replace(sql, 'CHECK (etag IS NOT NULL OR local_content IS NOT NULL)', 'CHECK (etag IS NOT NULL OR local_content IS NOT NULL OR local_deleted = 1)')
WHERE type = 'table' AND name = 'calendar_resource';
PRAGMA writable_schema = RESET;

-- 要寄的邀請：寫入確認的同一個交易中記錄（早已套用的確認不記錄），寄送服務依記錄建立草稿、凍結並標示完成，
-- 當機之後依狀態繼續，所以每一筆恰好寄一次。來源的意圖在確認的同一個交易中刪除，所以只記下它的識別碼，不是參照。
-- 帳號移除時串聯刪除；關閉行事曆同步時與意圖一起刪除。收件者是位址的 JSON 字串陣列，行事曆檔是要附上的 iTIP 內容
CREATE TABLE calendar_invitation (
    id             INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id     INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    change_id      INTEGER NOT NULL,
    method         TEXT    NOT NULL CHECK (method IN ('request', 'cancel', 'counter', 'declinecounter')),
    recipients     TEXT    NOT NULL CHECK (json_valid(recipients) AND json_type(recipients) = 'array'),
    calendar_text  TEXT    NOT NULL CHECK (length(calendar_text) > 0),
    subject        TEXT    NOT NULL,
    summary        TEXT    NOT NULL,
    -- 寄送服務建立的草稿；凍結之後草稿改為已提交，由提交狀態機保證不重送
    draft_id       INTEGER REFERENCES draft (id) ON DELETE SET NULL,
    state          TEXT    NOT NULL DEFAULT 'pending' CHECK (state IN ('pending', 'drafted', 'done', 'attention')),
    last_error     TEXT,
    created_at     INTEGER NOT NULL
) STRICT;

CREATE INDEX calendar_invitation_by_state ON calendar_invitation (state, id);
CREATE INDEX calendar_invitation_by_account ON calendar_invitation (account_id);
