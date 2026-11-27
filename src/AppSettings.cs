using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SpanShot
{
    internal sealed class UserPreferences
    {
        public bool KeepInBackground;
        public bool WindowShadowCapture;
        public bool QuickCopyOnly;
        public bool AutoSave;
        public string AutoSaveDir;
        public AppLanguage Language;
        public uint HotkeyModifiers;
        public uint HotkeyVk;
        public string HotkeyDisplay;

        public UserPreferences()
        {
            KeepInBackground = true;
            WindowShadowCapture = true;
            QuickCopyOnly = false;
            AutoSave = false;
            AutoSaveDir = string.Empty;
            Language = AppLanguageExtensions.DetectSystemDefault();
            HotkeyModifiers = NativeMethods.MOD_ALT;
            HotkeyVk = NativeMethods.VK_A;
            HotkeyDisplay = "Alt + A";
        }
    }

    internal static class AppSettings
    {
        private const string AppSettingsKeyPath = @"Software\SpanShot";
        private const string StartupRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppValueName = "SpanShot";

        public static string SettingsFilePath
        {
            get
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (string.IsNullOrEmpty(appData))
                {
                    appData = Path.GetTempPath();
                }
                return Path.Combine(Path.Combine(appData, "SpanShot"), "settings.ini");
            }
        }

        public static UserPreferences LoadAllPreferences()
        {
            UserPreferences prefs = new UserPreferences();
            bool loadedFromIni = false;

            // 1. Read legacy/synced Registry values first as baseline fallback
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AppSettingsKeyPath, false))
                {
                    if (key != null)
                    {
                        object keepVal = key.GetValue("KeepInBackground");
                        if (keepVal != null) prefs.KeepInBackground = Convert.ToInt32(keepVal) != 0;

                        object shadowVal = key.GetValue("WindowShadowCapture");
                        if (shadowVal != null) prefs.WindowShadowCapture = Convert.ToInt32(shadowVal) != 0;

                        object quickVal = key.GetValue("QuickCopyOnly");
                        if (quickVal != null) prefs.QuickCopyOnly = Convert.ToInt32(quickVal) != 0;

                        object dirVal = key.GetValue("AutoSaveDir");
                        if (dirVal is string) prefs.AutoSaveDir = ((string)dirVal).Trim();

                        object autoSaveVal = key.GetValue("AutoSave");
                        if (autoSaveVal != null) prefs.AutoSave = Convert.ToInt32(autoSaveVal) != 0;

                        object langVal = key.GetValue("Language");
                        if (langVal is string)
                        {
                            AppLanguage? parsedLang = AppLanguageExtensions.FromCode((string)langVal);
                            if (parsedLang.HasValue) prefs.Language = parsedLang.Value;
                        }

                        object modVal = key.GetValue("HotkeyModifiers");
                        object vkVal = key.GetValue("HotkeyVk");
                        object dispVal = key.GetValue("HotkeyDisplay");
                        if (modVal != null && vkVal != null && dispVal is string && ((string)dispVal).Trim().Length > 0)
                        {
                            uint mod = (uint)Convert.ToInt32(modVal);
                            uint vk = (uint)Convert.ToInt32(vkVal);
                            if (mod != 0 && vk != 0)
                            {
                                prefs.HotkeyModifiers = mod;
                                prefs.HotkeyVk = vk;
                                prefs.HotkeyDisplay = ((string)dispVal).Trim();
                            }
                        }
                    }
                }
            }
            catch { }

            // 2. Read settings.ini (primary v1.2.0 cross-platform config format)
            try
            {
                string iniPath = SettingsFilePath;
                if (File.Exists(iniPath))
                {
                    string[] lines = File.ReadAllLines(iniPath, Encoding.UTF8);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string line = lines[i].Trim();
                        if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                        int eqIdx = line.IndexOf('=');
                        if (eqIdx <= 0) continue;

                        string k = line.Substring(0, eqIdx).Trim();
                        string v = line.Substring(eqIdx + 1).Trim();
                        loadedFromIni = true;

                        if (string.Equals(k, "keep_in_background", StringComparison.OrdinalIgnoreCase))
                        {
                            prefs.KeepInBackground = ParseIniBool(v, prefs.KeepInBackground);
                        }
                        else if (string.Equals(k, "window_shadow_capture", StringComparison.OrdinalIgnoreCase))
                        {
                            prefs.WindowShadowCapture = ParseIniBool(v, prefs.WindowShadowCapture);
                        }
                        else if (string.Equals(k, "quick_copy_only", StringComparison.OrdinalIgnoreCase))
                        {
                            prefs.QuickCopyOnly = ParseIniBool(v, prefs.QuickCopyOnly);
                        }
                        else if (string.Equals(k, "auto_save", StringComparison.OrdinalIgnoreCase))
                        {
                            prefs.AutoSave = ParseIniBool(v, prefs.AutoSave);
                        }
                        else if (string.Equals(k, "auto_save_dir", StringComparison.OrdinalIgnoreCase))
                        {
                            prefs.AutoSaveDir = v;
                        }
                        else if (string.Equals(k, "language", StringComparison.OrdinalIgnoreCase))
                        {
                            AppLanguage? parsedLang = AppLanguageExtensions.FromCode(v);
                            if (parsedLang.HasValue) prefs.Language = parsedLang.Value;
                        }
                        else if (string.Equals(k, "hotkey_modifiers", StringComparison.OrdinalIgnoreCase))
                        {
                            uint mod;
                            if (uint.TryParse(v, out mod) && mod != 0) prefs.HotkeyModifiers = mod;
                        }
                        else if (string.Equals(k, "hotkey_vk", StringComparison.OrdinalIgnoreCase))
                        {
                            uint vk;
                            if (uint.TryParse(v, out vk) && vk != 0) prefs.HotkeyVk = vk;
                        }
                        else if (string.Equals(k, "hotkey_display", StringComparison.OrdinalIgnoreCase))
                        {
                            if (v.Length > 0) prefs.HotkeyDisplay = v;
                        }
                    }
                }
            }
            catch { }

            L10n.SetLanguage(prefs.Language, false);

            // Enforce invariant on load: autoSave can only remain enabled if folder is chosen and writable
            if (prefs.AutoSave)
            {
                string err;
                if (!ValidateWritableFolder(prefs.AutoSaveDir, out err))
                {
                    prefs.AutoSave = false;
                }
            }

            if (!loadedFromIni)
            {
                SaveAllPreferences(prefs);
            }

            return prefs;
        }

        private static bool ParseIniBool(string val, bool fallback)
        {
            if (string.IsNullOrEmpty(val)) return fallback;
            if (string.Equals(val, "true", StringComparison.OrdinalIgnoreCase) || val == "1") return true;
            if (string.Equals(val, "false", StringComparison.OrdinalIgnoreCase) || val == "0") return false;
            return fallback;
        }

        public static void SaveAllPreferences(UserPreferences prefs)
        {
            if (prefs == null) return;

            try
            {
                string iniPath = SettingsFilePath;
                string dir = Path.GetDirectoryName(iniPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                StringBuilder sb = new StringBuilder();
                sb.AppendLine("keep_in_background=" + (prefs.KeepInBackground ? "true" : "false"));
                sb.AppendLine("window_shadow_capture=" + (prefs.WindowShadowCapture ? "true" : "false"));
                sb.AppendLine("quick_copy_only=" + (prefs.QuickCopyOnly ? "true" : "false"));
                sb.AppendLine("auto_save=" + (prefs.AutoSave ? "true" : "false"));
                sb.AppendLine("auto_save_dir=" + (prefs.AutoSaveDir ?? string.Empty));
                sb.AppendLine("language=" + prefs.Language.ToCode());
                sb.AppendLine("hotkey_modifiers=" + prefs.HotkeyModifiers);
                sb.AppendLine("hotkey_vk=" + prefs.HotkeyVk);
                sb.AppendLine("hotkey_display=" + (prefs.HotkeyDisplay ?? "Alt + A"));

                File.WriteAllText(iniPath, sb.ToString(), Encoding.UTF8);
            }
            catch { }

            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(AppSettingsKeyPath))
                {
                    if (key != null)
                    {
                        key.SetValue("KeepInBackground", prefs.KeepInBackground ? 1 : 0, RegistryValueKind.DWord);
                        key.SetValue("WindowShadowCapture", prefs.WindowShadowCapture ? 1 : 0, RegistryValueKind.DWord);
                        key.SetValue("QuickCopyOnly", prefs.QuickCopyOnly ? 1 : 0, RegistryValueKind.DWord);
                        key.SetValue("AutoSave", prefs.AutoSave ? 1 : 0, RegistryValueKind.DWord);
                        key.SetValue("AutoSaveDir", prefs.AutoSaveDir ?? string.Empty, RegistryValueKind.String);
                        key.SetValue("Language", prefs.Language.ToCode(), RegistryValueKind.String);
                        key.SetValue("HotkeyModifiers", (int)prefs.HotkeyModifiers, RegistryValueKind.DWord);
                        key.SetValue("HotkeyVk", (int)prefs.HotkeyVk, RegistryValueKind.DWord);
                        key.SetValue("HotkeyDisplay", prefs.HotkeyDisplay ?? "Alt + A", RegistryValueKind.String);
                    }
                }
            }
            catch { }
        }

        public static void SaveLanguagePreference(AppLanguage lang)
        {
            try
            {
                string iniPath = SettingsFilePath;
                Dictionary<string, string> kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                List<string> keyOrder = new List<string>();
                if (File.Exists(iniPath))
                {
                    string[] lines = File.ReadAllLines(iniPath, Encoding.UTF8);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string line = lines[i].Trim();
                        if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                        int eqIdx = line.IndexOf('=');
                        if (eqIdx <= 0) continue;
                        string k = line.Substring(0, eqIdx).Trim();
                        string v = line.Substring(eqIdx + 1).Trim();
                        if (!kv.ContainsKey(k)) keyOrder.Add(k);
                        kv[k] = v;
                    }
                }
                if (!kv.ContainsKey("language")) keyOrder.Add("language");
                kv["language"] = lang.ToCode();

                string dir = Path.GetDirectoryName(iniPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < keyOrder.Count; i++)
                {
                    string k = keyOrder[i];
                    sb.AppendLine(k + "=" + kv[k]);
                }
                File.WriteAllText(iniPath, sb.ToString(), Encoding.UTF8);
            }
            catch { }

            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(AppSettingsKeyPath))
                {
                    if (key != null)
                    {
                        key.SetValue("Language", lang.ToCode(), RegistryValueKind.String);
                    }
                }
            }
            catch { }
        }

        public static void LoadPreferences(
            out bool keepInBackground,
            out bool quickCopyOnly,
            out bool autoSave,
            out string autoSaveDir)
        {
            UserPreferences prefs = LoadAllPreferences();
            keepInBackground = prefs.KeepInBackground;
            quickCopyOnly = prefs.QuickCopyOnly;
            autoSave = prefs.AutoSave;
            autoSaveDir = prefs.AutoSaveDir;
        }

        public static void SavePreferences(
            bool keepInBackground,
            bool quickCopyOnly,
            bool autoSave,
            string autoSaveDir)
        {
            UserPreferences prefs = LoadAllPreferences();
            prefs.KeepInBackground = keepInBackground;
            prefs.QuickCopyOnly = quickCopyOnly;
            prefs.AutoSave = autoSave;
            prefs.AutoSaveDir = autoSaveDir ?? string.Empty;
            SaveAllPreferences(prefs);
        }

        /// <summary>
        /// Verifies that <paramref name="folderPath"/> exists and is genuinely writable by creating,
        /// writing, flushing, and deleting a temporary probe file.
        /// </summary>
        public static bool ValidateWritableFolder(string folderPath, out string errorMessage)
        {
            errorMessage = null;
            if (string.IsNullOrEmpty(folderPath) || folderPath.Trim().Length == 0)
            {
                errorMessage = L10n.DirNotFoundNotice;
                return false;
            }

            string normalized;
            try
            {
                normalized = Path.GetFullPath(folderPath.Trim());
            }
            catch
            {
                errorMessage = L10n.DirNotFoundNotice;
                return false;
            }

            if (!Directory.Exists(normalized))
            {
                errorMessage = L10n.DirNotFoundNotice;
                return false;
            }

            string probeFile = Path.Combine(
                normalized,
                string.Format(".spanshot_write_check_{0:N}.tmp", Guid.NewGuid()));

            try
            {
                using (FileStream fs = new FileStream(probeFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] probeBytes = new byte[] { 0x53 };
                    fs.Write(probeBytes, 0, 1);
                    fs.Flush();
                }
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                errorMessage = L10n.ChosenDirNotWritableNotice;
                return false;
            }
            catch
            {
                errorMessage = L10n.ChosenDirNotWritableNotice;
                return false;
            }
            finally
            {
                try
                {
                    if (File.Exists(probeFile))
                    {
                        File.Delete(probeFile);
                    }
                }
                catch { }
            }
        }

        public static bool TryAutoSaveBitmap(Bitmap bmp, string folderPath, string tag, out string savedFilePath)
        {
            savedFilePath = null;
            if (bmp == null || string.IsNullOrEmpty(folderPath)) return false;

            try
            {
                if (!Directory.Exists(folderPath)) return false;

                string prefix = string.IsNullOrEmpty(tag)
                    ? string.Format("SpanShot_{0:yyyyMMdd_HHmmss}", DateTime.Now)
                    : string.Format("SpanShot_{0}_{1:yyyyMMdd_HHmmss}", tag, DateTime.Now);

                string candidate = Path.Combine(folderPath, prefix + ".png");
                int index = 1;
                while (File.Exists(candidate))
                {
                    candidate = Path.Combine(folderPath, string.Format("{0}_{1}.png", prefix, index));
                    index++;
                }

                bmp.Save(candidate, ImageFormat.Png);
                savedFilePath = candidate;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static string PickFolderDialog(IntPtr ownerHwnd, string initialFolder, string title)
        {
            // Try modern Windows Explorer folder picker (IFileOpenDialog + FOS_PICKFOLDERS)
            try
            {
                bool cancelled;
                string modernResult = ShowVistaFolderDialog(ownerHwnd, initialFolder, title, out cancelled);
                if (cancelled || !string.IsNullOrEmpty(modernResult))
                {
                    return modernResult;
                }
            }
            catch { }

            // Fallback to classic FolderBrowserDialog
            using (FolderBrowserDialog fbd = new FolderBrowserDialog())
            {
                fbd.Description = title ?? L10n.FolderPickerTitle;
                fbd.ShowNewFolderButton = true;
                if (!string.IsNullOrEmpty(initialFolder) && Directory.Exists(initialFolder))
                {
                    fbd.SelectedPath = initialFolder;
                }

                DialogResult dr = ownerHwnd != IntPtr.Zero
                    ? fbd.ShowDialog(new Win32WindowWrapper(ownerHwnd))
                    : fbd.ShowDialog();

                if (dr == DialogResult.OK && !string.IsNullOrEmpty(fbd.SelectedPath))
                {
                    return fbd.SelectedPath;
                }
                return null;
            }
        }

        public static bool IsAutoStartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(StartupRunKeyPath, false))
                {
                    if (key == null) return false;
                    string val = key.GetValue(AppValueName) as string;
                    return !string.IsNullOrEmpty(val);
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool SetAutoStart(bool enabled)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(StartupRunKeyPath, true))
                {
                    if (key == null) return false;
                    if (enabled)
                    {
                        string command = BuildAutoStartCommand();
                        key.SetValue(AppValueName, command, RegistryValueKind.String);
                    }
                    else
                    {
                        key.DeleteValue(AppValueName, false);
                    }
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        public static void SyncAutoStartPathIfEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(StartupRunKeyPath, true))
                {
                    if (key == null) return;
                    string currentVal = key.GetValue(AppValueName) as string;
                    if (!string.IsNullOrEmpty(currentVal))
                    {
                        string expected = BuildAutoStartCommand();
                        if (!string.Equals(currentVal, expected, StringComparison.OrdinalIgnoreCase))
                        {
                            key.SetValue(AppValueName, expected, RegistryValueKind.String);
                        }
                    }
                }
            }
            catch { }
        }

        private static string BuildAutoStartCommand()
        {
            return string.Format("\"{0}\" --autostart", Application.ExecutablePath);
        }

        #region Modern Windows Folder Picker (IFileOpenDialog COM Interop)

        private const uint FOS_PICKFOLDERS = 0x00000020;
        private const uint FOS_FORCEFILESYSTEM = 0x00000040;
        private const uint FOS_PATHMUSTEXIST = 0x00000800;
        private const uint FOS_NOCHANGEDIR = 0x00000008;
        private const uint SIGDN_FILESYSPATH = 0x80058000;
        private const int HRESULT_CANCELLED = unchecked((int)0x800704C7);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            IntPtr pbc,
            ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);

        private static string ShowVistaFolderDialog(IntPtr ownerHwnd, string initialFolder, string title, out bool cancelled)
        {
            cancelled = false;
            IFileDialog dialog = (IFileDialog)(new FileOpenDialogRCW());
            try
            {
                uint options;
                dialog.GetOptions(out options);
                dialog.SetOptions(options | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST | FOS_NOCHANGEDIR);

                if (!string.IsNullOrEmpty(title))
                {
                    dialog.SetTitle(title);
                }

                if (!string.IsNullOrEmpty(initialFolder) && Directory.Exists(initialFolder))
                {
                    Guid shellItemGuid = typeof(IShellItem).GUID;
                    IShellItem folderItem;
                    if (SHCreateItemFromParsingName(initialFolder, IntPtr.Zero, ref shellItemGuid, out folderItem) == 0 && folderItem != null)
                    {
                        try
                        {
                            dialog.SetFolder(folderItem);
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(folderItem);
                        }
                    }
                }

                int hr = dialog.Show(ownerHwnd);
                if (hr == HRESULT_CANCELLED)
                {
                    cancelled = true;
                    return null;
                }
                if (hr != 0)
                {
                    Marshal.ThrowExceptionForHR(hr);
                }

                IShellItem resultItem;
                dialog.GetResult(out resultItem);
                if (resultItem != null)
                {
                    try
                    {
                        string path;
                        resultItem.GetDisplayName(SIGDN_FILESYSPATH, out path);
                        return path;
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(resultItem);
                    }
                }
                return null;
            }
            finally
            {
                Marshal.ReleaseComObject(dialog);
            }
        }

        [ComImport]
        [Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        private class FileOpenDialogRCW
        {
        }

        [ComImport]
        [Guid("42f85136-db7e-439c-85f1-e4075d135fc8")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileDialog
        {
            [PreserveSig]
            int Show([In] IntPtr parent);
            void SetFileTypes([In] uint cFileTypes, [In] IntPtr rgFilterSpec);
            void SetFileTypeIndex([In] uint iFileType);
            void GetFileTypeIndex(out uint piFileType);
            void Advise([In] IntPtr pfde, out uint pdwCookie);
            void Unadvise([In] uint dwCookie);
            void SetOptions([In] uint fos);
            void GetOptions(out uint pfos);
            void SetDefaultFolder([In, MarshalAs(UnmanagedType.Interface)] IShellItem psi);
            void SetFolder([In, MarshalAs(UnmanagedType.Interface)] IShellItem psi);
            void GetFolder([MarshalAs(UnmanagedType.Interface)] out IShellItem ppsi);
            void GetCurrentSelection([MarshalAs(UnmanagedType.Interface)] out IShellItem ppsi);
            void SetFileName([In, MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
            void SetTitle([In, MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
            void SetOkButtonLabel([In, MarshalAs(UnmanagedType.LPWStr)] string pszText);
            void SetFileNameLabel([In, MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
            void GetResult([MarshalAs(UnmanagedType.Interface)] out IShellItem ppsi);
            void AddPlace([In, MarshalAs(UnmanagedType.Interface)] IShellItem psi, int fdap);
            void SetDefaultExtension([In, MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
            void Close([MarshalAs(UnmanagedType.Error)] int hr);
            void SetClientGuid([In] ref Guid guid);
            void ClearClientData();
            void SetFilter([MarshalAs(UnmanagedType.Interface)] IntPtr pFilter);
        }

        [ComImport]
        [Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler([In] IntPtr pbc, [In] ref Guid bhid, [In] ref Guid riid, out IntPtr ppv);
            void GetParent([MarshalAs(UnmanagedType.Interface)] out IShellItem ppsi);
            void GetDisplayName([In] uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
            void GetAttributes([In] uint sfgaoMask, out uint psfgaoAttribs);
            void Compare([In, MarshalAs(UnmanagedType.Interface)] IShellItem psi, [In] uint hint, out int piOrder);
        }

        private sealed class Win32WindowWrapper : IWin32Window
        {
            private readonly IntPtr _hwnd;
            public Win32WindowWrapper(IntPtr hwnd) { _hwnd = hwnd; }
            public IntPtr Handle { get { return _hwnd; } }
        }

        #endregion
    }
}
