-- 行事曆的編輯：待送出的意圖加入建立（create）、修改（edit）、刪除（delete）、分割（split）、復原與重做（restore）、
-- 移除被取消的事件（cancel），需要處理的原因加入已分歧（diverged）；分割與兩個資源的復原記錄步驟與第二個資源；
-- 意圖記錄這一步是否已送出寫入；資源加入本機已刪除的標示；以及送出寫入之前記錄的要寄的邀請。
-- 時間一律是 UTC 的 Unix 毫秒；布林值是 0 或 1；字串常值只用單引號。

-- 待送出的意圖：檢查條件不能修改，所以以新的定義重建資料表、複製既有的列（加入行事曆與寫回回覆狀態的意圖原樣保留）。
-- 沒有其他資料表參照它，刪除舊表不會串聯影響其他資料。
CREATE TABLE calendar_change_rebuilt (
    id                   INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id           INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    calendar_id          INTEGER REFERENCES calendar (id) ON DELETE SET NULL,
    resource_id          INTEGER REFERENCES calendar_resource (id) ON DELETE SET NULL,
    kind                 TEXT    NOT NULL CHECK (kind IN ('add', 'answer', 'create', 'edit', 'delete', 'split', 'restore', 'cancel')),
    -- 依種類區分的內容（JSON）
    payload              TEXT    NOT NULL,
    -- 建立意圖時資源的版本（診斷用）；新資源沒有
    base_etag            TEXT,
    -- 步驟：分割是 0（剩下的部分還沒有建立）與 1（已經建立、接著截止原系列）；兩個資源的復原是 0（建設性的那一個）與 1
    -- （破壞性的那一個，第一個確認之後才送出）；其他種類一律是 0
    step                 INTEGER NOT NULL DEFAULT 0 CHECK (step IN (0, 1)),
    -- 相關的資源：分割的剩下的部分、兩個資源的復原的第二個；其他種類沒有
    related_resource_id  INTEGER REFERENCES calendar_resource (id) ON DELETE SET NULL,
    -- 這一步已送出寫入：寫入之前標示，之後的結果（例如寫入成功而確認之前中斷，下一輪是早已套用）以它判斷要不要寄出記錄的邀請。
    -- 確定沒有到達伺服器（版本衝突、帳密被拒）時恢復為這一輪送出之前的值，暫時的錯誤保留它；進入下一步或列入需要處理時歸零
    written              INTEGER NOT NULL DEFAULT 0 CHECK (written IN (0, 1)),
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
    CHECK (kind IN ('split', 'restore') OR (step = 0 AND related_resource_id IS NULL))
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

-- 要寄的邀請：送出寫入之前，在標示意圖已送出寫入的同一個交易中以要寫入的內容規劃，記為等待寫入（awaiting_write）；
-- 寫入確認時（包括已送出寫入的意圖之後是早已套用：寫入成功而確認之前中斷或讀不回來）改為待寄（pending）。
-- 版本衝突之後重新套用時以新的規劃取代；已分歧、被拒或放棄時刪除；從未送出寫入的意圖是早已套用時不寄。
-- 寄送服務只處理待寄的記錄：建立草稿並記下草稿（drafted）、凍結之後標示完成（done），失敗時需要處理（attention），
-- 當機之後依狀態繼續。寫入與確認之間當機不會漏寄；最壞的情形是不確定的寫入其實沒有到達伺服器、其他地方又做了完全相同的修改，
-- 這時仍然寄出記錄的邀請，收件者可能收到同一個序號的兩份（漏寄比重複嚴重）。
-- 來源的意圖在確認時刪除，所以只記下它的識別碼與步驟（分割與兩個資源的復原的兩步各自記錄），不是參照。
-- 帳號移除時串聯刪除；關閉行事曆同步時與意圖一起刪除。收件者是位址的 JSON 字串陣列，行事曆檔是要附上的 iTIP 內容
CREATE TABLE calendar_invitation (
    id             INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id     INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    change_id      INTEGER NOT NULL,
    step           INTEGER NOT NULL DEFAULT 0 CHECK (step IN (0, 1)),
    method         TEXT    NOT NULL CHECK (method IN ('request', 'cancel', 'counter', 'declinecounter')),
    recipients     TEXT    NOT NULL CHECK (json_valid(recipients) AND json_type(recipients) = 'array'),
    calendar_text  TEXT    NOT NULL CHECK (length(calendar_text) > 0),
    subject        TEXT    NOT NULL,
    summary        TEXT    NOT NULL,
    -- 寄送服務建立的草稿；凍結之後草稿改為已提交，由提交狀態機保證不重送
    draft_id       INTEGER REFERENCES draft (id) ON DELETE SET NULL,
    state          TEXT    NOT NULL CHECK (state IN ('awaiting_write', 'pending', 'drafted', 'done', 'attention')),
    last_error     TEXT,
    created_at     INTEGER NOT NULL
) STRICT;

CREATE INDEX calendar_invitation_by_state ON calendar_invitation (state, id);
CREATE INDEX calendar_invitation_by_account ON calendar_invitation (account_id);
CREATE INDEX calendar_invitation_by_change ON calendar_invitation (change_id, step) WHERE state = 'awaiting_write';
