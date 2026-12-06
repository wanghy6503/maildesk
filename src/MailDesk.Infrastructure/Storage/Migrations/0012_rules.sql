-- 來信規則與每封郵件的評估紀錄：只存在這台電腦，不同步到伺服器。
-- 規則的動作經操作日誌寫入（批次的來源是規則），評估紀錄與動作在同一個交易中寫入，
-- 所以一封郵件在一個規則版本下的動作最多執行一次。
-- 時間一律是 UTC 的 Unix 毫秒；布林值是 0 或 1；字串常值只用單引號。

-- 帳號的規則版本：任何規則的新增、修改、刪除、排序與自動停用都加一
ALTER TABLE account ADD COLUMN rules_version INTEGER NOT NULL DEFAULT 0 CHECK (rules_version >= 0);

-- 規則：每個帳號一份有序的清單
CREATE TABLE mail_rule (
    id               INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id       INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    -- 帳號內的順序，由小到大；新增、刪除與排序時由寫入的程式重新編號為從 0 開始的連續整數
    sort_order       INTEGER NOT NULL CHECK (sort_order >= 0),
    name             TEXT    NOT NULL CHECK (length(trim(name)) > 0),
    enabled          INTEGER NOT NULL CHECK (enabled IN (0, 1)),
    match_mode       TEXT    NOT NULL CHECK (match_mode IN ('all', 'any')),
    -- [{"field", "comparison", "value"}]，至少一個；名稱是列舉的小駝峰名稱
    conditions       TEXT    NOT NULL CHECK (json_valid(conditions) AND json_array_length(conditions) > 0),
    -- [{"kind", "folder"}]，至少一個，依執行的順序。目的地以集合識別碼記錄而不以外鍵參照：
    -- 集合被刪除時規則不跟著改變，執行時發現目的地不存在才停用規則並說明原因
    actions          TEXT    NOT NULL CHECK (json_valid(actions) AND json_array_length(actions) > 0),
    stop_processing  INTEGER NOT NULL CHECK (stop_processing IN (0, 1)),
    -- 執行時自動停用的原因；使用者改為啟用時清除
    disabled_reason  TEXT    CHECK (disabled_reason IN ('regexTimeout', 'regexInvalid', 'destinationMissing')),
    created_at       INTEGER NOT NULL,
    modified_at      INTEGER NOT NULL,
    CHECK (disabled_reason IS NULL OR enabled = 0)
) STRICT;

CREATE INDEX mail_rule_by_account ON mail_rule (account_id, sort_order, id);

-- 評估紀錄：同步的新郵件步驟在收件匣寫入的新到達郵件（資料夾的初次同步已完成、不是草稿、寄件者不是帳號本身）
-- 在寫入的同一個交易中記為待評估；評估在另一個交易中與規則的動作一起寫入。對資料夾重跑也寫入這裡。
CREATE TABLE rule_evaluation (
    message_id     INTEGER PRIMARY KEY REFERENCES message (id) ON DELETE CASCADE,
    account_id     INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    -- pending：等待評估（可能在等內文）；evaluated：已評估，同一封郵件不再因為到達而評估
    state          TEXT    NOT NULL CHECK (state IN ('pending', 'evaluated')),
    -- 記為待評估的時間；規則用到內文時，內文最多等到它之後 24 小時，之後以內文條件不符合評估
    arrived_at     INTEGER NOT NULL,
    -- 等待評估而且已經比對過一次：規則用到內文而內文還沒下載，等內文寫入或期限到了再評估
    awaiting_body  INTEGER NOT NULL DEFAULT 0 CHECK (awaiting_body IN (0, 1)),
    -- 評估時帳號的規則版本
    rules_version  INTEGER CHECK (rules_version >= 0),
    -- 符合而執行了動作的規則：[規則識別碼, ...]，依執行的順序
    matched_rules  TEXT    CHECK (matched_rules IS NULL OR json_valid(matched_rules)),
    evaluated_at   INTEGER,
    CHECK ((state = 'evaluated') = (evaluated_at IS NOT NULL)),
    CHECK ((state = 'evaluated') = (rules_version IS NOT NULL)),
    CHECK ((state = 'evaluated') = (matched_rules IS NOT NULL)),
    CHECK (state = 'pending' OR awaiting_body = 0)
) STRICT;

-- 規則的執行依帳號找出待評估的郵件，依到達的順序處理
CREATE INDEX rule_evaluation_by_pending ON rule_evaluation (account_id, arrived_at, message_id) WHERE state = 'pending';
CREATE INDEX rule_evaluation_by_account ON rule_evaluation (account_id);

-- 規則寫入的批次記下規則當時的名稱，活動明細以它說明（規則之後被改名或刪除也不受影響）。
-- 來源欄位的檢查條件無法在不重建資料表的情況下放寬，而重建這個被操作參照的資料表會串聯刪除操作，
-- 所以規則的批次以來源 automatic 加上規則的名稱表示
ALTER TABLE operation_batch ADD COLUMN rule_name TEXT
    CHECK (rule_name IS NULL OR (length(rule_name) > 0 AND source = 'automatic'));
