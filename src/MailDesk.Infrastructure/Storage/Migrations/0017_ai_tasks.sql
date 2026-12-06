-- AI 的任務、用量與結果快取：只存在這台電腦。表中只有識別碼、狀態、代碼與數字；結果快取之外不保存任何提示詞、
-- 郵件內容或模型的回應，也不保存金鑰。時間一律是 UTC 的 Unix 毫秒；布林值是 0 或 1；字串常值只用單引號。
-- 動作以程式的代碼保存（例如 summarize、ask_mailbox），不以檢查條件列舉，之後新增動作不需要重建資料表。

-- 結果快取：只寫入完成的結果。鍵是動作、提示詞版本、輸出選項、供應者、模型設定檔與版本、來源郵件（依序的識別碼與內容雜湊）
-- 與選取文字雜湊的 SHA-256，任一個改變就不命中。結果是郵件的衍生資料：每一列至少有一封來源郵件，
-- 任何一封來源郵件被清除（或帳號被移除）時，由下方的外鍵與觸發程序在同一個交易中刪除整個結果。
CREATE TABLE ai_result (
    id                     INTEGER PRIMARY KEY AUTOINCREMENT,
    cache_key              TEXT    NOT NULL UNIQUE CHECK (length(cache_key) = 64),
    action                 TEXT    NOT NULL CHECK (length(action) > 0),
    account_id             INTEGER REFERENCES account (id) ON DELETE CASCADE,
    -- 通過驗證的最後輸出
    text                   TEXT    NOT NULL,
    provider_id            TEXT    NOT NULL,
    model_profile_id       TEXT    NOT NULL,
    model_profile_version  INTEGER NOT NULL CHECK (model_profile_version >= 1),
    -- 當時模型設定檔的顯示名稱與實際回答的模型，介面以它們標示「先前的結果」
    model_display_name     TEXT    NOT NULL,
    response_model         TEXT,
    -- 產生結果的用量與費用（奈美元）；未知時為 NULL，不是 0
    input_tokens           INTEGER CHECK (input_tokens >= 0),
    output_tokens          INTEGER CHECK (output_tokens >= 0),
    cost_nanousd           INTEGER CHECK (cost_nanousd >= 0),
    created_at             INTEGER NOT NULL
) STRICT;

CREATE INDEX ai_result_by_account ON ai_result (account_id);

-- 結果的來源郵件。郵件被刪除時串聯刪除這一列，觸發程序再刪除整個結果（它的其他來源列也隨之串聯刪除）
CREATE TABLE ai_result_source (
    result_id   INTEGER NOT NULL REFERENCES ai_result (id) ON DELETE CASCADE,
    message_id  INTEGER NOT NULL REFERENCES message (id) ON DELETE CASCADE,
    PRIMARY KEY (result_id, message_id)
) STRICT, WITHOUT ROWID;

CREATE INDEX ai_result_source_by_message ON ai_result_source (message_id);

-- 包含被刪除郵件內容的結果不得留下：任何一封來源郵件消失就刪除結果，而不是等到最後一封消失
CREATE TRIGGER ai_result_source_deletes_result AFTER DELETE ON ai_result_source
BEGIN
    DELETE FROM ai_result WHERE id = OLD.result_id;
END;

-- 任務：每一次 AI 執行一筆。凍結的內容（動作、來源的識別碼與雜湊、供應者與端點的來源、模型設定檔與版本、提示詞版本、
-- 輸出選項、段落的識別）以 JSON 保存，不含任何文字。結束的任務保留 30 天，最多保留最近的 1,000 筆。
CREATE TABLE ai_task (
    id           INTEGER PRIMARY KEY AUTOINCREMENT,
    action       TEXT    NOT NULL CHECK (length(action) > 0),
    priority     TEXT    NOT NULL CHECK (priority IN ('interactive', 'background')),
    -- queued：排隊（含詢問同意與檢查預算）；running：已送出請求；其餘是結束的狀態
    state        TEXT    NOT NULL CHECK (state IN ('queued', 'running', 'completed', 'incomplete', 'failed', 'cancelled')),
    -- 失敗的原因、未完整的缺口與取消的原因（JSON，只有代碼與識別）
    reasons      TEXT    NOT NULL DEFAULT '{}',
    frozen       TEXT    NOT NULL,
    -- 帳號被移除時它的任務紀錄一併刪除；用量另外保留（ai_usage.task_id 設為 NULL），預算不會因此變少
    account_id   INTEGER REFERENCES account (id) ON DELETE CASCADE,
    -- 寫入或命中的快取結果；結果被刪除時清除
    result_id    INTEGER REFERENCES ai_result (id) ON DELETE SET NULL,
    from_cache   INTEGER NOT NULL DEFAULT 0 CHECK (from_cache IN (0, 1)),
    created_at   INTEGER NOT NULL,
    started_at   INTEGER,
    finished_at  INTEGER,
    CHECK ((state IN ('queued', 'running')) = (finished_at IS NULL)),
    CHECK (state <> 'queued' OR started_at IS NULL),
    CHECK (state <> 'running' OR started_at IS NOT NULL),
    CHECK (from_cache = 0 OR state = 'completed')
) STRICT;

-- 啟動時把上次結束時還在排隊或執行中的任務標為已取消
CREATE INDEX ai_task_unfinished ON ai_task (state) WHERE state IN ('queued', 'running');
CREATE INDEX ai_task_by_created ON ai_task (created_at);
CREATE INDEX ai_task_by_account ON ai_task (account_id);
CREATE INDEX ai_task_by_result ON ai_task (result_id) WHERE result_id IS NOT NULL;

-- 用量：每一次模型呼叫（含重試的每一次）一筆。欄位不明時是 NULL，不是 0。
-- 預算以計入的 token 與費用計算：用量有回報時是實際值，沒有回報時是保守的估計（輸入以送出的內容估計，輸出以收到的內容估計）；
-- 單價未知的模型沒有計入的費用（只計 token）。
CREATE TABLE ai_usage (
    id                        INTEGER PRIMARY KEY AUTOINCREMENT,
    occurred_at               INTEGER NOT NULL,
    provider_id               TEXT    NOT NULL,
    model_profile_id          TEXT    NOT NULL,
    model_profile_version     INTEGER NOT NULL CHECK (model_profile_version >= 1),
    -- 動作的代碼；連線測試是 connection_test
    action                    TEXT    NOT NULL CHECK (length(action) > 0),
    task_id                   INTEGER REFERENCES ai_task (id) ON DELETE SET NULL,
    input_tokens              INTEGER CHECK (input_tokens >= 0),
    output_tokens             INTEGER CHECK (output_tokens >= 0),
    cache_read_input_tokens   INTEGER CHECK (cache_read_input_tokens >= 0),
    cache_write_input_tokens  INTEGER CHECK (cache_write_input_tokens >= 0),
    -- 回報的費用（奈美元）；單價或用量未知時為 NULL
    cost_nanousd              INTEGER CHECK (cost_nanousd >= 0),
    charged_tokens            INTEGER NOT NULL CHECK (charged_tokens >= 0),
    charged_cost_nanousd      INTEGER CHECK (charged_cost_nanousd >= 0),
    -- 收到的結束原因；沒有收到結束訊號（錯誤、逾時、取消、中斷）時為 NULL
    finish_reason             TEXT    CHECK (finish_reason IN ('end_turn', 'tool_use', 'max_tokens', 'refusal', 'content_filter', 'other')),
    CHECK ((cost_nanousd IS NULL) OR (input_tokens IS NOT NULL AND output_tokens IS NOT NULL))
) STRICT;

CREATE INDEX ai_usage_by_time ON ai_usage (occurred_at);
CREATE INDEX ai_usage_by_task ON ai_usage (task_id) WHERE task_id IS NOT NULL;
