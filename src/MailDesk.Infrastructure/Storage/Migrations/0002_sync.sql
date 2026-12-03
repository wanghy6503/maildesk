-- 帳號連線與同步：同步檢查點、帳號是否啟用、OAuth 用戶端登錄、收件者歷史與退訂標頭。
-- 時間一律是 UTC 的 Unix 毫秒；布林值是 0 或 1；字串常值只用單引號。

-- 停用的帳號不同步，它的郵件仍然顯示
ALTER TABLE account ADD COLUMN enabled INTEGER NOT NULL DEFAULT 1 CHECK (enabled IN (0, 1));

-- 退訂標頭展開折行後的原始值，由退訂功能解讀；郵件沒有這些標頭時為 NULL
ALTER TABLE message ADD COLUMN list_unsubscribe TEXT;
ALTER TABLE message ADD COLUMN list_unsubscribe_post TEXT;

-- 同步檢查點：每個被同步的資料夾一列，與它涵蓋的副本在同一個交易中寫入。
-- [synced_min_uid, uid_next) 中伺服器上存在的郵件都已寫入副本；這個範圍除了世代重設以外只會擴大。
CREATE TABLE folder_sync (
    folder_id        INTEGER PRIMARY KEY REFERENCES folder (id) ON DELETE CASCADE,
    -- 檢查點所屬的 UIDVALIDITY；資料夾的每個副本都屬於這個世代
    uid_validity     INTEGER NOT NULL CHECK (uid_validity > 0),
    uid_next         INTEGER NOT NULL CHECK (uid_next >= 1),
    synced_min_uid   INTEGER NOT NULL CHECK (synced_min_uid BETWEEN 1 AND uid_next),
    -- 已處理到的 mod-sequence；NULL 表示沒有基準（伺服器沒有 CONDSTORE，或開啟時回報 0）
    highest_mod_seq  INTEGER CHECK (highest_mod_seq > 0),
    -- 最近一次完成核對掃描的時間；NULL 表示尚未核對
    verified_at      INTEGER
) STRICT;

-- 使用者匯入的 OAuth 用戶端，每個供應者最多一個。密鑰是機密，這裡只存它的參照。
-- 帳號在連線設定中保存自己的一份，所以重新匯入不影響既有的帳號。
CREATE TABLE oauth_client (
    provider       TEXT    PRIMARY KEY CHECK (provider IN ('google', 'microsoft')),
    client_id      TEXT    NOT NULL CHECK (length(client_id) > 0),
    -- 32 個小寫十六進位字元的機密參照；Microsoft 是公開用戶端，沒有密鑰
    client_secret  TEXT    CHECK (client_secret IS NULL OR (length(client_secret) = 32 AND client_secret NOT GLOB '*[^0-9a-f]*')),
    -- Microsoft 的租用戶；NULL 表示 common
    tenant         TEXT,
    imported_at    INTEGER NOT NULL,
    CHECK ((provider = 'google') = (client_secret IS NOT NULL)),
    CHECK (provider = 'microsoft' OR tenant IS NULL)
) STRICT, WITHOUT ROWID;

-- 收件者歷史：每個帳號各自記錄與它往來過的位址，供收件者自動完成與本機聯絡人排名。不跨帳號共用。
CREATE TABLE recipient (
    account_id      INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    -- 轉為小寫的位址
    address         TEXT    NOT NULL CHECK (length(address) > 0 AND address = lower(address)),
    -- 最近一次看到的顯示名稱
    display_name    TEXT,
    sent_count      INTEGER NOT NULL DEFAULT 0 CHECK (sent_count >= 0),
    received_count  INTEGER NOT NULL DEFAULT 0 CHECK (received_count >= 0),
    -- 最近一封往來郵件的收信時間
    last_seen_at    INTEGER NOT NULL,
    PRIMARY KEY (account_id, address)
) STRICT, WITHOUT ROWID;
