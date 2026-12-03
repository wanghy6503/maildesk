-- 第一版 schema。時間一律是 UTC 的 Unix 毫秒；布林值是 0 或 1。
-- 字串常值只用單引號：內附的 SQLite 建置不把雙引號當成字串。

-- 帳號。連線設定是帶版本編號的 JSON，只含機密的參照，不含任何機密本身。
CREATE TABLE account (
    id              INTEGER PRIMARY KEY AUTOINCREMENT,
    address         TEXT    NOT NULL,
    display_name    TEXT    NOT NULL,
    identity_color  INTEGER NOT NULL CHECK (identity_color BETWEEN 1 AND 8),
    provider        TEXT    NOT NULL CHECK (provider IN ('imap', 'gmail', 'microsoft')),
    -- 由伺服器宣告的能力決定，不由供應者種類推測
    uses_labels     INTEGER NOT NULL DEFAULT 0 CHECK (uses_labels IN (0, 1)),
    sort_order      INTEGER NOT NULL,
    settings        TEXT    NOT NULL DEFAULT '{}',
    created_at      INTEGER NOT NULL
) STRICT;

-- 集合：伺服器上的資料夾、使用標籤的帳號中的標籤，以及每個帳號兩個只存在本機的檢視集合。
-- 三者共用識別碼，清單與計數都以「討論串在集合中的成員關係」表達。
CREATE TABLE folder (
    id                   INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id           INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    kind                 TEXT    NOT NULL CHECK (kind IN ('folder', 'label', 'view')),
    -- 伺服器上的完整名稱（已解碼）；檢視集合是它的角色名稱
    path                 TEXT    NOT NULL,
    delimiter            TEXT,
    role                 TEXT    NOT NULL DEFAULT 'general'
                         CHECK (role IN ('general', 'inbox', 'drafts', 'sent', 'archive', 'all', 'junk', 'trash', 'starred', 'all_mail')),
    -- 使用者指定的角色不被之後的偵測覆蓋
    role_source          TEXT    NOT NULL DEFAULT 'detected' CHECK (role_source IN ('detected', 'user')),
    thread_count         INTEGER NOT NULL DEFAULT 0 CHECK (thread_count >= 0),
    unread_thread_count  INTEGER NOT NULL DEFAULT 0 CHECK (unread_thread_count BETWEEN 0 AND thread_count),
    -- 檢視集合恰好使用兩個專屬的角色；'all' 是 Gmail 的所有郵件，只能是資料夾
    CHECK ((kind = 'view') = (role IN ('starred', 'all_mail'))),
    CHECK (role <> 'all' OR kind = 'folder')
) STRICT;

CREATE UNIQUE INDEX folder_by_path ON folder (account_id, kind, path);

-- 同一帳號內，一般以外的每個角色最多屬於一個集合，跨帳號檢視的計數才能直接相加
CREATE UNIQUE INDEX folder_by_role ON folder (account_id, role) WHERE role <> 'general';

-- 討論串。除了識別以外的欄位都是由郵件重算出來的讀取模型，只計算至少有一份副本的郵件。
CREATE TABLE thread (
    id                  INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id          INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    -- 提供者的討論串識別（Gmail 的 X-GM-THRID，十進位字串）
    provider_thread_id  TEXT,
    subject             TEXT    NOT NULL DEFAULT '',
    snippet             TEXT,
    -- 顯示用的參與者：[{"name": 顯示名稱或 null, "address": 位址}]，已排除帳號本身
    senders             TEXT    NOT NULL DEFAULT '[]',
    recipients          TEXT    NOT NULL DEFAULT '[]',
    message_count       INTEGER NOT NULL DEFAULT 0 CHECK (message_count >= 0),
    unread_count        INTEGER NOT NULL DEFAULT 0 CHECK (unread_count BETWEEN 0 AND message_count),
    starred_count       INTEGER NOT NULL DEFAULT 0 CHECK (starred_count BETWEEN 0 AND message_count),
    draft_count         INTEGER NOT NULL DEFAULT 0 CHECK (draft_count BETWEEN 0 AND message_count),
    has_attachments     INTEGER NOT NULL DEFAULT 0 CHECK (has_attachments IN (0, 1))
) STRICT;

CREATE UNIQUE INDEX thread_by_provider_id ON thread (account_id, provider_thread_id)
    WHERE provider_thread_id IS NOT NULL;

-- Message-ID 到討論串的對應，用來把回覆歸入原本的討論串；同一個值只指向一個討論串
CREATE TABLE thread_reference (
    account_id         INTEGER NOT NULL,
    header_message_id  TEXT    NOT NULL,
    thread_id          INTEGER NOT NULL REFERENCES thread (id) ON DELETE CASCADE,
    PRIMARY KEY (account_id, header_message_id)
) STRICT, WITHOUT ROWID;

CREATE INDEX thread_reference_by_thread ON thread_reference (thread_id);

-- 郵件。識別碼由收信時間產生（同一秒內再加序號），也是全文索引的 rowid，
-- 所以依識別碼由大到小列舉就近似依收信時間由新到舊。識別碼寫入後不再改變。
CREATE TABLE message (
    id                 INTEGER PRIMARY KEY,
    account_id         INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    -- 刪除仍有郵件的討論串是錯誤，因此不串聯刪除
    thread_id          INTEGER NOT NULL REFERENCES thread (id),
    -- 判斷兩份副本是否為同一封郵件的鍵，同一帳號內唯一
    identity_key       TEXT    NOT NULL,
    header_message_id  TEXT,
    in_reply_to        TEXT,
    -- References 標頭的值依原順序：["...", ...]
    reference_ids      TEXT    NOT NULL DEFAULT '[]',
    subject            TEXT    NOT NULL DEFAULT '',
    -- {"from": [...], "to": [...], "cc": [...], "bcc": [...], "replyTo": [...]}，每項是 {"name", "address"}
    addresses          TEXT    NOT NULL DEFAULT '{}',
    -- Date 標頭
    sent_at            INTEGER,
    -- 第一個寫入的副本在伺服器上的接收時間；清單的排序與顯示都使用它
    received_at        INTEGER NOT NULL,
    size               INTEGER CHECK (size >= 0),
    snippet            TEXT,
    raw_content_hash   TEXT,
    -- 完整原始內容的抓取時間；快取回收依它判斷原始內容是否抓取已久
    raw_fetched_at     INTEGER,
    -- 0：只有標頭；1：已有內文；2：完整原始內容。由儲存依 MIME 部分與原始內容計算
    download_state     INTEGER NOT NULL DEFAULT 0 CHECK (download_state IN (0, 1, 2)),
    -- 以下由副本、標籤與 MIME 部分計算；沒有副本的郵件全部為 0
    is_visible         INTEGER NOT NULL DEFAULT 0 CHECK (is_visible IN (0, 1)),
    is_unread          INTEGER NOT NULL DEFAULT 0 CHECK (is_unread IN (0, 1)),
    is_starred         INTEGER NOT NULL DEFAULT 0 CHECK (is_starred IN (0, 1)),
    is_draft           INTEGER NOT NULL DEFAULT 0 CHECK (is_draft IN (0, 1)),
    has_attachments    INTEGER NOT NULL DEFAULT 0 CHECK (has_attachments IN (0, 1)),
    -- 失去最後一份副本的時間；再次出現副本時清除，超過保留時間後郵件被清除
    orphaned_at        INTEGER,
    CHECK ((download_state = 2) = (raw_content_hash IS NOT NULL)),
    CHECK ((raw_content_hash IS NULL) = (raw_fetched_at IS NULL))
) STRICT;

CREATE UNIQUE INDEX message_by_identity ON message (account_id, identity_key);
CREATE INDEX message_by_thread ON message (thread_id, received_at);
CREATE INDEX message_by_orphaned_at ON message (orphaned_at) WHERE orphaned_at IS NOT NULL;
-- 判斷內容檔案是否仍被參照、修正遺失的內容檔案時，以雜湊找到參照它的郵件
CREATE INDEX message_by_raw_content ON message (raw_content_hash) WHERE raw_content_hash IS NOT NULL;

-- 郵件在資料夾中的一次出現。uid_validity 是資料夾的世代，它改變之後舊世代的 UID 不再指向同一封郵件。
CREATE TABLE placement (
    id            INTEGER PRIMARY KEY,
    message_id    INTEGER NOT NULL REFERENCES message (id) ON DELETE CASCADE,
    folder_id     INTEGER NOT NULL REFERENCES folder (id) ON DELETE CASCADE,
    uid_validity  INTEGER NOT NULL CHECK (uid_validity > 0),
    uid           INTEGER NOT NULL CHECK (uid > 0),
    -- 1：已讀；2：星號；4：草稿；8：已回覆；16：已轉寄
    flags         INTEGER NOT NULL DEFAULT 0 CHECK (flags BETWEEN 0 AND 31)
) STRICT;

CREATE UNIQUE INDEX placement_by_uid ON placement (folder_id, uid_validity, uid);
CREATE INDEX placement_by_message ON placement (message_id);

-- 使用標籤的帳號中，郵件帶有的標籤
CREATE TABLE message_label (
    message_id  INTEGER NOT NULL REFERENCES message (id) ON DELETE CASCADE,
    label_id    INTEGER NOT NULL REFERENCES folder (id) ON DELETE CASCADE,
    PRIMARY KEY (message_id, label_id)
) STRICT, WITHOUT ROWID;

CREATE INDEX message_label_by_label ON message_label (label_id);

-- 討論串在集合中的成員關係：清單、篩選與計數的唯一來源。
-- 星號與有附件是討論串的值，複製到這裡讓篩選不必聯結討論串。
CREATE TABLE thread_folder (
    folder_id        INTEGER NOT NULL REFERENCES folder (id) ON DELETE CASCADE,
    thread_id        INTEGER NOT NULL REFERENCES thread (id) ON DELETE CASCADE,
    message_count    INTEGER NOT NULL CHECK (message_count > 0),
    unread_count     INTEGER NOT NULL CHECK (unread_count BETWEEN 0 AND message_count),
    last_message_at  INTEGER NOT NULL,
    is_starred       INTEGER NOT NULL CHECK (is_starred IN (0, 1)),
    has_attachments  INTEGER NOT NULL CHECK (has_attachments IN (0, 1)),
    PRIMARY KEY (folder_id, thread_id)
) STRICT, WITHOUT ROWID;

-- 清單依最後時間由新到舊、相同時依討論串識別碼由大到小，以鍵集分頁
CREATE INDEX thread_folder_by_order ON thread_folder (folder_id, last_message_at DESC, thread_id DESC);
CREATE INDEX thread_folder_by_thread ON thread_folder (thread_id);

-- MIME 部分。內容檔案保存解除傳輸編碼後的位元組，不轉換字元集。
CREATE TABLE message_part (
    message_id    INTEGER NOT NULL REFERENCES message (id) ON DELETE CASCADE,
    -- IMAP 的部分編號，例如 '1'、'1.2'
    section       TEXT    NOT NULL,
    content_type  TEXT    NOT NULL,
    charset       TEXT,
    role          TEXT    NOT NULL CHECK (role IN ('body', 'inline', 'attachment', 'other')),
    file_name     TEXT,
    content_id    TEXT,
    -- 解碼後的位元組數；尚未下載時是依傳輸編碼推算的估計值
    size          INTEGER CHECK (size >= 0),
    content_hash  TEXT,
    fetched_at    INTEGER,
    CHECK ((content_hash IS NULL) = (fetched_at IS NULL)),
    PRIMARY KEY (message_id, section)
) STRICT, WITHOUT ROWID;

CREATE INDEX message_part_by_content ON message_part (content_hash) WHERE content_hash IS NOT NULL;

-- 全文索引：以郵件為單位、rowid 是郵件識別碼。兩個索引都不存內容、可以依 rowid 刪除；
-- 文字在寫入前由程式轉換，查詢使用同一套轉換。
-- unigram 索引讓每個中日韓字元成為一個詞元，回答中文與一到二個字元的查詢。
CREATE VIRTUAL TABLE search_unigram USING fts5 (
    subject, sender, recipients, body, variants,
    content = '', contentless_delete = 1, tokenize = 'unicode61 remove_diacritics 2'
);

-- 只含非中日韓文字的 trigram 索引，回答三個字元以上、在英文單字、數字或位址之內的子字串查詢
CREATE VIRTUAL TABLE search_trigram USING fts5 (
    subject, sender, recipients, body, variants,
    content = '', contentless_delete = 1, tokenize = 'trigram remove_diacritics 1'
);
