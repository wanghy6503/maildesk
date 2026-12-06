-- 台灣繁體顯示：帳號覆寫與內文的衍生內容快取。轉換只產生顯示用的衍生內容，原件、資料庫中的主旨與摘要都不改變。
-- 時間一律是 UTC 的 Unix 毫秒；字串常值只用單引號。

-- 帳號覆寫：空值表示沿用設定檔中的全域模式；其餘值是三種模式的名稱
ALTER TABLE account ADD COLUMN display_conversion TEXT
    CHECK (display_conversion IS NULL OR display_conversion IN ('off', 'taiwanCharacters', 'taiwanPhrases'));

-- 內文的衍生內容：一封郵件的內文經轉換之後的結果，內容存在內容檔案區（content_hash）。
-- 鍵涵蓋影響結果的每一項（郵件、內文的內容雜湊、模式、引擎版本、字典版本、保護詞版本、管線版本），
-- 任何一項不同就是另一列，所以不需要主動失效；讀取時以完整的鍵查詢。依最後使用的時間與總量上限回收：
-- 被回收的列不再參照它的內容檔案，檔案隨後由內容檔案區刪除。郵件被清除時隨之刪除
CREATE TABLE derived_content (
    message_id          INTEGER NOT NULL REFERENCES message (id) ON DELETE CASCADE,
    -- 內文部分（部分編號、格式、是否截斷與解碼後的文字）的 SHA-256，64 個小寫十六進位字元
    body_hash           TEXT    NOT NULL CHECK (length(body_hash) = 64),
    -- 不轉換時沒有衍生內容
    mode                TEXT    NOT NULL CHECK (mode IN ('taiwanCharacters', 'taiwanPhrases')),
    engine_version      TEXT    NOT NULL CHECK (length(engine_version) > 0),
    dictionary_version  TEXT    NOT NULL CHECK (length(dictionary_version) > 0),
    terms_version       INTEGER NOT NULL CHECK (terms_version >= 0),
    pipeline_version    INTEGER NOT NULL CHECK (pipeline_version > 0),
    content_hash        TEXT    NOT NULL CHECK (length(content_hash) = 64),
    -- 內容檔案的位元組數；回收時以總量上限判斷
    size                INTEGER NOT NULL CHECK (size >= 0),
    last_used_at        INTEGER NOT NULL,
    PRIMARY KEY (message_id, body_hash, mode, engine_version, dictionary_version, terms_version, pipeline_version)
) STRICT;

CREATE INDEX derived_content_by_last_used ON derived_content (last_used_at);
