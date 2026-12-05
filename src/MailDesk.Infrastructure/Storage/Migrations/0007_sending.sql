-- 寄送：凍結的快照，以及提交與寄件副本兩組獨立的狀態。
-- 時間一律是 UTC 的 Unix 毫秒；布林值是 0 或 1；字串常值只用單引號。

CREATE TABLE submission (
    id                     INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id             INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    -- 身分被刪除之後寄送仍在，提交前的檢查以「身分不存在」轉為需要處理，不改用其他身分
    identity_id            INTEGER REFERENCES identity (id) ON DELETE SET NULL,
    -- 返回草稿用；提交成功時草稿被刪除，這裡同時清除
    draft_id               INTEGER REFERENCES draft (id) ON DELETE SET NULL,
    -- 規範形式的 MIME 位元組在內容檔案區，寄送存在時不被清理
    content_hash           TEXT    NOT NULL,
    size                   INTEGER NOT NULL CHECK (size > 0),
    -- {"from": 位址, "recipients": [位址, ...]}
    envelope               TEXT    NOT NULL,
    -- 不含角括號的 Message-ID，與郵件的 Message-ID 欄位相同的形式
    header_message_id      TEXT    NOT NULL CHECK (length(header_message_id) > 0),
    identity_version       INTEGER NOT NULL CHECK (identity_version > 0),
    outgoing_version       INTEGER NOT NULL CHECK (outgoing_version > 0),
    send_action            TEXT    NOT NULL DEFAULT 'send' CHECK (send_action IN ('send', 'send_and_archive')),
    -- 送出後在來源郵件標上已回覆或已轉寄
    source_message_id      INTEGER REFERENCES message (id) ON DELETE SET NULL,
    reply_kind             TEXT    CHECK (reply_kind IN ('reply', 'forward')),
    -- 待寄匣顯示用：凍結時的主旨，以及收件者、副本、密件副本依序合併的清單 [{"name", "address"}]
    subject                TEXT    NOT NULL DEFAULT '',
    recipients             TEXT    NOT NULL DEFAULT '[]',
    -- 延後寄送（時間由使用者選擇，排程中可以變更時間）；送出前倒數與沒有排程的寄送為 0
    is_delayed             INTEGER NOT NULL DEFAULT 0 CHECK (is_delayed IN (0, 1)),
    -- 提交：scheduled 排程中、queued 待送出、submitting 提交中、unknown 結果待確認、
    -- attention 需要處理、accepted 已接受。返回草稿與捨棄直接刪除這一列
    state                  TEXT    NOT NULL
                           CHECK (state IN ('scheduled', 'queued', 'submitting', 'unknown', 'attention', 'accepted')),
    -- 需要處理的原因：寄送的需要處理原因以底線連接的小寫名稱；只有需要處理的寄送有
    attention_reason       TEXT,
    -- 已失敗而計入次數的暫時性嘗試；下次嘗試的時間只在待送出而且等待重試時有
    attempts               INTEGER NOT NULL DEFAULT 0 CHECK (attempts >= 0),
    next_attempt_at        INTEGER,
    -- 最後一次提交失敗的細節：類別是郵件錯誤類別的名稱（不是連線錯誤時為 NULL），原因是郵件錯誤原因或寄送特有原因的名稱，
    -- 代碼是 SMTP 狀態碼與增強狀態碼；被拒的收件者是 [{"address", "code", "message"}]。被接受時清除
    error_category         TEXT,
    error_reason           TEXT,
    error_code             TEXT,
    rejected_recipients    TEXT,
    -- 伺服器最後的回應：接受時的回應（佇列編號），或永久拒絕的回應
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
    -- 結果待確認時使用者要求的核對：requested 等帳號連線時在寄件備份中尋找、not_found 找不到（寄送維持結果待確認）；
    -- 找到時寄送直接改為已接受。離開結果待確認時清除。找不到時記下核對完成的時間
    reconcile_state        TEXT    CHECK (reconcile_state IN ('requested', 'not_found')),
    reconciled_at          INTEGER,
    -- 已接受而送出後的處理（來源郵件的已回覆、已轉寄與寄送並封存）還沒有完成
    post_send_pending      INTEGER NOT NULL DEFAULT 0 CHECK (post_send_pending IN (0, 1)),
    created_at             INTEGER NOT NULL,
    accepted_at            INTEGER,
    CHECK ((state = 'accepted') = (accepted_at IS NOT NULL)),
    CHECK ((state = 'accepted') = (copy_state <> 'not_started')),
    CHECK ((copy_uid IS NULL) = (copy_uid_validity IS NULL)),
    CHECK ((state = 'attention') = (attention_reason IS NOT NULL)),
    CHECK (next_attempt_at IS NULL OR state = 'queued'),
    CHECK (state <> 'accepted' OR draft_id IS NULL),
    CHECK (post_send_pending = 0 OR state = 'accepted'),
    CHECK (reconcile_state IS NULL OR state = 'unknown'),
    CHECK ((coalesce(reconcile_state, '') = 'not_found') = (reconciled_at IS NOT NULL))
) STRICT;

CREATE INDEX submission_by_account ON submission (account_id, state, id);
CREATE INDEX submission_by_copy ON submission (account_id, copy_state) WHERE copy_state NOT IN ('not_started', 'not_needed', 'done');
CREATE INDEX submission_by_content ON submission (content_hash);
CREATE UNIQUE INDEX submission_by_draft ON submission (draft_id) WHERE draft_id IS NOT NULL;
CREATE INDEX submission_by_post_send ON submission (account_id, id) WHERE post_send_pending = 1;
CREATE INDEX submission_by_reconcile ON submission (account_id, id) WHERE reconcile_state = 'requested';

-- 寄送排程（種類 send）的擁有者是寄送，但排程沒有外鍵（擁有者依種類指向不同的表）。寄送被刪除時
-- （返回草稿、捨棄、保留期限已過，以及帳號被移除的串聯刪除）一併刪除它的寄送排程，排程不會比擁有者活得久，
-- 刪除帳號的程式也不必知道寄送。排程表在之後的移轉才建立：觸發程序的內容在觸發時才解析，所以可以先建立。
CREATE TRIGGER submission_deletes_schedules AFTER DELETE ON submission
BEGIN
    DELETE FROM schedule WHERE kind = 'send' AND owner_id = OLD.id;
END;
