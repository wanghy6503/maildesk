-- 操作日誌：使用者對郵件的操作在結束之前保存在這裡。介面看到的旗標、成員關係與計數，是已確認狀態
-- （副本、旗標與標籤指派，只由同步與完成的操作寫入）依建立順序套上未結束的操作之後的投影；
-- 同步只寫入已確認狀態，所以過時的同步結果蓋不掉使用者的操作，也不需要鎖住副本。
-- 時間一律是 UTC 的 Unix 毫秒；布林值是 0 或 1；字串常值只用單引號。

-- 批次：使用者一次動作產生的所有操作，可以跨帳號。復原與「需要處理」都以批次為單位。
CREATE TABLE operation_batch (
    id            INTEGER PRIMARY KEY AUTOINCREMENT,
    -- 產生批次的動作名稱，供介面說明與需要處理的項目使用；之後的功能會加入新的動作，所以不限定值
    action        TEXT    NOT NULL CHECK (length(action) > 0),
    thread_count  INTEGER NOT NULL CHECK (thread_count >= 0),
    -- 自動標已讀與復原產生的批次不加入復原堆疊
    source        TEXT    NOT NULL CHECK (source IN ('user', 'automatic', 'undo')),
    created_at    INTEGER NOT NULL
) STRICT;

-- 操作：一個帳號、一個資料夾上的一種命令與一組目標（operation_target）。
-- 同一封郵件的操作依識別碼的順序執行，所以識別碼不重複使用。
CREATE TABLE operation (
    id                    INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id            INTEGER NOT NULL REFERENCES account (id) ON DELETE CASCADE,
    batch_id              INTEGER NOT NULL REFERENCES operation_batch (id) ON DELETE CASCADE,
    kind                  TEXT    NOT NULL CHECK (kind IN ('set_flag', 'set_label', 'move', 'expunge', 'empty_folder')),
    -- pending：尚未送出或等待重試；sending：非冪等的命令已開始送出、結果尚未寫入；
    -- awaiting_destination：搬移已在伺服器完成，等待同步在目的資料夾看到新的副本；
    -- 前三者套入投影，done、failed、cancelled 不套入
    state                 TEXT    NOT NULL DEFAULT 'pending'
                          CHECK (state IN ('pending', 'sending', 'awaiting_destination', 'done', 'failed', 'cancelled')),
    -- 執行命令的資料夾。刪除集合的寫入路徑先把以它為資料夾、目的地或標籤的未結束操作改為失敗；
    -- 外鍵設為空只是最後的保險，未結束的操作因檢查條件而無法被設為空
    folder_id             INTEGER REFERENCES folder (id) ON DELETE SET NULL,
    -- 目標所在的世代（資料夾的 UIDVALIDITY）；目標是待定副本時，繫結之前為空
    uid_validity          INTEGER CHECK (uid_validity > 0),
    -- 設定旗標的旗標，以及設定旗標與設定標籤的目標值
    flag                  TEXT    CHECK (flag IN ('seen', 'flagged')),
    value                 INTEGER CHECK (value IN (0, 1)),
    label_id              INTEGER REFERENCES folder (id) ON DELETE SET NULL,
    destination_id        INTEGER REFERENCES folder (id) ON DELETE SET NULL,
    -- 清空資料夾的上界：建立時資料夾檢查點的下一個 UID 減一
    through_uid           INTEGER CHECK (through_uid > 0),
    -- 目標是待定副本時，產生它的搬移操作。串聯刪除：若設為空，還沒繫結的操作會違反下方世代的檢查條件，
    -- 讓刪除帳號的交易失敗；清除完成的操作時，寫入路徑只清除沒有未結束或失敗的操作相依於它的
    depends_on            INTEGER REFERENCES operation (id) ON DELETE CASCADE,
    -- 核對用：送出搬移之前目的資料夾的 UIDNEXT，以及沒有 MOVE 時複製退回路徑完成到哪一步
    destination_uid_next  INTEGER CHECK (destination_uid_next > 0),
    progress              TEXT    CHECK (progress IN ('copied', 'marked')),
    attempts              INTEGER NOT NULL DEFAULT 0 CHECK (attempts >= 0),
    next_attempt_at       INTEGER,
    -- 最後一次的錯誤：類別與原因是錯誤分類的名稱，代碼是伺服器的回應碼
    error_category        TEXT,
    error_reason          TEXT,
    error_code            TEXT,
    created_at            INTEGER NOT NULL,
    finished_at           INTEGER,
    CHECK ((state IN ('done', 'failed', 'cancelled')) = (finished_at IS NOT NULL)),
    CHECK (folder_id IS NOT NULL OR state IN ('done', 'failed', 'cancelled')),
    CHECK ((kind = 'set_flag') = (flag IS NOT NULL)),
    CHECK ((kind IN ('set_flag', 'set_label')) = (value IS NOT NULL)),
    CHECK (kind = 'set_label' OR label_id IS NULL),
    CHECK (kind <> 'set_label' OR label_id IS NOT NULL OR state IN ('done', 'failed', 'cancelled')),
    CHECK (kind = 'move' OR destination_id IS NULL),
    CHECK (kind <> 'move' OR destination_id IS NOT NULL OR state IN ('done', 'failed', 'cancelled')),
    CHECK ((kind = 'empty_folder') = (through_uid IS NOT NULL)),
    -- 世代只有在目標是待定副本、還沒繫結時可以為空（這時一定相依於產生它的搬移）
    CHECK (uid_validity IS NOT NULL OR depends_on IS NOT NULL OR state IN ('done', 'failed', 'cancelled')),
    CHECK (kind = 'empty_folder' OR through_uid IS NULL),
    CHECK (kind = 'move' OR (destination_uid_next IS NULL AND progress IS NULL)),
    -- 送出中的搬移一定有核對需要的資料
    CHECK (NOT (kind = 'move' AND state = 'sending') OR destination_uid_next IS NOT NULL)
) STRICT;

-- 執行者依帳號找出未結束的操作並依識別碼排序
CREATE INDEX operation_by_account ON operation (account_id, state, id);
CREATE INDEX operation_by_batch ON operation (batch_id);
CREATE INDEX operation_by_dependency ON operation (depends_on) WHERE depends_on IS NOT NULL;

-- 目標：一封郵件的一份副本。一封郵件在同一個資料夾可以有多份合法的副本，各是一個目標。
CREATE TABLE operation_target (
    id                   INTEGER PRIMARY KEY,
    operation_id         INTEGER NOT NULL REFERENCES operation (id) ON DELETE CASCADE,
    message_id           INTEGER NOT NULL REFERENCES message (id) ON DELETE CASCADE,
    -- 目標副本的 UID；目標是待定副本時，繫結之前為空
    uid                  INTEGER CHECK (uid > 0),
    -- 建立時投影後的值：設定旗標是這份副本原本的旗標值，設定標籤是郵件原本是否帶有該標籤
    previous             INTEGER CHECK (previous IN (0, 1)),
    -- 使用標籤的帳號搬移到垃圾桶或垃圾郵件時，郵件原本的標籤（集合識別碼的 JSON 陣列），復原時補回
    previous_labels      TEXT,
    -- 操作結束時的結果：已套用、略過（目標副本已不存在）、失敗
    outcome              TEXT    CHECK (outcome IN ('applied', 'skipped', 'failed')),
    -- 搬移在目的地繫結到的副本，供復原把它移回
    result_uid_validity  INTEGER CHECK (result_uid_validity > 0),
    result_uid           INTEGER CHECK (result_uid > 0),
    CHECK ((result_uid IS NULL) = (result_uid_validity IS NULL))
) STRICT;

CREATE UNIQUE INDEX operation_target_by_copy ON operation_target (operation_id, message_id, uid);
-- 投影在重算郵件時以郵件找到它的未結束操作
CREATE INDEX operation_target_by_message ON operation_target (message_id);
