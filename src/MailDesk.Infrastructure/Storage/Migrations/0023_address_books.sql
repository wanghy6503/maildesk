-- 通訊錄：每位聯絡人屬於一本通訊錄。「這台電腦」恰好一本（識別碼 1，不能刪除，不同步），其他的是帳號同步的通訊錄
-- （CardDAV 的每個通訊錄集合、Google 的「我的聯絡人」、Microsoft 的每個聯絡人資料夾）。
-- 同步的聯絡人與群組保存伺服器最後一次確認的原文與 ETag；顯示的欄位是原文的欄位加上還沒送出的變更的投影，
-- 所以寫回只改動使用者變更的欄位，伺服器與其他用戶端寫入、MailDesk 不認得的內容原樣保留。
-- 帳號被移除或關閉通訊錄同步時，它的通訊錄、聯絡人、群組與待送出的變更由外鍵在同一個敘述中串聯刪除。
-- 時間一律是 UTC 的 Unix 毫秒；布林值是 0 或 1；字串常值只用單引號。

-- 帳號設定中通訊錄的區段（JSON 物件）：是否開啟同步、探索到的服務網址、使用者輸入的網址、使用者確認過的主機、
-- 已授予的 OAuth 範圍。從未開啟過時是 NULL。和連線設定分開保存：連線設定的寫入以整份新的設定取代舊的，
-- 放在同一份 JSON 中會在重新授權或重新連線時被一併清除
ALTER TABLE account ADD COLUMN contacts_settings TEXT
    CHECK (contacts_settings IS NULL OR (json_valid(contacts_settings) AND json_type(contacts_settings) = 'object'));

CREATE TABLE address_book (
    id              INTEGER PRIMARY KEY AUTOINCREMENT,
    -- 「這台電腦」沒有帳號
    account_id      INTEGER REFERENCES account (id) ON DELETE CASCADE,
    source          TEXT    NOT NULL CHECK (source IN ('local', 'carddav', 'google', 'microsoft')),
    -- 伺服器上的識別：CardDAV 是集合的網址，其他供應者是它們的識別碼。只存在資料庫，不組成任何本機路徑
    remote_id       TEXT    CHECK (remote_id IS NULL OR length(remote_id) > 0),
    -- 伺服器提供的名稱（沒有時是網址的最後一段）；「這台電腦」是空字串，名稱依介面語言顯示
    name            TEXT    NOT NULL,
    description     TEXT    NOT NULL DEFAULT '',
    read_only       INTEGER NOT NULL DEFAULT 0 CHECK (read_only IN (0, 1)),
    -- 能力描述：可否寫入、群組的形式、欄位的數量上限、新卡片的版本、是否支援增量同步；由供應者在同步時決定
    capabilities    TEXT    NOT NULL DEFAULT '{}' CHECK (json_valid(capabilities) AND json_type(capabilities) = 'object'),
    -- 這一輪的變更全部寫入之後才一起保存；沒有值時是 NULL
    sync_token      TEXT,
    ctag            TEXT,
    last_synced_at  INTEGER,
    created_at      INTEGER NOT NULL,
    CHECK ((source = 'local') = (account_id IS NULL)),
    CHECK ((source = 'local') = (remote_id IS NULL))
) STRICT;

-- 「這台電腦」只有一本（就是下面建立的識別碼 1）；同一個帳號的同一個伺服器識別只有一本
CREATE UNIQUE INDEX address_book_single_local ON address_book (source) WHERE source = 'local';
CREATE UNIQUE INDEX address_book_by_remote ON address_book (account_id, remote_id) WHERE remote_id IS NOT NULL;

CREATE TRIGGER address_book_local_not_deleted BEFORE DELETE ON address_book
WHEN OLD.source = 'local'
BEGIN
    SELECT RAISE(ABORT, 'The address book on this computer cannot be deleted');
END;

CREATE TRIGGER address_book_identity_fixed BEFORE UPDATE OF id, source, account_id ON address_book
WHEN NEW.id IS NOT OLD.id OR NEW.source IS NOT OLD.source OR NEW.account_id IS NOT OLD.account_id
BEGIN
    SELECT RAISE(ABORT, 'An address book keeps its identity, source and account');
END;

-- 建立時間取既有手動聯絡人中最早的（沒有時是 0），不取移轉當下的時間：同樣的資料移轉後的資料庫內容相同
INSERT INTO address_book (id, account_id, source, remote_id, name, created_at)
VALUES (1, NULL, 'local', NULL, '', coalesce((SELECT min(created_at) FROM contact), 0));

-- 聯絡人改以完整的欄位（JSON）保存，並加入通訊錄與伺服器的原文。原本的位址至少一個的檢查條件只適用於「這台電腦」
-- （同步的通訊錄可以有只有電話的聯絡人），由寫入的程式檢查，所以重建資料表。識別碼沿用，既有的參照不受影響
CREATE TABLE contact_rebuilt (
    id               INTEGER PRIMARY KEY AUTOINCREMENT,
    address_book_id  INTEGER NOT NULL REFERENCES address_book (id) ON DELETE CASCADE,
    -- 伺服器上的識別（CardDAV 是資源的網址）；還沒有送到伺服器的新聯絡人與「這台電腦」的聯絡人是 NULL
    remote_id        TEXT    CHECK (remote_id IS NULL OR length(remote_id) > 0),
    etag             TEXT,
    -- 伺服器最後一次確認的原文與它的格式；「這台電腦」與還沒有送出的新聯絡人沒有原文。
    -- 原文太大而沒有讀取時也沒有原文（這時是無法解讀）
    raw              TEXT,
    raw_format       TEXT    CHECK (raw_format IN ('vcard21', 'vcard30', 'vcard40', 'google', 'microsoft')),
    -- 原文無法解讀（或太大）：只保留寬鬆讀取的名稱、唯讀顯示，伺服器的新版本到達時重新解析
    parse_state      TEXT    NOT NULL DEFAULT 'parsed' CHECK (parse_state IN ('parsed', 'unreadable')),
    -- 群組以它指稱成員：vCard 的 UID（去掉 urn:uuid: 前綴），以識別碼指稱成員的供應者是它的識別碼
    uid              TEXT,
    -- 顯示的欄位：原文的欄位加上待送出變更的投影；「這台電腦」的聯絡人就是它的欄位
    fields           TEXT    NOT NULL CHECK (json_valid(fields) AND json_type(fields) = 'object'),
    -- 清單與自動完成用：顯示名稱（可以是空的）與轉為小寫的電子郵件位址（依欄位的順序）
    display_name     TEXT    NOT NULL,
    emails           TEXT    NOT NULL CHECK (json_valid(emails) AND json_type(emails) = 'array'),
    -- 刪除還沒送到伺服器：清單與自動完成不顯示，但保留網址與 ETag 讓刪除可以送出，同步也不會把它當成伺服器上的新聯絡人
    pending_delete   INTEGER NOT NULL DEFAULT 0 CHECK (pending_delete IN (0, 1)),
    created_at       INTEGER NOT NULL,
    modified_at      INTEGER NOT NULL,
    CHECK (raw IS NULL OR raw_format IS NOT NULL)
) STRICT;

-- 原本的手動聯絡人移到「這台電腦」：六個欄位轉成新的欄位形式（位址與電話的種類是其他），順序不變
INSERT INTO contact_rebuilt (id, address_book_id, fields, display_name, emails, created_at, modified_at)
SELECT c.id,
       1,
       json_object(
           'displayName', c.display_name,
           'emails', (SELECT json_group_array(json_object('address', e.value, 'kind', 'other'))
                      FROM (SELECT value FROM json_each(c.emails) ORDER BY key) e),
           'phones', (SELECT json_group_array(json_object('number', p.value, 'kind', 'other'))
                      FROM (SELECT value FROM json_each(c.phones) ORDER BY key) p),
           'organization', c.company,
           'jobTitle', c.job_title,
           'note', c.note),
       c.display_name,
       (SELECT json_group_array(lower(trim(e.value))) FROM (SELECT value FROM json_each(c.emails) ORDER BY key) e),
       c.created_at,
       c.modified_at
FROM contact c;

-- 已刪除的聯絡人的識別碼不重新使用：沿用原本的遞增序號
INSERT INTO sqlite_sequence (name, seq)
SELECT 'contact_rebuilt', 0
WHERE NOT EXISTS (SELECT 1 FROM sqlite_sequence WHERE name = 'contact_rebuilt');
UPDATE sqlite_sequence
SET seq = max(seq, coalesce((SELECT seq FROM sqlite_sequence WHERE name = 'contact'), 0))
WHERE name = 'contact_rebuilt';

DROP TABLE contact;
ALTER TABLE contact_rebuilt RENAME TO contact;

CREATE INDEX contact_by_book ON contact (address_book_id);
CREATE UNIQUE INDEX contact_by_remote ON contact (address_book_id, remote_id) WHERE remote_id IS NOT NULL;
-- 伺服器上可能有 UID 相同的卡片，所以不是唯一的
CREATE INDEX contact_by_uid ON contact (address_book_id, uid) WHERE uid IS NOT NULL;

-- 群組：「這台電腦」的群組只存在本機；同步的群組保存原文（CardDAV 的群組卡片、供應者的群組）。
-- 名稱在同一本通訊錄中不重複（不分大小寫）由寫入的程式檢查：伺服器上其他用戶端建立的群組可能重複
CREATE TABLE contact_group (
    id               INTEGER PRIMARY KEY AUTOINCREMENT,
    address_book_id  INTEGER NOT NULL REFERENCES address_book (id) ON DELETE CASCADE,
    remote_id        TEXT    CHECK (remote_id IS NULL OR length(remote_id) > 0),
    etag             TEXT,
    raw              TEXT,
    raw_format       TEXT    CHECK (raw_format IN ('vcard21', 'vcard30', 'vcard40', 'google', 'microsoft')),
    uid              TEXT,
    -- 顯示的名稱：原文的名稱加上待送出的改名
    name             TEXT    NOT NULL,
    pending_delete   INTEGER NOT NULL DEFAULT 0 CHECK (pending_delete IN (0, 1)),
    created_at       INTEGER NOT NULL,
    modified_at      INTEGER NOT NULL,
    CHECK (raw IS NULL OR raw_format IS NOT NULL)
) STRICT;

CREATE INDEX contact_group_by_book ON contact_group (address_book_id);
CREATE UNIQUE INDEX contact_group_by_remote ON contact_group (address_book_id, remote_id) WHERE remote_id IS NOT NULL;

-- 顯示的成員關係（同步的群組是原文的成員加上待送出變更的投影）；成員與群組屬於同一本通訊錄
CREATE TABLE contact_group_member (
    group_id    INTEGER NOT NULL REFERENCES contact_group (id) ON DELETE CASCADE,
    contact_id  INTEGER NOT NULL REFERENCES contact (id) ON DELETE CASCADE,
    PRIMARY KEY (group_id, contact_id)
) STRICT, WITHOUT ROWID;

CREATE INDEX contact_group_member_by_contact ON contact_group_member (contact_id);

CREATE TRIGGER contact_group_member_same_book BEFORE INSERT ON contact_group_member
WHEN (SELECT address_book_id FROM contact_group WHERE id = NEW.group_id)
     IS NOT (SELECT address_book_id FROM contact WHERE id = NEW.contact_id)
BEGIN
    SELECT RAISE(ABORT, 'A group member belongs to the address book of the group');
END;

-- 待送出的變更（同步的通訊錄）：使用者的每個動作在同一個交易中更新顯示並記下一筆意圖，同步依建立的順序送出。
-- 送出中的變更不再合併；需要處理的變更不自動送出。放棄的變更（對象在伺服器已刪除、或伺服器拒絕）只留作需要處理的說明，
-- 不再指向聯絡人或群組
CREATE TABLE contact_change (
    id                INTEGER PRIMARY KEY AUTOINCREMENT,
    address_book_id   INTEGER NOT NULL REFERENCES address_book (id) ON DELETE CASCADE,
    contact_id        INTEGER REFERENCES contact (id) ON DELETE CASCADE,
    group_id          INTEGER REFERENCES contact_group (id) ON DELETE CASCADE,
    kind              TEXT    NOT NULL
                      CHECK (kind IN ('create', 'update', 'delete', 'group_create', 'group_rename', 'group_delete', 'group_members')),
    -- 意圖的內容：新增的欄位、修改的欄位與新值、群組的名稱與成員的增減
    payload           TEXT    NOT NULL CHECK (json_valid(payload) AND json_type(payload) = 'object'),
    -- 建立這筆變更時對象的 ETag（新的對象沒有）
    base_etag         TEXT,
    -- 對象建立變更時的名稱，供需要處理的說明使用
    title             TEXT    NOT NULL,
    state             TEXT    NOT NULL DEFAULT 'pending' CHECK (state IN ('pending', 'sending', 'attention')),
    -- 需要處理的原因：conflict 連續版本衝突（還是有效的意圖，可以再試）；not_found 與 rejected 已放棄
    attention_reason  TEXT    CHECK (attention_reason IN ('conflict', 'not_found', 'rejected')),
    -- 連續版本衝突的輪數
    attempts          INTEGER NOT NULL DEFAULT 0 CHECK (attempts >= 0),
    -- 最近一次失敗的分類（狀態碼與伺服器說明的條件，不含任何內容）
    last_error        TEXT,
    created_at        INTEGER NOT NULL,
    CHECK ((state = 'attention') = (attention_reason IS NOT NULL)),
    CHECK (contact_id IS NULL OR group_id IS NULL),
    CHECK ((contact_id IS NULL AND group_id IS NULL) = (attention_reason IS NOT NULL AND attention_reason <> 'conflict')),
    CHECK (contact_id IS NULL OR kind IN ('create', 'update', 'delete')),
    CHECK (group_id IS NULL OR kind LIKE 'group\_%' ESCAPE '\')
) STRICT;

CREATE INDEX contact_change_by_book ON contact_change (address_book_id, id);
CREATE INDEX contact_change_by_contact ON contact_change (contact_id) WHERE contact_id IS NOT NULL;
CREATE INDEX contact_change_by_group ON contact_change (group_id) WHERE group_id IS NOT NULL;
