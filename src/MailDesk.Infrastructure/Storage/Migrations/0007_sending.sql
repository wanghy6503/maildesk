-- 寄送：凍結的快照，以及提交與寄件副本兩組獨立的狀態。
-- 時間一律是 UTC 的 Unix 毫秒；布林值是 0 或 1；字串常值只用單引號。

CREATE TABLE submission (
    id                     INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id             INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    -- 身分被刪除之後寄送仍在，提交前的檢查以「身分不存在」轉為需要處理，不改用其他身分
    identity_id            INTEGER REFERENCES identity (id) ON DELETE SET NULL,
    -- 返回草稿用；提交成功時草稿被刪除
    draft_id               INTEGER REFERENCES draft (id) ON DELETE SET NULL,
    -- 規範形式的 MIME 位元組在內容檔案區，寄送存在時不被清理
    content_hash           TEXT    NOT NULL,
    size                   INTEGER NOT NULL CHECK (size > 0),
    -- {"from": 位址, "recipients": [位址, ...]}
    envelope               TEXT    NOT NULL,
    header_message_id      TEXT    NOT NULL CHECK (length(header_message_id) > 0),
    identity_version       INTEGER NOT NULL CHECK (identity_version > 0),
    outgoing_version       INTEGER NOT NULL CHECK (outgoing_version > 0),
    send_action            TEXT    NOT NULL DEFAULT 'send' CHECK (send_action IN ('send', 'send_and_archive')),
    -- 送出後在來源郵件標上已回覆或已轉寄
    source_message_id      INTEGER REFERENCES message (id) ON DELETE SET NULL,
    reply_kind             TEXT    CHECK (reply_kind IN ('reply', 'forward')),
    -- 提交：scheduled 排程中、queued 待送出、submitting 提交中、unknown 結果待確認、
    -- attention 需要處理、accepted 已接受。返回草稿直接刪除這一列
    state                  TEXT    NOT NULL
                           CHECK (state IN ('scheduled', 'queued', 'submitting', 'unknown', 'attention', 'accepted')),
    attempts               INTEGER NOT NULL DEFAULT 0 CHECK (attempts >= 0),
    next_attempt_at        INTEGER,
    -- 最後一次的錯誤：分類與原因是錯誤分類的名稱，代碼是 SMTP 狀態碼與增強狀態碼，被拒的收件者是 JSON
    error_category         TEXT,
    error_reason           TEXT,
    error_code             TEXT,
    rejected_recipients    TEXT,
    server_response        TEXT,
    -- 寄件副本：server_saves 伺服器自動保存、check_then_append 先核對再附加
    copy_policy            TEXT    NOT NULL CHECK (copy_policy IN ('server_saves', 'check_then_append')),
    -- not_started 提交尚未被接受；not_needed、pending、checking、appending、unknown、done、failed
    copy_state             TEXT    NOT NULL DEFAULT 'not_started'
                           CHECK (copy_state IN ('not_started', 'not_needed', 'pending', 'checking', 'appending', 'unknown', 'done', 'failed')),
    copy_attempts          INTEGER NOT NULL DEFAULT 0 CHECK (copy_attempts >= 0),
    copy_next_attempt_at   INTEGER,
    copy_folder_id         INTEGER REFERENCES folder (id) ON DELETE SET NULL,
    copy_uid_validity      INTEGER CHECK (copy_uid_validity > 0),
    copy_uid               INTEGER CHECK (copy_uid > 0),
    -- 自己附加的副本在這個時間之前遇到伺服器晚到的重複副本時刪除自己的
    copy_dedupe_until      INTEGER,
    copy_error_category    TEXT,
    copy_error_reason      TEXT,
    created_at             INTEGER NOT NULL,
    accepted_at            INTEGER,
    CHECK ((state = 'accepted') = (accepted_at IS NOT NULL)),
    CHECK (state = 'accepted' OR copy_state = 'not_started'),
    CHECK ((copy_uid IS NULL) = (copy_uid_validity IS NULL))
) STRICT;

CREATE INDEX submission_by_account ON submission (account_id, state, id);
CREATE INDEX submission_by_copy ON submission (account_id, copy_state) WHERE copy_state NOT IN ('not_started', 'not_needed', 'done');
CREATE INDEX submission_by_content ON submission (content_hash);
CREATE UNIQUE INDEX submission_by_draft ON submission (draft_id) WHERE draft_id IS NOT NULL;
