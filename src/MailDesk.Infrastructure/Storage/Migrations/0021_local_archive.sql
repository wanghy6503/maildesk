-- 本機封存：只在這台電腦上的帳號，沒有伺服器、連線設定、機密與寄件身分，不參與同步、遠端搜尋與快取回收。
-- 它的郵件從 EML 檔匯入，副本沒有伺服器的識別（UID 與 UIDVALIDITY），也不建立假的值；原始內容是使用者的資料。
-- 上傳到有伺服器的帳號是使用者明確要求的工作，記在這裡由目的帳號的同步執行者執行。
-- 時間一律是 UTC 的 Unix 毫秒；布林值是 0 或 1；字串常值只用單引號。

-- 帳號的種類：server 是有伺服器的帳號（既有的帳號都是），local_archive 是本機封存。
-- 本機封存沒有供應者（下方放寬供應者欄位），所以兩者的對應以這裡的檢查條件保證
ALTER TABLE account ADD COLUMN kind TEXT NOT NULL DEFAULT 'server'
    CHECK (kind IN ('server', 'local_archive') AND (kind = 'server') = (provider IS NOT NULL));

-- 每個設定檔最多一個本機封存
CREATE UNIQUE INDEX account_local_archive ON account (kind) WHERE kind = 'local_archive';

-- 只放寬限制、不改變資料的格式，所以直接改寫資料表的定義，不重建資料表（重建在外鍵開啟時會串聯刪除參照它的資料）：
-- 帳號的供應者可以是空的（本機封存）；副本的世代與 UID 可以一起是空的（本機封存的副本），一個空、一個不空的副本不合法。
-- RESET 關閉可寫入並讓這條連線重新讀取 schema，同一個移轉交易中之後的敘述就看到新的定義；移轉時沒有其他連線。
-- 既有的副本兩者都不是空的、既有的帳號都有供應者，所以新加的成對條件不會被既有的資料違反
PRAGMA writable_schema = ON;
UPDATE sqlite_schema
SET sql = replace(sql,
    'provider        TEXT    NOT NULL CHECK (provider IN (''imap'', ''gmail'', ''microsoft''))',
    'provider        TEXT    CHECK (provider IN (''imap'', ''gmail'', ''microsoft''))')
WHERE type = 'table' AND name = 'account';
UPDATE sqlite_schema
SET sql = replace(replace(sql,
    'uid_validity  INTEGER NOT NULL CHECK (uid_validity > 0)',
    'uid_validity  INTEGER CHECK (uid_validity > 0)'),
    'uid           INTEGER NOT NULL CHECK (uid > 0)',
    'uid           INTEGER CHECK (uid > 0) CHECK ((uid IS NULL) = (uid_validity IS NULL))')
WHERE type = 'table' AND name = 'placement';
PRAGMA writable_schema = RESET;

-- 本機封存的郵件恰好有一份本機副本：它的位置以郵件識別，不需要伺服器的識別
CREATE UNIQUE INDEX placement_local_by_message ON placement (message_id) WHERE uid IS NULL;

-- 上傳要求：使用者一次把幾封本機封存的郵件上傳到一個帳號的資料夾。活動明細與需要處理以它為一列。
CREATE TABLE archive_upload_request (
    id          INTEGER PRIMARY KEY AUTOINCREMENT,
    -- 目的帳號（有伺服器的帳號）與資料夾；資料夾被刪除時未結束的上傳失敗
    account_id  INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    folder_id   INTEGER REFERENCES folder (id) ON DELETE SET NULL,
    created_at  INTEGER NOT NULL
) STRICT;

CREATE INDEX archive_upload_request_by_account ON archive_upload_request (account_id);

-- 上傳一封郵件。APPEND 不是冪等的：送出之前先寫入附加中；下一次執行開始時仍是附加中的就是結果不明，
-- 先以 Message-ID 在目的資料夾核對，找到就完成，找不到才再附加。
CREATE TABLE archive_upload (
    id                   INTEGER PRIMARY KEY AUTOINCREMENT,
    request_id           INTEGER NOT NULL REFERENCES archive_upload_request (id) ON DELETE CASCADE,
    -- 來源的本機封存郵件；它被刪除之後上傳仍以記下的原始內容繼續
    message_id           INTEGER REFERENCES message (id) ON DELETE SET NULL,
    -- 上傳的原始內容；還沒結束的上傳所參照的內容檔案不被清理。同一份內容上傳到同一個資料夾第二次時先警告，也以它判斷
    content_hash         TEXT    NOT NULL CHECK (length(content_hash) = 64 AND content_hash NOT GLOB '*[^0-9a-f]*'),
    -- 不含角括號的 Message-ID；沒有時結果不明就無法核對
    header_message_id    TEXT,
    -- 郵件的 Date 標頭，作為伺服器上的接收時間；沒有時由伺服器決定
    sent_at              INTEGER,
    -- pending：等待附加；appending：已開始附加、結果尚未寫入；unknown：結果不明，先核對；
    -- done：伺服器上已有這封郵件；failed：需要使用者重試或放棄；cancelled：使用者放棄
    state                TEXT    NOT NULL DEFAULT 'pending'
                         CHECK (state IN ('pending', 'appending', 'unknown', 'done', 'failed', 'cancelled')),
    -- 連續的明確失敗次數（伺服器以 NO 拒絕）；重試時歸零
    failures             INTEGER NOT NULL DEFAULT 0 CHECK (failures >= 0),
    next_attempt_at      INTEGER,
    -- 最後一次的錯誤：類別與原因是錯誤分類或上傳特有的原因的名稱
    error_category       TEXT,
    error_reason         TEXT,
    -- 伺服器以 APPENDUID 回報、或核對找到的副本
    result_uid_validity  INTEGER CHECK (result_uid_validity > 0),
    result_uid           INTEGER CHECK (result_uid > 0),
    created_at           INTEGER NOT NULL,
    finished_at          INTEGER,
    CHECK ((state IN ('done', 'cancelled')) = (finished_at IS NOT NULL)),
    CHECK ((result_uid IS NULL) = (result_uid_validity IS NULL)),
    CHECK (state = 'done' OR result_uid IS NULL)
) STRICT;

CREATE INDEX archive_upload_by_request ON archive_upload (request_id);
CREATE INDEX archive_upload_by_state ON archive_upload (state) WHERE state NOT IN ('done', 'cancelled');
CREATE INDEX archive_upload_by_content ON archive_upload (content_hash);
CREATE INDEX archive_upload_by_message ON archive_upload (message_id) WHERE message_id IS NOT NULL;
