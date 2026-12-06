-- 已儲存的搜尋與最近的搜尋：只存在這台電腦，不同步到伺服器。
-- 查詢文字是語法樹轉回的正規文字；範圍是檢視描述（種類、帳號、資料夾或標籤、篩選、是否包含垃圾桶與垃圾郵件）的 JSON，
-- 不含搜尋文字。範圍中的帳號或資料夾被移除時紀錄不連帶刪除：開啟已儲存的搜尋時由介面說明，讓使用者刪除或改為所有郵件；
-- 最近的搜尋在範圍不存在時改在目前的位置執行。
-- 時間一律是 UTC 的 Unix 毫秒；字串常值只用單引號。

CREATE TABLE saved_search (
    id          INTEGER PRIMARY KEY AUTOINCREMENT,
    name        TEXT    NOT NULL CHECK (length(trim(name)) > 0),
    query_text  TEXT    NOT NULL CHECK (length(trim(query_text)) > 0),
    scope       TEXT    NOT NULL CHECK (json_valid(scope)),
    -- 資料夾窗格中的順序，由小到大；移動時由寫入的程式重新編號為連續的整數
    sort_order  INTEGER NOT NULL,
    created_at  INTEGER NOT NULL
) STRICT;

CREATE INDEX saved_search_by_order ON saved_search (sort_order, id);

-- 同一個查詢文字與範圍只有一筆，再次執行時更新時間；最多保留 10 筆，由寫入的程式在同一個交易中刪除最久沒有使用的
CREATE TABLE recent_search (
    id            INTEGER PRIMARY KEY AUTOINCREMENT,
    query_text    TEXT    NOT NULL CHECK (length(trim(query_text)) > 0),
    scope         TEXT    NOT NULL CHECK (json_valid(scope)),
    last_used_at  INTEGER NOT NULL,
    UNIQUE (query_text, scope)
) STRICT;

CREATE INDEX recent_search_by_use ON recent_search (last_used_at);
