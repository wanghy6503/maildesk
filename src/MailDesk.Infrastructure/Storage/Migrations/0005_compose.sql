-- 撰寫的基礎：寄件身分、簽名、範本與它們的內嵌圖片；帳號的寄件設定版本與寄件暫停；
-- 操作日誌的旗標加入已回覆與已轉寄；以 Message-ID 找郵件的索引。
-- 時間一律是 UTC 的 Unix 毫秒；布林值是 0 或 1；字串常值只用單引號。

-- 寄件設定（SMTP 的主機、驗證）改變時加一；寄送在凍結時記下它，提交前比對，排程後換了設定就不寄出
ALTER TABLE account ADD COLUMN outgoing_version INTEGER NOT NULL DEFAULT 1 CHECK (outgoing_version > 0);

-- 開啟時待送出的寄送不開始提交；還原備份之後讓使用者先核對再寄出
ALTER TABLE account ADD COLUMN sending_paused INTEGER NOT NULL DEFAULT 0 CHECK (sending_paused IN (0, 1));

-- 簽名：內容以編輯器的文件模型保存，序列化的 HTML 與純文字在每次保存時一起寫入
CREATE TABLE signature (
    id          INTEGER PRIMARY KEY AUTOINCREMENT,
    name        TEXT    NOT NULL CHECK (length(name) > 0),
    document    TEXT    NOT NULL,
    html        TEXT    NOT NULL,
    text        TEXT    NOT NULL,
    created_at  INTEGER NOT NULL,
    updated_at  INTEGER NOT NULL
) STRICT;

-- 範本：主旨與內容；內容中的範本變數是文件模型的節點
CREATE TABLE template (
    id          INTEGER PRIMARY KEY AUTOINCREMENT,
    name        TEXT    NOT NULL CHECK (length(name) > 0),
    subject     TEXT    NOT NULL DEFAULT '',
    document    TEXT    NOT NULL,
    html        TEXT    NOT NULL,
    text        TEXT    NOT NULL,
    created_at  INTEGER NOT NULL,
    updated_at  INTEGER NOT NULL
) STRICT;

-- 簽名與範本的內嵌圖片，內容在內容檔案區；插入草稿時複製成草稿的內嵌附件
CREATE TABLE compose_asset (
    id            INTEGER PRIMARY KEY AUTOINCREMENT,
    signature_id  INTEGER REFERENCES signature (id) ON DELETE CASCADE,
    template_id   INTEGER REFERENCES template (id) ON DELETE CASCADE,
    content_id    TEXT    NOT NULL CHECK (length(content_id) > 0),
    file_name     TEXT    NOT NULL,
    content_type  TEXT    NOT NULL,
    size          INTEGER NOT NULL CHECK (size >= 0),
    content_hash  TEXT    NOT NULL,
    CHECK ((signature_id IS NULL) <> (template_id IS NULL))
) STRICT;

CREATE INDEX compose_asset_by_signature ON compose_asset (signature_id) WHERE signature_id IS NOT NULL;
CREATE INDEX compose_asset_by_template ON compose_asset (template_id) WHERE template_id IS NOT NULL;
CREATE INDEX compose_asset_by_content ON compose_asset (content_hash);

-- 寄件身分：寄出郵件時的 From。每個帳號恰好一個帳號身分（位址等於帳號的位址、不能刪除）
CREATE TABLE identity (
    id            INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id    INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    address       TEXT    NOT NULL CHECK (length(address) > 0),
    display_name  TEXT    NOT NULL DEFAULT '',
    reply_to      TEXT,
    signature_id  INTEGER REFERENCES signature (id) ON DELETE SET NULL,
    is_account    INTEGER NOT NULL DEFAULT 0 CHECK (is_account IN (0, 1)),
    sort_order    INTEGER NOT NULL,
    -- 位址、顯示名稱或回覆地址改變時加一；寄送在凍結時記下它，提交前比對
    version       INTEGER NOT NULL DEFAULT 1 CHECK (version > 0),
    created_at    INTEGER NOT NULL
) STRICT;

CREATE UNIQUE INDEX identity_by_address ON identity (account_id, address COLLATE NOCASE);
CREATE UNIQUE INDEX identity_of_account ON identity (account_id) WHERE is_account = 1;

INSERT INTO identity (account_id, address, display_name, is_account, sort_order, created_at)
SELECT id, address, display_name, 1, 0, created_at FROM account;

-- 本機草稿與被取代的伺服器副本以 Message-ID 對應
CREATE INDEX message_by_header_id ON message (account_id, header_message_id) WHERE header_message_id IS NOT NULL;

-- 操作日誌的設定旗標加入已回覆與已轉寄（寄出回覆或轉寄之後標在來源郵件上）。
-- 只放寬檢查條件、不改變資料的格式，所以直接改寫資料表的定義，不重建資料表：
-- 重建在外鍵開啟時會讓刪除舊表串聯刪除所有目標。RESET 關閉可寫入並讓這條連線重新讀取 schema，
-- 同一個移轉交易中之後的敘述就看到新的定義；移轉時沒有其他連線。
PRAGMA writable_schema = ON;
UPDATE sqlite_schema
SET sql = replace(sql, 'CHECK (flag IN (''seen'', ''flagged''))', 'CHECK (flag IN (''seen'', ''flagged'', ''answered'', ''forwarded''))')
WHERE type = 'table' AND name = 'operation';
PRAGMA writable_schema = RESET;
