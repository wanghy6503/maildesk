-- AI 的提案：模型提出、等待使用者確認的動作，只存在這台電腦。工具與代理只能寫入待確認的提案；
-- 之後的狀態只由介面的確認路徑（採用、拒絕）、時間（24 小時後過期）與重新啟動（已結束的助手對話）改變。
-- 已決定的提案保留 7 天、最多 500 筆，寫入新的提案時在同一個交易中清理；草稿類的參數含有模型寫的內文，不無限保留。
-- 時間一律是 UTC 的 Unix 毫秒；字串常值只用單引號。

CREATE TABLE ai_proposal (
    -- 不重複使用：外部代理以識別碼查詢狀態，清理之後的新提案不會沿用舊的識別碼
    id            INTEGER PRIMARY KEY AUTOINCREMENT,
    client        TEXT    NOT NULL CHECK (client IN ('assistant', 'mcp')),
    -- 對話或 MCP 工作階段的識別，由呼叫端提供；「在本次對話內記住」與狀態查詢以它為範圍
    session_id    TEXT    NOT NULL CHECK (length(session_id) <= 200),
    -- 來源的顯示名稱（例如外部代理回報的名稱）；不可信，只當文字顯示
    origin_name   TEXT    NOT NULL CHECK (length(origin_name) <= 200),
    kind          TEXT    NOT NULL CHECK (kind IN ('archive', 'mark_read', 'mark_unread', 'star', 'unstar', 'move', 'label', 'snooze',
                                                   'create_draft', 'create_reply_draft', 'request_send')),
    -- 作用的帳號：整理類是討論串所屬的帳號（一個提案只作用在一個帳號），草稿類是草稿的帳號，回覆草稿是回覆的郵件所屬的帳號。
    -- 帳號移除時一併刪除
    account_id    INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    -- 參數（JSON，依種類）；使用者修改參數再採用時改為採用的參數
    parameters    TEXT    NOT NULL,
    -- 模型的說明；不可信，只以引文的文字顯示
    explanation   TEXT    CHECK (explanation IS NULL OR length(explanation) <= 2000),
    -- pending：待確認；applying：使用者已採用、正在執行；accepted：已採用；rejected：已拒絕；expired：已過期；failed：執行失敗
    status        TEXT    NOT NULL CHECK (status IN ('pending', 'applying', 'accepted', 'rejected', 'expired', 'failed')),
    created_at    INTEGER NOT NULL,
    -- 使用者採用或拒絕、或提案過期的時間
    decided_at    INTEGER,
    -- 採用的結果（JSON）：操作批次與建立的草稿；只有已採用的提案有
    result        TEXT,
    -- 執行失敗的原因；只有執行失敗的提案有
    failure       TEXT    CHECK (failure IS NULL OR failure IN ('not_allowed', 'invalid', 'reply_draft_exists', 'error', 'interrupted')),
    CHECK ((status = 'pending') = (decided_at IS NULL)),
    CHECK ((status = 'failed') = (failure IS NOT NULL)),
    CHECK (status = 'accepted' OR result IS NULL)
) STRICT;

-- 列出待確認與最近處理過的提案、過期與清理
CREATE INDEX ai_proposal_by_status ON ai_proposal (status, created_at);
CREATE INDEX ai_proposal_by_account ON ai_proposal (account_id);
CREATE INDEX ai_proposal_by_origin ON ai_proposal (client, session_id, status);

-- 提案的討論串與建立時的寄件者、主旨與時間的快照（顯示用）。整理類是作用對象，依提案的順序；
-- 回覆草稿是回覆的郵件所在的討論串（只供顯示，執行以參數中的郵件為準）；新的草稿與寄送要求沒有。
CREATE TABLE ai_proposal_thread (
    proposal_id  INTEGER NOT NULL REFERENCES ai_proposal (id) ON DELETE CASCADE,
    ordinal      INTEGER NOT NULL CHECK (ordinal >= 0),
    -- 不參照討論串：討論串之後被清除或合併時，提案仍保留原本的作用對象，執行時的檢查因此整個失敗，
    -- 而不是默默地只作用在剩下的討論串上
    thread_id    INTEGER NOT NULL,
    sender       TEXT    NOT NULL,
    subject      TEXT    NOT NULL,
    -- 討論串最後一封郵件的收信時間（回覆草稿是那封郵件的時間）；建立時已沒有郵件時為空值
    last_at      INTEGER,
    PRIMARY KEY (proposal_id, ordinal)
) STRICT, WITHOUT ROWID;
