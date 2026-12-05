-- 草稿：本機為主、背景同步到伺服器的草稿資料夾。編輯中的草稿另有一封本機草稿郵件
-- （識別鍵 d: 加草稿識別碼），讓它以一般郵件的方式出現在清單、計數與討論串中。
-- 時間一律是 UTC 的 Unix 毫秒；布林值是 0 或 1；字串常值只用單引號。

-- 被取代的伺服器副本：同一帳號中 Message-ID 等於某份編輯中、已捨棄或已提交草稿、本身是草稿、而且不是本機草稿郵件的郵件。
-- 它的副本照常保存（不是孤兒），但不計入成員關係、討論串的彙總與討論串內容；由重算與旗標一起維護
ALTER TABLE message ADD COLUMN is_superseded INTEGER NOT NULL DEFAULT 0 CHECK (is_superseded IN (0, 1));

CREATE TABLE draft (
    id                     INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id             INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    -- 新信在多帳號時可以還沒有選擇寄件者；身分被刪除時改用帳號身分由寫入路徑處理，這裡只是最後的保險
    identity_id            INTEGER REFERENCES identity (id) ON DELETE SET NULL,
    kind                   TEXT    NOT NULL
                           CHECK (kind IN ('new', 'reply', 'reply_all', 'forward', 'forward_attachment', 'resend')),
    -- editing：出現在清單；discarded：捨棄後等待刪除伺服器副本的墓碑；submitted：已凍結成一筆寄送
    state                  TEXT    NOT NULL DEFAULT 'editing' CHECK (state IN ('editing', 'discarded', 'submitted')),
    -- 建立時產生，修訂之間不變，寄出時沿用。與 message 的 header_message_id 相同的正規化形式（不含角括號），
    -- 被取代的伺服器副本以兩者直接相等判斷
    header_message_id      TEXT    NOT NULL CHECK (length(header_message_id) > 0),
    -- 本機草稿郵件；只有編輯中的草稿有
    message_id             INTEGER REFERENCES message (id) ON DELETE SET NULL,
    thread_id              INTEGER REFERENCES thread (id) ON DELETE SET NULL,
    -- 回覆與轉寄的來源郵件，以及推導時使用的來源標頭（JSON），來源被清除之後仍能顯示與組裝：
    -- {"messageId", "references": [...], "from", "to": [...], "cc": [...], "replyTo": [...], "subject", "date"}，
    -- 識別含角括號、位址是 {"name", "address"}、日期是 Unix 毫秒
    source_message_id      INTEGER REFERENCES message (id) ON DELETE SET NULL,
    source_headers         TEXT,
    -- In-Reply-To 與 References 同樣是不含角括號的正規化形式
    in_reply_to            TEXT,
    reference_ids          TEXT    NOT NULL DEFAULT '[]',
    subject                TEXT    NOT NULL DEFAULT '',
    -- {"to": [...], "cc": [...], "bcc": [...]}，每項是 {"name", "address"}
    addresses              TEXT    NOT NULL DEFAULT '{}',
    -- 使用者手動加入的位址（等價形式：小寫並去掉本機部分的 + 標記），回覆與全部回覆互轉時不被移除
    manual_addresses       TEXT    NOT NULL DEFAULT '[]',
    format                 TEXT    NOT NULL DEFAULT 'html' CHECK (format IN ('html', 'plain')),
    -- 編輯器的文件模型與它序列化的結果；從伺服器採用、還沒在編輯器開啟過的草稿只有匯入的 HTML
    document               TEXT,
    body_html              TEXT,
    body_text              TEXT,
    import_html            TEXT,
    revision               INTEGER NOT NULL DEFAULT 0 CHECK (revision >= 0),
    synced_revision        INTEGER NOT NULL DEFAULT 0 CHECK (synced_revision >= 0),
    pristine               INTEGER NOT NULL DEFAULT 1 CHECK (pristine IN (0, 1)),
    -- 撰寫檢視開著它；正常關閉時清除，啟動時仍為 1 表示上一次執行沒有正常關閉
    is_open                INTEGER NOT NULL DEFAULT 0 CHECK (is_open IN (0, 1)),
    conflict_of            INTEGER REFERENCES draft (id) ON DELETE SET NULL,
    -- 記錄的伺服器副本：所在的信箱、世代與 UID；使用標籤的帳號另記 X-GM-MSGID
    remote_folder_id       INTEGER REFERENCES folder (id) ON DELETE SET NULL,
    remote_uid_validity    INTEGER CHECK (remote_uid_validity > 0),
    remote_uid             INTEGER CHECK (remote_uid > 0),
    remote_gm_msgid        TEXT,
    -- local：尚未上傳或已清除記錄；uploading：已開始上傳這個修訂；synced：記錄的副本等於已同步的修訂；
    -- unsupported：帳號沒有草稿集合或伺服器沒有 UIDPLUS；failed：最後一次同步失敗，等待重試
    remote_state           TEXT    NOT NULL DEFAULT 'local'
                           CHECK (remote_state IN ('local', 'uploading', 'synced', 'unsupported', 'failed')),
    uploading_revision     INTEGER CHECK (uploading_revision > 0),
    remote_attempts        INTEGER NOT NULL DEFAULT 0 CHECK (remote_attempts >= 0),
    remote_next_attempt_at INTEGER,
    remote_error_category  TEXT,
    remote_error_reason    TEXT,
    -- 已捨棄的草稿（墓碑）：記錄的副本與它負責的別人的副本已在伺服器上刪除的時間。墓碑留到同步寫入的已確認狀態
    -- 也看不到那些副本才刪除，所以在那之前它們仍被取代、也不會被當成別人的副本
    remote_deleted_at      INTEGER,
    discarded_at           INTEGER,
    created_at             INTEGER NOT NULL,
    updated_at             INTEGER NOT NULL,
    CHECK ((state = 'discarded') = (discarded_at IS NOT NULL)),
    CHECK (synced_revision <= revision),
    CHECK ((remote_uid IS NULL) = (remote_uid_validity IS NULL)),
    CHECK ((remote_state = 'uploading') = (uploading_revision IS NOT NULL))
) STRICT;

CREATE INDEX draft_by_account ON draft (account_id, state);
CREATE INDEX draft_by_header_id ON draft (account_id, header_message_id);
CREATE UNIQUE INDEX draft_by_message ON draft (message_id) WHERE message_id IS NOT NULL;
CREATE INDEX draft_by_source ON draft (source_message_id) WHERE source_message_id IS NOT NULL;

-- 草稿的附件與內嵌圖片（有 Content-ID）。內容在內容檔案區，草稿存在時不被清理
CREATE TABLE draft_attachment (
    id            INTEGER PRIMARY KEY AUTOINCREMENT,
    draft_id      INTEGER NOT NULL REFERENCES draft (id) ON DELETE CASCADE,
    ordinal       INTEGER NOT NULL,
    file_name     TEXT    NOT NULL,
    content_type  TEXT    NOT NULL,
    size          INTEGER NOT NULL DEFAULT 0 CHECK (size >= 0),
    -- 加入中與失敗時沒有內容
    content_hash  TEXT,
    -- 不含角括號；文件中的內嵌圖片以 cid: 參照它
    content_id    TEXT,
    source        TEXT    NOT NULL CHECK (source IN ('file', 'message', 'paste', 'asset')),
    -- 重新嘗試失敗的附件時再取一次內容的地方：檔案的完整路徑，或來源郵件與它的 MIME 部分編號
    -- （部分編號是空字串表示整封原始郵件）
    source_path        TEXT,
    source_message_id  INTEGER REFERENCES message (id) ON DELETE SET NULL,
    source_section     TEXT,
    state         TEXT    NOT NULL DEFAULT 'adding' CHECK (state IN ('adding', 'ready', 'failed')),
    -- 失敗的原因：read_failed、too_large、source_unavailable
    error_reason  TEXT,
    CHECK ((state = 'ready') = (content_hash IS NOT NULL)),
    CHECK ((state = 'failed') = (error_reason IS NOT NULL))
) STRICT;

CREATE INDEX draft_attachment_by_draft ON draft_attachment (draft_id, ordinal);
CREATE INDEX draft_attachment_by_content ON draft_attachment (content_hash) WHERE content_hash IS NOT NULL;
CREATE INDEX draft_attachment_by_source ON draft_attachment (source_message_id) WHERE source_message_id IS NOT NULL;
