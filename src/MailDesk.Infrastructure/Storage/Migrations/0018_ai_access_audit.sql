-- 信箱工具的稽核：「詢問信箱」助手與 MCP 用戶端的每一次工具呼叫各一列，只存在這台電腦。
-- 不含郵件內容：參數只記錄識別碼、數量與查詢文字的前段。保留 30 天或最近 10,000 筆，寫入時在同一個交易中清理。
-- 時間一律是 UTC 的 Unix 毫秒；字串常值只用單引號。

CREATE TABLE ai_access_audit (
    -- 不重複使用：清除之後新的紀錄仍然比舊的大，讀取的分頁游標因此不會指到別的紀錄
    id          INTEGER PRIMARY KEY AUTOINCREMENT,
    at          INTEGER NOT NULL,
    client      TEXT    NOT NULL CHECK (client IN ('assistant', 'mcp')),
    -- 對話或 MCP 工作階段的識別，由呼叫端提供，只當文字顯示
    session_id  TEXT    NOT NULL CHECK (length(session_id) <= 200),
    -- 工具名稱；呼叫了不存在的工具時是呼叫端給的名稱的前段
    tool        TEXT    NOT NULL CHECK (length(tool) <= 64),
    -- 工具需要的授權等級
    level       TEXT    NOT NULL CHECK (level IN ('read_only', 'organize', 'draft', 'send')),
    outcome     TEXT    NOT NULL CHECK (outcome IN ('allowed', 'denied', 'invalid_arguments', 'error', 'proposal_created')),
    item_count  INTEGER NOT NULL CHECK (item_count >= 0),
    -- 參數的摘要：識別碼與數量，查詢文字最多 200 個字元
    arguments   TEXT    NOT NULL CHECK (length(arguments) <= 2000)
) STRICT;

-- 依時間清理過期的紀錄，並依時間篩選
CREATE INDEX ai_access_audit_by_time ON ai_access_audit (at);

-- 設定中依用戶端檢視與清除
CREATE INDEX ai_access_audit_by_client ON ai_access_audit (client, id);
