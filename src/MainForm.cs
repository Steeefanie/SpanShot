using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace SpanShot
{
    public sealed class MainForm : Form
    {
        private const int HOTKEY_ID_GENERAL = 9001;

        private NotifyIcon _trayIcon;
        private MenuItem _menuStartCapture;
        private MenuItem _menuVerticalScroll;
        private MenuItem _menuHorizontalScroll;
        private MenuItem _menuWindowShadow;
        private MenuItem _menuQuickCopy;
        private MenuItem _menuAutoSave;
        private MenuItem _menuSetDir;
        private MenuItem _menuKeepAlive;
        private MenuItem _menuAutoStart;
        private MenuItem _menuLanguageRoot;
        private MenuItem[] _menuLanguageItems;
        private MenuItem _menuCheckUpdate;
        private MenuItem _menuShowMain;
        private MenuItem _menuQuitApp;

        private enum NoticeClickAction
        {
            None = 0,
            RetryCheckUpdate = 1,
            RetryPullUpdate = 2,
            OpenReleasesWeb = 3
        }

        private bool _startHidden;
        private bool _isCapturing;
        private bool _captureWasNormalVisible;
        private bool _suppressNextActivation;

        private bool _keepInBackground = true;
        private bool _windowShadowCapture = true;
        private bool _quickCopyOnly = false;
        private bool _autoSave = false;
        private string _autoSaveDir = string.Empty;
        private bool _autoStart = false;
        private uint _hotkeyModifiers = NativeMethods.MOD_ALT;
        private uint _hotkeyVk = NativeMethods.VK_A;
        private string _hotkeyDisplay = "Alt + A";

        private bool _isRecordingHotkey = false;
        private bool _isLanguageMenuOpen = false;

        private bool _checkingUpdate = false;
        private bool _pullingUpdate = false;
        private int _pullProgressPct = 0;
        private ReleaseInfo _availableUpdate = null;
        private string _noticeText = string.Empty;
        private Color _noticeColor;
        private NoticeClickAction _noticeClickAction = NoticeClickAction.None;
        private System.Windows.Forms.Timer _noticeTimer;
        private bool _forceExit;

        private bool _draggingWindow;
        private Point _dragStartPt;
        private Point _mousePos = new Point(-1, -1);

        // Layout rectangles
        private Rectangle _headerFullRect;
        private Rectangle _headerDragRect;
        private Rectangle _btnLangRect;
        private Rectangle _btnMinRect;
        private Rectangle _btnCloseRect;
        private Rectangle _langPopupRect;

        private Rectangle _btnCaptureRect;
        private Rectangle _btnHotkeyBadgeRect;

        private Rectangle _lblCaptureSectionRect;
        private Rectangle _captureCardRect;
        private Rectangle _chkWindowShadowRect;
        private Rectangle _chkQuickCopyRect;
        private Rectangle _chkAutoSaveRect;
        private Rectangle _lblAutoSavePathRect;
        private Rectangle _btnOpenDirRect;
        private Rectangle _btnChooseDirRect;

        private Rectangle _lblSystemSectionRect;
        private Rectangle _systemCardRect;
        private Rectangle _chkKeepAliveRect;
        private Rectangle _chkAutoStartRect;

        private Rectangle _bottomStatusRowRect;
        private Rectangle _lnkUpdateRect;
        private Rectangle _lnkPullUpdateRect;
        private Rectangle _lnkDismissUpdateRect;

        // Cached DPI-scaled fonts
        private Font _brandFont;
        private Font _actionFont;
        private Font _hotkeyFont;
        private Font _hotkeyRecFont;
        private Font _sectionFont;
        private Font _optionFont;
        private Font _hintFont;
        private Font _subNoteFont;
        private Font _dirBtnFont;
        private Font _langItemFont;
        private Font _langItemBoldFont;

        private float? _cachedPathOpticalDy;
        private float _cachedCjkCenterRelDy;
        private AppLanguage? _cachedOpticalLang;

        public MainForm(bool startInTray = false)
        {
            UiTheme.RefreshSystemTheme();
            _startHidden = startInTray;

            UserPreferences prefs = AppSettings.LoadAllPreferences();
            _keepInBackground = prefs.KeepInBackground;
            _windowShadowCapture = prefs.WindowShadowCapture;
            _quickCopyOnly = prefs.QuickCopyOnly;
            _autoSave = prefs.AutoSave;
            _autoSaveDir = prefs.AutoSaveDir;
            _hotkeyModifiers = prefs.HotkeyModifiers;
            _hotkeyVk = prefs.HotkeyVk;
            _hotkeyDisplay = prefs.HotkeyDisplay;
            _autoStart = AppSettings.IsAutoStartEnabled();

            _brandFont = UiTheme.FontPx(13.5f, true);
            _actionFont = UiTheme.FontPx(15f, true);
            _hotkeyFont = UiTheme.FontPx(11.5f, false);
            _hotkeyRecFont = UiTheme.FontPx(11f, true);
            _sectionFont = UiTheme.FontPx(11.5f, true);
            _optionFont = UiTheme.FontPx(13f, false);
            _hintFont = UiTheme.FontPx(11.2f, false);
            _subNoteFont = UiTheme.FontPx(11f, false);
            _dirBtnFont = UiTheme.FontPx(11f, false);
            _langItemFont = UiTheme.FontPx(12.5f, false);
            _langItemBoldFont = UiTheme.FontPx(12.5f, true);

            AutoScaleMode = AutoScaleMode.None;
            Text = "SpanShot";
            Icon = AppIcon.GetWindowIcon();
            FormBorderStyle = FormBorderStyle.None;
            Size = new Size(UiTheme.S(376), UiTheme.S(402));
            KeyPreview = true;

            StartPosition = FormStartPosition.Manual;
            Rectangle workArea = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(
                workArea.Left + (workArea.Width - Width) / 2,
                workArea.Top + (workArea.Height - Height) / 2);

            BackColor = UiTheme.BgDark;
            ForeColor = UiTheme.TextPrimary;
            ShowInTaskbar = true;
            DoubleBuffered = true;

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Region = new Region(UiTheme.CreateRoundedRectPath(new Rectangle(0, 0, Width, Height), UiTheme.S(12)));

            _noticeTimer = new System.Windows.Forms.Timer { Interval = 2600 };
            _noticeTimer.Tick += (s, e) =>
            {
                _noticeTimer.Stop();
                if (_noticeClickAction == NoticeClickAction.None)
                {
                    _noticeText = string.Empty;
                    Invalidate();
                }
            };

            ComputeLayout();
            InitializeTrayIcon();
        }

        protected override bool ShowWithoutActivation
        {
            get { return _suppressNextActivation || base.ShowWithoutActivation; }
        }

        protected override void SetVisibleCore(bool value)
        {
            if (_startHidden && value)
            {
                value = false;
                if (!IsHandleCreated)
                {
                    CreateHandle();
                }
            }
            base.SetVisibleCore(value);
        }

        private void ComputeLayout()
        {
            int padX = UiTheme.S(19);
            int fullW = Width - padX * 2;
            int innerX = padX + UiTheme.S(14);
            int innerW = fullW - UiTheme.S(28);

            // 1. Spacious 52px header: left Globe button, centered "SpanShot" title, right Minimize / Close buttons
            int hdrH = UiTheme.S(52);
            int btnSz = UiTheme.S(26);
            int btnY = (hdrH - btnSz) / 2;
            int btnGap = UiTheme.S(4);

            _headerFullRect = new Rectangle(0, 0, Width, hdrH);
            _btnLangRect = new Rectangle(padX, btnY, btnSz, btnSz);
            _btnCloseRect = new Rectangle(Width - padX - btnSz, btnY, btnSz, btnSz);
            _btnMinRect = new Rectangle(_btnCloseRect.Left - btnGap - btnSz, btnY, btnSz, btnSz);
            int dragLeft = _btnLangRect.Right + UiTheme.S(4);
            int dragRight = _btnMinRect.Left - UiTheme.S(4);
            _headerDragRect = new Rectangle(dragLeft, 0, Math.Max(0, dragRight - dragLeft), hdrH);

            int popupW = UiTheme.S(152);
            int popupRowH = UiTheme.S(28);
            int popupH = AppLanguageExtensions.AllLanguages.Length * popupRowH + UiTheme.S(12);
            _langPopupRect = new Rectangle(padX, UiTheme.S(44), popupW, popupH);

            // 2. Primary Capture Action Button (y = 52, height = 44)
            _btnCaptureRect = new Rectangle(padX, UiTheme.S(52), fullW, UiTheme.S(44));
            int badgeW = UiTheme.S(76);
            int badgeH = UiTheme.S(26);
            _btnHotkeyBadgeRect = new Rectangle(
                _btnCaptureRect.Right - UiTheme.S(12) - badgeW,
                _btnCaptureRect.Y + (_btnCaptureRect.Height - badgeH) / 2,
                badgeW,
                badgeH);

            // 3. Group 1: 「截图与保存」 (Capture & Save)
            _lblCaptureSectionRect = new Rectangle(padX + UiTheme.S(4), UiTheme.S(106), fullW - UiTheme.S(8), UiTheme.S(18));
            _captureCardRect = new Rectangle(padX, UiTheme.S(126), fullW, UiTheme.S(132));
            _chkWindowShadowRect = new Rectangle(innerX, UiTheme.S(126), innerW, UiTheme.S(36));
            _chkQuickCopyRect = new Rectangle(innerX, UiTheme.S(162), innerW, UiTheme.S(36));
            _chkAutoSaveRect = new Rectangle(innerX, UiTheme.S(198), innerW, UiTheme.S(60));
            _lblAutoSavePathRect = new Rectangle(innerX, UiTheme.S(232), innerW, UiTheme.S(20));

            // 4. Group 2: 「系统与后台」 (System & Background — clean 2 rows without right hints)
            _lblSystemSectionRect = new Rectangle(padX + UiTheme.S(4), UiTheme.S(268), fullW - UiTheme.S(8), UiTheme.S(18));
            _systemCardRect = new Rectangle(padX, UiTheme.S(288), fullW, UiTheme.S(72));
            _chkKeepAliveRect = new Rectangle(innerX, UiTheme.S(288), innerW, UiTheme.S(36));
            _chkAutoStartRect = new Rectangle(innerX, UiTheme.S(324), innerW, UiTheme.S(36));

            // 5. Bottom Status & Update Row (strictly inside window bounds)
            _bottomStatusRowRect = new Rectangle(padX, UiTheme.S(368), fullW, UiTheme.S(24));
            _lnkUpdateRect = Rectangle.Empty;
            _lnkPullUpdateRect = Rectangle.Empty;
            _lnkDismissUpdateRect = Rectangle.Empty;
        }

        private void InitializeTrayIcon()
        {
            ContextMenu trayMenu = new ContextMenu();

            _menuStartCapture = new MenuItem(L10n.MenuStartCapture(_hotkeyDisplay), (s, e) => TriggerCaptureFromMenu(CaptureActionMode.None));
            _menuVerticalScroll = new MenuItem(L10n.MenuVerticalScroll, (s, e) => TriggerCaptureFromMenu(CaptureActionMode.VerticalScroll));
            _menuHorizontalScroll = new MenuItem(L10n.MenuHorizontalScroll, (s, e) => TriggerCaptureFromMenu(CaptureActionMode.HorizontalScroll));

            _menuWindowShadow = new MenuItem(L10n.MenuWindowShadow, (s, e) => ToggleWindowShadow());
            _menuQuickCopy = new MenuItem(L10n.MenuQuickCopy, (s, e) => ToggleQuickCopy());
            _menuAutoSave = new MenuItem(L10n.MenuAutoSave, (s, e) => ToggleAutoSave());
            _menuSetDir = new MenuItem(L10n.MenuPickAutoSaveDir, (s, e) => ChooseAutoSaveDirectory(false));

            _menuKeepAlive = new MenuItem(L10n.MenuKeepAlive, (s, e) => ToggleKeepInBackground());
            _menuAutoStart = new MenuItem(L10n.MenuAutoStart, (s, e) => ToggleAutoStart());

            _menuLanguageRoot = new MenuItem(L10n.MenuLanguage);
            AppLanguage[] allLangs = AppLanguageExtensions.AllLanguages;
            _menuLanguageItems = new MenuItem[allLangs.Length];
            for (int i = 0; i < allLangs.Length; i++)
            {
                AppLanguage capturedLang = allLangs[i];
                MenuItem langItem = new MenuItem(capturedLang.GetDisplayName(), (s, e) => SwitchLanguage(capturedLang));
                _menuLanguageItems[i] = langItem;
                _menuLanguageRoot.MenuItems.Add(langItem);
            }

            _menuCheckUpdate = new MenuItem(L10n.MenuCheckUpdate, (s, e) =>
            {
                RestoreFromTray();
                TriggerUpdateAction();
            });
            _menuShowMain = new MenuItem(L10n.MenuShowMain, (s, e) => RestoreFromTray());
            _menuQuitApp = new MenuItem(L10n.MenuQuitApp, (s, e) => ExitApplication());

            trayMenu.MenuItems.Add(_menuStartCapture);
            trayMenu.MenuItems.Add(_menuVerticalScroll);
            trayMenu.MenuItems.Add(_menuHorizontalScroll);
            trayMenu.MenuItems.Add("-");
            trayMenu.MenuItems.Add(_menuWindowShadow);
            trayMenu.MenuItems.Add(_menuQuickCopy);
            trayMenu.MenuItems.Add(_menuAutoSave);
            trayMenu.MenuItems.Add(_menuSetDir);
            trayMenu.MenuItems.Add("-");
            trayMenu.MenuItems.Add(_menuKeepAlive);
            trayMenu.MenuItems.Add(_menuAutoStart);
            trayMenu.MenuItems.Add(_menuLanguageRoot);
            trayMenu.MenuItems.Add("-");
            trayMenu.MenuItems.Add(_menuCheckUpdate);
            trayMenu.MenuItems.Add(_menuShowMain);
            trayMenu.MenuItems.Add(_menuQuitApp);

            trayMenu.Popup += (s, e) =>
            {
                _autoStart = AppSettings.IsAutoStartEnabled();
                RefreshTrayTextsAndChecks();
            };

            _trayIcon = new NotifyIcon
            {
                Icon = AppIcon.GetTrayIcon(),
                ContextMenu = trayMenu,
                Visible = true
            };
            SetTrayTooltipSafe(L10n.StatusTooltip(_hotkeyDisplay));

            _trayIcon.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    RestoreFromTray();
                }
            };
            _trayIcon.DoubleClick += (s, e) => RestoreFromTray();
        }

        private void SetTrayTooltipSafe(string text)
        {
            if (_trayIcon == null) return;
            string safe = text ?? "SpanShot";
            if (safe.Length >= 63)
            {
                safe = safe.Substring(0, 62);
            }
            try { _trayIcon.Text = safe; } catch { }
        }

        private void RefreshTrayTextsAndChecks()
        {
            if (_menuStartCapture == null) return;
            _menuStartCapture.Text = L10n.MenuStartCapture(_hotkeyDisplay);
            _menuVerticalScroll.Text = L10n.MenuVerticalScroll;
            _menuHorizontalScroll.Text = L10n.MenuHorizontalScroll;
            _menuWindowShadow.Text = L10n.MenuWindowShadow;
            _menuWindowShadow.Checked = _windowShadowCapture;
            _menuQuickCopy.Text = L10n.MenuQuickCopy;
            _menuQuickCopy.Checked = _quickCopyOnly;
            _menuAutoSave.Text = L10n.MenuAutoSave;
            _menuAutoSave.Checked = _autoSave;
            _menuSetDir.Text = L10n.MenuPickAutoSaveDir;
            _menuKeepAlive.Text = L10n.MenuKeepAlive;
            _menuKeepAlive.Checked = _keepInBackground;
            _menuAutoStart.Text = L10n.MenuAutoStart;
            _menuAutoStart.Checked = _autoStart;
            _menuLanguageRoot.Text = L10n.MenuLanguage;

            AppLanguage[] allLangs = AppLanguageExtensions.AllLanguages;
            for (int i = 0; i < allLangs.Length && i < _menuLanguageItems.Length; i++)
            {
                _menuLanguageItems[i].Checked = (allLangs[i] == L10n.Current);
            }

            _menuCheckUpdate.Text = L10n.MenuCheckUpdate;
            _menuShowMain.Text = L10n.MenuShowMain;
            _menuQuitApp.Text = L10n.MenuQuitApp;
            SetTrayTooltipSafe(L10n.StatusTooltip(_hotkeyDisplay));
        }

        public void SwitchLanguage(AppLanguage lang)
        {
            _isLanguageMenuOpen = false;
            if (L10n.Current == lang)
            {
                Invalidate();
                return;
            }

            L10n.SetLanguage(lang, true);
            _cachedPathOpticalDy = null;
            _cachedOpticalLang = null;
            SaveCurrentPreferences();
            RefreshTrayTextsAndChecks();
            ShowInlineNotice(L10n.LanguageSwitchedNotice(lang), UiTheme.WeChatGreen);
            Invalidate();
        }

        private void TriggerCaptureFromMenu(CaptureActionMode presetMode)
        {
            System.Windows.Forms.Timer delayTimer = new System.Windows.Forms.Timer { Interval = 110 };
            delayTimer.Tick += (s, e) =>
            {
                delayTimer.Stop();
                delayTimer.Dispose();
                StartCaptureFlow(presetMode);
            };
            delayTimer.Start();
        }

        public void HideToTray()
        {
            _draggingWindow = false;
            _isLanguageMenuOpen = false;
            _isRecordingHotkey = false;
            Hide();
        }

        public void ShowInlineNotice(string message, Color accent, int durationMs = 2600)
        {
            ShowInlineNoticeCore(message, accent, durationMs, NoticeClickAction.None);
        }

        private void ShowInlineNoticeCore(
            string message,
            Color accent,
            int durationMs,
            NoticeClickAction clickAction)
        {
            if (string.IsNullOrEmpty(message)) return;
            _noticeText = message;
            _noticeColor = (accent == UiTheme.WeChatGreen) ? UiTheme.TextSecondary : accent;
            _noticeClickAction = clickAction;

            if (_noticeTimer != null)
            {
                _noticeTimer.Stop();
                if (clickAction == NoticeClickAction.None && durationMs > 0)
                {
                    _noticeTimer.Interval = durationMs;
                    _noticeTimer.Start();
                }
            }
            Invalidate();
        }

        private void ClearInlineNotice()
        {
            _noticeText = string.Empty;
            _noticeClickAction = NoticeClickAction.None;
            if (_noticeTimer != null) _noticeTimer.Stop();
        }

        private void NotifyFeedback(string message, Color accent)
        {
            if (Visible || _captureWasNormalVisible)
            {
                ShowInlineNotice(message, accent);
            }
            else
            {
                ToastForm.ShowToast(message, accent);
            }
        }

        public void RestoreFromTray()
        {
            _startHidden = false;
            Opacity = 1.0;
            Show();
            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
            }
            Activate();
            if (IsHandleCreated)
            {
                NativeMethods.SetForegroundWindow(Handle);
            }
            Invalidate();
        }

        private void ExitApplication()
        {
            _forceExit = true;
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
            }
            Application.Exit();
        }

        private void SaveCurrentPreferences()
        {
            UserPreferences prefs = new UserPreferences
            {
                KeepInBackground = _keepInBackground,
                WindowShadowCapture = _windowShadowCapture,
                QuickCopyOnly = _quickCopyOnly,
                AutoSave = _autoSave,
                AutoSaveDir = _autoSaveDir,
                Language = L10n.Current,
                HotkeyModifiers = _hotkeyModifiers,
                HotkeyVk = _hotkeyVk,
                HotkeyDisplay = _hotkeyDisplay
            };
            AppSettings.SaveAllPreferences(prefs);
        }

        private void ToggleWindowShadow()
        {
            _windowShadowCapture = !_windowShadowCapture;
            SaveCurrentPreferences();
            RefreshTrayTextsAndChecks();
            ShowInlineNotice(L10n.WindowShadowNotice(_windowShadowCapture), UiTheme.WeChatGreen);
            Invalidate();
        }

        private void ToggleKeepInBackground()
        {
            _keepInBackground = !_keepInBackground;
            SaveCurrentPreferences();
            RefreshTrayTextsAndChecks();
            ShowInlineNotice(L10n.KeepAliveNotice(_keepInBackground), UiTheme.WeChatGreen);
            Invalidate();
        }

        private void ToggleQuickCopy()
        {
            _quickCopyOnly = !_quickCopyOnly;
            SaveCurrentPreferences();
            RefreshTrayTextsAndChecks();
            ShowInlineNotice(L10n.QuickCopyNotice(_quickCopyOnly), UiTheme.WeChatGreen);
            Invalidate();
        }

        private void ToggleAutoSave()
        {
            if (_autoSave)
            {
                _autoSave = false;
                SaveCurrentPreferences();
                RefreshTrayTextsAndChecks();
                ShowInlineNotice(L10n.AutoSaveDisabledNotice, UiTheme.WeChatGreen);
                Invalidate();
                return;
            }

            if (!string.IsNullOrEmpty(_autoSaveDir))
            {
                string errorMsg;
                if (AppSettings.ValidateWritableFolder(_autoSaveDir, out errorMsg))
                {
                    _autoSave = true;
                    SaveCurrentPreferences();
                    RefreshTrayTextsAndChecks();
                    ShowInlineNotice(L10n.AutoSaveEnabledNotice, UiTheme.WeChatGreen);
                    Invalidate();
                    return;
                }
                else
                {
                    ShowInlineNotice(L10n.SaveDirInvalidNotice, UiTheme.AccentOrange);
                    ChooseAutoSaveDirectory(true);
                    return;
                }
            }

            ChooseAutoSaveDirectory(true);
        }

        private bool ChooseAutoSaveDirectory(bool enableAfterValidSelection)
        {
            IntPtr owner = (Visible && IsHandleCreated) ? Handle : IntPtr.Zero;
            string chosen = AppSettings.PickFolderDialog(owner, _autoSaveDir, L10n.FolderPickerTitle);
            if (string.IsNullOrEmpty(chosen))
            {
                if (enableAfterValidSelection)
                {
                    _autoSave = false;
                    SaveCurrentPreferences();
                    RefreshTrayTextsAndChecks();
                    Invalidate();
                }
                return false;
            }

            string errorMessage;
            if (!AppSettings.ValidateWritableFolder(chosen, out errorMessage))
            {
                if (enableAfterValidSelection)
                {
                    _autoSave = false;
                    SaveCurrentPreferences();
                    RefreshTrayTextsAndChecks();
                }
                ShowInlineNotice(errorMessage ?? L10n.ChosenDirNotWritableNotice, UiTheme.AccentRed);
                Invalidate();
                return false;
            }

            _autoSaveDir = Path.GetFullPath(chosen.Trim());
            if (enableAfterValidSelection)
            {
                _autoSave = true;
                ShowInlineNotice(L10n.AutoSaveEnabledNotice, UiTheme.WeChatGreen);
            }
            else
            {
                ShowInlineNotice(L10n.SaveDirUpdatedNotice, UiTheme.WeChatGreen);
            }

            SaveCurrentPreferences();
            RefreshTrayTextsAndChecks();
            Invalidate();
            return true;
        }

        private void OpenAutoSaveDirectory()
        {
            if (string.IsNullOrEmpty(_autoSaveDir))
            {
                ShowInlineNotice(L10n.DirNotFoundNotice, UiTheme.AccentOrange);
                return;
            }
            if (!Directory.Exists(_autoSaveDir))
            {
                ShowInlineNotice(L10n.DirNotFoundNotice, UiTheme.AccentRed);
                return;
            }
            try
            {
                System.Diagnostics.Process.Start("explorer.exe", string.Format("\"{0}\"", _autoSaveDir));
            }
            catch
            {
                ShowInlineNotice(L10n.DirNotFoundNotice, UiTheme.AccentRed);
            }
        }

        private void TriggerUpdateAction()
        {
            if (_checkingUpdate || _pullingUpdate) return;

            ClearInlineNotice();
            _checkingUpdate = true;
            Invalidate();

            ThreadPool.QueueUserWorkItem(_ =>
            {
                ReleaseInfo info;
                string err;
                bool ok = UpdateManager.CheckLatestRelease(out info, out err);

                try
                {
                    if (IsHandleCreated && !IsDisposed)
                    {
                        BeginInvoke(new Action(() =>
                        {
                            _checkingUpdate = false;
                            if (!ok)
                            {
                                ShowInlineNoticeCore(
                                    err ?? L10n.UpdateNetworkFailedNotice,
                                    UiTheme.AccentOrange,
                                    0,
                                    NoticeClickAction.RetryCheckUpdate);
                                return;
                            }

                            if (info != null && info.IsNewer)
                            {
                                _availableUpdate = info;
                                ClearInlineNotice();
                                Invalidate();
                            }
                            else
                            {
                                _availableUpdate = null;
                                ShowInlineNoticeCore(
                                    L10n.AlreadyLatestVersionNotice(UpdateManager.CurrentVersion),
                                    UiTheme.WeChatGreen,
                                    2600,
                                    NoticeClickAction.None);
                            }
                        }));
                    }
                }
                catch { }
            });
        }

        private void StartInlinePullUpdate()
        {
            if (_pullingUpdate || _availableUpdate == null) return;

            if (string.IsNullOrEmpty(_availableUpdate.WindowsDownloadUrl))
            {
                try { System.Diagnostics.Process.Start(_availableUpdate.HtmlUrl ?? UpdateManager.RepoReleasesPageUrl); } catch { }
                return;
            }

            ClearInlineNotice();
            _pullingUpdate = true;
            _pullProgressPct = 0;
            Invalidate();

            ReleaseInfo targetRelease = _availableUpdate;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                bool permDenied;
                string err;
                bool ok = UpdateManager.DownloadAndApplyUpdate(
                    targetRelease,
                    pct =>
                    {
                        try
                        {
                            if (IsHandleCreated && !IsDisposed)
                            {
                                BeginInvoke(new Action(() =>
                                {
                                    _pullProgressPct = pct;
                                    Invalidate();
                                }));
                            }
                        }
                        catch { }
                    },
                    out permDenied,
                    out err);

                try
                {
                    if (IsHandleCreated && !IsDisposed)
                    {
                        BeginInvoke(new Action(() =>
                        {
                            _pullingUpdate = false;
                            if (ok)
                            {
                                ExitApplication();
                            }
                            else
                            {
                                ShowInlineNoticeCore(
                                    err ?? L10n.UpdateDownloadFailedNotice,
                                    UiTheme.AccentOrange,
                                    0,
                                    permDenied ? NoticeClickAction.OpenReleasesWeb : NoticeClickAction.RetryPullUpdate);
                            }
                        }));
                    }
                }
                catch { }
            });
        }

        private void ToggleAutoStart()
        {
            bool target = !_autoStart;
            if (AppSettings.SetAutoStart(target))
            {
                _autoStart = target;
                RefreshTrayTextsAndChecks();
                ShowInlineNotice(L10n.AutoStartNotice(_autoStart), UiTheme.WeChatGreen);
            }
            else
            {
                _autoStart = AppSettings.IsAutoStartEnabled();
                RefreshTrayTextsAndChecks();
                ShowInlineNotice(L10n.AutoStartFailedNotice, UiTheme.AccentRed);
            }
            Invalidate();
        }

        private bool RegisterCurrentHotkey()
        {
            if (!IsHandleCreated) return false;
            NativeMethods.UnregisterHotKey(Handle, HOTKEY_ID_GENERAL);
            return NativeMethods.RegisterHotKey(Handle, HOTKEY_ID_GENERAL, _hotkeyModifiers, _hotkeyVk);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RegisterCurrentHotkey();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            NativeMethods.UnregisterHotKey(Handle, HOTKEY_ID_GENERAL);
            base.OnHandleDestroyed(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);

            if (_isLanguageMenuOpen && e.KeyCode == Keys.Escape)
            {
                _isLanguageMenuOpen = false;
                e.Handled = true;
                Invalidate();
                return;
            }

            if (_isRecordingHotkey)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                if (e.KeyCode == Keys.Escape)
                {
                    _isRecordingHotkey = false;
                    Invalidate();
                    return;
                }

                if (TryRecordHotkeyFromEvent(e))
                {
                    _isRecordingHotkey = false;
                    Invalidate();
                }
                return;
            }

            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                StartCaptureFlow(CaptureActionMode.None);
            }
        }

        private bool TryRecordHotkeyFromEvent(KeyEventArgs e)
        {
            Keys key = e.KeyCode;
            if (key == Keys.ControlKey || key == Keys.ShiftKey || key == Keys.Menu ||
                key == Keys.LWin || key == Keys.RWin || key == Keys.None)
            {
                return false;
            }

            uint mods = 0;
            System.Collections.Generic.List<string> parts = new System.Collections.Generic.List<string>();
            if (e.Control) { mods |= NativeMethods.MOD_CONTROL; parts.Add("Ctrl"); }
            if (e.Alt) { mods |= NativeMethods.MOD_ALT; parts.Add("Alt"); }
            if (e.Shift) { mods |= NativeMethods.MOD_SHIFT; parts.Add("Shift"); }

            bool isFuncKey = (key >= Keys.F1 && key <= Keys.F12);
            if (mods == 0 && !isFuncKey)
            {
                return false;
            }

            string keyLabel = FormatKeyLabel(key);
            if (string.IsNullOrEmpty(keyLabel))
            {
                return false;
            }
            parts.Add(keyLabel);
            string display = string.Join(" + ", parts.ToArray());
            uint vk = (uint)key;

            uint prevMods = _hotkeyModifiers;
            uint prevVk = _hotkeyVk;
            string prevDisp = _hotkeyDisplay;

            _hotkeyModifiers = mods;
            _hotkeyVk = vk;
            _hotkeyDisplay = display;

            if (IsHandleCreated && !RegisterCurrentHotkey())
            {
                _hotkeyModifiers = prevMods;
                _hotkeyVk = prevVk;
                _hotkeyDisplay = prevDisp;
                RegisterCurrentHotkey();
                ShowInlineNotice(L10n.HotkeyConflictNotice(display), UiTheme.AccentRed);
                return true;
            }

            SaveCurrentPreferences();
            RefreshTrayTextsAndChecks();
            ShowInlineNotice(L10n.HotkeyUpdatedNotice(_hotkeyDisplay), UiTheme.WeChatGreen);
            return true;
        }

        private static string FormatKeyLabel(Keys key)
        {
            if (key >= Keys.A && key <= Keys.Z) return key.ToString();
            if (key >= Keys.D0 && key <= Keys.D9) return ((int)(key - Keys.D0)).ToString();
            if (key >= Keys.F1 && key <= Keys.F12) return key.ToString();
            if (key == Keys.Space) return "Space";
            if (key == Keys.Oemtilde) return "`";
            if (key == Keys.OemMinus) return "-";
            if (key == Keys.Oemplus) return "=";
            return null;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (!_isCapturing && WindowState == FormWindowState.Minimized)
            {
                HideToTray();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_forceExit && e.CloseReason == CloseReason.UserClosing && _keepInBackground)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_SYSCOMMAND)
            {
                int cmd = (int)(m.WParam.ToInt64() & 0xFFF0);
                if (cmd == NativeMethods.SC_MINIMIZE)
                {
                    HideToTray();
                    return;
                }
            }
            else if (m.Msg == NativeMethods.WM_HOTKEY && !_isCapturing && !_isRecordingHotkey)
            {
                int id = m.WParam.ToInt32();
                if (id == HOTKEY_ID_GENERAL)
                {
                    StartCaptureFlow(CaptureActionMode.None);
                    return;
                }
            }
            else if (m.Msg == NativeMethods.WM_SETTINGCHANGE)
            {
                bool themeChanged = UiTheme.RefreshSystemTheme();
                if (_trayIcon != null)
                {
                    _trayIcon.Icon = AppIcon.GetTrayIcon();
                }
                if (themeChanged)
                {
                    BackColor = UiTheme.BgDark;
                    ForeColor = UiTheme.TextPrimary;
                    Invalidate();
                }
            }
            else if (Program.WM_SHOW_MAIN != 0 && (uint)m.Msg == Program.WM_SHOW_MAIN)
            {
                RestoreFromTray();
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left)
            {
                if (_isLanguageMenuOpen)
                {
                    _isLanguageMenuOpen = false;
                    Invalidate();
                }
                return;
            }

            Point pt = e.Location;

            // 1. Handle open Language Popup menu clicks first
            if (_isLanguageMenuOpen)
            {
                if (_btnLangRect.Contains(pt))
                {
                    _isLanguageMenuOpen = false;
                    Invalidate();
                    return;
                }
                if (_langPopupRect.Contains(pt))
                {
                    AppLanguage[] langs = AppLanguageExtensions.AllLanguages;
                    int rowH = UiTheme.S(28);
                    int padTop = UiTheme.S(6);
                    int idx = (pt.Y - (_langPopupRect.Y + padTop)) / rowH;
                    if (idx >= 0 && idx < langs.Length)
                    {
                        Rectangle rowRect = new Rectangle(
                            _langPopupRect.X + UiTheme.S(6),
                            _langPopupRect.Y + padTop + idx * rowH,
                            _langPopupRect.Width - UiTheme.S(12),
                            rowH);
                        if (rowRect.Contains(pt))
                        {
                            SwitchLanguage(langs[idx]);
                            return;
                        }
                    }
                    return;
                }

                // Clicked outside language popup -> dismiss popup
                _isLanguageMenuOpen = false;
                Invalidate();
            }

            if (_isRecordingHotkey && !_btnHotkeyBadgeRect.Contains(pt))
            {
                _isRecordingHotkey = false;
                Invalidate();
            }

            if (_btnLangRect.Contains(pt))
            {
                _isRecordingHotkey = false;
                _isLanguageMenuOpen = !_isLanguageMenuOpen;
                Invalidate();
                return;
            }
            if (_btnMinRect.Contains(pt))
            {
                HideToTray();
                return;
            }
            if (_btnCloseRect.Contains(pt))
            {
                if (_keepInBackground)
                {
                    HideToTray();
                }
                else
                {
                    ExitApplication();
                }
                return;
            }
            if (_headerDragRect.Contains(pt))
            {
                _draggingWindow = true;
                _dragStartPt = pt;
                return;
            }

            if (_btnHotkeyBadgeRect.Contains(pt))
            {
                _isRecordingHotkey = !_isRecordingHotkey;
                Invalidate();
                return;
            }
            if (_btnCaptureRect.Contains(pt))
            {
                _isRecordingHotkey = false;
                StartCaptureFlow(CaptureActionMode.None);
                return;
            }

            // Group 1: Capture & Save
            if (_chkWindowShadowRect.Contains(pt))
            {
                ToggleWindowShadow();
                return;
            }
            if (_chkQuickCopyRect.Contains(pt))
            {
                ToggleQuickCopy();
                return;
            }

            bool hasDir = !string.IsNullOrEmpty(_autoSaveDir);
            if (_btnChooseDirRect.Contains(pt))
            {
                ChooseAutoSaveDirectory(false);
                return;
            }
            if (hasDir && _btnOpenDirRect.Contains(pt))
            {
                OpenAutoSaveDirectory();
                return;
            }
            if (hasDir && _lblAutoSavePathRect.Contains(pt))
            {
                OpenAutoSaveDirectory();
                return;
            }
            if (_chkAutoSaveRect.Contains(pt) && pt.Y <= _chkAutoSaveRect.Y + UiTheme.S(34))
            {
                ToggleAutoSave();
                return;
            }

            // Group 2: System & Background
            if (_chkKeepAliveRect.Contains(pt))
            {
                ToggleKeepInBackground();
                return;
            }
            if (_chkAutoStartRect.Contains(pt))
            {
                ToggleAutoStart();
                return;
            }

            if (HandleBottomStatusMouseDown(pt))
            {
                return;
            }
        }

        private bool HandleBottomStatusMouseDown(Point pt)
        {
            if (_checkingUpdate || _pullingUpdate) return false;

            if (!string.IsNullOrEmpty(_noticeText))
            {
                if (_noticeClickAction != NoticeClickAction.None && _bottomStatusRowRect.Contains(pt))
                {
                    NoticeClickAction act = _noticeClickAction;
                    ClearInlineNotice();
                    if (act == NoticeClickAction.RetryCheckUpdate)
                    {
                        TriggerUpdateAction();
                    }
                    else if (act == NoticeClickAction.RetryPullUpdate)
                    {
                        StartInlinePullUpdate();
                    }
                    else if (act == NoticeClickAction.OpenReleasesWeb)
                    {
                        string url = (_availableUpdate != null && !string.IsNullOrEmpty(_availableUpdate.HtmlUrl))
                            ? _availableUpdate.HtmlUrl
                            : UpdateManager.RepoReleasesPageUrl;
                        try { System.Diagnostics.Process.Start(url); } catch { }
                        Invalidate();
                    }
                    return true;
                }
                return false;
            }

            if (_availableUpdate != null && _availableUpdate.IsNewer)
            {
                if (_lnkPullUpdateRect.Contains(pt))
                {
                    StartInlinePullUpdate();
                    return true;
                }
                if (_lnkDismissUpdateRect.Contains(pt))
                {
                    _availableUpdate = null;
                    Invalidate();
                    return true;
                }
                return false;
            }

            if (_lnkUpdateRect.Contains(pt))
            {
                TriggerUpdateAction();
                return true;
            }
            return false;
        }

        private bool IsBottomStatusClickableAt(Point pt)
        {
            if (_checkingUpdate || _pullingUpdate) return false;
            if (!string.IsNullOrEmpty(_noticeText))
            {
                return _noticeClickAction != NoticeClickAction.None && _bottomStatusRowRect.Contains(pt);
            }
            if (_availableUpdate != null && _availableUpdate.IsNewer)
            {
                return _lnkPullUpdateRect.Contains(pt) || _lnkDismissUpdateRect.Contains(pt);
            }
            return _lnkUpdateRect.Contains(pt);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _mousePos = e.Location;

            if (_draggingWindow)
            {
                Location = new Point(Left + e.X - _dragStartPt.X, Top + e.Y - _dragStartPt.Y);
                return;
            }

            if (_isLanguageMenuOpen)
            {
                bool inMenu = _langPopupRect.Contains(e.Location) || _btnLangRect.Contains(e.Location);
                Cursor = inMenu ? Cursors.Hand : Cursors.Default;
                Invalidate();
                return;
            }

            bool hasDir = !string.IsNullOrEmpty(_autoSaveDir);
            bool inAutoSaveTop = _chkAutoSaveRect.Contains(e.Location) && e.Location.Y <= _chkAutoSaveRect.Y + UiTheme.S(34);
            bool clickable = _btnLangRect.Contains(e.Location) ||
                             _btnMinRect.Contains(e.Location) ||
                             _btnCloseRect.Contains(e.Location) ||
                             _btnCaptureRect.Contains(e.Location) ||
                             _chkWindowShadowRect.Contains(e.Location) ||
                             _chkQuickCopyRect.Contains(e.Location) ||
                             _btnChooseDirRect.Contains(e.Location) ||
                             (hasDir && _btnOpenDirRect.Contains(e.Location)) ||
                             (hasDir && _lblAutoSavePathRect.Contains(e.Location)) ||
                             inAutoSaveTop ||
                             _chkKeepAliveRect.Contains(e.Location) ||
                             _chkAutoStartRect.Contains(e.Location) ||
                             IsBottomStatusClickableAt(e.Location);

            Cursor = clickable ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _mousePos = new Point(-1, -1);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _draggingWindow = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            Rectangle outer = new Rectangle(0, 0, Width - 1, Height - 1);
            using (SolidBrush bg = new SolidBrush(UiTheme.BgDark))
            using (Pen border = new Pen(UiTheme.BorderSubtle, 1f))
            {
                UiTheme.FillRoundedRect(g, bg, outer, UiTheme.S(12));
                UiTheme.DrawRoundedRect(g, border, outer, UiTheme.S(12));
            }

            // 1. Spacious 52px header: Centered "SpanShot" title (NO small app icon) + right [Globe] [Min] [Close]
            using (StringFormat sfCenter = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap
            })
            using (SolidBrush brandBrush = new SolidBrush(UiTheme.TextPrimary))
            {
                g.DrawString("SpanShot", _brandFont, brandBrush, _headerFullRect, sfCenter);
            }

            bool langHover = _btnLangRect.Contains(_mousePos) || _isLanguageMenuOpen;
            if (langHover)
            {
                using (SolidBrush lb = new SolidBrush(UiTheme.BgCardHover))
                {
                    UiTheme.FillRoundedRect(g, lb, _btnLangRect, UiTheme.S(6));
                }
            }
            UiTheme.DrawIconGlobe(g, _btnLangRect, langHover ? UiTheme.TextPrimary : UiTheme.TextSecondary);

            bool minHover = !_isLanguageMenuOpen && _btnMinRect.Contains(_mousePos);
            if (minHover)
            {
                using (SolidBrush hb = new SolidBrush(UiTheme.BgCardHover))
                {
                    UiTheme.FillRoundedRect(g, hb, _btnMinRect, UiTheme.S(6));
                }
            }
            using (Pen minPen = new Pen(minHover ? UiTheme.TextPrimary : UiTheme.TextSecondary, Math.Max(1.6f, 1.6f * UiTheme.DpiScale))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            })
            {
                int my = _btnMinRect.Y + _btnMinRect.Height / 2;
                int halfW = UiTheme.S(5);
                int mx = _btnMinRect.X + _btnMinRect.Width / 2;
                g.DrawLine(minPen, mx - halfW, my, mx + halfW, my);
            }

            bool closeHover = !_isLanguageMenuOpen && _btnCloseRect.Contains(_mousePos);
            if (closeHover)
            {
                using (SolidBrush cb = new SolidBrush(UiTheme.AccentRed))
                {
                    UiTheme.FillRoundedRect(g, cb, _btnCloseRect, UiTheme.S(6));
                }
            }
            using (Pen closePen = new Pen(closeHover ? Color.White : UiTheme.TextSecondary, Math.Max(1.6f, 1.6f * UiTheme.DpiScale))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            })
            {
                int r = UiTheme.S(4);
                int cx = _btnCloseRect.X + _btnCloseRect.Width / 2;
                int cy = _btnCloseRect.Y + _btnCloseRect.Height / 2;
                g.DrawLine(closePen, cx - r, cy - r, cx + r, cy + r);
                g.DrawLine(closePen, cx + r, cy - r, cx - r, cy + r);
            }

            // 2. Primary Capture Action Button + Interactive Hotkey Recorder Badge
            bool interactable = !_isLanguageMenuOpen;
            string hkText = _isRecordingHotkey ? L10n.PressKeysPrompt : _hotkeyDisplay;
            Font hkFont = _isRecordingHotkey ? _hotkeyRecFont : _hotkeyFont;
            int badgeTextW = (int)Math.Ceiling(g.MeasureString(hkText, hkFont).Width);
            int badgeW = Math.Max(UiTheme.S(72), Math.Min(UiTheme.S(136), badgeTextW + UiTheme.S(18)));
            int badgeH = UiTheme.S(26);
            _btnHotkeyBadgeRect = new Rectangle(
                _btnCaptureRect.Right - UiTheme.S(12) - badgeW,
                _btnCaptureRect.Y + (_btnCaptureRect.Height - badgeH) / 2,
                badgeW,
                badgeH);

            bool badgeHover = interactable && _btnHotkeyBadgeRect.Contains(_mousePos);
            bool captureHover = interactable && _btnCaptureRect.Contains(_mousePos) && !badgeHover;
            DrawCaptureButton(g, _btnCaptureRect, _btnHotkeyBadgeRect, L10n.StartCapture, hkText, captureHover, badgeHover, _isRecordingHotkey);

            // 3. Group 1: 「截图与保存」
            DrawSectionHeader(g, _lblCaptureSectionRect, L10n.SectionCaptureAndSave);
            DrawCardSurface(g, _captureCardRect);

            DrawToggleRow(
                g,
                _chkWindowShadowRect,
                L10n.WindowShadowLabel,
                L10n.WindowShadowHint,
                _windowShadowCapture,
                interactable && _chkWindowShadowRect.Contains(_mousePos));

            DrawCardDivider(g, _captureCardRect, _chkQuickCopyRect.Top);

            DrawToggleRow(
                g,
                _chkQuickCopyRect,
                L10n.QuickCopyLabel,
                L10n.QuickCopyHint,
                _quickCopyOnly,
                interactable && _chkQuickCopyRect.Contains(_mousePos));

            DrawCardDivider(g, _captureCardRect, _chkAutoSaveRect.Top);

            DrawAutoSaveRow(g, interactable);

            // 4. Group 2: 「系统与后台」 (Clean 2 rows without right hints)
            DrawSectionHeader(g, _lblSystemSectionRect, L10n.SectionSystemAndBg);
            DrawCardSurface(g, _systemCardRect);

            DrawToggleRow(
                g,
                _chkKeepAliveRect,
                L10n.KeepAliveLabel,
                null,
                _keepInBackground,
                interactable && _chkKeepAliveRect.Contains(_mousePos));

            DrawCardDivider(g, _systemCardRect, _chkAutoStartRect.Top);

            DrawToggleRow(
                g,
                _chkAutoStartRect,
                L10n.AutoStartLabel,
                null,
                _autoStart,
                interactable && _chkAutoStartRect.Contains(_mousePos));

            // 5. Bottom Status / Update Check Area (strictly inside window bounds)
            DrawBottomStatusArea(g, interactable);

            // 6. Top-most in-window Language Selector Popup Overlay (right-aligned inside window bounds)
            if (_isLanguageMenuOpen)
            {
                DrawLanguagePopupOverlay(g);
            }
        }

        private void DrawSectionHeader(Graphics g, Rectangle rect, string text)
        {
            Color col = Color.FromArgb(230, UiTheme.TextSecondary.R, UiTheme.TextSecondary.G, UiTheme.TextSecondary.B);
            using (SolidBrush b = new SolidBrush(col))
            using (StringFormat sf = new StringFormat
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap,
                Trimming = StringTrimming.EllipsisCharacter
            })
            {
                g.DrawString(text, _sectionFont, b, rect, sf);
            }
        }

        private static void DrawCardSurface(Graphics g, Rectangle rect)
        {
            int r = UiTheme.S(10);
            Color stroke = Color.FromArgb(
                UiTheme.IsDarkMode ? 145 : 190,
                UiTheme.BorderSubtle.R,
                UiTheme.BorderSubtle.G,
                UiTheme.BorderSubtle.B);
            using (SolidBrush fill = new SolidBrush(UiTheme.BgCard))
            using (Pen pen = new Pen(stroke, 1f))
            {
                UiTheme.FillRoundedRect(g, fill, rect, r);
                UiTheme.DrawRoundedRect(g, pen, rect, r);
            }
        }

        private static void DrawCardDivider(Graphics g, Rectangle cardRect, int y)
        {
            Color divCol = Color.FromArgb(
                UiTheme.IsDarkMode ? 140 : 168,
                UiTheme.DividerColor.R,
                UiTheme.DividerColor.G,
                UiTheme.DividerColor.B);
            using (Pen p = new Pen(divCol, 1f))
            {
                g.DrawLine(p, cardRect.Left + UiTheme.S(14), y, cardRect.Right - UiTheme.S(14), y);
            }
        }

        private void DrawCaptureButton(
            Graphics g,
            Rectangle rect,
            Rectangle badgeRect,
            string label,
            string hotkey,
            bool btnHovered,
            bool badgeHovered,
            bool recording)
        {
            Color bg = btnHovered ? UiTheme.Lighten(UiTheme.WeChatGreen, 14) : UiTheme.WeChatGreen;
            using (SolidBrush b = new SolidBrush(bg))
            {
                UiTheme.FillRoundedRect(g, b, rect, UiTheme.S(10));
            }

            int availTextW = Math.Max(UiTheme.S(80), badgeRect.Left - (rect.X + UiTheme.S(16)) - UiTheme.S(8));
            Rectangle textRect = new Rectangle(rect.X + UiTheme.S(16), rect.Y, availTextW, rect.Height);
            using (StringFormat sf = new StringFormat
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap,
                Trimming = StringTrimming.EllipsisCharacter
            })
            {
                g.DrawString(label, _actionFont, Brushes.White, textRect, sf);
            }

            Color badgeBg = recording
                ? UiTheme.AccentOrange
                : (badgeHovered ? Color.FromArgb(95, 0, 0, 0) : Color.FromArgb(48, 0, 0, 0));
            using (SolidBrush bb = new SolidBrush(badgeBg))
            {
                UiTheme.FillRoundedRect(g, bb, badgeRect, UiTheme.S(6));
            }
            if (recording || badgeHovered)
            {
                Color strokeCol = recording ? Color.White : Color.FromArgb(115, 255, 255, 255);
                using (Pen bp = new Pen(strokeCol, 1f))
                {
                    UiTheme.DrawRoundedRect(g, bp, badgeRect, UiTheme.S(6));
                }
            }

            using (SolidBrush fg = new SolidBrush(recording ? Color.Black : Color.White))
            using (StringFormat sfCenter = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap,
                Trimming = StringTrimming.EllipsisCharacter
            })
            {
                g.DrawString(hotkey, recording ? _hotkeyRecFont : _hotkeyFont, fg, badgeRect, sfCenter);
            }
        }

        private void DrawToggleRow(
            Graphics g,
            Rectangle rect,
            string label,
            string rightHint,
            bool isChecked,
            bool hovered)
        {
            int swW = UiTheme.S(32);
            int swH = UiTheme.S(18);
            Rectangle swRect = new Rectangle(
                rect.Right - swW,
                rect.Y + (rect.Height - swH) / 2,
                swW,
                swH);

            int maxAvailW = swRect.Left - rect.Left - UiTheme.S(8);
            int measuredTitleW = TextRenderer.MeasureText(
                label ?? string.Empty,
                _optionFont,
                new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width + UiTheme.S(6);
            int titleW = Math.Min(maxAvailW, measuredTitleW);
            Rectangle lblRect = new Rectangle(rect.X, rect.Y, titleW, rect.Height);

            using (SolidBrush tb = new SolidBrush(UiTheme.TextPrimary))
            using (StringFormat sfLeft = new StringFormat
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap,
                Trimming = StringTrimming.EllipsisCharacter
            })
            {
                g.DrawString(label, _optionFont, tb, lblRect, sfLeft);
            }

            if (!string.IsNullOrEmpty(rightHint))
            {
                int hintX = lblRect.Right + UiTheme.S(4);
                int hintW = swRect.Left - UiTheme.S(8) - hintX;
                if (hintW >= UiTheme.S(32))
                {
                    Rectangle hintRect = new Rectangle(hintX, rect.Y, hintW, rect.Height);
                    Color hintCol = Color.FromArgb(
                        hovered ? 242 : 198,
                        UiTheme.TextSecondary.R,
                        UiTheme.TextSecondary.G,
                        UiTheme.TextSecondary.B);
                    using (SolidBrush hb = new SolidBrush(hintCol))
                    using (StringFormat sfRight = new StringFormat
                    {
                        Alignment = StringAlignment.Far,
                        LineAlignment = StringAlignment.Center,
                        FormatFlags = StringFormatFlags.NoWrap,
                        Trimming = StringTrimming.EllipsisCharacter
                    })
                    {
                        g.DrawString(rightHint, _hintFont, hb, hintRect, sfRight);
                    }
                }
            }

            UiTheme.DrawToggleSwitch(g, swRect, isChecked, hovered);
        }

        private void DrawAutoSaveRow(Graphics g, bool interactable)
        {
            Rectangle rowRect = _chkAutoSaveRect;
            int topLineH = UiTheme.S(34);
            int swW = UiTheme.S(32);
            int swH = UiTheme.S(18);
            Rectangle swRect = new Rectangle(
                rowRect.Right - swW,
                rowRect.Y + (topLineH - swH) / 2,
                swW,
                swH);

            bool hasSaveDir = !string.IsNullOrEmpty(_autoSaveDir);
            string changeText = hasSaveDir ? L10n.BtnChangeDir : L10n.BtnSelectDir;
            string openText = L10n.BtnOpenDir;

            int changeBtnW = Math.Max(UiTheme.S(48), (int)Math.Ceiling(g.MeasureString(changeText, _dirBtnFont).Width) + UiTheme.S(16));
            int openBtnW = Math.Max(UiTheme.S(48), (int)Math.Ceiling(g.MeasureString(openText, _dirBtnFont).Width) + UiTheme.S(16));
            int dirBtnH = UiTheme.S(20);
            int dirBtnY = rowRect.Y + (topLineH - dirBtnH) / 2;

            _btnChooseDirRect = new Rectangle(swRect.Left - UiTheme.S(8) - changeBtnW, dirBtnY, changeBtnW, dirBtnH);
            _btnOpenDirRect = hasSaveDir
                ? new Rectangle(_btnChooseDirRect.Left - UiTheme.S(6) - openBtnW, dirBtnY, openBtnW, dirBtnH)
                : Rectangle.Empty;

            bool chooseHover = interactable && _btnChooseDirRect.Contains(_mousePos);
            bool openHover = interactable && hasSaveDir && _btnOpenDirRect.Contains(_mousePos);
            bool pathHover = interactable && hasSaveDir && !chooseHover && !openHover && _lblAutoSavePathRect.Contains(_mousePos);
            bool mainRowHover = interactable &&
                                rowRect.Contains(_mousePos) &&
                                _mousePos.Y <= rowRect.Y + topLineH &&
                                !chooseHover && !openHover && !pathHover;

            int rightActionLeft = hasSaveDir ? _btnOpenDirRect.Left : _btnChooseDirRect.Left;
            int titleW = Math.Max(UiTheme.S(54), rightActionLeft - rowRect.Left - UiTheme.S(6));
            Rectangle titleRect = new Rectangle(rowRect.X, rowRect.Y, titleW, topLineH);

            using (SolidBrush tb = new SolidBrush(UiTheme.TextPrimary))
            using (StringFormat sfLeft = new StringFormat
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap,
                Trimming = StringTrimming.EllipsisCharacter
            })
            {
                g.DrawString(L10n.AutoSaveLabel, _optionFont, tb, titleRect, sfLeft);
            }

            if (hasSaveDir)
            {
                DrawSmallDirButton(g, _btnOpenDirRect, openText, openHover);
            }
            DrawSmallDirButton(g, _btnChooseDirRect, changeText, chooseHover);
            UiTheme.DrawToggleSwitch(g, swRect, _autoSave, mainRowHover);

            Rectangle noteRect = new Rectangle(rowRect.X, rowRect.Y + topLineH - UiTheme.S(1), rowRect.Width, UiTheme.S(21));
            if (!hasSaveDir)
            {
                _lblAutoSavePathRect = Rectangle.Empty;
                Color noteCol = Color.FromArgb(198, UiTheme.TextSecondary.R, UiTheme.TextSecondary.G, UiTheme.TextSecondary.B);
                using (SolidBrush nb = new SolidBrush(noteCol))
                using (StringFormat sfNote = new StringFormat
                {
                    Alignment = StringAlignment.Near,
                    LineAlignment = StringAlignment.Center,
                    FormatFlags = StringFormatFlags.NoWrap,
                    Trimming = StringTrimming.EllipsisCharacter
                })
                {
                    g.DrawString(L10n.AutoSaveNoDirNote, _subNoteFont, nb, noteRect, sfNote);
                }
            }
            else
            {
                _lblAutoSavePathRect = noteRect;
                DrawFolderPathLine(g, noteRect, _autoSaveDir, pathHover);
            }
        }

        private void DrawSmallDirButton(Graphics g, Rectangle rect, string text, bool hovered)
        {
            Color fill = hovered ? UiTheme.BgCardHover : UiTheme.BgDark;
            Color borderCol = hovered ? UiTheme.WeChatGreen : UiTheme.BorderSubtle;
            Color fg = hovered ? UiTheme.TextPrimary : UiTheme.TextSecondary;

            using (SolidBrush b = new SolidBrush(fill))
            using (Pen p = new Pen(borderCol, 1f))
            using (SolidBrush tb = new SolidBrush(fg))
            using (StringFormat sf = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap
            })
            {
                UiTheme.FillRoundedRect(g, b, rect, UiTheme.S(5));
                UiTheme.DrawRoundedRect(g, p, rect, UiTheme.S(5));
                g.DrawString(text, _dirBtnFont, tb, rect, sf);
            }
        }

        private void DrawFolderPathLine(Graphics g, Rectangle rowRect, string folderPath, bool hovered)
        {
            Color col = hovered ? UiTheme.WeChatGreen : Color.FromArgb(218, UiTheme.TextSecondary.R, UiTheme.TextSecondary.G, UiTheme.TextSecondary.B);

            // For CJK languages (zh-Hans, zh-Hant, ja, ko), apply optical ink-centroid alignment between CJK prefix and Latin path
            if (L10n.Current.IsCjk())
            {
                string cjkWord = L10n.AutoSaveDirPrefixWord.Replace(":", "").Trim();
                if (!_cachedPathOpticalDy.HasValue || !_cachedOpticalLang.HasValue || _cachedOpticalLang.Value != L10n.Current)
                {
                    float cjkRel;
                    _cachedPathOpticalDy = ComputeInkMidpointOffset(_subNoteFont, cjkWord, @"C:\Users\SpanShot", out cjkRel);
                    _cachedCjkCenterRelDy = cjkRel;
                    _cachedOpticalLang = L10n.Current;
                }

                StringFormat sfTypo = StringFormat.GenericTypographic;
                int prefixW = (int)Math.Ceiling(g.MeasureString(cjkWord, _subNoteFont, 400, sfTypo).Width);
                int colonSpaceW = UiTheme.S(9);

                using (SolidBrush b = new SolidBrush(col))
                using (StringFormat sfPrefix = new StringFormat
                {
                    Alignment = StringAlignment.Near,
                    LineAlignment = StringAlignment.Center,
                    FormatFlags = StringFormatFlags.NoWrap
                })
                using (StringFormat sfPath = new StringFormat
                {
                    Alignment = StringAlignment.Near,
                    LineAlignment = StringAlignment.Center,
                    FormatFlags = StringFormatFlags.NoWrap,
                    Trimming = StringTrimming.EllipsisPath
                })
                {
                    RectangleF prefixRect = new RectangleF(rowRect.X, rowRect.Y, prefixW + UiTheme.S(8), rowRect.Height);
                    g.DrawString(cjkWord, _subNoteFont, b, prefixRect, sfPrefix);

                    float dotRadius = Math.Max(0.95f, 0.95f * UiTheme.DpiScale);
                    float colonCenterX = rowRect.X + prefixW + UiTheme.S(5);
                    float cjkCenterY = rowRect.Y + rowRect.Height * 0.5f + _cachedCjkCenterRelDy;
                    float dotOffset = Math.Max(2.2f, 2.3f * UiTheme.DpiScale);
                    g.FillEllipse(b, colonCenterX - dotRadius, cjkCenterY - dotOffset - dotRadius, dotRadius * 2f, dotRadius * 2f);
                    g.FillEllipse(b, colonCenterX - dotRadius, cjkCenterY + dotOffset - dotRadius, dotRadius * 2f, dotRadius * 2f);

                    float pathX = rowRect.X + prefixW + colonSpaceW;
                    RectangleF pathRect = new RectangleF(
                        pathX,
                        rowRect.Y + _cachedPathOpticalDy.Value,
                        Math.Max(10f, rowRect.Right - pathX),
                        rowRect.Height);
                    g.DrawString(folderPath, _subNoteFont, b, pathRect, sfPath);
                }
                return;
            }

            // Non-CJK languages (en, fr, de, es, pt, ru): natural shared Latin/Cyrillic baseline + EllipsisPath
            string prefix = L10n.AutoSaveDirPrefixWord;
            int latPrefixW = (int)Math.Ceiling(g.MeasureString(prefix, _subNoteFont, 400, StringFormat.GenericTypographic).Width) + UiTheme.S(3);
            using (SolidBrush b = new SolidBrush(col))
            using (StringFormat sfLeft = new StringFormat
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap
            })
            using (StringFormat sfPath = new StringFormat
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap,
                Trimming = StringTrimming.EllipsisPath
            })
            {
                g.DrawString(prefix, _subNoteFont, b, new RectangleF(rowRect.X, rowRect.Y, latPrefixW + UiTheme.S(8), rowRect.Height), sfLeft);
                float pathX = rowRect.X + latPrefixW;
                g.DrawString(folderPath, _subNoteFont, b, new RectangleF(pathX, rowRect.Y, Math.Max(10f, rowRect.Right - pathX), rowRect.Height), sfPath);
            }
        }

        private static float ComputeInkMidpointOffset(Font font, string cjkSample, string latinSample, out float cjkRelFromRectCenter)
        {
            const int boxH = 72;
            float cjkCentroid = MeasureGlyphInkCentroidY(font, cjkSample, boxH);
            float latinCentroid = MeasureGlyphInkCentroidY(font, latinSample, boxH);
            cjkRelFromRectCenter = (cjkCentroid > 0f) ? (cjkCentroid - boxH * 0.5f) : 0f;
            if (cjkCentroid < 0f || latinCentroid < 0f) return 0f;
            return cjkCentroid - latinCentroid;
        }

        private static float MeasureGlyphInkCentroidY(Font font, string sample, int h)
        {
            const int w = 520;
            using (Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                using (StringFormat sf = new StringFormat
                {
                    Alignment = StringAlignment.Near,
                    LineAlignment = StringAlignment.Center,
                    FormatFlags = StringFormatFlags.NoWrap
                })
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.White);
                    g.DrawString(sample, font, Brushes.Black, new RectangleF(8f, 0f, w - 16f, h), sf);
                }

                double weightedSumY = 0.0;
                double totalWeight = 0.0;
                BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    int stride = Math.Abs(bd.Stride);
                    byte[] raw = new byte[stride * h];
                    System.Runtime.InteropServices.Marshal.Copy(bd.Scan0, raw, 0, raw.Length);
                    for (int y = 0; y < h; y++)
                    {
                        int rowOff = y * stride;
                        for (int x = 0; x < w; x++)
                        {
                            int darkness = 255 - raw[rowOff + x * 4];
                            if (darkness > 12)
                            {
                                weightedSumY += y * darkness;
                                totalWeight += darkness;
                            }
                        }
                    }
                }
                finally
                {
                    bmp.UnlockBits(bd);
                }

                if (totalWeight <= 0.0) return -1f;
                return (float)(weightedSumY / totalWeight);
            }
        }

        private void DrawBottomStatusArea(Graphics g, bool interactable)
        {
            _lnkUpdateRect = Rectangle.Empty;
            _lnkPullUpdateRect = Rectangle.Empty;
            _lnkDismissUpdateRect = Rectangle.Empty;

            using (StringFormat sfCenter = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap,
                Trimming = StringTrimming.EllipsisCharacter
            })
            {
                if (_pullingUpdate && _availableUpdate != null)
                {
                    string dlText = L10n.PullingUpdate(_availableUpdate.NormalizedVersion, _pullProgressPct);
                    using (SolidBrush lb = new SolidBrush(UiTheme.LinkBlue))
                    {
                        g.DrawString(dlText, _subNoteFont, lb, _bottomStatusRowRect, sfCenter);
                    }

                    int barW = UiTheme.S(160);
                    int barH = UiTheme.S(3);
                    Rectangle barTrack = new Rectangle((Width - barW) / 2, _bottomStatusRowRect.Bottom, barW, barH);
                    int fillW = Math.Max(UiTheme.S(6), (barW * _pullProgressPct) / 100);
                    using (SolidBrush trackBrush = new SolidBrush(UiTheme.BgCard))
                    using (SolidBrush fillBrush = new SolidBrush(UiTheme.LinkBlue))
                    {
                        UiTheme.FillRoundedRect(g, trackBrush, barTrack, UiTheme.S(2));
                        UiTheme.FillRoundedRect(g, fillBrush, new Rectangle(barTrack.X, barTrack.Y, fillW, barH), UiTheme.S(2));
                    }
                    return;
                }

                if (_checkingUpdate)
                {
                    using (SolidBrush sb = new SolidBrush(UiTheme.TextSecondary))
                    {
                        g.DrawString(L10n.CheckingUpdate, _subNoteFont, sb, _bottomStatusRowRect, sfCenter);
                    }
                    return;
                }

                if (!string.IsNullOrEmpty(_noticeText))
                {
                    bool clickable = interactable && _noticeClickAction != NoticeClickAction.None;
                    bool hovered = clickable && _bottomStatusRowRect.Contains(_mousePos);
                    Color col = hovered ? UiTheme.Lighten(_noticeColor, UiTheme.IsDarkMode ? 22 : -22) : _noticeColor;
                    using (SolidBrush nb = new SolidBrush(col))
                    {
                        g.DrawString(_noticeText, _subNoteFont, nb, _bottomStatusRowRect, sfCenter);
                    }
                    return;
                }

                if (_availableUpdate != null && _availableUpdate.IsNewer)
                {
                    string prefix = L10n.NewVersionFoundPrefix(_availableUpdate.NormalizedVersion);
                    string actionText = string.IsNullOrEmpty(_availableUpdate.WindowsDownloadUrl) ? L10n.GoToDownload : L10n.PullUpdateNow;
                    string dismissText = L10n.IgnoreUpdate;

                    StringFormat sfTypo = StringFormat.GenericTypographic;
                    int wPrefix = (int)Math.Ceiling(g.MeasureString(prefix, _subNoteFont, 1000, sfTypo).Width);
                    int dotGap = UiTheme.S(4);
                    int wAction = (int)Math.Ceiling(g.MeasureString(actionText, _subNoteFont, 1000, sfTypo).Width);
                    int gap = UiTheme.S(10);
                    int wDismiss = (int)Math.Ceiling(g.MeasureString(dismissText, _subNoteFont, 1000, sfTypo).Width);
                    int textH = (int)Math.Ceiling(g.MeasureString("Ag测", _subNoteFont, 200, sfTypo).Height);
                    int totalW = wPrefix + dotGap + wAction + gap + wDismiss;

                    int startX = Math.Max(_bottomStatusRowRect.X, (Width - totalW) / 2);
                    int rowY = _bottomStatusRowRect.Y;
                    int rowH = _bottomStatusRowRect.Height;
                    float drawY = rowY + (rowH - textH) / 2f;

                    int actionX = startX + wPrefix + dotGap;
                    int dismissX = actionX + wAction + gap;
                    _lnkPullUpdateRect = new Rectangle(actionX - UiTheme.S(2), rowY, wAction + UiTheme.S(4), rowH);
                    _lnkDismissUpdateRect = new Rectangle(dismissX - UiTheme.S(2), rowY, wDismiss + UiTheme.S(4), rowH);

                    bool pullHover = interactable && _lnkPullUpdateRect.Contains(_mousePos);
                    bool dismissHover = interactable && _lnkDismissUpdateRect.Contains(_mousePos);

                    Color pullCol = pullHover
                        ? UiTheme.Lighten(UiTheme.LinkBlue, UiTheme.IsDarkMode ? 24 : -24)
                        : UiTheme.LinkBlue;
                    Color dismissCol = dismissHover ? UiTheme.TextPrimary : UiTheme.TextSecondary;

                    using (SolidBrush bPrefix = new SolidBrush(UiTheme.TextPrimary))
                    using (SolidBrush bPull = new SolidBrush(pullCol))
                    using (SolidBrush bDismiss = new SolidBrush(dismissCol))
                    {
                        g.DrawString(prefix, _subNoteFont, bPrefix, new PointF(startX, drawY), sfTypo);
                        g.DrawString(actionText, _subNoteFont, bPull, new PointF(actionX, drawY), sfTypo);
                        g.DrawString(dismissText, _subNoteFont, bDismiss, new PointF(dismissX, drawY), sfTypo);
                    }
                    return;
                }

                string checkText = L10n.CheckUpdate;
                int cw = Math.Min(_bottomStatusRowRect.Width, (int)Math.Ceiling(g.MeasureString(checkText, _subNoteFont).Width) + UiTheme.S(16));
                _lnkUpdateRect = new Rectangle(
                    _bottomStatusRowRect.X + (_bottomStatusRowRect.Width - cw) / 2,
                    _bottomStatusRowRect.Y,
                    cw,
                    _bottomStatusRowRect.Height);

                bool linkHover = interactable && _lnkUpdateRect.Contains(_mousePos);
                Color linkColor = linkHover
                    ? UiTheme.Lighten(UiTheme.LinkBlue, UiTheme.IsDarkMode ? 24 : -24)
                    : UiTheme.LinkBlue;
                using (SolidBrush lb = new SolidBrush(linkColor))
                {
                    g.DrawString(checkText, _subNoteFont, lb, _bottomStatusRowRect, sfCenter);
                }
            }
        }

        private void DrawLanguagePopupOverlay(Graphics g)
        {
            Rectangle popup = _langPopupRect;
            int r = UiTheme.S(10);

            // Soft layered elevation shadow (strictly inside window bounds)
            for (int i = 3; i >= 1; i--)
            {
                int spread = UiTheme.S(i * 2);
                int dy = UiTheme.S(i + 1);
                Rectangle shRect = new Rectangle(
                    popup.X - spread / 2,
                    popup.Y + dy - spread / 2,
                    popup.Width + spread,
                    popup.Height + spread);
                int alpha = UiTheme.IsDarkMode ? (32 - i * 7) : (16 - i * 3);
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(Math.Max(4, alpha), 0, 0, 0)))
                {
                    UiTheme.FillRoundedRect(g, sb, shRect, r + spread / 2);
                }
            }

            Color popupBg = UiTheme.ToolbarBg;
            using (SolidBrush bg = new SolidBrush(popupBg))
            using (Pen border = new Pen(UiTheme.BorderSubtle, 1f))
            {
                UiTheme.FillRoundedRect(g, bg, popup, r);
                UiTheme.DrawRoundedRect(g, border, popup, r);
            }

            AppLanguage[] langs = AppLanguageExtensions.AllLanguages;
            int rowH = UiTheme.S(28);
            int padTop = UiTheme.S(6);
            int padSide = UiTheme.S(6);

            using (StringFormat sfLeft = new StringFormat
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap
            })
            {
                for (int i = 0; i < langs.Length; i++)
                {
                    AppLanguage lang = langs[i];
                    Rectangle rowRect = new Rectangle(
                        popup.X + padSide,
                        popup.Y + padTop + i * rowH,
                        popup.Width - padSide * 2,
                        rowH);

                    bool selected = (lang == L10n.Current);
                    bool hovered = rowRect.Contains(_mousePos);

                    if (hovered)
                    {
                        Color hoverFill = Color.FromArgb(
                            UiTheme.IsDarkMode ? 56 : 30,
                            UiTheme.WeChatGreen.R,
                            UiTheme.WeChatGreen.G,
                            UiTheme.WeChatGreen.B);
                        using (SolidBrush hb = new SolidBrush(hoverFill))
                        {
                            UiTheme.FillRoundedRect(g, hb, rowRect, UiTheme.S(6));
                        }
                    }

                    if (selected)
                    {
                        float u = UiTheme.DpiScale;
                        float cx = rowRect.X + 13f * u;
                        float cy = rowRect.Y + rowRect.Height / 2f;
                        using (Pen cp = new Pen(UiTheme.WeChatGreen, Math.Max(1.6f, 1.8f * u))
                        {
                            StartCap = LineCap.Round,
                            EndCap = LineCap.Round,
                            LineJoin = LineJoin.Round
                        })
                        {
                            g.DrawLines(cp, new PointF[]
                            {
                                new PointF(cx - 4.0f * u, cy + 0.4f * u),
                                new PointF(cx - 1.0f * u, cy + 3.4f * u),
                                new PointF(cx + 4.5f * u, cy - 3.0f * u)
                            });
                        }
                    }

                    Rectangle textRect = new Rectangle(
                        rowRect.X + UiTheme.S(25),
                        rowRect.Y,
                        rowRect.Width - UiTheme.S(30),
                        rowRect.Height);
                    Font itemFont = selected ? _langItemBoldFont : _langItemFont;
                    Color itemColor = selected ? UiTheme.WeChatGreen : UiTheme.TextPrimary;
                    using (SolidBrush tb = new SolidBrush(itemColor))
                    {
                        g.DrawString(lang.GetDisplayName(), itemFont, tb, textRect, sfLeft);
                    }
                }
            }
        }

        private void CopyAndOptionalAutoSave(Bitmap bmp, string tag)
        {
            if (bmp == null) return;
            UiTheme.CopyBitmapToClipboard(bmp);

            if (_autoSave)
            {
                string savedPath;
                if (AppSettings.TryAutoSaveBitmap(bmp, _autoSaveDir, tag, out savedPath))
                {
                    NotifyFeedback(L10n.CopiedAndAutoSaved(bmp.Width, bmp.Height), UiTheme.WeChatGreen);
                }
                else
                {
                    _autoSave = false;
                    SaveCurrentPreferences();
                    RefreshTrayTextsAndChecks();
                    Invalidate();
                    NotifyFeedback(L10n.CopiedButAutoSaveFailed, UiTheme.AccentRed);
                }
            }
            else
            {
                NotifyFeedback(L10n.CopiedToClipboardSize(bmp.Width, bmp.Height), UiTheme.WeChatGreen);
            }
        }

        private void OpenPreviewAndOptionalAutoSave(Bitmap bmp, string titleTag, string fileTag)
        {
            if (bmp == null) return;
            using (ResultPreviewForm editor = new ResultPreviewForm(bmp, titleTag, _autoSaveDir))
            {
                editor.ShowDialog();
                if (_autoSave && !editor.ManuallySaved && editor.WorkingBitmap != null)
                {
                    string savedPath;
                    if (AppSettings.TryAutoSaveBitmap(editor.WorkingBitmap, _autoSaveDir, fileTag, out savedPath))
                    {
                        NotifyFeedback(editor.ConfirmedCopy ? L10n.CopiedAndAutoSavedShort : L10n.AutoSavedShort, UiTheme.WeChatGreen);
                    }
                    else
                    {
                        _autoSave = false;
                        SaveCurrentPreferences();
                        RefreshTrayTextsAndChecks();
                        Invalidate();
                        NotifyFeedback(L10n.DirNotWritableAutoSaveDisabled, UiTheme.AccentRed);
                    }
                }
                else if (!editor.ManuallySaved && editor.ConfirmedCopy)
                {
                    NotifyFeedback(L10n.CopiedToClipboardShort, UiTheme.WeChatGreen);
                }
            }
        }

        private void SaveBitmapDialog(Bitmap bmp, string tag)
        {
            if (bmp == null) return;
            UiTheme.CopyBitmapToClipboard(bmp);

            using (SaveFileDialog sfd = new SaveFileDialog())
            {
                sfd.Filter = L10n.SaveFileFilter;
                sfd.DefaultExt = "png";
                if (!string.IsNullOrEmpty(_autoSaveDir) && Directory.Exists(_autoSaveDir))
                {
                    sfd.InitialDirectory = _autoSaveDir;
                }
                sfd.FileName = string.Format("SpanShot_{0}_{1:yyyyMMdd_HHmmss}.png", tag, DateTime.Now);
                if (sfd.ShowDialog() == DialogResult.OK)
                {
                    UiTheme.SaveBitmapToFile(bmp, sfd.FileName);
                    NotifyFeedback(L10n.SavedShort, UiTheme.WeChatGreen);
                }
            }
        }

        private void StartCaptureFlow(CaptureActionMode presetMode = CaptureActionMode.None)
        {
            if (_isCapturing) return;
            _isCapturing = true;
            _isLanguageMenuOpen = false;
            _isRecordingHotkey = false;

            bool wasNormalVisible = Visible && WindowState != FormWindowState.Minimized;
            bool wasMainFocused = wasNormalVisible && IsHandleCreated && (NativeMethods.GetForegroundWindow() == Handle);
            _captureWasNormalVisible = wasNormalVisible;
            if (wasNormalVisible)
            {
                Hide();
                Application.DoEvents();
                Thread.Sleep(80);
            }

            try
            {
                Rectangle selectedRect;
                CaptureActionMode chosenAction;
                Bitmap inlineAnnotatedBmp = null;
                bool capturedWithShadow = false;

                using (RegionSelectorForm selector = new RegionSelectorForm(presetMode, Handle, _windowShadowCapture))
                {
                    if (selector.ShowDialog() != DialogResult.OK || selector.ChosenAction == CaptureActionMode.None)
                    {
                        return;
                    }
                    selectedRect = selector.SelectedPhysicalRect;
                    chosenAction = selector.ChosenAction;
                    inlineAnnotatedBmp = selector.AnnotatedRegionBitmap;
                    capturedWithShadow = selector.CapturedWithWindowShadow;
                }

                if (chosenAction == CaptureActionMode.NormalCopyCompleted)
                {
                    using (inlineAnnotatedBmp)
                    {
                        if (_quickCopyOnly)
                        {
                            CopyAndOptionalAutoSave(inlineAnnotatedBmp, "Shot");
                        }
                        else
                        {
                            OpenPreviewAndOptionalAutoSave(inlineAnnotatedBmp, L10n.TitleNormalShot, "Shot");
                        }
                    }
                    return;
                }
                if (chosenAction == CaptureActionMode.NormalPinCompleted)
                {
                    using (inlineAnnotatedBmp)
                    {
                        CopyAndOptionalAutoSave(inlineAnnotatedBmp, "Shot");
                        Point pinLoc = capturedWithShadow
                            ? new Point(
                                selectedRect.X - UiTheme.S(ScreenCapturer.ShadowPadLeftPt),
                                selectedRect.Y - UiTheme.S(ScreenCapturer.ShadowPadTopPt))
                            : selectedRect.Location;
                        PinWindowForm pin = new PinWindowForm(inlineAnnotatedBmp, pinLoc);
                        pin.Show();
                    }
                    return;
                }
                if (chosenAction == CaptureActionMode.NormalSaveCompleted)
                {
                    using (inlineAnnotatedBmp)
                    {
                        SaveBitmapDialog(inlineAnnotatedBmp, "Shot");
                    }
                    return;
                }

                Application.DoEvents();
                Thread.Sleep(45);

                ScrollDirection dir = chosenAction == CaptureActionMode.VerticalScroll
                    ? ScrollDirection.Vertical
                    : ScrollDirection.Horizontal;
                string scrollTag = dir == ScrollDirection.Vertical ? "Vertical" : "Horizontal";

                Bitmap stitchedResult = null;
                ScrollSessionExitAction exitAction = ScrollSessionExitAction.Cancelled;

                using (ScrollCaptureSessionForm session = new ScrollCaptureSessionForm(selectedRect, dir))
                {
                    if (session.ShowDialog() == DialogResult.OK)
                    {
                        stitchedResult = session.FinalStitchedBitmap;
                        exitAction = session.ExitAction;
                    }
                }

                if (stitchedResult != null)
                {
                    using (stitchedResult)
                    {
                        if (_quickCopyOnly || exitAction == ScrollSessionExitAction.CopyDirectly)
                        {
                            CopyAndOptionalAutoSave(stitchedResult, scrollTag);
                        }
                        else if (exitAction == ScrollSessionExitAction.PinDirectly)
                        {
                            CopyAndOptionalAutoSave(stitchedResult, scrollTag);
                            PinWindowForm pin = new PinWindowForm(stitchedResult);
                            pin.Show();
                        }
                        else if (exitAction == ScrollSessionExitAction.SaveDirectly)
                        {
                            SaveBitmapDialog(stitchedResult, scrollTag);
                        }
                        else if (exitAction == ScrollSessionExitAction.OpenEditor)
                        {
                            OpenPreviewAndOptionalAutoSave(
                                stitchedResult,
                                dir == ScrollDirection.Vertical ? L10n.TitleVerticalScroll : L10n.TitleHorizontalScroll,
                                scrollTag);
                        }
                    }
                }
            }
            finally
            {
                if (wasNormalVisible)
                {
                    Opacity = 1.0;
                    if (wasMainFocused)
                    {
                        Show();
                        WindowState = FormWindowState.Normal;
                        Activate();
                    }
                    else
                    {
                        _suppressNextActivation = true;
                        try
                        {
                            Show();
                            WindowState = FormWindowState.Normal;
                        }
                        finally
                        {
                            _suppressNextActivation = false;
                        }
                    }
                    Invalidate();
                }
                _captureWasNormalVisible = false;
                _isCapturing = false;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_noticeTimer != null) _noticeTimer.Dispose();
                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                }
                if (_brandFont != null) _brandFont.Dispose();
                if (_actionFont != null) _actionFont.Dispose();
                if (_hotkeyFont != null) _hotkeyFont.Dispose();
                if (_hotkeyRecFont != null) _hotkeyRecFont.Dispose();
                if (_sectionFont != null) _sectionFont.Dispose();
                if (_optionFont != null) _optionFont.Dispose();
                if (_hintFont != null) _hintFont.Dispose();
                if (_subNoteFont != null) _subNoteFont.Dispose();
                if (_dirBtnFont != null) _dirBtnFont.Dispose();
                if (_langItemFont != null) _langItemFont.Dispose();
                if (_langItemBoldFont != null) _langItemBoldFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
