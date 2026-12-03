-- MIME 部分的傳輸編碼（Content-Transfer-Encoding，轉為小寫）：按部分下載取得的是伺服器上尚未解碼的位元組，
-- 下載時要依它解除傳輸編碼，內容檔案才是解碼後的位元組。沒有宣告時為 NULL，視為不需要解碼。
ALTER TABLE message_part ADD COLUMN transfer_encoding TEXT;
