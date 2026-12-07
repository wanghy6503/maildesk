-- 還原後的暫停：由備份還原的設定檔從第一次開啟起不產生任何遠端副作用（同步、規則、郵件操作的回寫、草稿上傳、寄件副本、
-- 寄送、背景 AI、MCP 伺服器），直到使用者在還原核對中恢復。暫停保存在郵件資料庫，所以重新啟動後仍然暫停。
-- 時間一律是 UTC 的 Unix 毫秒；字串常值只用單引號。

-- 設定檔層級的一列；不是由還原建立的設定檔沒有任何列。解除的時間是 NULL 時仍在暫停
CREATE TABLE restore_hold (
    id                 INTEGER PRIMARY KEY CHECK (id = 1),
    -- 還原的來源：備份建立的時間、範圍（user_data 設定與無法重新下載的資料、full_snapshot 完整快照）與建立備份的版本
    backup_created_at  INTEGER NOT NULL,
    backup_scope       TEXT    NOT NULL CHECK (backup_scope IN ('user_data', 'full_snapshot')),
    app_version        TEXT    NOT NULL,
    restored_at        INTEGER NOT NULL,
    -- 使用者恢復的時間；之後規則的新到達只算伺服器在這個時間之後才收到的郵件
    released_at        INTEGER
) STRICT;

-- 解除之後不能再回到暫停，解除的時間也不再改變。還原另一份備份時寫入的是另一個資料庫：先刪除備份中帶來的列再寫入新的
CREATE TRIGGER restore_hold_stays_released BEFORE UPDATE OF released_at ON restore_hold
WHEN OLD.released_at IS NOT NULL
BEGIN
    SELECT RAISE(ABORT, 'A released restore hold cannot be held again');
END;
