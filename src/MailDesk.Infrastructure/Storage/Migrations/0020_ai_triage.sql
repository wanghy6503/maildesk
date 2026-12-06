-- 智慧整理（選用的背景功能）：逐帳號啟用之後新到達的郵件，以及每個帳號每天的用量。只存在這台電腦。
-- 時間一律是 UTC 的 Unix 毫秒；字串常值只用單引號。

-- 已排入的郵件：同步的新郵件步驟在收件匣寫入的新到達郵件（資料夾的回補已完成、不是草稿、寄件者不是帳號本身），
-- 而且帳號啟用了智慧整理，在寫入的同一個交易中記為 pending；處理在同步的交易之外，以背景優先級進行。
-- 結果是郵件的衍生資料：郵件被清除或帳號被移除時一併刪除。
CREATE TABLE ai_triage (
    message_id    INTEGER PRIMARY KEY REFERENCES message (id) ON DELETE CASCADE,
    account_id    INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    -- pending：等待處理（可能在等內文）；done：有結果；skipped：沒有處理（帳號停用、預算用完、需要同意、沒有內文等）；
    -- failed：模型的任務失敗。每封郵件只處理一次，之後不再重試
    state         TEXT    NOT NULL CHECK (state IN ('pending', 'done', 'skipped', 'failed')),
    arrived_at    INTEGER NOT NULL,
    processed_at  INTEGER,
    -- markup：結構化標記（沒有呼叫模型）；model：模型的結果
    origin        TEXT    CHECK (origin IN ('markup', 'model')),
    -- 模型的結果在閘道的結果快取中的列。快取被清除（或結果因為來源郵件被清除而刪除）時，
    -- 下方的觸發程序把這一列的結果一併清除，所以清單與卡片不會留下快取之外的模型輸出
    result_id     INTEGER,
    -- 經過確定性後處理的一句話重點（最多 60 個字元）；結構化標記沒有重點
    gist          TEXT    CHECK (gist IS NULL OR length(gist) <= 60),
    needs_action  TEXT    CHECK (needs_action IN ('yes', 'no', 'unclear')),
    -- 結構化卡片（JSON）：包裹、收據或訂位的欄位
    card          TEXT    CHECK (card IS NULL OR json_valid(card)),
    -- skipped 與 failed 的原因代碼
    reason        TEXT,
    CHECK ((state = 'pending') = (processed_at IS NULL)),
    CHECK (state = 'done' OR (origin IS NULL AND gist IS NULL AND needs_action IS NULL AND card IS NULL)),
    CHECK (state IN ('skipped', 'failed') OR reason IS NULL),
    CHECK (origin = 'model' OR result_id IS NULL)
) STRICT;

-- 背景的處理依到達的順序取出等待處理的郵件
CREATE INDEX ai_triage_pending ON ai_triage (arrived_at, message_id) WHERE state = 'pending';
CREATE INDEX ai_triage_by_account ON ai_triage (account_id, processed_at);
CREATE INDEX ai_triage_by_result ON ai_triage (result_id) WHERE result_id IS NOT NULL;

-- 清除 AI 快取或來源郵件被清除而刪除結果時，清除由它產生的重點與卡片（列本身留下，郵件不會因此被再次處理）
CREATE TRIGGER ai_result_clears_triage AFTER DELETE ON ai_result
BEGIN
    UPDATE ai_triage SET result_id = NULL, gist = NULL, needs_action = NULL, card = NULL, origin = NULL, state = 'skipped', reason = 'cleared'
    WHERE result_id = OLD.id;
END;

-- 每個帳號每天（這台電腦的當地日曆）的用量：送給模型處理的郵件數與計入的費用。
-- 達到每日的封數或費用上限、或 AI 的整體預算不足時記下停止的原因，當天之後到達的郵件不再處理；隔天是新的一列
CREATE TABLE ai_triage_day (
    account_id     INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    -- 當地日期，yyyy-MM-dd
    day            TEXT    NOT NULL CHECK (length(day) = 10),
    messages       INTEGER NOT NULL DEFAULT 0 CHECK (messages >= 0),
    -- 已知的費用（奈美元）；費用未知的郵件另外計數，不當成零
    cost_nanousd   INTEGER NOT NULL DEFAULT 0 CHECK (cost_nanousd >= 0),
    unknown_cost   INTEGER NOT NULL DEFAULT 0 CHECK (unknown_cost >= 0),
    -- messages：達到封數上限；cost：達到費用上限；budget：AI 的整體預算不足
    stopped        TEXT    CHECK (stopped IN ('messages', 'cost', 'budget')),
    stopped_at     INTEGER,
    CHECK ((stopped IS NULL) = (stopped_at IS NULL)),
    PRIMARY KEY (account_id, day)
) STRICT, WITHOUT ROWID;
