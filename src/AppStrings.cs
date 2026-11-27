using System;
using System.Globalization;

namespace SpanShot
{
    public enum AppLanguage
    {
        ZhHans = 0,
        ZhHant = 1,
        En = 2,
        Ja = 3,
        Ko = 4,
        Fr = 5,
        De = 6,
        Es = 7,
        Pt = 8,
        Ru = 9
    }

    public static class AppLanguageExtensions
    {
        public static readonly AppLanguage[] AllLanguages = new AppLanguage[]
        {
            AppLanguage.ZhHans,
            AppLanguage.ZhHant,
            AppLanguage.En,
            AppLanguage.Ja,
            AppLanguage.Ko,
            AppLanguage.Fr,
            AppLanguage.De,
            AppLanguage.Es,
            AppLanguage.Pt,
            AppLanguage.Ru
        };

        public static string ToCode(this AppLanguage lang)
        {
            switch (lang)
            {
                case AppLanguage.ZhHans: return "zh-Hans";
                case AppLanguage.ZhHant: return "zh-Hant";
                case AppLanguage.En: return "en";
                case AppLanguage.Ja: return "ja";
                case AppLanguage.Ko: return "ko";
                case AppLanguage.Fr: return "fr";
                case AppLanguage.De: return "de";
                case AppLanguage.Es: return "es";
                case AppLanguage.Pt: return "pt";
                case AppLanguage.Ru: return "ru";
                default: return "en";
            }
        }

        public static string GetDisplayName(this AppLanguage lang)
        {
            switch (lang)
            {
                case AppLanguage.ZhHans: return "简体中文";
                case AppLanguage.ZhHant: return "繁體中文";
                case AppLanguage.En: return "English";
                case AppLanguage.Ja: return "日本語";
                case AppLanguage.Ko: return "한국어";
                case AppLanguage.Fr: return "Français";
                case AppLanguage.De: return "Deutsch";
                case AppLanguage.Es: return "Español";
                case AppLanguage.Pt: return "Português";
                case AppLanguage.Ru: return "Русский";
                default: return "English";
            }
        }

        public static bool IsCjk(this AppLanguage lang)
        {
            return lang == AppLanguage.ZhHans ||
                   lang == AppLanguage.ZhHant ||
                   lang == AppLanguage.Ja ||
                   lang == AppLanguage.Ko;
        }

        public static AppLanguage? FromCode(string code)
        {
            if (string.IsNullOrEmpty(code)) return null;
            string trimmed = code.Trim().ToLowerInvariant();
            if (trimmed.Length == 0) return null;

            if (trimmed.StartsWith("zh-hant") || trimmed.StartsWith("zh_tw") || trimmed.StartsWith("zh-tw") ||
                trimmed.StartsWith("zh_hk") || trimmed.StartsWith("zh-hk") || trimmed.StartsWith("zh-mo") ||
                trimmed.StartsWith("zh-cht"))
            {
                return AppLanguage.ZhHant;
            }
            if (trimmed.StartsWith("zh")) return AppLanguage.ZhHans;
            if (trimmed.StartsWith("en")) return AppLanguage.En;
            if (trimmed.StartsWith("ja")) return AppLanguage.Ja;
            if (trimmed.StartsWith("ko")) return AppLanguage.Ko;
            if (trimmed.StartsWith("fr")) return AppLanguage.Fr;
            if (trimmed.StartsWith("de")) return AppLanguage.De;
            if (trimmed.StartsWith("es")) return AppLanguage.Es;
            if (trimmed.StartsWith("pt")) return AppLanguage.Pt;
            if (trimmed.StartsWith("ru")) return AppLanguage.Ru;
            return null;
        }

        public static AppLanguage DetectSystemDefault()
        {
            try
            {
                string uiName = CultureInfo.CurrentUICulture.Name;
                AppLanguage? detected = FromCode(uiName);
                if (detected.HasValue) return detected.Value;
            }
            catch { }

            try
            {
                string curName = CultureInfo.CurrentCulture.Name;
                AppLanguage? detected = FromCode(curName);
                if (detected.HasValue) return detected.Value;
            }
            catch { }

            return AppLanguage.En;
        }
    }

    public static class L10n
    {
        private static AppLanguage _current = AppLanguageExtensions.DetectSystemDefault();

        public static AppLanguage Current
        {
            get { return _current; }
        }

        public static void SetLanguage(AppLanguage lang, bool persist = true)
        {
            _current = lang;
            if (persist)
            {
                AppSettings.SaveLanguagePreference(lang);
            }
        }

        public static string Tr(
            string zhHans,
            string zhHant,
            string en,
            string ja = null,
            string ko = null,
            string fr = null,
            string de = null,
            string es = null,
            string pt = null,
            string ru = null)
        {
            switch (_current)
            {
                case AppLanguage.ZhHans: return zhHans;
                case AppLanguage.ZhHant: return zhHant;
                case AppLanguage.En: return en;
                case AppLanguage.Ja: return ja ?? en;
                case AppLanguage.Ko: return ko ?? en;
                case AppLanguage.Fr: return fr ?? en;
                case AppLanguage.De: return de ?? en;
                case AppLanguage.Es: return es ?? en;
                case AppLanguage.Pt: return pt ?? en;
                case AppLanguage.Ru: return ru ?? en;
                default: return en;
            }
        }

        // MainForm UI
        public static string StartCapture
        {
            get
            {
                return Tr(
                    "开始截图", "開始截圖", "Start Capture",
                    ja: "キャプチャ開始", ko: "캡처 시작",
                    fr: "Capturer", de: "Aufnahme starten",
                    es: "Iniciar captura", pt: "Iniciar captura",
                    ru: "Начать снимок");
            }
        }

        public static string PressKeysPrompt
        {
            get
            {
                return Tr(
                    "请按键...", "請按鍵...", "Press keys...",
                    ja: "キーを入力...", ko: "단축키 입력...",
                    fr: "Appuyez...", de: "Tasten drücken...",
                    es: "Pulse teclas...", pt: "Pressione...",
                    ru: "Нажмите...");
            }
        }

        public static string SectionCaptureAndSave
        {
            get
            {
                return Tr(
                    "截图与保存", "截圖與儲存", "Capture & Save",
                    ja: "キャプチャと保存", ko: "캡처 및 저장",
                    fr: "Capture et sauvegarde", de: "Aufnahme & Speichern",
                    es: "Captura y guardado", pt: "Captura e salvamento",
                    ru: "Снимок и сохранение");
            }
        }

        public static string WindowShadowLabel
        {
            get
            {
                return Tr(
                    "窗口截图", "視窗截圖", "Window Capture",
                    ja: "ウィンドウ撮影", ko: "창 캡처",
                    fr: "Capture de fenêtre", de: "Fensteraufnahme",
                    es: "Captura de ventana", pt: "Captura de janela",
                    ru: "Снимок окна");
            }
        }

        public static string WindowShadowHint
        {
            get
            {
                return Tr(
                    "保留圆角与阴影", "保留圓角與陰影", "Keep corners & shadow",
                    ja: "角丸と影を保持", ko: "둥근 모서리 및 그림자 유지",
                    fr: "Coins et ombre", de: "Ecken & Schatten",
                    es: "Bordes y sombra", pt: "Cantos e sombra",
                    ru: "Углы и тень");
            }
        }

        public static string QuickCopyLabel
        {
            get
            {
                return Tr(
                    "快捷截图", "快捷截圖", "Quick Copy",
                    ja: "クイックコピー", ko: "빠른 복사",
                    fr: "Copie rapide", de: "Schnellkopie",
                    es: "Copia rápida", pt: "Cópia rápida",
                    ru: "Быстрое копирование");
            }
        }

        public static string QuickCopyHint
        {
            get
            {
                return Tr(
                    "只复制不预览", "只複製不預覽", "Copy without preview",
                    ja: "プレビューなし", ko: "미리보기 없이 복사",
                    fr: "Sans aperçu", de: "Ohne Vorschau",
                    es: "Sin vista previa", pt: "Sem prévia",
                    ru: "Без окна");
            }
        }

        public static string AutoSaveLabel
        {
            get
            {
                return Tr(
                    "自动保存", "自動儲存", "Auto Save",
                    ja: "自動保存", ko: "자동 저장",
                    fr: "Sauvegarde auto", de: "Auto-Speichern",
                    es: "Autoguardado", pt: "Salvar auto",
                    ru: "Автосохранение");
            }
        }

        public static string BtnOpenDir
        {
            get
            {
                return Tr(
                    "打开", "打開", "Open",
                    ja: "開く", ko: "열기",
                    fr: "Ouvrir", de: "Öffnen",
                    es: "Abrir", pt: "Abrir",
                    ru: "Откр.");
            }
        }

        public static string BtnChangeDir
        {
            get
            {
                return Tr(
                    "更改", "更改", "Change",
                    ja: "変更", ko: "변경",
                    fr: "Changer", de: "Ändern",
                    es: "Cambiar", pt: "Alterar",
                    ru: "Изм.");
            }
        }

        public static string BtnSelectDir
        {
            get
            {
                return Tr(
                    "选择目录", "選擇目錄", "Select...",
                    ja: "フォルダ選択", ko: "폴더 선택",
                    fr: "Choisir...", de: "Wählen...",
                    es: "Elegir...", pt: "Selecionar...",
                    ru: "Выбрать...");
            }
        }

        public static string AutoSaveNoDirNote
        {
            get
            {
                return Tr(
                    "未指定目录，开启时将提示选择文件夹",
                    "未指定目錄，開啟時將提示選擇資料夾",
                    "No folder selected (will prompt when enabled)",
                    ja: "フォルダ未指定（有効化時に選択します）",
                    ko: "폴더 미지정 (활성화 시 폴더 선택)",
                    fr: "Aucun dossier défini (demandé à l'activation)",
                    de: "Kein Ordner gewählt (Auswahl beim Aktivieren)",
                    es: "Sin carpeta (se solicitará al activar)",
                    pt: "Sem pasta definida (solicitará ao ativar)",
                    ru: "Папка не выбрана (запрос при включении)");
            }
        }

        public static string AutoSaveDirPrefixWord
        {
            get
            {
                return Tr(
                    "目录: ", "目錄: ", "Folder: ",
                    ja: "保存先: ", ko: "폴더: ",
                    fr: "Dossier: ", de: "Ordner: ",
                    es: "Carpeta: ", pt: "Pasta: ",
                    ru: "Папка: ");
            }
        }

        public static string AutoSaveDirPrefix(string path)
        {
            return AutoSaveDirPrefixWord + (path ?? string.Empty);
        }

        public static string SectionSystemAndBg
        {
            get
            {
                return Tr(
                    "系统与后台", "系統與背景", "System & Background",
                    ja: "システムとバックグラウンド", ko: "시스템 및 백그라운드",
                    fr: "Système et arrière-plan", de: "System & Hintergrund",
                    es: "Sistema y segundo plano", pt: "Sistema e segundo plano",
                    ru: "Система и фон");
            }
        }

        public static string KeepAliveLabel
        {
            get
            {
                return Tr(
                    "常驻后台", "常駐背景", "Keep in Background",
                    ja: "バックグラウンド常駐", ko: "백그라운드 유지",
                    fr: "Garder en arrière-plan", de: "Im Hintergrund halten",
                    es: "Mantener en 2.º plano", pt: "Manter em 2.º plano",
                    ru: "Работать в фоне");
            }
        }

        public static string KeepAliveHint
        {
            get
            {
                return Tr(
                    "关闭主窗口不退出", "關閉主視窗不退出", "Minimize on close",
                    ja: "閉じても終了しない", ko: "창 닫을 때 최소화",
                    fr: "Réduire à la fermeture", de: "Beim Schließen minimieren",
                    es: "Minimizar al cerrar", pt: "Minimizar ao fechar",
                    ru: "Сворачивать при закрытии");
            }
        }

        public static string AutoStartLabel
        {
            get
            {
                return Tr(
                    "开机自启", "開機自啟", "Launch at Login",
                    ja: "ログイン時に起動", ko: "로그인 시 자동 실행",
                    fr: "Lancer à la connexion", de: "Bei Anmeldung starten",
                    es: "Iniciar al encender", pt: "Iniciar no login",
                    ru: "Запуск при входе");
            }
        }

        public static string AutoStartHint
        {
            get
            {
                return Tr(
                    "登录系统时自动启动", "登入系統時自動啟動", "Start automatically",
                    ja: "自動スタート", ko: "시스템 시작 시 실행",
                    fr: "Démarrage auto", de: "Automatisch starten",
                    es: "Inicio automático", pt: "Início automático",
                    ru: "Автозапуск");
            }
        }

        // Update & Notices
        public static string CheckUpdate
        {
            get
            {
                return Tr(
                    "检查更新", "檢查更新", "Check for Updates",
                    ja: "アップデートを確認", ko: "업데이트 확인",
                    fr: "Vérifier les mises à jour", de: "Nach Updates suchen",
                    es: "Buscar actualizaciones", pt: "Verificar atualizações",
                    ru: "Проверить обновления");
            }
        }

        public static string CheckingUpdate
        {
            get
            {
                return Tr(
                    "正在检查更新...", "正在檢查更新...", "Checking for updates...",
                    ja: "アップデートを確認中...", ko: "업데이트 확인 중...",
                    fr: "Recherche de mises à jour...", de: "Suche nach Updates...",
                    es: "Buscando actualizaciones...", pt: "Verificando atualizações...",
                    ru: "Проверка обновлений...");
            }
        }

        public static string PullingUpdate(string ver, int pct)
        {
            return Tr(
                string.Format("正在拉取 v{0}... {1}%", ver, pct),
                string.Format("正在拉取 v{0}... {1}%", ver, pct),
                string.Format("Downloading v{0}... {1}%", ver, pct),
                ja: string.Format("v{0} をダウンロード中... {1}%", ver, pct),
                ko: string.Format("v{0} 다운로드 중... {1}%", ver, pct),
                fr: string.Format("Téléchargement v{0}... {1}%", ver, pct),
                de: string.Format("Lade v{0}... {1}%", ver, pct),
                es: string.Format("Descargando v{0}... {1}%", ver, pct),
                pt: string.Format("Baixando v{0}... {1}%", ver, pct),
                ru: string.Format("Загрузка v{0}... {1}%", ver, pct));
        }

        public static string NewVersionFoundPrefix(string ver)
        {
            return Tr(
                string.Format("发现新版本 v{0} · ", ver),
                string.Format("發現新版本 v{0} · ", ver),
                string.Format("New version v{0} · ", ver),
                ja: string.Format("新バージョン v{0} · ", ver),
                ko: string.Format("새 버전 v{0} · ", ver),
                fr: string.Format("Nouvelle version v{0} · ", ver),
                de: string.Format("Neue Version v{0} · ", ver),
                es: string.Format("Nueva versión v{0} · ", ver),
                pt: string.Format("Nova versão v{0} · ", ver),
                ru: string.Format("Новая версия v{0} · ", ver));
        }

        public static string GoToDownload
        {
            get
            {
                return Tr(
                    "前往下载", "前往下載", "Download",
                    ja: "ダウンロード", ko: "다운로드",
                    fr: "Télécharger", de: "Herunterladen",
                    es: "Descargar", pt: "Baixar",
                    ru: "Скачать");
            }
        }

        public static string PullUpdateNow
        {
            get
            {
                return Tr(
                    "拉取更新", "拉取更新", "Update Now",
                    ja: "今すぐ更新", ko: "지금 업데이트",
                    fr: "Mettre à jour", de: "Jetzt aktualisieren",
                    es: "Actualizar", pt: "Atualizar",
                    ru: "Обновить");
            }
        }

        public static string IgnoreUpdate
        {
            get
            {
                return Tr(
                    "忽略", "忽略", "Ignore",
                    ja: "無視", ko: "무시",
                    fr: "Ignorer", de: "Ignorieren",
                    es: "Omitir", pt: "Ignorar",
                    ru: "Скрыть");
            }
        }

        public static string LanguageSwitchedNotice(AppLanguage lang)
        {
            switch (lang)
            {
                case AppLanguage.ZhHans: return "语言已切换为 简体中文";
                case AppLanguage.ZhHant: return "語言已切換為 繁體中文";
                case AppLanguage.En: return "Language switched to English";
                case AppLanguage.Ja: return "言語を日本語に切り替えました";
                case AppLanguage.Ko: return "언어가 한국어로 변경되었습니다";
                case AppLanguage.Fr: return "Langue changée en Français";
                case AppLanguage.De: return "Sprache auf Deutsch geändert";
                case AppLanguage.Es: return "Idioma cambiado a Español";
                case AppLanguage.Pt: return "Idioma alterado para Português";
                case AppLanguage.Ru: return "Язык изменён на Русский";
                default: return "Language switched to English";
            }
        }

        public static string WindowShadowNotice(bool enabled)
        {
            if (enabled)
            {
                return Tr(
                    "已开启窗口圆角阴影截图", "已開啟視窗圓角陰影截圖", "Window shadow capture enabled",
                    ja: "ウィンドウ角丸・影キャプチャを有効にしました", ko: "창 둥근 모서리 및 그림자 캡처 켜짐",
                    fr: "Capture avec ombre de fenêtre activée", de: "Fensterschatten-Aufnahme aktiviert",
                    es: "Captura con sombra de ventana activada", pt: "Captura com sombra da janela ativada",
                    ru: "Снимок окна с тенью включён");
            }
            return Tr(
                "已关闭窗口圆角阴影截图", "已關閉視窗圓角陰影截圖", "Window shadow capture disabled",
                ja: "ウィンドウ角丸・影キャプチャを無効にしました", ko: "창 둥근 모서리 및 그림자 캡처 꺼짐",
                fr: "Capture avec ombre de fenêtre désactivée", de: "Fensterschatten-Aufnahme deaktiviert",
                es: "Captura con sombra de ventana desactivada", pt: "Captura com sombra da janela desativada",
                ru: "Снимок окна с тенью выключен");
        }

        public static string QuickCopyNotice(bool enabled)
        {
            if (enabled)
            {
                return Tr(
                    "已开启快捷截图（只复制不预览）", "已開啟快捷截圖（只複製不預覽）", "Quick Copy enabled",
                    ja: "クイックコピーを有効にしました", ko: "빠른 복사 켜짐",
                    fr: "Copie rapide activée", de: "Schnellkopie aktiviert",
                    es: "Copia rápida activada", pt: "Cópia rápida ativada",
                    ru: "Быстрое копирование включено");
            }
            return Tr(
                "已关闭快捷截图", "已關閉快捷截圖", "Quick Copy disabled",
                ja: "クイックコピーを無効にしました", ko: "빠른 복사 꺼짐",
                fr: "Copie rapide désactivée", de: "Schnellkopie deaktiviert",
                es: "Copia rápida desactivada", pt: "Cópia rápida desativada",
                ru: "Быстрое копирование выключено");
        }

        public static string KeepAliveNotice(bool enabled)
        {
            if (enabled)
            {
                return Tr(
                    "已开启常驻后台", "已開啟常駐背景", "Keep in Background enabled",
                    ja: "バックグラウンド常駐を有効にしました", ko: "백그라운드 유지 켜짐",
                    fr: "Maintien en arrière-plan activé", de: "Hintergrundmodus aktiviert",
                    es: "Ejecución en segundo plano activada", pt: "Execução em segundo plano ativada",
                    ru: "Работа в фоне включена");
            }
            return Tr(
                "已关闭常驻后台（关闭窗口将退出）", "已關閉常駐背景（關閉視窗將退出）", "Keep in Background disabled",
                ja: "バックグラウンド常駐を無効にしました", ko: "백그라운드 유지 꺼짐",
                fr: "Maintien en arrière-plan désactivé", de: "Hintergrundmodus deaktiviert",
                es: "Ejecución en segundo plano desactivada", pt: "Execução em segundo plano desativada",
                ru: "Работа в фоне выключена");
        }

        public static string AutoStartNotice(bool enabled)
        {
            if (enabled)
            {
                return Tr(
                    "已开启开机自启", "已開啟開機自啟", "Launch at Login enabled",
                    ja: "ログイン時に起動を有効にしました", ko: "로그인 시 자동 실행 켜짐",
                    fr: "Lancement à la connexion activé", de: "Start bei Anmeldung aktiviert",
                    es: "Inicio automático activado", pt: "Iniciar no login ativado",
                    ru: "Запуск при входе включён");
            }
            return Tr(
                "已关闭开机自启", "已關閉開機自啟", "Launch at Login disabled",
                ja: "ログイン時に起動を無効にしました", ko: "로그인 시 자동 실행 꺼짐",
                fr: "Lancement à la connexion désactivé", de: "Start bei Anmeldung deaktiviert",
                es: "Inicio automático desactivado", pt: "Iniciar no login desativado",
                ru: "Запуск при входе выключен");
        }

        public static string AutoStartFailedNotice
        {
            get
            {
                return Tr(
                    "设置开机自启失败", "設定開機自啟失敗", "Failed to update Launch at Login",
                    ja: "自動起動の設定に失敗しました", ko: "자동 실행 설정 실패",
                    fr: "Échec du réglage de démarrage", de: "Autostart-Einstellung fehlgeschlagen",
                    es: "Error al configurar inicio automático", pt: "Falha ao configurar início automático",
                    ru: "Ошибка настройки автозапуска");
            }
        }

        public static string SaveDirInvalidNotice
        {
            get
            {
                return Tr(
                    "保存目录不存在或无写入权限，请重选", "儲存目錄不存在或無寫入權限，請重選", "Folder does not exist or is not writable",
                    ja: "保存先フォルダが無効または書き込み不可です", ko: "저장 폴더가 없거나 쓰기 권한이 없습니다",
                    fr: "Dossier introuvable ou non inscriptible", de: "Ordner existiert nicht oder ist schreibgeschützt",
                    es: "La carpeta no existe o no tiene permisos", pt: "A pasta não existe ou sem permissão de escrita",
                    ru: "Папка не существует или недоступна для записи");
            }
        }

        public static string AutoSaveEnabledNotice
        {
            get
            {
                return Tr(
                    "已开启自动保存", "已開啟自動儲存", "Auto Save enabled",
                    ja: "自動保存を有効にしました", ko: "자동 저장 켜짐",
                    fr: "Sauvegarde auto activée", de: "Auto-Speichern aktiviert",
                    es: "Autoguardado activado", pt: "Salvamento automático ativado",
                    ru: "Автосохранение включено");
            }
        }

        public static string AutoSaveDisabledNotice
        {
            get
            {
                return Tr(
                    "已关闭自动保存", "已關閉自動儲存", "Auto Save disabled",
                    ja: "自動保存を無効にしました", ko: "자동 저장 꺼짐",
                    fr: "Sauvegarde auto désactivée", de: "Auto-Speichern deaktiviert",
                    es: "Autoguardado desactivado", pt: "Salvamento automático desativado",
                    ru: "Автосохранение выключено");
            }
        }

        public static string ChosenDirNotWritableNotice
        {
            get
            {
                return Tr(
                    "所选文件夹无写入权限，请更换目录", "所選資料夾無寫入權限，請更換目錄", "Selected folder is not writable",
                    ja: "選択したフォルダに書き込み権限がありません", ko: "선택한 폴더에 쓰기 권한이 없습니다",
                    fr: "Le dossier choisi n'est pas accessible en écriture", de: "Gewählter Ordner ist nicht beschreibbar",
                    es: "La carpeta seleccionada no permite escritura", pt: "A pasta selecionada não permite escrita",
                    ru: "Нет прав на запись в выбранную папку");
            }
        }

        public static string SaveDirUpdatedNotice
        {
            get
            {
                return Tr(
                    "保存目录已更新", "儲存目錄已更新", "Auto-save folder updated",
                    ja: "保存先フォルダを更新しました", ko: "저장 폴더가 업데이트되었습니다",
                    fr: "Dossier de sauvegarde mis à jour", de: "Speicherordner aktualisiert",
                    es: "Carpeta de guardado actualizada", pt: "Pasta de salvamento atualizada",
                    ru: "Папка автосохранения обновлена");
            }
        }

        public static string DirNotFoundNotice
        {
            get
            {
                return Tr(
                    "目录不存在，请重新选择", "目錄不存在，請重新選擇", "Folder not found, please reselect",
                    ja: "フォルダが見つかりません", ko: "폴더를 찾을 수 없습니다",
                    fr: "Dossier introuvable", de: "Ordner nicht gefunden",
                    es: "Carpeta no encontrada", pt: "Pasta não encontrada",
                    ru: "Папка не найдена");
            }
        }

        public static string CheckUpdateFailedNotice
        {
            get
            {
                return Tr(
                    "检查更新失败", "檢查更新失敗", "Update check failed",
                    ja: "アップデートの確認に失敗しました", ko: "업데이트 확인 실패",
                    fr: "Échec de la vérification", de: "Update-Prüfung fehlgeschlagen",
                    es: "Error al buscar actualizaciones", pt: "Falha ao verificar atualizações",
                    ru: "Не удалось проверить обновления");
            }
        }

        public static string UpdateRateLimitedNotice
        {
            get
            {
                return Tr(
                    "请求频率受限，请稍后重试", "請求頻率受限，請稍後重試", "Rate limit exceeded, try again later",
                    ja: "リクエスト制限に達しました。後でお試しください", ko: "요청 제한 초과, 잠시 후 다시 시도하세요",
                    fr: "Limite atteinte, réessayez plus tard", de: "Anfragelimit erreicht, später erneut versuchen",
                    es: "Límite excedido, reintente más tarde", pt: "Limite excedido, tente mais tarde",
                    ru: "Превышен лимит запросов, повторите позже");
            }
        }

        public static string UpdateNetworkFailedNotice
        {
            get
            {
                return Tr(
                    "连接 GitHub 失败，点击重试", "連接 GitHub 失敗，點擊重試", "Failed to reach GitHub, click to retry",
                    ja: "GitHub への接続に失敗（クリックで再試行）", ko: "GitHub 연결 실패 (클릭하여 재시도)",
                    fr: "Échec de connexion à GitHub", de: "GitHub nicht erreichbar",
                    es: "Error al conectar con GitHub", pt: "Falha ao conectar ao GitHub",
                    ru: "Нет связи с GitHub, нажмите для повтора");
            }
        }

        public static string UpdateNoReleaseNotice
        {
            get
            {
                return Tr(
                    "暂未找到已发布版本", "暫未找到已發佈版本", "No published release found",
                    ja: "リリースが見つかりません", ko: "배포된 버전을 찾을 수 없습니다",
                    fr: "Aucune version publiée trouvée", de: "Keine veröffentlichte Version gefunden",
                    es: "No se encontró versión publicada", pt: "Nenhuma versão publicada encontrada",
                    ru: "Опубликованных версий не найдено");
            }
        }

        public static string UpdateNoAssetNotice
        {
            get
            {
                return Tr(
                    "暂未包含 Windows 安装包", "暫未包含 Windows 安裝套件", "Windows package not yet uploaded",
                    ja: "Windows 版パッケージがまだありません", ko: "Windows 패키지가 아직 없습니다",
                    fr: "Paquet Windows non disponible", de: "Windows-Paket noch nicht verfügbar",
                    es: "Paquete de Windows no disponible", pt: "Pacote Windows indisponível",
                    ru: "Пакет для Windows ещё не загружен");
            }
        }

        public static string UpdateDirNotWritableNotice
        {
            get
            {
                return Tr(
                    "程序目录无写入权限，请前往网页下载", "程式目錄無寫入權限，請前往網頁下載", "App folder is read-only, opening browser",
                    ja: "フォルダに書き込めません。ブラウザで開きます", ko: "폴더 쓰기 권한 없음, 브라우저에서 다운로드",
                    fr: "Dossier en lecture seule, ouverture navigateur", de: "Ordner schreibgeschützt, öffne Browser",
                    es: "Carpeta sin escritura, abriendo navegador", pt: "Pasta sem escrita, abrindo navegador",
                    ru: "Папка защищена от записи, открываем браузер");
            }
        }

        public static string UpdateCorruptNotice
        {
            get
            {
                return Tr(
                    "下载的安装包不完整，已取消替换", "下載的安裝套件不完整，已取消替換", "Downloaded package is incomplete, aborted",
                    ja: "ダウンロードファイルが不完全なため中断しました", ko: "다운로드한 파일이 불완전하여 취소됨",
                    fr: "Téléchargement incomplet, annulé", de: "Download unvollständig, abgebrochen",
                    es: "Descarga incompleta, cancelado", pt: "Download incompleto, cancelado",
                    ru: "Файл повреждён, обновление отменено");
            }
        }

        public static string UpdateDownloadFailedNotice
        {
            get
            {
                return Tr(
                    "拉取更新失败，点击重试", "拉取更新失敗，點擊重試", "Update download failed, click to retry",
                    ja: "更新のダウンロードに失敗しました", ko: "업데이트 다운로드 실패",
                    fr: "Échec du téléchargement de la mise à jour", de: "Update-Download fehlgeschlagen",
                    es: "Error al descargar la actualización", pt: "Falha ao baixar atualização",
                    ru: "Ошибка загрузки обновления");
            }
        }

        public static string AlreadyLatestVersionNotice(string ver)
        {
            return Tr(
                string.Format("当前已是最新版本 (v{0})", ver),
                string.Format("目前為最新版本 (v{0})", ver),
                string.Format("Up to date (v{0})", ver),
                ja: string.Format("最新バージョンです (v{0})", ver),
                ko: string.Format("최신 버전입니다 (v{0})", ver),
                fr: string.Format("À jour (v{0})", ver),
                de: string.Format("Auf dem neuesten Stand (v{0})", ver),
                es: string.Format("Ya está actualizado (v{0})", ver),
                pt: string.Format("Já está atualizado (v{0})", ver),
                ru: string.Format("Установлена последняя версия (v{0})", ver));
        }

        public static string HotkeyUpdatedNotice(string hk)
        {
            return Tr(
                string.Format("快捷键已设为 {0}", hk),
                string.Format("快捷鍵已設為 {0}", hk),
                string.Format("Shortcut set to {0}", hk),
                ja: string.Format("ショートカットを {0} に設定しました", hk),
                ko: string.Format("단축키가 {0}(으)로 설정됨", hk),
                fr: string.Format("Raccourci défini sur {0}", hk),
                de: string.Format("Kurzbefehl auf {0} gesetzt", hk),
                es: string.Format("Atajo establecido en {0}", hk),
                pt: string.Format("Atalho definido para {0}", hk),
                ru: string.Format("Быстрая клавиша: {0}", hk));
        }

        public static string HotkeyConflictNotice(string hk)
        {
            return Tr(
                string.Format("快捷键 {0} 被其他程序占用", hk),
                string.Format("快捷鍵 {0} 被其他程式佔用", hk),
                string.Format("Shortcut {0} is already in use", hk),
                ja: string.Format("ショートカット {0} は使用中です", hk),
                ko: string.Format("단축키 {0} 이미 사용 중", hk),
                fr: string.Format("Raccourci {0} déjà utilisé", hk),
                de: string.Format("Kurzbefehl {0} bereits belegt", hk),
                es: string.Format("Atajo {0} ya está en uso", hk),
                pt: string.Format("Atalho {0} já está em uso", hk),
                ru: string.Format("Клавиша {0} уже занята", hk));
        }

        public static string CopiedAndAutoSaved(int w, int h)
        {
            return Tr(
                string.Format("已复制并自动保存 ({0} × {1})", w, h),
                string.Format("已複製並自動儲存 ({0} × {1})", w, h),
                string.Format("Copied & auto-saved ({0} × {1})", w, h),
                ja: string.Format("コピー＆自動保存しました ({0} × {1})", w, h),
                ko: string.Format("복사 및 자동 저장됨 ({0} × {1})", w, h),
                fr: string.Format("Copié et enregistré ({0} × {1})", w, h),
                de: string.Format("Kopiert & gespeichert ({0} × {1})", w, h),
                es: string.Format("Copiado y guardado ({0} × {1})", w, h),
                pt: string.Format("Copiado e salvo ({0} × {1})", w, h),
                ru: string.Format("Скопировано и сохранено ({0} × {1})", w, h));
        }

        public static string CopiedAndAutoSavedShort
        {
            get
            {
                return Tr(
                    "已复制并自动保存", "已複製並自動儲存", "Copied & auto-saved",
                    ja: "コピー＆自動保存しました", ko: "복사 및 자동 저장됨",
                    fr: "Copié et enregistré", de: "Kopiert & gespeichert",
                    es: "Copiado y guardado", pt: "Copiado e salvo",
                    ru: "Скопировано и сохранено");
            }
        }

        public static string AutoSavedShort
        {
            get
            {
                return Tr(
                    "已自动保存", "已自動儲存", "Auto-saved",
                    ja: "自動保存しました", ko: "자동 저장됨",
                    fr: "Enregistré auto", de: "Automatisch gespeichert",
                    es: "Autoguardado", pt: "Salvo automaticamente",
                    ru: "Автосохранено");
            }
        }

        public static string CopiedButAutoSaveFailed
        {
            get
            {
                return Tr(
                    "已复制（目录不可写，已关自动保存）", "已複製（目錄不可寫，已關自動儲存）", "Copied (folder not writable, Auto Save disabled)",
                    ja: "コピー済み（保存先書き込み不可のため自動保存オフ）", ko: "복사됨 (폴더 쓰기 불가로 자동 저장 꺼짐)",
                    fr: "Copié (dossier non inscriptible, sauvegarde auto désactivée)", de: "Kopiert (Ordner schreibgeschützt, Auto-Speichern aus)",
                    es: "Copiado (carpeta sin permisos, autoguardado desactivado)", pt: "Copiado (pasta sem escrita, salvamento auto desativado)",
                    ru: "Скопировано (папка недоступна, автосохранение выкл.)");
            }
        }

        public static string DirNotWritableAutoSaveDisabled
        {
            get
            {
                return Tr(
                    "目录不可写，已关闭自动保存", "目錄不可寫，已關閉自動儲存", "Folder not writable, Auto Save disabled",
                    ja: "保存先に書き込めないため自動保存を無効化", ko: "폴더 쓰기 불가, 자동 저장 해제됨",
                    fr: "Dossier non inscriptible, sauvegarde auto désactivée", de: "Ordner schreibgeschützt, Auto-Speichern deaktiviert",
                    es: "Carpeta sin permisos, autoguardado desactivado", pt: "Pasta sem escrita, salvamento auto desativado",
                    ru: "Папка недоступна, автосохранение выключено");
            }
        }

        public static string CopiedToClipboardSize(int w, int h)
        {
            return Tr(
                string.Format("已复制到剪贴板 ({0} × {1})", w, h),
                string.Format("已複製到剪貼簿 ({0} × {1})", w, h),
                string.Format("Copied to clipboard ({0} × {1})", w, h),
                ja: string.Format("クリップボードにコピー ({0} × {1})", w, h),
                ko: string.Format("클립보드에 복사됨 ({0} × {1})", w, h),
                fr: string.Format("Copié dans le presse-papiers ({0} × {1})", w, h),
                de: string.Format("In Zwischenablage kopiert ({0} × {1})", w, h),
                es: string.Format("Copiado al portapapeles ({0} × {1})", w, h),
                pt: string.Format("Copiado para a área de transferência ({0} × {1})", w, h),
                ru: string.Format("Скопировано в буфер ({0} × {1})", w, h));
        }

        public static string CopiedToClipboardShort
        {
            get
            {
                return Tr(
                    "已复制到剪贴板", "已複製到剪貼簿", "Copied to clipboard",
                    ja: "クリップボードにコピーしました", ko: "클립보드에 복사됨",
                    fr: "Copié dans le presse-papiers", de: "In Zwischenablage kopiert",
                    es: "Copiado al portapapeles", pt: "Copiado para a área de transferência",
                    ru: "Скопировано в буфер обмена");
            }
        }

        public static string SavedShort
        {
            get
            {
                return Tr(
                    "已保存", "已儲存", "Saved",
                    ja: "保存しました", ko: "저장됨",
                    fr: "Enregistré", de: "Gespeichert",
                    es: "Guardado", pt: "Salvo",
                    ru: "Сохранено");
            }
        }

        // Tray & Menu
        public static string StatusTooltip(string hk)
        {
            return Tr(
                string.Format("SpanShot — 跨屏横纵长截图 ({0})", hk),
                string.Format("SpanShot — 跨螢幕橫縱長截圖 ({0})", hk),
                string.Format("SpanShot — Cross-Screen & Scrolling Capture ({0})", hk),
                ja: string.Format("SpanShot — スクロール＆マルチ画面キャプチャ ({0})", hk),
                ko: string.Format("SpanShot — 스크롤 및 다중 모니터 캡처 ({0})", hk),
                fr: string.Format("SpanShot — Capture défilante & multi-écrans ({0})", hk),
                de: string.Format("SpanShot — Scroll- & Multi-Monitor-Aufnahme ({0})", hk),
                es: string.Format("SpanShot — Captura desplazable y multipantalla ({0})", hk),
                pt: string.Format("SpanShot — Captura rolante e multitelas ({0})", hk),
                ru: string.Format("SpanShot — Длинные и многоэкранные снимки ({0})", hk));
        }

        public static string MenuStartCapture(string hk)
        {
            return string.Format("{0} ({1})", StartCapture, hk);
        }

        public static string MenuVerticalScroll
        {
            get
            {
                return Tr(
                    "纵向长截图...", "縱向長截圖...", "Vertical Scroll Capture...",
                    ja: "縦スクロールキャプチャ...", ko: "세로 스크롤 캡처...",
                    fr: "Capture défilante verticale...", de: "Vertikale Scroll-Aufnahme...",
                    es: "Captura con desplazamiento vertical...", pt: "Captura de rolagem vertical...",
                    ru: "Вертикальный длинный снимок...");
            }
        }

        public static string MenuHorizontalScroll
        {
            get
            {
                return Tr(
                    "横向长截图...", "橫向長截圖...", "Horizontal Scroll Capture...",
                    ja: "横スクロールキャプチャ...", ko: "가로 스크롤 캡처...",
                    fr: "Capture défilante horizontale...", de: "Horizontale Scroll-Aufnahme...",
                    es: "Captura con desplazamiento horizontal...", pt: "Captura de rolagem horizontal...",
                    ru: "Горизонтальный длинный снимок...");
            }
        }

        public static string MenuWindowShadow { get { return WindowShadowLabel; } }

        public static string MenuQuickCopy
        {
            get
            {
                return Tr(
                    "快捷截图（只复制不弹窗）", "快捷截圖（只複製不彈窗）", "Quick Copy (No Preview)",
                    ja: "クイックコピー（プレビューなし）", ko: "빠른 복사 (미리보기 없음)",
                    fr: "Copie rapide (sans aperçu)", de: "Schnellkopie (ohne Vorschau)",
                    es: "Copia rápida (sin vista previa)", pt: "Cópia rápida (sem prévia)",
                    ru: "Быстрое копирование (без окна)");
            }
        }

        public static string MenuAutoSave { get { return AutoSaveLabel; } }

        public static string MenuPickAutoSaveDir
        {
            get
            {
                return Tr(
                    "选择自动保存目录...", "選擇自動儲存目錄...", "Select Auto-Save Folder...",
                    ja: "自動保存フォルダを選択...", ko: "자동 저장 폴더 선택...",
                    fr: "Choisir le dossier de sauvegarde...", de: "Auto-Speicherordner wählen...",
                    es: "Seleccionar carpeta de autoguardado...", pt: "Selecionar pasta de salvamento...",
                    ru: "Выбрать папку автосохранения...");
            }
        }

        public static string MenuKeepAlive { get { return KeepAliveLabel; } }
        public static string MenuAutoStart { get { return AutoStartLabel; } }

        public static string MenuLanguage
        {
            get
            {
                return Tr(
                    "语言 / Language", "語言 / Language", "Language",
                    ja: "言語 / Language", ko: "언어 / Language",
                    fr: "Langue / Language", de: "Sprache / Language",
                    es: "Idioma / Language", pt: "Idioma / Language",
                    ru: "Язык / Language");
            }
        }

        public static string MenuCheckUpdate { get { return CheckUpdate + "..."; } }

        public static string MenuShowMain
        {
            get
            {
                return Tr(
                    "显示主窗口", "顯示主視窗", "Show Main Window",
                    ja: "メインウィンドウを表示", ko: "메인 창 표시",
                    fr: "Afficher la fenêtre principale", de: "Hauptfenster anzeigen",
                    es: "Mostrar ventana principal", pt: "Mostrar janela principal",
                    ru: "Показать главное окно");
            }
        }

        public static string MenuQuitApp
        {
            get
            {
                return Tr(
                    "彻底退出 SpanShot", "徹底退出 SpanShot", "Quit SpanShot",
                    ja: "SpanShot を終了", ko: "SpanShot 종료",
                    fr: "Quitter SpanShot", de: "SpanShot beenden",
                    es: "Salir de SpanShot", pt: "Sair do SpanShot",
                    ru: "Выйти из SpanShot");
            }
        }

        // RegionSelectorForm
        public static string PromptVerticalScroll
        {
            get
            {
                return Tr(
                    "纵向长截图 · 请拖动框选区域或点击窗口 (Esc 退出)",
                    "縱向長截圖 · 請拖動框選區域或點選視窗 (Esc 退出)",
                    "Vertical Scroll · Drag region or click window (Esc to cancel)",
                    ja: "縦スクロール · 範囲をドラッグまたはウィンドウをクリック (Escで終了)",
                    ko: "세로 스크롤 · 영역을 드래그하거나 창을 클릭하세요 (Esc 취소)",
                    fr: "Défilement vertical · Glissez ou cliquez sur une fenêtre (Échap pour annuler)",
                    de: "Vertikales Scrollen · Bereich ziehen oder Fenster klicken (Esc zum Abbrechen)",
                    es: "Desplazamiento vertical · Arrastre o haga clic en ventana (Esc para cancelar)",
                    pt: "Rolagem vertical · Arraste ou clique na janela (Esc para cancelar)",
                    ru: "Вертикальная прокрутка · Выделите область или кликните окно (Esc — отмена)");
            }
        }

        public static string PromptHorizontalScroll
        {
            get
            {
                return Tr(
                    "横向长截图 · 请拖动框选区域或点击窗口 (Esc 退出)",
                    "橫向長截圖 · 請拖動框選區域或點選視窗 (Esc 退出)",
                    "Horizontal Scroll · Drag region or click window (Esc to cancel)",
                    ja: "横スクロール · 範囲をドラッグまたはウィンドウをクリック (Escで終了)",
                    ko: "가로 스크롤 · 영역을 드래그하거나 창을 클릭하세요 (Esc 취소)",
                    fr: "Défilement horizontal · Glissez ou cliquez sur une fenêtre (Échap pour annuler)",
                    de: "Horizontales Scrollen · Bereich ziehen oder Fenster klicken (Esc zum Abbrechen)",
                    es: "Desplazamiento horizontal · Arrastre o haga clic en ventana (Esc para cancelar)",
                    pt: "Rolagem horizontal · Arraste ou clique na janela (Esc para cancelar)",
                    ru: "Горизонтальная прокрутка · Выделите область или кликните окно (Esc — отмена)");
            }
        }

        public static string PromptNormalCapture
        {
            get
            {
                return Tr(
                    "请拖动框选区域或点击窗口 · 右键或 Esc 退出",
                    "請拖動框選區域或點選視窗 · 右鍵或 Esc 退出",
                    "Drag to select region or click a window · Right-click or Esc to cancel",
                    ja: "範囲をドラッグまたはウィンドウをクリック · 右クリック/Escで終了",
                    ko: "영역을 드래그하거나 창을 클릭 · 우클릭 또는 Esc로 취소",
                    fr: "Glissez pour sélectionner ou cliquez une fenêtre · Clic droit ou Échap",
                    de: "Bereich ziehen oder Fenster klicken · Rechtsklick oder Esc zum Abbrechen",
                    es: "Arrastre para seleccionar o clic en ventana · Clic derecho o Esc",
                    pt: "Arraste para selecionar ou clique na janela · Clique direito ou Esc",
                    ru: "Выделите область или кликните окно · ПКМ или Esc для отмены");
            }
        }

        public static string SizeBadgeWithWindowShadow(int w, int h)
        {
            return Tr(
                string.Format("{0} × {1} px · 圆角阴影", w, h),
                string.Format("{0} × {1} px · 圓角陰影", w, h),
                string.Format("{0} × {1} px · Window Shadow", w, h),
                ja: string.Format("{0} × {1} px · 角丸と影", w, h),
                ko: string.Format("{0} × {1} px · 창 그림자", w, h),
                fr: string.Format("{0} × {1} px · Ombre", w, h),
                de: string.Format("{0} × {1} px · Schatten", w, h),
                es: string.Format("{0} × {1} px · Sombra", w, h),
                pt: string.Format("{0} × {1} px · Sombra", w, h),
                ru: string.Format("{0} × {1} px · С тенью", w, h));
        }

        public static string ToolbarVerticalScrollBtn
        {
            get
            {
                return Tr(
                    "纵向长截", "縱向長截", "V-Scroll",
                    ja: "縦長撮影", ko: "세로 캡처",
                    fr: "Défil. V", de: "V-Scroll",
                    es: "Desp. V", pt: "Rolag. V",
                    ru: "Верт.");
            }
        }

        public static string ToolbarHorizontalScrollBtn
        {
            get
            {
                return Tr(
                    "横向长截", "橫向長截", "H-Scroll",
                    ja: "横長撮影", ko: "가로 캡처",
                    fr: "Défil. H", de: "H-Scroll",
                    es: "Desp. H", pt: "Rolag. H",
                    ru: "Гориз.");
            }
        }

        public static string TipRectTool
        {
            get
            {
                return Tr("矩形", "矩形", "Rectangle", ja: "四角形", ko: "사각형", fr: "Rectangle", de: "Rechteck", es: "Rectángulo", pt: "Retângulo", ru: "Прямоугольник");
            }
        }

        public static string TipArrowTool
        {
            get
            {
                return Tr("箭头", "箭頭", "Arrow", ja: "矢印", ko: "화살표", fr: "Flèche", de: "Pfeil", es: "Flecha", pt: "Seta", ru: "Стрелка");
            }
        }

        public static string TipPenTool
        {
            get
            {
                return Tr("画笔", "畫筆", "Pen", ja: "ペン", ko: "펜", fr: "Stylo", de: "Stift", es: "Lápiz", pt: "Caneta", ru: "Перо");
            }
        }

        public static string TipVerticalScroll
        {
            get
            {
                return Tr("纵向长截图 (V)", "縱向長截圖 (V)", "Vertical Scroll (V)", ja: "縦スクロール (V)", ko: "세로 스크롤 (V)", fr: "Défilement vertical (V)", de: "Vertikal scrollen (V)", es: "Desplazamiento vertical (V)", pt: "Rolagem vertical (V)", ru: "Вертикальный снимок (V)");
            }
        }

        public static string TipHorizontalScroll
        {
            get
            {
                return Tr("横向长截图 (H)", "橫向長截圖 (H)", "Horizontal Scroll (H)", ja: "横スクロール (H)", ko: "가로 스크롤 (H)", fr: "Défilement horizontal (H)", de: "Horizontal scrollen (H)", es: "Desplazamiento horizontal (H)", pt: "Rolagem horizontal (H)", ru: "Горизонтальный снимок (H)");
            }
        }

        public static string TipUndo
        {
            get
            {
                return Tr("撤销 (Ctrl+Z)", "復原 (Ctrl+Z)", "Undo (Ctrl+Z)", ja: "元に戻す (Ctrl+Z)", ko: "실행 취소 (Ctrl+Z)", fr: "Annuler (Ctrl+Z)", de: "Rückgängig (Ctrl+Z)", es: "Deshacer (Ctrl+Z)", pt: "Desfazer (Ctrl+Z)", ru: "Отменить (Ctrl+Z)");
            }
        }

        public static string TipPin
        {
            get
            {
                return Tr("贴图 (P)", "釘選貼圖 (P)", "Pin to Screen (P)", ja: "ピン留め (P)", ko: "화면 고정 (P)", fr: "Épingler (P)", de: "Anheften (P)", es: "Fijar (P)", pt: "Fixar (P)", ru: "Закрепить (P)");
            }
        }

        public static string TipSave
        {
            get
            {
                return Tr("保存 (Ctrl+S)", "儲存 (Ctrl+S)", "Save (Ctrl+S)", ja: "保存 (Ctrl+S)", ko: "저장 (Ctrl+S)", fr: "Enregistrer (Ctrl+S)", de: "Speichern (Ctrl+S)", es: "Guardar (Ctrl+S)", pt: "Salvar (Ctrl+S)", ru: "Сохранить (Ctrl+S)");
            }
        }

        public static string TipCancel
        {
            get
            {
                return Tr("退出 (Esc)", "退出 (Esc)", "Cancel (Esc)", ja: "キャンセル (Esc)", ko: "취소 (Esc)", fr: "Annuler (Échap)", de: "Abbrechen (Esc)", es: "Cancelar (Esc)", pt: "Cancelar (Esc)", ru: "Отмена (Esc)");
            }
        }

        public static string TipFinish
        {
            get
            {
                return Tr("完成 (Enter)", "完成 (Enter)", "Done (Enter)", ja: "完了 (Enter)", ko: "완료 (Enter)", fr: "Terminer (Entrée)", de: "Fertig (Enter)", es: "Listo (Enter)", pt: "Concluir (Enter)", ru: "Готово (Enter)");
            }
        }

        // ScrollCaptureSessionForm
        public static string TitleVerticalScroll
        {
            get
            {
                return Tr("纵向长截图", "縱向長截圖", "Vertical Scroll", ja: "縦スクロール", ko: "세로 스크롤", fr: "Défilement V", de: "Vertikal-Scroll", es: "Desplazamiento V", pt: "Rolagem V", ru: "Верт. снимок");
            }
        }

        public static string TitleHorizontalScroll
        {
            get
            {
                return Tr("横向长截图", "橫向長截圖", "Horizontal Scroll", ja: "横スクロール", ko: "가로 스크롤", fr: "Défilement H", de: "Horizontal-Scroll", es: "Desplazamiento H", pt: "Rolagem H", ru: "Гориз. снимок");
            }
        }

        public static string TitleNormalShot
        {
            get
            {
                return Tr("截图", "截圖", "Screenshot", ja: "スクリーンショット", ko: "스크린샷", fr: "Capture", de: "Aufnahme", es: "Captura", pt: "Captura", ru: "Снимок");
            }
        }

        public static string BtnPauseScroll
        {
            get
            {
                return Tr("暂停", "暫停", "Pause", ja: "一時停止", ko: "일시정지", fr: "Pause", de: "Pause", es: "Pausar", pt: "Pausar", ru: "Пауза");
            }
        }

        public static string BtnAutoScroll
        {
            get
            {
                return Tr("自动滚动", "自動捲動", "Auto Scroll", ja: "自動スクロール", ko: "자동 스크롤", fr: "Défil. auto", de: "Auto-Scroll", es: "Auto-despl.", pt: "Auto-rolagem", ru: "Автоскролл");
            }
        }

        public static string BtnDone
        {
            get
            {
                return Tr("完成", "完成", "Done", ja: "完了", ko: "완료", fr: "OK", de: "Fertig", es: "Listo", pt: "OK", ru: "Готово");
            }
        }

        // ResultPreviewForm
        public static string PreviewPan
        {
            get
            {
                return Tr("浏览", "瀏覽", "Pan", ja: "移動", ko: "이동", fr: "Main", de: "Bewegen", es: "Mover", pt: "Mover", ru: "Обзор");
            }
        }

        public static string PreviewRect
        {
            get
            {
                return Tr("方框", "方框", "Rect", ja: "四角", ko: "사각형", fr: "Cadre", de: "Rechteck", es: "Cuadro", pt: "Retâng.", ru: "Рамка");
            }
        }

        public static string PreviewArrow
        {
            get
            {
                return Tr("箭头", "箭頭", "Arrow", ja: "矢印", ko: "화살표", fr: "Flèche", de: "Pfeil", es: "Flecha", pt: "Seta", ru: "Стрелка");
            }
        }

        public static string PreviewPen
        {
            get
            {
                return Tr("画笔", "畫筆", "Pen", ja: "ペン", ko: "펜", fr: "Stylo", de: "Stift", es: "Lápiz", pt: "Caneta", ru: "Перо");
            }
        }

        public static string PreviewCrop
        {
            get
            {
                return Tr("裁剪", "裁剪", "Crop", ja: "切り抜き", ko: "자르기", fr: "Rogner", de: "Zuschnitt", es: "Recortar", pt: "Cortar", ru: "Обрезка");
            }
        }

        public static string PreviewUndo
        {
            get
            {
                return Tr("撤销", "復原", "Undo", ja: "戻す", ko: "취소", fr: "Annuler", de: "Zurück", es: "Deshacer", pt: "Desfazer", ru: "Отмена");
            }
        }

        public static string PreviewFitWindow
        {
            get
            {
                return Tr("适应窗口", "適應視窗", "Fit", ja: "全体表示", ko: "창 맞춤", fr: "Ajuster", de: "Anpassen", es: "Ajustar", pt: "Ajustar", ru: "Вписать");
            }
        }

        public static string PreviewPin
        {
            get
            {
                return Tr("钉选", "釘選", "Pin", ja: "ピン", ko: "고정", fr: "Épingler", de: "Pin", es: "Fijar", pt: "Fixar", ru: "Пин");
            }
        }

        public static string PreviewSave
        {
            get
            {
                return Tr("下载", "儲存", "Save", ja: "保存", ko: "저장", fr: "Sauver", de: "Speichern", es: "Guardar", pt: "Salvar", ru: "Сохр.");
            }
        }

        public static string PreviewFinish
        {
            get
            {
                return Tr("完成", "完成", "Done", ja: "完了", ko: "완료", fr: "Terminer", de: "Fertig", es: "Listo", pt: "Concluir", ru: "Готово");
            }
        }

        public static string SaveFileFilter
        {
            get
            {
                return Tr(
                    "PNG 图像 (*.png)|*.png|JPEG 图像 (*.jpg)|*.jpg",
                    "PNG 影像 (*.png)|*.png|JPEG 影像 (*.jpg)|*.jpg",
                    "PNG Image (*.png)|*.png|JPEG Image (*.jpg)|*.jpg",
                    ja: "PNG 画像 (*.png)|*.png|JPEG 画像 (*.jpg)|*.jpg",
                    ko: "PNG 이미지 (*.png)|*.png|JPEG 이미지 (*.jpg)|*.jpg",
                    fr: "Image PNG (*.png)|*.png|Image JPEG (*.jpg)|*.jpg",
                    de: "PNG-Bild (*.png)|*.png|JPEG-Bild (*.jpg)|*.jpg",
                    es: "Imagen PNG (*.png)|*.png|Imagen JPEG (*.jpg)|*.jpg",
                    pt: "Imagem PNG (*.png)|*.png|Imagem JPEG (*.jpg)|*.jpg",
                    ru: "Изображение PNG (*.png)|*.png|Изображение JPEG (*.jpg)|*.jpg");
            }
        }

        // PinWindowForm
        public static string PinCopyImage
        {
            get
            {
                return Tr("复制图像 (Ctrl+C)", "複製影像 (Ctrl+C)", "Copy Image (Ctrl+C)", ja: "画像をコピー (Ctrl+C)", ko: "이미지 복사 (Ctrl+C)", fr: "Copier l'image (Ctrl+C)", de: "Bild kopieren (Ctrl+C)", es: "Copiar imagen (Ctrl+C)", pt: "Copiar imagem (Ctrl+C)", ru: "Копировать (Ctrl+C)");
            }
        }

        public static string PinResetSize
        {
            get
            {
                return Tr("还原 100% 尺寸", "還原 100% 尺寸", "Actual Size (100%)", ja: "100% サイズに戻す", ko: "원래 크기 (100%)", fr: "Taille réelle (100%)", de: "Originalgröße (100%)", es: "Tamaño real (100%)", pt: "Tamanho real (100%)", ru: "Масштаб 100%");
            }
        }

        public static string PinClose
        {
            get
            {
                return Tr("关闭贴图 (Esc / 双击)", "關閉貼圖 (Esc / 雙擊)", "Close Pin (Esc / Double-click)", ja: "閉じる (Esc / ダブルクリック)", ko: "닫기 (Esc / 더블클릭)", fr: "Fermer (Échap / Double-clic)", de: "Schließen (Esc / Doppelklick)", es: "Cerrar (Esc / Doble clic)", pt: "Fechar (Esc / Duplo clique)", ru: "Закрыть (Esc / Двойной клик)");
            }
        }

        // Folder Picker Dialog
        public static string FolderPickerTitle
        {
            get
            {
                return Tr("选择截图自动保存目录", "選擇截圖自動儲存目錄", "Select Auto-Save Folder", ja: "自動保存フォルダの選択", ko: "자동 저장 폴더 선택", fr: "Choisir le dossier de sauvegarde", de: "Auto-Speicherordner wählen", es: "Seleccionar carpeta de autoguardado", pt: "Selecionar pasta de salvamento", ru: "Выбор папки автосохранения");
            }
        }
    }
}
