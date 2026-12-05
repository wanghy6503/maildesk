-- 全文索引的第二版：主要索引的欄位改為主旨、寄件者、收件者、內文與附件檔名；簡繁通用的變體改放另外兩個索引，
-- 變體的更新因此不必重寫主要的索引列；每封郵件的索引狀態（索引版本、內文是否已索引、變體的版本）記在 search_document。
-- 無內容的 FTS5 表不能改變欄位，也讀不回已索引的文字，所以兩個主要索引刪除後重建。移轉之後索引與索引狀態都是空的，
-- 應用程式在背景依索引狀態補上所有郵件；內文已被快取回收的郵件，補上之後只有標頭與附件檔名的欄位。
-- 字串常值只用單引號。

DROP TABLE search_unigram;
DROP TABLE search_trigram;

-- 以下四個索引都以郵件識別碼為 rowid、不存內容、可以依 rowid 刪除；文字在寫入前由程式轉換，查詢使用同一套轉換。
-- unigram 索引讓每個中日韓字元成為一個詞元，回答中文與一到二個字元的查詢
CREATE VIRTUAL TABLE search_unigram USING fts5 (
    subject, sender, recipients, body, attachments,
    content = '', contentless_delete = 1, tokenize = 'unicode61 remove_diacritics 2'
);

-- 只含非中日韓文字的 trigram 索引，回答三個字元以上、在英文單字、數字、位址或檔名之內的子字串查詢
CREATE VIRTUAL TABLE search_trigram USING fts5 (
    subject, sender, recipients, body, attachments,
    content = '', contentless_delete = 1, tokenize = 'trigram remove_diacritics 1'
);

-- 簡繁通用的變體：主旨、內文與附件檔名轉換為台灣繁體後的正規化文字（與原文相同的欄位是空字串）。
-- 寄件者與收件者不轉換，所以沒有這兩個欄位；切分與分詞器與對應的主要索引相同
CREATE VIRTUAL TABLE search_variant_unigram USING fts5 (
    subject, body, attachments,
    content = '', contentless_delete = 1, tokenize = 'unicode61 remove_diacritics 2'
);

CREATE VIRTUAL TABLE search_variant_trigram USING fts5 (
    subject, body, attachments,
    content = '', contentless_delete = 1, tokenize = 'trigram remove_diacritics 1'
);

-- 每封郵件的索引狀態，與它的索引列在同一個交易中寫入或刪除。沒有這一列、或版本不是應用程式目前版本的郵件，
-- 由背景逐批補上；郵件被清除時隨之刪除
CREATE TABLE search_document (
    message_id        INTEGER PRIMARY KEY REFERENCES message (id) ON DELETE CASCADE,
    -- 寫入索引列時的索引版本；正規化、欄位或萃取規則改變時，應用程式的目前版本加一
    index_version     INTEGER NOT NULL CHECK (index_version > 0),
    -- 寫入索引列時是否有任何內文部分的內容：1 是有。快取回收不重寫索引，所以回收之後維持原值
    body_indexed      INTEGER NOT NULL CHECK (body_indexed IN (0, 1)),
    -- 變體的版本（轉換引擎、字典與保護詞版本的組合）；沒有變體時為空。重寫主要索引列時一併清除變體，所以也為空
    variants_version  TEXT CHECK (variants_version IS NULL OR length(variants_version) > 0)
) STRICT;
