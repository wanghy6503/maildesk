# P11-03 系統匣、工作列與開機啟動（Effort：high）

先讀 `common.md`。規格：13.1、13.5、13.6、13.7（全部）、13.2 的 `--background`、13.13 的 `tray` 區段、1.3 與 1.6（執行個體與結束流程）、2.9 第 3 ～ 5 點。決策：ADR-0020 第 2、4、5 點。

## 基準中已有、你要使用的（P11-04 已整合）

- `src/MailDesk.Desktop/Integration/`：`IUserRegistry`、`WindowsUserRegistry(root)`、`ISystemRegistration` 與 `SystemRegistrations.All(...)`（開機啟動的項目要加進這份清單，`--unregister` 才會移除它）、`AppIdentity`（`AppUserModelId`、`ProfileArguments`：開機啟動與跳躍清單的命令列要帶非預設設定檔的參數）、`AddWindowsIntegration(identity)`、`DefaultMailProgram.RefreshExecutablePath()`（執行檔路徑更新的寫法，開機啟動比照）。
- `StartupOptions.Background` 已經解析，但主視窗照常顯示：由你實作。
- `ApplicationRestart`（`IApplicationRestart` 的實作）目前以關閉主視窗結束程序。關閉主視窗改為縮到系統匣之後，**它必須改用共用的結束流程**（第 3 點），否則重新啟動時舊程序不會結束。
- 啟動路由（`src/MailDesk.Presentation/Launch/`）以 `ILaunchShell` 把主視窗帶到前面；主視窗隱藏在系統匣時要能顯示它。
- H.NotifyIcon.Wpf 2.4.1 已經加入桌面程式（`Directory.Packages.props` 與 `MailDesk.Desktop.csproj`），你不需要修改專案檔。它的 API 以套件內附的文件與官方範例為準。

## 目標

1. **系統匣**（13.6）：圖示（預設顯示，可以關閉）、左鍵或 Enter 顯示並帶到前面、右鍵選單（開啟 MailDesk、新郵件、設定、分隔線、結束 MailDesk；經既有的命令；套用目前的主題）、提示文字（未讀數依徽章的計數定義）、一般與有未讀兩種狀態並依工作列的淺色或深色選擇（以向量繪製、依 DPI 產生，或使用多尺寸的圖示；在回報中說明你的做法）。
2. **關閉主視窗的行為**（13.6 第 2 點）：縮到系統匣（預設）或結束；只在圖示顯示時可以縮到系統匣；縮到系統匣時同步、寄送、排程與通知照常；第一次縮到系統匣時以系統匣的提示說明一次（記住已顯示）。
3. **共用的結束流程**（13.6 第 7 點）：「結束 MailDesk」、圖示關閉時關閉主視窗、`IApplicationRestart` 都走同一個流程：關閉所有視窗（撰寫中的草稿依既有的自動儲存）、停止背景工作、釋放儲存，結束代碼 0。修改 `ApplicationRestart` 改用它。
4. **`--background`**（13.6 第 8 點）：主視窗建立並載入外殼但不顯示，系統匣顯示；系統匣關閉時照常顯示主視窗；從系統匣或第二次啟動（啟動路由）顯示時不重新載入。
5. **工作列**（13.7）：未讀徽章（`TaskbarItemInfo` 的疊加圖示，向量繪製、依 DPI 產生、「99+」上限、說明文字「N 封未讀」、0 時移除）；計數定義（「所有帳號收件匣的未讀郵件」預設、「不顯示」），數字與資料夾窗格中統一收件匣的未讀數相同（找出它的來源並沿用）；跳躍清單「新郵件」（執行 `--compose`，非預設的設定檔帶 `AppIdentity.ProfileArguments`）。
6. **開機啟動**（13.5）：預設關閉；在 `Software\Microsoft\Windows\CurrentVersion\Run` 寫入或刪除（值名稱依規格：預設設定檔 `MailDesk`，其他設定檔加上設定檔雜湊）；讀 `Explorer\StartupApproved\Run` 判斷是否被 Windows 停用（只讀，不改寫）；執行檔路徑改變時只更新已存在而且屬於目前設定檔的項目；以 `ISystemRegistration` 提供移除。
7. **睡眠喚醒**：確認 `Program` 既有的電源事件處理在主視窗隱藏時仍然有效（喚醒後立即同步）；有缺口時補上。
8. **設定**：設定檔 `tray` 區段（圖示、關閉主視窗的行為、徽章的計數定義、已顯示過「仍在執行」的說明）與它的擁有者服務（讀寫與變更事件）。
9. **設定中心的頁面**：分類「一般」，識別碼 `trayAndStartup`、順序 300：系統匣圖示、關閉主視窗的行為、徽章的計數定義（也可以放在「通知與提醒」；選一處，另一處以搜尋關鍵字指向它）、開機啟動與它的狀態（已開啟、已在 Windows 中停用）。
10. **端對端的設定檔**：預設改為縮到系統匣之後，既有以關閉主視窗結束的端對端測試會停不下來。修改端對端測試建立設定檔的輔助程式（`tests/MailDesk.E2E.Tests` 中建立 `settings.json` 的地方，例如 `ProfileSettings`），讓測試的設定檔預設「關閉主視窗時結束」；新增縮到系統匣的端對端情境時再個別開啟。

## 你擁有的範圍

- `src/MailDesk.Presentation/Tray/`、`src/MailDesk.Desktop/Tray/`、`src/MailDesk.Desktop/Taskbar/`、`src/MailDesk.Desktop/Startup/` 中新增的檔案（新增）
- `MainWindow.xaml.cs`、`Program.cs`、`ShellContext.cs`、`ApplicationRestart`：結束流程、`--background` 與關閉行為需要的修改（`Program` 只保留簡短的呼叫）
- `tests/MailDesk.E2E.Tests` 的設定檔輔助程式（第 10 點）與新增的測試類別（由 Main 執行）
- 測試：`tests/MailDesk.Presentation.Tests/Tray` 等新資料夾；登錄相關的放在 `tests/MailDesk.WebView.Tests/Integration`

## 驗收條件

1. 關閉主視窗（縮到系統匣）後同步持續（以主機與服務的狀態證明：背景服務沒有停止）；完全結束後背景工作全部停止（主機停止、同步監督者沒有執行者、寫入者已釋放）。
2. 開機啟動預設關閉；開啟與關閉在測試根位置下的鍵與值；`StartupApproved` 的停用狀態偵測；路徑更新只在已存在且屬於目前設定檔時發生；`--unregister` 移除它。
3. 徽章的數字、「99+」、0 時移除、說明文字；計數定義為不顯示時沒有疊加圖示。
4. `IApplicationRestart` 在縮到系統匣的設定下仍然結束舊程序（測試）。
5. 端對端（寫好測試類別，由 Main 執行）：縮到系統匣的設定下關閉主視窗，程序仍在執行、第二次啟動把主視窗帶回來、`--background` 啟動時主視窗不可見；既有的端對端測試在第 10 點的修改後照常結束。
6. Build、Format、架構測試與相關測試全部通過。
