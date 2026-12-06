-- 會議邀請的答案：使用者以回覆送出的答案只存在這台電腦，不寫入任何行事曆，也不同步到伺服器或其他裝置。
-- 每封郵件一列：再次回覆時以新的答案取代。郵件被清除時一併刪除。
-- 時間一律是 UTC 的 Unix 毫秒；字串常值只用單引號。

CREATE TABLE invite_response (
    message_id     INTEGER PRIMARY KEY REFERENCES message (id) ON DELETE CASCADE,
    -- 回覆時邀請的 UID 與 SEQUENCE；之後同一封郵件的內容不會改變，記下來供核對與診斷
    uid            TEXT    NOT NULL CHECK (length(uid) > 0),
    sequence       INTEGER NOT NULL CHECK (sequence >= 0),
    response       TEXT    NOT NULL CHECK (response IN ('accepted', 'tentative', 'declined')),
    -- 送出回覆的寄送；寄送結束後被清除時保留答案
    submission_id  INTEGER REFERENCES submission (id) ON DELETE SET NULL,
    responded_at   INTEGER NOT NULL
) STRICT;
