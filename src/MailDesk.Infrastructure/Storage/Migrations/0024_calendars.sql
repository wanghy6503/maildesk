-- 行事曆：帳號的 CalDAV 服務中支援事件的集合、集合中的資源（伺服器上的一個 .ics）、資源中每個事件元件的正規化欄位，
-- 以及兩種寫入（加入行事曆、寫回回覆狀態）的待送出意圖。行事曆是伺服器的快取，不放進備份。
-- 伺服器的網址、識別碼與 UID 只存在這裡，不組成任何本機路徑。
-- 時間一律是 UTC 的 Unix 毫秒；布林值是 0 或 1；字串常值只用單引號。

-- 帳號的行事曆同步設定（帶版本的 JSON：是否開啟、探索成功的起點、使用者輸入的網址）。
-- 放在獨立的欄位而不是連線設定之中：連線設定在重新設定或重新授權時整份取代，不會連帶清掉這裡。
ALTER TABLE account ADD COLUMN calendar_sync TEXT NOT NULL DEFAULT '{}';

-- 行事曆：同一個帳號的同一個網址只有一列。識別碼不重用，本機的顏色與隱藏才不會被之後的行事曆繼承
CREATE TABLE calendar (
    id               INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id       INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    -- 集合的網址（正規化的絕對網址）
    href             TEXT    NOT NULL CHECK (length(href) > 0),
    name             TEXT    NOT NULL,
    description      TEXT    NOT NULL DEFAULT '',
    -- 伺服器的顏色，#RRGGBB（大寫）；伺服器沒有提供時是 NULL
    server_color     TEXT    CHECK (server_color IS NULL OR (length(server_color) = 7 AND server_color GLOB '#[0-9A-F][0-9A-F][0-9A-F][0-9A-F][0-9A-F][0-9A-F]')),
    is_read_only     INTEGER NOT NULL CHECK (is_read_only IN (0, 1)),
    ownership        TEXT    NOT NULL CHECK (ownership IN ('unknown', 'mine', 'others')),
    -- 行事曆使用者位址：JSON 字串陣列，原樣保留
    user_addresses   TEXT    NOT NULL DEFAULT '[]',
    -- 伺服器的時區（calendar-timezone 中的時區識別）；沒有時是 NULL
    time_zone        TEXT,
    -- 能力描述（JSON）
    capabilities     TEXT    NOT NULL DEFAULT '{}',
    -- 這一輪全部寫入之後才保存的同步權杖與 getctag；沒有時是 NULL
    sync_token       TEXT,
    ctag             TEXT,
    -- 是否嘗試同步報告：伺服器回報不支援之後改為比對
    sync_report      INTEGER NOT NULL DEFAULT 1 CHECK (sync_report IN (0, 1)),
    last_synced_at   INTEGER,
    sort_order       INTEGER NOT NULL,
    created_at       INTEGER NOT NULL
) STRICT;

CREATE UNIQUE INDEX calendar_by_href ON calendar (account_id, href);

-- 資源：伺服器上的一個 .ics 恰好一列。content 是伺服器最後確認的原文（寫回的基礎），etag 是它的版本；
-- local_content 是套用待送出的意圖之後的本機內容，沒有待送出的意圖時是 NULL。加入行事曆的新資源在送出之前只有本機內容，
-- 它的網址（集合加上亂數產生的名稱）在建立意圖時就決定，重送才不會建立第二份。
-- 狀態、UID 與大小描述顯示的內容（本機內容，沒有時是原文）；太大的原文不保存內容。
-- revision 在顯示的內容每次改變時加一，展開的快取以 ETag 與它為鍵。
CREATE TABLE calendar_resource (
    id             INTEGER PRIMARY KEY AUTOINCREMENT,
    calendar_id    INTEGER NOT NULL REFERENCES calendar (id) ON DELETE CASCADE,
    href           TEXT    NOT NULL CHECK (length(href) > 0),
    etag           TEXT,
    uid            TEXT,
    content        TEXT,
    local_content  TEXT,
    status         TEXT    NOT NULL CHECK (status IN ('readable', 'unreadable', 'too_large')),
    size           INTEGER NOT NULL CHECK (size >= 0),
    revision       INTEGER NOT NULL DEFAULT 1 CHECK (revision > 0),
    updated_at     INTEGER NOT NULL,
    -- 伺服器上的資源有版本；還沒有版本的只能是等待建立的新資源
    CHECK (etag IS NOT NULL OR local_content IS NOT NULL),
    CHECK (status <> 'too_large' OR (content IS NULL AND local_content IS NULL))
) STRICT;

CREATE UNIQUE INDEX calendar_resource_by_href ON calendar_resource (calendar_id, href);

-- 事件元件：資源中每個 VEVENT（系列一個、每個例外一個）一列，由顯示的內容解析，內容改變時在同一個交易中整組取代。
-- 時間的文字形式：確切的時刻 'I:' 加上帶原時區位移的 ISO 8601、全天 'D:yyyy-MM-dd'、浮動 'F:yyyy-MM-ddTHH:mm:ss'。
-- span_start 與 span_end 是這個 UID 的系列跨度（本機計算；無限或無法確定的系列沒有結束），供範圍查詢篩選。
CREATE TABLE calendar_event (
    id                  INTEGER PRIMARY KEY AUTOINCREMENT,
    resource_id         INTEGER NOT NULL REFERENCES calendar_resource (id) ON DELETE CASCADE,
    calendar_id         INTEGER NOT NULL REFERENCES calendar (id) ON DELETE CASCADE,
    uid                 TEXT    NOT NULL CHECK (length(uid) > 0),
    recurrence_id       TEXT,
    this_and_future     INTEGER NOT NULL DEFAULT 0 CHECK (this_and_future IN (0, 1)),
    start_time          TEXT    NOT NULL,
    end_time            TEXT    NOT NULL,
    time_zone           TEXT,
    resolved_time_zone  TEXT,
    summary             TEXT    NOT NULL DEFAULT '',
    location            TEXT    NOT NULL DEFAULT '',
    description         TEXT    NOT NULL DEFAULT '',
    status              TEXT    NOT NULL CHECK (status IN ('confirmed', 'tentative', 'cancelled')),
    transparency        TEXT    NOT NULL CHECK (transparency IN ('busy', 'free')),
    -- 主辦人 {"name", "address"} 與與會者 [{"name", "address", "role", "participation"}]（JSON）
    organizer           TEXT,
    attendees           TEXT    NOT NULL DEFAULT '[]',
    my_address          TEXT,
    my_participation    TEXT    CHECK (my_participation IN ('needs_action', 'accepted', 'tentative', 'declined', 'delegated')),
    sequence            INTEGER NOT NULL DEFAULT 0,
    stamp               INTEGER,
    is_recurring        INTEGER NOT NULL DEFAULT 0 CHECK (is_recurring IN (0, 1)),
    span_start          INTEGER NOT NULL,
    span_end            INTEGER CHECK (span_end IS NULL OR span_end >= span_start),
    CHECK ((my_address IS NULL) = (my_participation IS NULL))
) STRICT;

CREATE INDEX calendar_event_by_span ON calendar_event (calendar_id, span_start, span_end);
CREATE INDEX calendar_event_by_uid ON calendar_event (uid);
CREATE INDEX calendar_event_by_resource ON calendar_event (resource_id);

-- 待送出的意圖：加入行事曆（add）與寫回回覆狀態（answer），同一個帳號依建立的順序送出。
-- 內容（JSON）有邀請的原文、答案、來源的郵件與新資源的名稱。帳號移除時一併刪除；
-- 行事曆或資源在伺服器消失時保留這一列並列入需要處理，所以它們的參照在刪除時設為 NULL。
-- attempts 是連續衝突的輪數；需要處理的意圖帶有原因與時間，等使用者再試一次或捨棄。
CREATE TABLE calendar_change (
    id                INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id        INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    calendar_id       INTEGER REFERENCES calendar (id) ON DELETE SET NULL,
    resource_id       INTEGER REFERENCES calendar_resource (id) ON DELETE SET NULL,
    kind              TEXT    NOT NULL CHECK (kind IN ('add', 'answer')),
    payload           TEXT    NOT NULL,
    -- 建立意圖時資源的版本；新資源沒有
    base_etag         TEXT,
    state             TEXT    NOT NULL CHECK (state IN ('pending', 'attention')),
    attempts          INTEGER NOT NULL DEFAULT 0 CHECK (attempts >= 0),
    last_error        TEXT,
    attention_reason  TEXT    CHECK (attention_reason IN (
                          'unsafe_content', 'not_attendee', 'different_event', 'not_writable',
                          'copy_deleted', 'calendar_deleted', 'rejected', 'conflicts')),
    attention_at      INTEGER,
    created_at        INTEGER NOT NULL,
    CHECK ((state = 'attention') = (attention_reason IS NOT NULL)),
    CHECK ((attention_reason IS NULL) = (attention_at IS NULL))
) STRICT;

CREATE INDEX calendar_change_by_account ON calendar_change (account_id, state, id);
CREATE INDEX calendar_change_by_calendar ON calendar_change (calendar_id);
CREATE INDEX calendar_change_by_resource ON calendar_change (resource_id);
