-- 本機聯絡人：手動建立的聯絡人與隱藏的往來擷取位址。只存在這台電腦，不同步到伺服器或其他裝置。
-- 往來擷取的項目就是各帳號的收件者歷史（recipient），這裡不重複保存；聯絡人清單以位址去重，
-- 同一個位址有手動聯絡人時以手動聯絡人為準。
-- 時間一律是 UTC 的 Unix 毫秒；字串常值只用單引號。

CREATE TABLE contact (
    id            INTEGER PRIMARY KEY AUTOINCREMENT,
    -- 顯示名稱；可以是空字串，這時清單以主要的位址顯示
    display_name  TEXT    NOT NULL,
    -- 電子郵件位址的 JSON 字串陣列，至少一個，第一個是主要的。寫入的程式保證同一個位址（不分大小寫）
    -- 只屬於一個手動聯絡人，匯入因此能以位址合併到既有的聯絡人而不建立重複
    emails        TEXT    NOT NULL CHECK (json_valid(emails) AND json_type(emails) = 'array' AND json_array_length(emails) > 0),
    -- 電話的 JSON 字串陣列，可以是空的
    phones        TEXT    NOT NULL CHECK (json_valid(phones) AND json_type(phones) = 'array'),
    company       TEXT    NOT NULL,
    job_title     TEXT    NOT NULL,
    note          TEXT    NOT NULL,
    created_at    INTEGER NOT NULL,
    modified_at   INTEGER NOT NULL
) STRICT;

-- 隱藏的往來擷取位址（轉為小寫）：不出現在聯絡人清單與收件者的自動完成。所有帳號共用；
-- 收件者歷史本身不變，取消隱藏之後立即恢復
CREATE TABLE contact_hidden (
    address    TEXT    PRIMARY KEY CHECK (length(address) > 0 AND address = lower(address)),
    hidden_at  INTEGER NOT NULL
) STRICT, WITHOUT ROWID;
