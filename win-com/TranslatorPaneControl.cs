using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DocTranslatorAddIn
{
    internal static class UiDpi
    {
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(IntPtr hdc, int nIndex);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        private const int EM_SETCUEBANNER = 0x1501;

        public static float GetSystemScale()
        {
            try
            {
                IntPtr dc = GetDC(IntPtr.Zero);
                if (dc != IntPtr.Zero)
                {
                    int dpi = GetDeviceCaps(dc, 88);
                    ReleaseDC(IntPtr.Zero, dc);
                    if (dpi >= 96 && dpi <= 384) return dpi / 96f;
                }
            }
            catch { }
            return 1f;
        }

        public static float GetControlScale(Control ctrl)
        {
            try
            {
                if (ctrl != null && ctrl.IsHandleCreated)
                {
                    uint dpi = GetDpiForWindow(ctrl.Handle);
                    if (dpi >= 96 && dpi <= 384) return dpi / 96f;
                }
            }
            catch { }
            return GetSystemScale();
        }

        public static int GetPhysicalScreenWidth()
        {
            try
            {
                int w = GetSystemMetrics(0);
                if (w > 0) return w;
            }
            catch { }
            return Screen.PrimaryScreen.Bounds.Width;
        }

        public static int RecommendedPaneWidthPx(int dip96)
        {
            float sc = GetSystemScale();
            int desired = (int)Math.Round(dip96 * sc);
            int maxW = Math.Max(dip96, (int)(GetPhysicalScreenWidth() * 0.42));
            return Math.Min(desired, maxW);
        }

        public static void SetCueBanner(TextBox tb, string text)
        {
            if (tb == null || tb.Multiline) return;
            Action apply = () =>
            {
                try
                {
                    if (!tb.IsDisposed && tb.IsHandleCreated)
                        SendMessage(tb.Handle, EM_SETCUEBANNER, (IntPtr)1, text ?? "");
                }
                catch { }
            };
            if (tb.IsHandleCreated) apply();
            else tb.HandleCreated += (s, e) => apply();
        }
    }

    [ComVisible(true)]
    [Guid("B2F56E20-7D3C-4C0F-8B22-6F91E3020002")]
    [ProgId("DocTranslatorAddIn.TaskPaneControl")]
    [ClassInterface(ClassInterfaceType.AutoDual)]
    public class TranslatorPaneControl : UserControl
    {
        private WordTranslateAdapter _adapter;
        private readonly float _scale;
        private int _lineH;
        private bool _isZh = true;
        private volatile bool _running;
        private volatile bool _shuttingDown;
        private bool _bindingUi;
        private bool _secretsCorrupt;
        private CancellationTokenSource _cts;
        private readonly List<Dictionary<string, object>> _lastFailedUnits = new List<Dictionary<string, object>>();
        private readonly List<string> _failedUnitIds = new List<string>();
        private readonly List<Label> _wrapLabels = new List<Label>();
        private readonly List<Image> _ownedImages = new List<Image>();

        // Only committed translations may be reused by a later run. Replacing
        // the cache when settings change also isolates any run still in flight.
        private ConcurrentDictionary<string, string> _sessionCache = new ConcurrentDictionary<string, string>();
        private long _rateGateUntilTicks;

        private List<Dictionary<string, object>> _profiles = new List<Dictionary<string, object>>();
        private string _activeProfileId = "p_ms_free";
        private string _editingProfileId = "p_ms_free";
        private string _customPrompt = "";
        private string _glossaryText = "";
        private string _translationHexColor = "#1D4ED8";
        private string _currentViewMode = "bilingual";
        private CancellationTokenSource _quickCts;
        private bool _testBusy;

        // Cached disposable GDI resources (zero GDI leaks!)
        private readonly Font _fontBase;
        private readonly Font _fontBold;
        private readonly Font _fontTitle;
        private readonly Font _fontCardTitle;
        private readonly Font _fontSmall;
        private readonly Font _fontSmallBold;
        private readonly Font _fontMono;
        private readonly Font _fontMonoSmall;
        private readonly ToolTip _toolTip;
        private readonly Pen _penBorder;
        private readonly Pen _penWarnBorder;

        // Snapshot the Windows app theme on load. Use window luminance in high contrast.
        private static bool UseDarkTheme()
        {
            if (SystemInformation.HighContrast) return SystemColors.Window.GetBrightness() < 0.5f;
            try
            {
                return Convert.ToInt32(Microsoft.Win32.Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme", 1) ?? 1) == 0;
            }
            catch { return false; }
        }

        private static readonly bool Dark = UseDarkTheme();
        private static Color Tone(string light, string dark)
        {
            return ColorTranslator.FromHtml(Dark ? dark : light);
        }

        private static readonly Color ColBg = Tone("#edf4f3", "#101c23");
        private static readonly Color ColCard = Tone("#ffffff", "#1a2a32");
        private static readonly Color ColBorder = Tone("#cad9d6", "#536974");
        private static readonly Color ColText = Tone("#0f172a", "#f1faf9");
        private static readonly Color ColMuted = Tone("#475569", "#bfd0d7");
        private static readonly Color ColTeal = Tone("#0f766e", "#78e8cd");
        private static readonly Color ColBlue = Tone("#144a70", "#9bd5ff");
        private static readonly Color ColPurple = Tone("#6d28d9", "#dfceff");
        private static readonly Color ColDanger = Tone("#b91c1c", "#ffb4b4");
        private static readonly Color ColDangerBg = Tone("#fef2f2", "#48232c");
        private static readonly Color ColDangerBorder = Tone("#fca5a5", "#a96775");
        private static readonly Color ColMtBg = Tone("#eff6ff", "#203e57");
        private static readonly Color ColMtBorder = Tone("#bfdbfe", "#4b7392");
        private static readonly Color ColLlmBg = Tone("#f5f3ff", "#382e50");
        private static readonly Color ColLlmBorder = Tone("#ddd6fe", "#7c67a3");
        private static readonly Color ColSoft = Tone("#ecfdf5", "#16443f");
        private static readonly Color ColBrand = Color.FromArgb(16, 75, 72);
        private static readonly Color ColAction = Color.FromArgb(11, 112, 103);

        private static readonly string[,] LangDefs = {
            {"auto",  "自动检测", "Auto Detect"},
            {"zh-CN", "简体中文", "Chinese (Simplified)"},
            {"zh-TW", "繁体中文", "Chinese (Traditional)"},
            {"en",    "英语",     "English"},
            {"ja",    "日语",     "Japanese"},
            {"ko",    "韩语",     "Korean"},
            {"fr",    "法语",     "French"},
            {"de",    "德语",     "German"},
            {"es",    "西班牙语", "Spanish"},
            {"ru",    "俄语",     "Russian"},
            {"pt",    "葡萄牙语", "Portuguese"},
            {"ar",    "阿拉伯语", "Arabic"}
        };

        private static readonly string[,] ProviderDefs = {
            {"microsoft-free", "[机翻] 微软翻译（免Key免费版 / Edge）",               "[MT] Microsoft Free (No Key / Edge)"},
            {"microsoft",      "[机翻] Azure 翻译（官方认知服务 API v3）",            "[MT] Azure Translator (Official API v3)"},
            {"baidu",          "[机翻] 百度翻译开放平台 (MD5 签名)",                  "[MT] Baidu Translate (MD5 Sign)"},
            {"tencent",        "[机翻] 腾讯翻译君 (TMT v3 / TC3 签名)",              "[MT] Tencent TMT (TC3 Sign)"},
            {"youdao",         "[机翻] 有道智云翻译 (SHA256 v3)",                     "[MT] Youdao Translate (SHA256 v3)"},
            {"deepl",          "[机翻] DeepL API (Free / Pro)",                      "[MT] DeepL API (Free / Pro)"},
            {"google",         "[机翻] Google Cloud Translate (v2)",                 "[MT] Google Cloud Translate (v2)"},
            {"niutrans",       "[机翻] 小牛翻译开放 API (自填 Key)",                  "[MT] NiuTrans Open API (Own Key)"},
            {"openai-compat",  "[大模型] OpenAI 兼容 (DeepSeek/GPT/通义/Kimi/Ollama)","[LLM] OpenAI Compatible"},
            {"anthropic",      "[大模型] Anthropic Claude (原生协议)",                "[LLM] Anthropic Claude (Native)"},
            {"gemini",         "[大模型] Google Gemini (原生协议)",                   "[LLM] Google Gemini (Native)"},
            {"azure-openai",   "[大模型] Azure OpenAI",                              "[LLM] Azure OpenAI"},
            {"custom-http",    "[通用] 自定义 HTTP 接口模板",                         "[Custom] Generic HTTP Template"}
        };

        // 3x3 MT Presets: { labelZh, labelEn, id, nameZh, nameEn, type, baseUrl, region, deeplTier }
        private static readonly string[,] MtPresets = {
            {"微软翻译(免Key)", "Microsoft (Free)", "p_ms_free",   "[机翻] 微软翻译 (免Key免费版)", "[MT] Microsoft Free (No Key)",     "microsoft-free", "", "", ""},
            {"Azure 翻译(API)", "Azure API v3",     "p_microsoft", "[机翻] Azure 翻译 (官方API)",   "[MT] Azure Translator (API v3)",   "microsoft",      "", "eastasia", ""},
            {"DeepL API",      "DeepL API",        "p_deepl",     "[机翻] DeepL API",              "[MT] DeepL API",                   "deepl",          "", "", "free"},
            {"百度翻译",        "Baidu MT",         "p_baidu",     "[机翻] 百度翻译",               "[MT] Baidu Translate",             "baidu",          "", "", ""},
            {"腾讯翻译君",      "Tencent TMT",      "p_tencent",   "[机翻] 腾讯翻译君",             "[MT] Tencent TMT",                 "tencent",        "", "ap-beijing", ""},
            {"有道智云",        "Youdao MT",        "p_youdao",    "[机翻] 有道智云翻译",           "[MT] Youdao Translate",            "youdao",         "", "", ""},
            {"Google 翻译",    "Google Translate", "p_google",    "[机翻] Google 翻译",            "[MT] Google Translate",            "google",         "", "", ""},
            {"小牛开放API",     "NiuTrans API",     "p_niutrans",  "[机翻] 小牛翻译 API",           "[MT] NiuTrans API",                "niutrans",       "", "", ""},
            {"自定义 HTTP",     "Custom HTTP",      "p_custom",    "[通用] 自定义 HTTP",            "[Custom] HTTP Template",           "custom-http",    "https://example.com/translate", "", ""}
        };

        // 3x4 LLM Presets: { labelZh, labelEn, id, nameZh, nameEn, type, baseUrl, model, defaultKey }
        private static readonly string[,] LlmPresets = {
            {"DeepSeek",    "DeepSeek",     "p_deepseek",  "[大模型] DeepSeek",    "[LLM] DeepSeek",     "openai-compat", "https://api.deepseek.com/v1", "deepseek-chat", ""},
            {"OpenAI",      "OpenAI",       "p_openai",    "[大模型] OpenAI",      "[LLM] OpenAI",       "openai-compat", "https://api.openai.com/v1", "gpt-4o-mini", ""},
            {"通义千问",     "Qwen",         "p_qwen",      "[大模型] 通义千问",     "[LLM] Qwen",         "openai-compat", "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen-plus", ""},
            {"Kimi",        "Kimi",         "p_kimi",      "[大模型] Kimi",        "[LLM] Kimi",         "openai-compat", "https://api.moonshot.cn/v1", "moonshot-v1-8k", ""},
            {"豆包/方舟",    "Doubao",       "p_doubao",    "[大模型] 豆包",        "[LLM] Doubao",       "openai-compat", "https://ark.cn-beijing.volces.com/api/v3", "doubao-1-5-pro-32k-250115", ""},
            {"硅基流动",     "SiliconFlow",  "p_sf",        "[大模型] 硅基流动",     "[LLM] SiliconFlow",  "openai-compat", "https://api.siliconflow.cn/v1", "Qwen/Qwen2.5-72B-Instruct", ""},
            {"OpenRouter",  "OpenRouter",   "p_or",        "[大模型] OpenRouter",  "[LLM] OpenRouter",   "openai-compat", "https://openrouter.ai/api/v1", "openai/gpt-4o-mini", ""},
            {"Ollama 本地",  "Local Ollama", "p_ollama",    "[大模型] 本地 Ollama",  "[LLM] Local Ollama", "openai-compat", "http://127.0.0.1:11434/v1", "qwen2.5:7b", "ollama"},
            {"LM Studio",   "LM Studio",    "p_lmstudio",  "[大模型] LM Studio",   "[LLM] LM Studio",    "openai-compat", "http://127.0.0.1:1234/v1", "local-model", "lm-studio"},
            {"Claude",      "Claude",       "p_claude",    "[大模型] Claude",      "[LLM] Claude",       "anthropic",     "https://api.anthropic.com", "claude-3-5-sonnet-20241022", ""},
            {"Gemini",      "Gemini",       "p_gemini",    "[大模型] Gemini",      "[LLM] Gemini",       "gemini",        "https://generativelanguage.googleapis.com", "gemini-2.5-flash", ""},
            {"Azure AI",    "Azure OpenAI", "p_azure",     "[大模型] Azure OpenAI","[LLM] Azure OpenAI", "azure-openai",  "https://YOUR-RESOURCE.openai.azure.com", "gpt-4o", ""}
        };

        private static readonly Dictionary<string, string> BuiltInProfileEnNames = new Dictionary<string, string>();
        private static readonly Dictionary<string, string> BuiltInProfileZhNames = new Dictionary<string, string>();

        static TranslatorPaneControl()
        {
            for (int i = 0; i < MtPresets.GetLength(0); i++)
            {
                BuiltInProfileZhNames[MtPresets[i, 2]] = MtPresets[i, 3];
                BuiltInProfileEnNames[MtPresets[i, 2]] = MtPresets[i, 4];
            }
            for (int i = 0; i < LlmPresets.GetLength(0); i++)
            {
                BuiltInProfileZhNames[LlmPresets[i, 2]] = LlmPresets[i, 3];
                BuiltInProfileEnNames[LlmPresets[i, 2]] = LlmPresets[i, 4];
            }
        }

        // Top nav & pages
        private Label _lblTitle, _lblStatus;
        private Button _btnLang, _btnOpenLog;
        private Button[] _navBtns;
        private Panel[] _navIndicators;
        private Panel[] _pages;
        private int _currentPage;

        // Page 0 (Translate)
        private ComboBox _cboActiveProfile, _cboSrcLang, _cboTgtLang, _cboPlacement, _cboVisual, _cboHlColor;
        private Label _lblEngineBadge, _lblKeyWarn, _lblCtxLabel, _lblProgStats, _lblAdvSummary;
        private Button _btnTransAll, _btnTransSel, _btnAbort, _btnRetryFailed, _btnPickColor, _btnToggleAdv, _btnSwapLang;
        private Button _btnViewBi, _btnViewSrc, _btnViewTgt, _btnExpTgt, _btnExpBi, _btnRest;
        private Panel _pnlVisualSub, _pnlProgress, _pnlKeyWarn, _pnlProviderHint, _pnlAdvBody;
        private ProgressBar _progBar;
        private ListBox _lstFailed;
        private CheckBox _chkStripNum, _chkPreserveInline, _chkSmartSkip, _chkResume;
        private CheckBox _chkBody, _chkTables, _chkHeaders, _chkFooters, _chkTextBoxes, _chkFootnotes;
        private NumericUpDown _numConcurrency, _numContextWin;

        // Page 1 (Helper)
        private Label _lblHelperStrip, _lblHelperCharCount;
        private TextBox _txtHelperSrc, _txtHelperDst;
        private CheckBox _chkAutoCopy, _chkGrabAutoTr;
        private Button _btnQuickTr, _btnReplaceSel;

        // Page 2 (Engines)
        private readonly List<Button> _mtPresetBtns = new List<Button>();
        private readonly List<Button> _llmPresetBtns = new List<Button>();
        private ComboBox _cboEditProfile, _cboProviderType, _cboDeeplTier;
        private Label _lblEngineCountBadge, _lblProviderHint, _lblFieldAppId, _lblFieldApiKey, _lblFieldModel, _lblFieldBaseUrl, _lblFieldRegion, _lblTestRes;
        private Panel _rowDeeplTier, _rowAppId, _rowApiKey, _rowModel, _rowBaseUrl, _rowRegion, _rowBodyTpl, _rowRespPath, _rowExtraHdr, _pnlAdvEndpoint;
        private TextBox _txtCfgName, _txtCfgBaseUrl, _txtCfgAppId, _txtCfgApiKey, _txtCfgModel, _txtCfgRegion, _txtCfgExtraHdr, _txtCfgBodyTpl, _txtCfgRespPath;
        private Button _btnToggleKeyVis, _btnTestApi, _btnToggleEndpointAdv, _btnNewProfile, _btnSaveAsProfile, _btnDelProfile, _btnEngineHelp;

        // Page 3 (Glossary & Prompt)
        private TextBox _txtCustomPrompt, _txtGlossary;

        // Required public contract called by Connect.cs
        public bool IsTranslating { get { return _running; } }

        public void BeginShutdown()
        {
            _shuttingDown = true;
            CancelQuickTranslation();
            var cts = Interlocked.Exchange(ref _cts, null);
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
                try { cts.Dispose(); } catch { }
            }
        }

        public void SyncViewButtonFromRibbon(string mode)
        {
            if (IsDisposed) return;
            Action apply = () => { if (!IsDisposed) HighlightActiveViewButton(mode); };
            if (InvokeRequired && IsHandleCreated) { try { BeginInvoke(apply); } catch { } }
            else apply();
        }

        public TranslatorPaneControl()
        {
            AutoScaleMode = AutoScaleMode.None;
            _scale = UiDpi.GetSystemScale();
            Dock = DockStyle.Fill;

            _fontBase = new Font("Microsoft YaHei UI", 9.0F, FontStyle.Regular);
            _fontBold = new Font("Microsoft YaHei UI", 9.0F, FontStyle.Bold);
            _fontTitle = new Font("Microsoft YaHei UI", 10.4F, FontStyle.Bold);
            _fontCardTitle = new Font("Microsoft YaHei UI", 9.2F, FontStyle.Bold);
            _fontSmall = new Font("Microsoft YaHei UI", 8.3F, FontStyle.Regular);
            _fontSmallBold = new Font("Microsoft YaHei UI", 8.3F, FontStyle.Bold);
            _fontMono = new Font("Consolas", 9.1F, FontStyle.Regular);
            _fontMonoSmall = new Font("Consolas", 8.6F, FontStyle.Regular);
            _toolTip = new ToolTip { InitialDelay = 350, AutoPopDelay = 8000, ReshowDelay = 120, ShowAlways = true };
            _penBorder = new Pen(ColBorder, 1);
            _penWarnBorder = new Pen(Color.FromArgb(253, 230, 138), 1);

            Font = _fontBase;
            BackColor = ColBg;
            ForeColor = ColText;
            _lineH = Math.Max(S(18), TextRenderer.MeasureText("中文Ag", _fontBase).Height);

            InitDefaultProfiles();
            BuildUI();
            ApplyFieldColors(this);
            BindProfileCombos();
            UpdateAdvSummary();
            UpdateToolTips();
            HighlightActiveViewButton("bilingual");
            SelectPage(0);
            SizeChanged += (s, e) => UpdateWrapLabelWidths();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                BeginShutdown();
                try { _toolTip.Dispose(); } catch { }
                foreach (var img in _ownedImages) { try { img.Dispose(); } catch { } }
                _ownedImages.Clear();
                try { _fontBase.Dispose(); } catch { }
                try { _fontBold.Dispose(); } catch { }
                try { _fontTitle.Dispose(); } catch { }
                try { _fontCardTitle.Dispose(); } catch { }
                try { _fontSmall.Dispose(); } catch { }
                try { _fontSmallBold.Dispose(); } catch { }
                try { _fontMono.Dispose(); } catch { }
                try { _fontMonoSmall.Dispose(); } catch { }
                try { _penBorder.Dispose(); } catch { }
                try { _penWarnBorder.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }

        private void ApplyBtnIcon(Button btn, string kind, Color color)
        {
            try
            {
                int sz = Math.Max(14, S(14));
                var bmp = RibbonIcons.CreateButtonIcon(kind, sz, color);
                _ownedImages.Add(bmp);
                btn.Image = bmp;
                btn.ImageAlign = ContentAlignment.MiddleCenter;
                btn.TextAlign = ContentAlignment.MiddleCenter;
                btn.TextImageRelation = TextImageRelation.ImageBeforeText;
            }
            catch { }
        }

        private void UpdateWrapLabelWidths()
        {
            int maxW = Math.Max(S(180), ClientSize.Width - S(62));
            foreach (var lbl in _wrapLabels)
            {
                if (lbl != null && !lbl.IsDisposed) lbl.MaximumSize = new Size(maxW, 0);
            }
        }

        private int S(int px96) { return Math.Max(1, (int)Math.Round(px96 * _scale)); }
        private int S0(int px96) { return (int)Math.Round(px96 * _scale); }
        private Padding SP(int all) { int v = S0(all); return new Padding(v); }
        private Padding SP(int l, int t, int r, int b) { return new Padding(S0(l), S0(t), S0(r), S0(b)); }

        private static bool IsLlmProvider(string type)
        {
            return type == "openai-compat" || type == "anthropic" || type == "gemini" || type == "azure-openai";
        }

        private static bool NeedsAppId(string type)
        {
            return type == "baidu" || type == "tencent" || type == "youdao";
        }

        private static bool SupportsInlineMarkup(string type)
        {
            return IsLlmProvider(type) || type == "deepl" || type == "microsoft-free" || type == "microsoft" || type == "google";
        }

        private static bool IsHtmlEntityProvider(string type)
        {
            return type == "microsoft-free" || type == "microsoft" || type == "deepl" || type == "google";
        }

        private static bool IsProfileReady(Dictionary<string, object> p)
        {
            if (p == null) return false;
            string pt = GetStr(p, "type", "microsoft-free");
            if (pt == "microsoft-free") return true;
            string url = GetStr(p, "baseUrl");
            if (pt == "custom-http") return !string.IsNullOrWhiteSpace(url);
            if (url.IndexOf("127.0.0.1", StringComparison.OrdinalIgnoreCase) >= 0 || url.IndexOf("localhost", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            string key = GetStr(p, "apiKey");
            if (string.IsNullOrWhiteSpace(key)) return false;
            if (NeedsAppId(pt) && string.IsNullOrWhiteSpace(GetStr(p, "appId"))) return false;
            return true;
        }

        private static bool IsCustomProfile(Dictionary<string, object> p)
        {
            if (p == null) return false;
            string id = GetStr(p, "id");
            return !BuiltInProfileZhNames.ContainsKey(id);
        }

        private string GetLocalizedProfileName(Dictionary<string, object> p)
        {
            if (p == null) return "";
            string id = GetStr(p, "id");
            string rawName = GetStr(p, "name", "Unnamed");
            // Localize built-in profile names cleanly when they haven't been customized by the user!
            if (BuiltInProfileZhNames.ContainsKey(id) && BuiltInProfileEnNames.ContainsKey(id))
            {
                string zh = BuiltInProfileZhNames[id];
                string en = BuiltInProfileEnNames[id];
                if (rawName == zh || rawName == en) return _isZh ? zh : en;
            }
            return rawName;
        }

        private void UpdateEngineCountBadge()
        {
            if (_lblEngineCountBadge == null || _lblEngineCountBadge.IsDisposed) return;
            int customCnt = 0;
            foreach (var p in _profiles) if (IsCustomProfile(p)) customCnt++;
            if (customCnt > 0)
            {
                _lblEngineCountBadge.Text = _isZh
                    ? string.Format("共 {0} 个 · {1} 自定义", _profiles.Count, customCnt)
                    : string.Format("{0} total · {1} custom", _profiles.Count, customCnt);
            }
            else
            {
                _lblEngineCountBadge.Text = _isZh
                    ? string.Format("已保存 {0} 个", _profiles.Count)
                    : string.Format("{0} saved", _profiles.Count);
            }
        }

        private string FormatProfileComboLabel(Dictionary<string, object> p)
        {
            string name = GetLocalizedProfileName(p);
            string pt = GetStr(p, "type", "microsoft-free");
            string url = GetStr(p, "baseUrl");
            if (pt == "microsoft-free") return "✓ " + name;
            if (url.IndexOf("127.0.0.1", StringComparison.OrdinalIgnoreCase) >= 0 || url.IndexOf("localhost", StringComparison.OrdinalIgnoreCase) >= 0)
                return "✓ " + name;
            return (IsProfileReady(p) ? "✓ " : "○ ") + name;
        }

        public void AttachAdapter(WordTranslateAdapter adapter)
        {
            _adapter = adapter;
            LoadPersistedConfig();
        }

        public void SwitchToTab(int idx)
        {
            if (idx < 0 || _pages == null || idx >= _pages.Length) return;
            if (InvokeRequired) BeginInvoke(new Action(() => SelectPage(idx)));
            else SelectPage(idx);
        }

        public void TriggerTranslate(bool selectionOnly)
        {
            SwitchToTab(0);
            if (InvokeRequired) BeginInvoke(new Action(() => StartTranslationAsync(selectionOnly, null)));
            else StartTranslationAsync(selectionOnly, null);
        }

        public void TriggerAbort()
        {
            var cts = _cts;
            if (cts != null) { try { cts.Cancel(); } catch { } }
        }

        public void TriggerGrabHelper()
        {
            SwitchToTab(1);
            if (InvokeRequired) BeginInvoke(new Action(GrabSelectionText));
            else GrabSelectionText();
        }

        private static Dictionary<string, object> MakeProfile(string id, string name, string type, string baseUrl = "", string apiKey = "", string model = "", string appId = "", string region = "", string deeplTier = "")
        {
            return new Dictionary<string, object>
            {
                { "id", id }, { "name", name }, { "type", type },
                { "baseUrl", baseUrl }, { "apiKey", apiKey }, { "model", model },
                { "deployment", type == "azure-openai" ? model : "" },
                { "appId", appId }, { "region", region },
                { "apiVersion", type == "azure-openai" ? "2024-06-01" : "" },
                { "deeplTier", deeplTier },
                { "extraHeaders", "" }, { "bodyTemplate", "" }, { "responsePath", "text" }
            };
        }

        private void InitDefaultProfiles()
        {
            _profiles.Clear();
            _profiles.Add(MakeProfile("p_ms_free", "[机翻] 微软翻译 (免Key免费版)", "microsoft-free"));
            _profiles.Add(MakeProfile("p_microsoft", "[机翻] Azure 翻译 (官方API)", "microsoft", region: "eastasia"));
            _profiles.Add(MakeProfile("p_baidu", "[机翻] 百度翻译", "baidu"));
            _profiles.Add(MakeProfile("p_tencent", "[机翻] 腾讯翻译君", "tencent", region: "ap-beijing"));
            _profiles.Add(MakeProfile("p_youdao", "[机翻] 有道智云翻译", "youdao"));
            _profiles.Add(MakeProfile("p_deepl", "[机翻] DeepL API", "deepl", deeplTier: "free"));
            _profiles.Add(MakeProfile("p_google", "[机翻] Google 翻译", "google"));
            _profiles.Add(MakeProfile("p_niutrans", "[机翻] 小牛翻译 API", "niutrans"));
            _profiles.Add(MakeProfile("p_deepseek", "[大模型] DeepSeek", "openai-compat", "https://api.deepseek.com/v1", "", "deepseek-chat"));
            _profiles.Add(MakeProfile("p_openai", "[大模型] OpenAI", "openai-compat", "https://api.openai.com/v1", "", "gpt-4o-mini"));
            _profiles.Add(MakeProfile("p_ollama", "[大模型] 本地 Ollama", "openai-compat", "http://127.0.0.1:11434/v1", "ollama", "qwen2.5:7b"));
            _activeProfileId = "p_ms_free";
            _editingProfileId = "p_ms_free";
        }

        private Button MakeBtn(string text, string style = "default", int minHeight96 = 31)
        {
            var b = new Button
            {
                Text = text,
                Height = Math.Max(S(minHeight96), _lineH + S(11)),
                Dock = DockStyle.Fill,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand,
                Margin = SP(3, 3, 3, 3),
                TextAlign = ContentAlignment.MiddleCenter,
                AutoEllipsis = true,
                UseMnemonic = false,
                AccessibleName = text
            };
            b.FlatAppearance.BorderSize = 1;
            if (style == "primary")
            {
                b.BackColor = ColAction;
                b.ForeColor = Color.White;
                b.Font = _fontBold;
                b.FlatAppearance.BorderColor = ColAction;
                b.FlatAppearance.MouseOverBackColor = Color.FromArgb(17, 94, 89);
            }
            else if (style == "accent")
            {
                b.BackColor = ColSoft;
                b.ForeColor = ColTeal;
                b.Font = _fontBold;
                b.FlatAppearance.BorderColor = ColTeal;
                b.FlatAppearance.MouseOverBackColor = ColMtBg;
            }
            else if (style == "danger")
            {
                b.BackColor = ColDangerBg;
                b.ForeColor = ColDanger;
                b.Font = _fontBase;
                b.FlatAppearance.BorderColor = ColDangerBorder;
                b.FlatAppearance.MouseOverBackColor = Tone("#fee2e2", "#642c3b");
            }
            else if (style == "mt-chip")
            {
                b.BackColor = ColMtBg;
                b.ForeColor = ColBlue;
                b.Font = _fontSmall;
                b.FlatAppearance.BorderColor = ColMtBorder;
                b.FlatAppearance.MouseOverBackColor = ColCard;
            }
            else if (style == "llm-chip")
            {
                b.BackColor = ColLlmBg;
                b.ForeColor = ColPurple;
                b.Font = _fontSmall;
                b.FlatAppearance.BorderColor = ColLlmBorder;
                b.FlatAppearance.MouseOverBackColor = ColCard;
            }
            else if (style == "toggle")
            {
                b.BackColor = ColBg;
                b.ForeColor = ColText;
                b.Font = _fontSmallBold;
                b.FlatAppearance.BorderColor = ColBorder;
                b.FlatAppearance.MouseOverBackColor = ColMtBg;
                b.TextAlign = ContentAlignment.MiddleLeft;
            }
            else if (style == "link")
            {
                b.BackColor = Color.Transparent;
                b.ForeColor = ColBlue;
                b.FlatAppearance.BorderSize = 0;
                b.Font = _fontSmallBold;
                b.FlatAppearance.MouseOverBackColor = ColMtBg;
            }
            else
            {
                b.BackColor = ColCard;
                b.ForeColor = ColText;
                b.Font = _fontBase;
                b.FlatAppearance.BorderColor = ColBorder;
                b.FlatAppearance.MouseOverBackColor = ColSoft;
            }
            return b;
        }

        private Panel CreateCard(TableLayoutPanel parentStack, string title, out TableLayoutPanel body, Control rightHeaderCtrl = null)
        {
            var card = new Panel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = ColCard,
                Padding = SP(13, 11, 13, 11),
                Margin = SP(0, 0, 0, 9)
            };
            card.Paint += (s, e) => e.Graphics.DrawRectangle(_penBorder, 0, 0, card.Width - 1, card.Height - 1);

            body = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                BackColor = ColCard,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

            if (!string.IsNullOrEmpty(title))
            {
                var hdr = new TableLayoutPanel
                {
                    Dock = DockStyle.Fill,
                    AutoSize = true,
                    ColumnCount = rightHeaderCtrl != null ? 2 : 1,
                    Margin = SP(0, 0, 0, 7),
                    BackColor = ColCard
                };
                hdr.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
                if (rightHeaderCtrl != null) hdr.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

                var lbl = new Label
                {
                    Text = title,
                    AutoSize = true,
                    Font = _fontCardTitle,
                    ForeColor = ColText,
                    UseMnemonic = false,
                    Anchor = AnchorStyles.Left,
                    Margin = SP(0, 2, 4, 2)
                };
                hdr.Controls.Add(lbl, 0, 0);
                if (rightHeaderCtrl != null)
                {
                    rightHeaderCtrl.Anchor = AnchorStyles.Right;
                    hdr.Controls.Add(rightHeaderCtrl, 1, 0);
                }
                AddStackRow(body, hdr);
            }

            card.Controls.Add(body);
            AddStackRow(parentStack, card);
            return card;
        }

        private static void AddStackRow(TableLayoutPanel stack, Control ctrl)
        {
            int row = stack.RowCount++;
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            ctrl.Dock = DockStyle.Fill;
            stack.Controls.Add(ctrl, 0, row);
        }

        private Panel CreateScrollPage(out TableLayoutPanel stack)
        {
            var page = new Panel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                BackColor = ColBg,
                Padding = SP(10, 10, 10, 10)
            };
            stack = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                BackColor = ColBg,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            page.Controls.Add(stack);
            return page;
        }

        private static void ApplyFieldColors(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                if (child is TextBox || child is ComboBox || child is NumericUpDown)
                {
                    child.BackColor = ColCard;
                    child.ForeColor = ColText;
                }
                else if (child.HasChildren) ApplyFieldColors(child);
            }
        }

        private void BuildUI()
        {
            int hdrH = Math.Max(S(50), _lineH + S(18));
            var topBar = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = hdrH,
                ColumnCount = 2,
                BackColor = ColBrand,
                Padding = SP(12, 6, 12, 6)
            };
            topBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            topBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _lblTitle = new Label
            {
                Text = "文档翻译",
                AutoSize = true,
                Font = _fontTitle,
                ForeColor = Color.White,
                UseMnemonic = false,
                Anchor = AnchorStyles.Left,
                Margin = SP(0, 2, 0, 2)
            };
            _btnLang = new Button
            {
                Text = "EN",
                Width = S(50),
                Height = Math.Max(S(32), _lineH + S(6)),
                FlatStyle = FlatStyle.Flat,
                BackColor = ColBrand,
                ForeColor = Color.White,
                Font = _fontSmallBold,
                UseMnemonic = false,
                Cursor = Cursors.Hand,
                Anchor = AnchorStyles.Right,
                Margin = Padding.Empty,
                AccessibleName = "Toggle Language"
            };
            _btnLang.FlatAppearance.BorderColor = Color.FromArgb(140, 182, 177);
            _btnLang.FlatAppearance.MouseOverBackColor = ColAction;
            _btnLang.Click += (s, e) => { _isZh = !_isZh; ApplyLanguage(true); };
            topBar.Controls.Add(_lblTitle, 0, 0);
            topBar.Controls.Add(_btnLang, 1, 0);

            string[] navLabels = { "文档翻译", "划词助手", "引擎配置", "术语提示" };
            int navH = Math.Max(S(42), _lineH + S(14));
            var navBar = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = navH,
                ColumnCount = navLabels.Length,
                RowCount = 2,
                BackColor = ColCard,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };
            navBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            navBar.RowStyles.Add(new RowStyle(SizeType.Absolute, S(3)));
            _navBtns = new Button[navLabels.Length];
            _navIndicators = new Panel[navLabels.Length];
            for (int i = 0; i < navLabels.Length; i++)
            {
                int idx = i;
                navBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / navLabels.Length));
                var b = new Button
                {
                    Text = navLabels[i],
                    Dock = DockStyle.Fill,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = ColCard,
                    ForeColor = ColMuted,
                    Font = _fontBase,
                    Cursor = Cursors.Hand,
                    UseMnemonic = false,
                    Margin = Padding.Empty,
                    AccessibleName = navLabels[i]
                };
                b.FlatAppearance.BorderSize = 0;
                b.FlatAppearance.MouseOverBackColor = ColBg;
                b.Click += (s, e) => SelectPage(idx);
                b.PreviewKeyDown += (s, e) =>
                {
                    if (e.KeyData == Keys.Left || e.KeyData == Keys.Right) e.IsInputKey = true;
                };
                b.KeyDown += (s, e) =>
                {
                    int next;
                    if (e.KeyData == Keys.Left) next = (idx + _pages.Length - 1) % _pages.Length;
                    else if (e.KeyData == Keys.Right) next = (idx + 1) % _pages.Length;
                    else if (e.KeyData == Keys.Home) next = 0;
                    else if (e.KeyData == Keys.End) next = _pages.Length - 1;
                    else return;
                    e.SuppressKeyPress = true;
                    SelectPage(next);
                    _navBtns[next].Focus();
                };
                _navBtns[i] = b;
                navBar.Controls.Add(b, i, 0);

                var ind = new Panel { Dock = DockStyle.Fill, BackColor = ColBorder, Margin = Padding.Empty };
                _navIndicators[i] = ind;
                navBar.Controls.Add(ind, i, 1);
            }

            int statusH = Math.Max(S(30), _lineH + S(10));
            var statusBar = new TableLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = statusH,
                ColumnCount = 2,
                BackColor = ColCard,
                Padding = SP(10, 3, 8, 3)
            };
            statusBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            statusBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            statusBar.Paint += (s, e) => e.Graphics.DrawLine(_penBorder, 0, 0, statusBar.Width, 0);

            _lblStatus = new Label
            {
                Text = "就绪",
                Dock = DockStyle.Fill,
                ForeColor = ColMuted,
                Font = _fontSmall,
                UseMnemonic = false,
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft
            };
            _btnOpenLog = MakeBtn("日志", "link", 22);
            _btnOpenLog.Dock = DockStyle.None;
            _btnOpenLog.AutoSize = true;
            _btnOpenLog.Margin = Padding.Empty;
            _btnOpenLog.Anchor = AnchorStyles.Right;
            _btnOpenLog.Click += (s, e) => DiagLog.OpenLogFolder();
            statusBar.Controls.Add(_lblStatus, 0, 0);
            statusBar.Controls.Add(_btnOpenLog, 1, 0);

            var pageHost = new Panel { Dock = DockStyle.Fill, BackColor = ColBg };
            _pages = new Panel[4];
            _pages[0] = BuildTranslatePage();
            _pages[1] = BuildHelperPage();
            _pages[2] = BuildEnginesPage();
            _pages[3] = BuildGlossaryPage();
            for (int i = 0; i < _pages.Length; i++)
            {
                _pages[i].Visible = false;
                pageHost.Controls.Add(_pages[i]);
            }

            topBar.TabIndex = 0;
            navBar.TabIndex = 1;
            pageHost.TabIndex = 2;
            statusBar.TabIndex = 3;
            Controls.Add(pageHost);
            Controls.Add(navBar);
            Controls.Add(topBar);
            Controls.Add(statusBar);
        }

        private void SelectPage(int idx)
        {
            _currentPage = idx;
            for (int i = 0; i < _pages.Length; i++)
            {
                bool active = i == idx;
                _pages[i].Visible = active;
                _navBtns[i].BackColor = active ? ColSoft : ColCard;
                _navBtns[i].ForeColor = active ? ColTeal : ColMuted;
                _navBtns[i].Font = active ? _fontBold : _fontBase;
                _navIndicators[i].BackColor = active ? ColTeal : ColBorder;
            }
            if (idx == 1) RefreshHelperStrip();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape && _running)
            {
                TriggerAbort();
                SetStatus(_isZh ? "正在中止翻译..." : "Aborting translation...", true);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private Panel BuildTranslatePage()
        {
            TableLayoutPanel stack;
            var page = CreateScrollPage(out stack);

            var hdrRight = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Padding.Empty, Padding = Padding.Empty };
            _lblEngineBadge = new Label
            {
                Text = "免 Key",
                AutoSize = true,
                BackColor = ColSoft,
                ForeColor = ColTeal,
                Font = _fontSmallBold,
                UseMnemonic = false,
                Padding = SP(6, 2, 6, 2),
                Margin = SP(0, 2, 5, 0)
            };
            var btnGoCfg = MakeBtn("配置 ▸", "link", 22);
            btnGoCfg.Dock = DockStyle.None; btnGoCfg.AutoSize = true; btnGoCfg.Margin = Padding.Empty;
            btnGoCfg.Click += (s, e) =>
            {
                _editingProfileId = _activeProfileId;
                BindProfileCombos();
                SelectPage(2);
            };
            hdrRight.Controls.Add(_lblEngineBadge);
            hdrRight.Controls.Add(btnGoCfg);

            TableLayoutPanel c1;
            CreateCard(stack, "引擎", out c1, hdrRight);

            _cboActiveProfile = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = SP(0, 1, 0, 7), AccessibleName = "Active Engine" };
            _cboActiveProfile.SelectedIndexChanged += (s, e) =>
            {
                if (_bindingUi) return;
                int i = _cboActiveProfile.SelectedIndex;
                if (i >= 0 && i < _profiles.Count)
                {
                    _activeProfileId = Convert.ToString(_profiles[i]["id"]);
                    RefreshActiveEngineIndicators();
                    UpdateAdvSummary();
                    SavePrefsSilently();
                }
            };
            AddStackRow(c1, _cboActiveProfile);

            _pnlKeyWarn = new Panel
            {
                Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Color.FromArgb(255, 251, 235), Padding = SP(9, 6, 9, 6), Margin = SP(0, 0, 0, 7), Visible = false
            };
            _pnlKeyWarn.Paint += (s, e) => e.Graphics.DrawRectangle(_penWarnBorder, 0, 0, _pnlKeyWarn.Width - 1, _pnlKeyWarn.Height - 1);
            _lblKeyWarn = new Label
            {
                Text = "",
                AutoSize = true, Dock = DockStyle.Fill, BackColor = Color.Transparent,
                ForeColor = Color.FromArgb(180, 83, 9), Font = _fontSmall, UseMnemonic = false
            };
            _wrapLabels.Add(_lblKeyWarn);
            _pnlKeyWarn.Controls.Add(_lblKeyWarn);
            AddStackRow(c1, _pnlKeyWarn);

            var langGrid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = SP(0, 1, 0, 9) };
            langGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 43F));
            langGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 14F));
            langGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 43F));
            _cboSrcLang = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = SP(0, 2, 0, 2), AccessibleName = "Source Language" };
            _cboTgtLang = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = SP(0, 2, 0, 2), AccessibleName = "Target Language" };
            PopulateLangCombos(0, 0);
            _cboSrcLang.SelectedIndexChanged += (s, e) => { if (!_bindingUi) { RefreshHelperStrip(); SavePrefsSilently(); } };
            _cboTgtLang.SelectedIndexChanged += (s, e) => { if (!_bindingUi) { RefreshHelperStrip(); SavePrefsSilently(); } };

            _btnSwapLang = MakeBtn("⇄", "default", 27);
            _btnSwapLang.Margin = SP(4, 0, 4, 0);
            _btnSwapLang.Click += (s, e) =>
            {
                if (_cboSrcLang.SelectedIndex > 0)
                {
                    int prevSrc = _cboSrcLang.SelectedIndex;
                    int prevTgt = _cboTgtLang.SelectedIndex;
                    _bindingUi = true;
                    _cboSrcLang.SelectedIndex = prevTgt + 1;
                    _cboTgtLang.SelectedIndex = prevSrc - 1;
                    _bindingUi = false;
                    RefreshHelperStrip();
                    SavePrefsSilently();
                }
            };
            langGrid.Controls.Add(new Label { Text = "原文语言", AutoSize = true, ForeColor = ColMuted, Font = _fontSmallBold, Margin = SP(0, 0, 0, 3) }, 0, 0);
            langGrid.Controls.Add(new Label { Text = "译文语言", AutoSize = true, ForeColor = ColMuted, Font = _fontSmallBold, Margin = SP(0, 0, 0, 3) }, 2, 0);
            langGrid.Controls.Add(_cboSrcLang, 0, 1);
            langGrid.Controls.Add(_btnSwapLang, 1, 1);
            langGrid.Controls.Add(_cboTgtLang, 2, 1);
            // A Fill-docked button otherwise inherits the previous row height on resizing.
            langGrid.RowCount = 2;
            langGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            langGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, Math.Max(S(29), _cboSrcLang.PreferredHeight + S(4))));
            int langHeight = _fontSmallBold.Height + S(8) + Math.Max(S(29), _cboSrcLang.PreferredHeight + S(4));
            langGrid.MinimumSize = langGrid.MaximumSize = new Size(0, langHeight);
            AddStackRow(c1, langGrid);

            var ctaGrid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
            ctaGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            ctaGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            _btnTransAll = MakeBtn(" 开始全文翻译", "primary", 42);
            ApplyBtnIcon(_btnTransAll, "translate", Color.White);
            _btnTransAll.Margin = SP(0, 0, 4, 0);
            _btnTransAll.Click += (s, e) => StartTranslationAsync(false, null);
            _btnTransSel = MakeBtn(" 翻译选中区域", "accent", 42);
            ApplyBtnIcon(_btnTransSel, "selection", ColTeal);
            _btnTransSel.Margin = SP(4, 0, 0, 0);
            _btnTransSel.Click += (s, e) => StartTranslationAsync(true, null);
            ctaGrid.Controls.Add(_btnTransAll, 0, 0);
            ctaGrid.Controls.Add(_btnTransSel, 1, 0);
            ctaGrid.RowCount = 1;
            ctaGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, Math.Max(S(42), _lineH + S(11))));
            ctaGrid.MinimumSize = ctaGrid.MaximumSize = new Size(0, Math.Max(S(42), _lineH + S(11)));
            AddStackRow(c1, ctaGrid);

            _pnlProgress = new Panel { Dock = DockStyle.Fill, AutoSize = true, Visible = false, Margin = SP(0, 8, 0, 0) };
            var progTbl = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
            progTbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _progBar = new ProgressBar { Dock = DockStyle.Fill, Height = S(11), Margin = SP(0, 2, 0, 5) };
            _lblProgStats = new Label { Text = "", AutoSize = true, ForeColor = ColMuted, Font = _fontSmall, UseMnemonic = false, Margin = SP(0, 0, 0, 5) };
            _wrapLabels.Add(_lblProgStats);

            var runSubBtns = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
            runSubBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            runSubBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            _btnAbort = MakeBtn("中止翻译 (Esc)", "danger", 29); _btnAbort.Visible = false; _btnAbort.Click += (s, e) => TriggerAbort();
            _btnRetryFailed = MakeBtn("重试失败段", "default", 29); _btnRetryFailed.Visible = false;
            _btnRetryFailed.Click += (s, e) => { if (_lastFailedUnits.Count > 0) StartTranslationAsync(false, new List<Dictionary<string, object>>(_lastFailedUnits)); };
            runSubBtns.Controls.Add(_btnAbort, 0, 0);
            runSubBtns.Controls.Add(_btnRetryFailed, 1, 0);

            _lstFailed = new ListBox
            {
                Dock = DockStyle.Fill, Height = S(82), BackColor = ColDangerBg, ForeColor = ColDanger,
                BorderStyle = BorderStyle.FixedSingle, Visible = false, Margin = SP(0, 6, 0, 0),
                Font = _fontSmall, HorizontalScrollbar = true, Cursor = Cursors.Hand
            };
            _lstFailed.SelectedIndexChanged += (s, e) =>
            {
                int idx = _lstFailed.SelectedIndex;
                if (_adapter != null && idx >= 0 && idx < _failedUnitIds.Count)
                {
                    try
                    {
                        var result = _adapter.HandleSyncRpc("doc.selectUnit", new Dictionary<string, object> { { "unitId", _failedUnitIds[idx] } }) as Dictionary<string, object>;
                        if (!ReadBool(result, "ok", false))
                        {
                            // Let the same row fire again once the user returns to the original document.
                            _lstFailed.ClearSelected();
                            SetStatus(_isZh ? "无法定位该段，请切回原文档或重新扫描。" : "Cannot locate the paragraph. Return to the original document or rescan.", true);
                        }
                    }
                    catch (Exception ex) { _lstFailed.ClearSelected(); SetStatus(ex.Message, true); }
                }
            };

            AddStackRow(progTbl, _progBar);
            AddStackRow(progTbl, _lblProgStats);
            AddStackRow(progTbl, runSubBtns);
            AddStackRow(progTbl, _lstFailed);
            _pnlProgress.Controls.Add(progTbl);
            AddStackRow(c1, _pnlProgress);

            // === CARD 2 (ABOVE THE FOLD): View Switch · Export · Restore ===
            TableLayoutPanel cView;
            CreateCard(stack, "文档视图", out cView);

            var viewGrid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
            for (int i = 0; i < 3; i++) viewGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33F));
            _btnViewBi = MakeBtn("双语对照", "default", 31); _btnViewBi.Click += (s, e) => ExecViewMode("bilingual");
            _btnViewSrc = MakeBtn("仅看原文", "default", 31); _btnViewSrc.Click += (s, e) => ExecViewMode("source");
            _btnViewTgt = MakeBtn("仅看译文", "default", 31); _btnViewTgt.Click += (s, e) => ExecViewMode("target");
            _btnExpTgt = MakeBtn(" 导出纯译文", "default", 31); ApplyBtnIcon(_btnExpTgt, "export", ColText); _btnExpTgt.Click += (s, e) => ExecExport("target");
            _btnExpBi = MakeBtn(" 导出双语", "default", 31); ApplyBtnIcon(_btnExpBi, "export", ColText); _btnExpBi.Click += (s, e) => ExecExport("bilingual");
            _btnRest = MakeBtn(" 一键还原", "danger", 31); ApplyBtnIcon(_btnRest, "restore", ColDanger); _btnRest.Click += (s, e) => ExecRestore();
            viewGrid.Controls.Add(_btnViewBi, 0, 0);
            viewGrid.Controls.Add(_btnViewSrc, 1, 0);
            viewGrid.Controls.Add(_btnViewTgt, 2, 0);
            AddStackRow(cView, viewGrid);

            var exports = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
            exports.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            exports.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            exports.Controls.Add(_btnExpTgt, 0, 0);
            exports.Controls.Add(_btnExpBi, 1, 0);
            AddStackRow(cView, MakeFieldLabel("导出副本"));
            AddStackRow(cView, exports);
            AddStackRow(cView, new Panel { Height = S(1), BackColor = ColBorder, Margin = SP(3, 6, 3, 6) });
            AddStackRow(cView, _btnRest);
            _btnRest.Dock = DockStyle.None;
            _btnRest.Anchor = AnchorStyles.Right;
            _btnRest.Width = S(152);

            // === CARD 3: Collapsible Layout & Scope Drawer ===
            TableLayoutPanel cAdvWrap;
            CreateCard(stack, null, out cAdvWrap);

            _btnToggleAdv = MakeBtn("▸ 排版 · 范围 · 高级设置", "toggle", 30);
            _btnToggleAdv.Margin = SP(0, 0, 0, 4);
            _btnToggleAdv.Click += (s, e) => { _pnlAdvBody.Visible = !_pnlAdvBody.Visible; UpdateAdvToggleText(); };
            AddStackRow(cAdvWrap, _btnToggleAdv);

            _lblAdvSummary = new Label
            {
                Text = "",
                AutoSize = true, ForeColor = ColMuted, Font = _fontSmall, UseMnemonic = false, Margin = SP(2, 0, 2, 2)
            };
            _wrapLabels.Add(_lblAdvSummary);
            AddStackRow(cAdvWrap, _lblAdvSummary);

            _pnlAdvBody = new Panel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Visible = false, Margin = SP(0, 8, 0, 0) };
            var advBody = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, BackColor = ColCard };
            advBody.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

            var fmtGrid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = SP(0, 0, 0, 7) };
            fmtGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            fmtGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            fmtGrid.Controls.Add(MakeFieldLabel("插入位置"), 0, 0);
            fmtGrid.Controls.Add(MakeFieldLabel("译文视觉区分"), 1, 0);
            _cboPlacement = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = SP(0, 2, 4, 3) };
            _cboVisual = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = SP(4, 2, 0, 3) };
            PopulatePlacementAndVisualCombos(0, 0, 0);
            fmtGrid.Controls.Add(_cboPlacement, 0, 1);
            fmtGrid.Controls.Add(_cboVisual, 1, 1);
            AddStackRow(advBody, fmtGrid);

            _pnlVisualSub = new Panel { Dock = DockStyle.Fill, AutoSize = true, Visible = false, Margin = SP(0, 0, 0, 7) };
            var visSubTbl = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            visSubTbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            visSubTbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            _btnPickColor = MakeBtn("译文颜色 (#1D4ED8)", "default", 29);
            _btnPickColor.BackColor = ColorTranslator.FromHtml(_translationHexColor);
            _btnPickColor.ForeColor = Color.White;
            _btnPickColor.FlatAppearance.BorderColor = _btnPickColor.BackColor;
            _btnPickColor.Click += (s, e) =>
            {
                using (var cd = new ColorDialog { Color = ColorTranslator.FromHtml(_translationHexColor) })
                {
                    if (cd.ShowDialog() == DialogResult.OK)
                    {
                        _translationHexColor = string.Format("#{0:X2}{1:X2}{2:X2}", cd.Color.R, cd.Color.G, cd.Color.B);
                        _btnPickColor.BackColor = cd.Color;
                        double lum = 0.299 * cd.Color.R + 0.587 * cd.Color.G + 0.114 * cd.Color.B;
                        _btnPickColor.ForeColor = lum > 150 ? Color.Black : Color.White;
                        _btnPickColor.FlatAppearance.BorderColor = lum > 180 ? ColBorder : cd.Color;
                        _btnPickColor.Text = (_isZh ? "译文颜色 (" : "Color (") + _translationHexColor + ")";
                        SavePrefsSilently();
                    }
                }
            };
            _cboHlColor = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = SP(4, 3, 0, 3) };
            PopulateHlColorCombo(0);
            visSubTbl.Controls.Add(_btnPickColor, 0, 0);
            visSubTbl.Controls.Add(_cboHlColor, 1, 0);
            _pnlVisualSub.Controls.Add(visSubTbl);
            AddStackRow(advBody, _pnlVisualSub);

            _cboVisual.SelectedIndexChanged += (s, e) =>
            {
                _pnlVisualSub.Visible = _cboVisual.SelectedIndex > 0;
                _btnPickColor.Visible = _cboVisual.SelectedIndex == 1;
                _cboHlColor.Visible = _cboVisual.SelectedIndex == 2;
                if (!_bindingUi) { UpdateAdvSummary(); SavePrefsSilently(); }
            };
            _cboPlacement.SelectedIndexChanged += (s, e) =>
            {
                if (_chkStripNum != null) _chkStripNum.Enabled = _cboPlacement.SelectedIndex != 2;
                if (!_bindingUi) { UpdateAdvSummary(); SavePrefsSilently(); }
            };

            _chkStripNum = MakeCheck("自动去除译文编号与标题大纲层级", true);
            _chkPreserveInline = MakeCheck("保留段内加粗 / 斜体 / 颜色 / 高亮", true);
            _chkSmartSkip = MakeCheck("智能跳过空段 / 纯数字 / 已是目标语", true);
            _chkResume = MakeCheck("断点续翻（跳过已翻译段落）", true);
            AddStackRow(advBody, _chkStripNum);
            AddStackRow(advBody, _chkPreserveInline);
            AddStackRow(advBody, _chkSmartSkip);
            AddStackRow(advBody, _chkResume);

            var numGrid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4, Margin = SP(0, 5, 0, 8) };
            numGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            numGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            numGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            numGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            var lblConc = new Label { Text = "并发数", AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = ColMuted, Font = _fontSmall, UseMnemonic = false, Margin = SP(0, 4, 6, 0) };
            _numConcurrency = new NumericUpDown { Minimum = 1, Maximum = 8, Value = 3, Dock = DockStyle.Fill, Margin = SP(0, 0, 10, 0) };
            _lblCtxLabel = new Label { Text = "上文滑窗", AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = ColMuted, Font = _fontSmall, UseMnemonic = false, Margin = SP(0, 4, 6, 0) };
            _numContextWin = new NumericUpDown { Minimum = 0, Maximum = 3, Value = 1, Dock = DockStyle.Fill, Margin = Padding.Empty };
            _numConcurrency.ValueChanged += (s, e) => { if (!_bindingUi) { UpdateAdvSummary(); SavePrefsSilently(); } };
            _numContextWin.ValueChanged += (s, e) => { if (!_bindingUi) SavePrefsSilently(); };
            numGrid.Controls.Add(lblConc, 0, 0);
            numGrid.Controls.Add(_numConcurrency, 1, 0);
            numGrid.Controls.Add(_lblCtxLabel, 2, 0);
            numGrid.Controls.Add(_numContextWin, 3, 0);
            AddStackRow(advBody, numGrid);

            AddStackRow(advBody, MakeFieldLabel("文档扫描范围"));
            var scopeGrid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, RowCount = 2, Margin = Padding.Empty };
            for (int i = 0; i < 3; i++) scopeGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33F));
            _chkBody = MakeCheck("正文", true);
            _chkTables = MakeCheck("表格", true);
            _chkTextBoxes = MakeCheck("文本框", true);
            _chkHeaders = MakeCheck("页眉", false);
            _chkFooters = MakeCheck("页脚", false);
            _chkFootnotes = MakeCheck("脚注/尾注", false);
            EventHandler scopeChanged = (s, e) => { if (!_bindingUi) { UpdateAdvSummary(); SavePrefsSilently(); } };
            _chkBody.CheckedChanged += scopeChanged;
            _chkTables.CheckedChanged += scopeChanged;
            _chkTextBoxes.CheckedChanged += scopeChanged;
            _chkHeaders.CheckedChanged += scopeChanged;
            _chkFooters.CheckedChanged += scopeChanged;
            _chkFootnotes.CheckedChanged += scopeChanged;
            scopeGrid.Controls.Add(_chkBody, 0, 0);
            scopeGrid.Controls.Add(_chkTables, 1, 0);
            scopeGrid.Controls.Add(_chkTextBoxes, 2, 0);
            scopeGrid.Controls.Add(_chkHeaders, 0, 1);
            scopeGrid.Controls.Add(_chkFooters, 1, 1);
            scopeGrid.Controls.Add(_chkFootnotes, 2, 1);
            AddStackRow(advBody, scopeGrid);

            _pnlAdvBody.Controls.Add(advBody);
            AddStackRow(cAdvWrap, _pnlAdvBody);

            return page;
        }

        private Panel BuildHelperPage()
        {
            var page = new Panel { Dock = DockStyle.Fill, BackColor = ColBg, Padding = SP(11, 9, 11, 10) };
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, BackColor = ColBg };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 45F));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 55F));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var strip = new Panel { Dock = DockStyle.Fill, AutoSize = true, BackColor = ColMtBg, Padding = SP(9, 5, 9, 5), Margin = SP(0, 0, 0, 7) };
            _lblHelperStrip = new Label { Text = "", AutoSize = true, ForeColor = ColBlue, Font = _fontSmallBold, UseMnemonic = false };
            strip.Controls.Add(_lblHelperStrip);

            var topBtns = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = SP(0, 0, 0, 6) };
            topBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42F));
            topBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38F));
            topBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20F));
            var bGrab = MakeBtn("读取选中文本", "default", 32); bGrab.Click += (s, e) => GrabSelectionText();
            _btnQuickTr = MakeBtn(" 立即翻译", "primary", 32); ApplyBtnIcon(_btnQuickTr, "translate", Color.White); _btnQuickTr.Click += (s, e) => QuickTranslateAsync();
            var bClr = MakeBtn("清空", "default", 32); bClr.Click += (s, e) => { _txtHelperSrc.Text = ""; _txtHelperDst.Text = ""; };
            topBtns.Controls.Add(bGrab, 0, 0);
            topBtns.Controls.Add(_btnQuickTr, 1, 0);
            topBtns.Controls.Add(bClr, 2, 0);

            var srcHdr = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
            srcHdr.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            srcHdr.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            srcHdr.Controls.Add(MakeFieldLabel("原文内容（Ctrl+Enter 翻译）"), 0, 0);
            _lblHelperCharCount = new Label { Text = "0 字", AutoSize = true, ForeColor = ColMuted, Font = _fontSmall, UseMnemonic = false, Anchor = AnchorStyles.Right };
            srcHdr.Controls.Add(_lblHelperCharCount, 1, 0);

            _txtHelperSrc = new TextBox { Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle, BackColor = ColCard, Margin = SP(0, 2, 0, 8) };
            _txtHelperSrc.TextChanged += (s, e) =>
            {
                CancelQuickTranslation();
                if (_txtHelperDst != null) _txtHelperDst.Clear();
                int n = _txtHelperSrc.Text.Length;
                _lblHelperCharCount.Text = _isZh ? (n + " 字") : (n + " chars");
            };
            _txtHelperSrc.KeyDown += (s, e) =>
            {
                if (e.Control && e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; QuickTranslateAsync(); }
            };

            _txtHelperDst = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle, BackColor = ColCard, Margin = SP(0, 2, 0, 7) };

            var botWrap = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, Margin = Padding.Empty };
            botWrap.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

            var chkRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
            chkRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            chkRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            _chkGrabAutoTr = MakeCheck("抓取后自动翻译", false);
            _chkAutoCopy = MakeCheck("译完自动复制", false);
            chkRow.Controls.Add(_chkGrabAutoTr, 0, 0);
            chkRow.Controls.Add(_chkAutoCopy, 1, 0);
            AddStackRow(botWrap, chkRow);

            var botBtns = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = SP(0, 5, 0, 0) };
            botBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32F));
            botBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34F));
            botBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34F));
            var bCopy = MakeBtn(" 复制译文", "default", 32); ApplyBtnIcon(bCopy, "copy", ColText);
            bCopy.Click += (s, e) =>
            {
                if (!string.IsNullOrEmpty(_txtHelperDst.Text))
                {
                    try { Clipboard.SetText(_txtHelperDst.Text); SetStatus(_isZh ? "已复制译文" : "Copied translation"); }
                    catch (Exception ex) { SetStatus(ex.Message, true); }
                }
            };
            var bIns = MakeBtn("插入光标处", "accent", 32);
            bIns.Click += (s, e) =>
            {
                if (_adapter == null || string.IsNullOrEmpty(_txtHelperDst.Text)) return;
                try { _adapter.HandleSyncRpc("doc.insertAtCursor", new Dictionary<string, object> { { "text", _txtHelperDst.Text } }); SetStatus(_isZh ? "已插入光标处" : "Inserted at cursor"); }
                catch (Exception ex) { SetStatus(ex.Message, true); }
            };
            _btnReplaceSel = MakeBtn("替换选中文本", "primary", 32);
            _btnReplaceSel.Click += (s, e) =>
            {
                if (_adapter == null || string.IsNullOrEmpty(_txtHelperDst.Text)) return;
                try { _adapter.HandleSyncRpc("doc.replaceSelection", new Dictionary<string, object> { { "text", _txtHelperDst.Text } }); SetStatus(_isZh ? "已替换文档选中文本" : "Replaced selection"); }
                catch (Exception ex) { SetStatus(ex.Message, true); }
            };
            botBtns.Controls.Add(bCopy, 0, 0);
            botBtns.Controls.Add(bIns, 1, 0);
            botBtns.Controls.Add(_btnReplaceSel, 2, 0);
            AddStackRow(botWrap, botBtns);

            layout.Controls.Add(strip, 0, 0);
            layout.Controls.Add(topBtns, 0, 1);
            layout.Controls.Add(srcHdr, 0, 2);
            layout.Controls.Add(_txtHelperSrc, 0, 3);
            layout.Controls.Add(MakeFieldLabel("翻译结果"), 0, 4);
            layout.Controls.Add(_txtHelperDst, 0, 5);
            layout.Controls.Add(botWrap, 0, 6);
            page.Controls.Add(layout);
            return page;
        }

        private Panel BuildEnginesPage()
        {
            TableLayoutPanel stack;
            var page = CreateScrollPage(out stack);

            // Card 1 (ABOVE THE FOLD!): Saved Engines Manager & Custom Naming
            var editHdrRight = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Padding.Empty, Padding = Padding.Empty };
            _lblEngineCountBadge = new Label
            {
                Text = "已保存 11 个",
                AutoSize = true,
                Font = _fontSmallBold,
                BackColor = ColSoft,
                ForeColor = ColTeal,
                UseMnemonic = false,
                Padding = SP(6, 2, 6, 2),
                Margin = SP(0, 1, 5, 0)
            };
            _btnEngineHelp = new Button
            {
                Text = "?",
                Width = S(20),
                Height = Math.Max(S(20), _lineH + S(1)),
                FlatStyle = FlatStyle.Flat,
                BackColor = ColMtBg,
                ForeColor = ColBlue,
                Font = _fontSmallBold,
                UseMnemonic = false,
                Cursor = Cursors.Hand,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                AccessibleName = "Custom Engine Help"
            };
            _btnEngineHelp.FlatAppearance.BorderSize = 1;
            _btnEngineHelp.FlatAppearance.BorderColor = ColMtBorder;
            _btnEngineHelp.Click += (s, e) => ShowEngineCustomHelp();
            editHdrRight.Controls.Add(_lblEngineCountBadge);
            editHdrRight.Controls.Add(_btnEngineHelp);

            TableLayoutPanel cEdit;
            CreateCard(stack, "我的引擎配置（支持多个自定义命名）", out cEdit, editHdrRight);

            _cboEditProfile = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = SP(0, 2, 0, 5), AccessibleName = "Saved Engine Profiles" };
            _cboEditProfile.SelectedIndexChanged += (s, e) =>
            {
                if (_bindingUi) return;
                int i = _cboEditProfile.SelectedIndex;
                if (i >= 0 && i < _profiles.Count)
                {
                    _editingProfileId = Convert.ToString(_profiles[i]["id"]);
                    LoadProfileIntoEditor(_profiles[i]);
                }
            };
            AddStackRow(cEdit, _cboEditProfile);

            var profActRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = SP(0, 0, 0, 7) };
            profActRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38F));
            profActRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38F));
            profActRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 24F));
            _btnNewProfile = MakeBtn("+ 新建自定义", "mt-chip", 29); _btnNewProfile.Click += (s, e) => CreateNewProfile();
            _btnSaveAsProfile = MakeBtn("另存为新引擎", "default", 29); _btnSaveAsProfile.Click += (s, e) => SaveAsNewCustomProfile();
            _btnDelProfile = MakeBtn("删除", "danger", 29); _btnDelProfile.Click += (s, e) => DeleteEditingProfile();
            profActRow.Controls.Add(_btnNewProfile, 0, 0);
            profActRow.Controls.Add(_btnSaveAsProfile, 1, 0);
            profActRow.Controls.Add(_btnDelProfile, 2, 0);
            AddStackRow(cEdit, profActRow);

            _pnlProviderHint = new Panel
            {
                Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = ColMtBg, Padding = SP(9, 7, 9, 7), Margin = SP(0, 0, 0, 8)
            };
            _lblProviderHint = new Label { Text = "", AutoSize = true, Dock = DockStyle.Fill, BackColor = Color.Transparent, ForeColor = ColBlue, Font = _fontSmall, UseMnemonic = false };
            _wrapLabels.Add(_lblProviderHint);
            _pnlProviderHint.Controls.Add(_lblProviderHint);
            AddStackRow(cEdit, _pnlProviderHint);

            Label dummy;
            AddStackRow(cEdit, BuildInputRow("引擎名称（支持自由起名）", out dummy, out _txtCfgName, false, false));
            UiDpi.SetCueBanner(_txtCfgName, "如：公司内网大模型 / 论文专用 Claude / 备用 DeepSeek");

            var protoRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, Margin = SP(0, 0, 0, 7) };
            protoRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            AddStackRow(protoRow, MakeFieldLabel("接口协议类型"));
            _cboProviderType = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = SP(0, 2, 0, 3) };
            PopulateProviderTypeCombo(0);
            _cboProviderType.SelectedIndexChanged += (s, e) => { if (!_bindingUi) UpdateProviderFieldVisibility(); };
            AddStackRow(protoRow, _cboProviderType);
            AddStackRow(cEdit, protoRow);

            _rowDeeplTier = new Panel { Dock = DockStyle.Fill, AutoSize = true, Margin = SP(0, 0, 0, 7) };
            var tierTbl = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
            tierTbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            AddStackRow(tierTbl, MakeFieldLabel("DeepL 套餐类型"));
            _cboDeeplTier = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = SP(0, 2, 0, 0) };
            PopulateDeeplTierCombo(0);
            AddStackRow(tierTbl, _cboDeeplTier);
            _rowDeeplTier.Controls.Add(tierTbl);
            AddStackRow(cEdit, _rowDeeplTier);

            _rowAppId = BuildInputRow("APP ID / SecretId", out _lblFieldAppId, out _txtCfgAppId, true, false);
            AddStackRow(cEdit, _rowAppId);

            _rowApiKey = new Panel { Dock = DockStyle.Fill, AutoSize = true, Margin = SP(0, 0, 0, 7) };
            var keyTbl = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
            keyTbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _lblFieldApiKey = MakeFieldLabel("API Key / SecretKey");
            AddStackRow(keyTbl, _lblFieldApiKey);
            var keyInRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = SP(0, 2, 0, 0) };
            keyInRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            keyInRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _txtCfgApiKey = new TextBox { Dock = DockStyle.Fill, Font = _fontMono, UseSystemPasswordChar = true, Margin = SP(0, 2, 4, 2) };
            _btnToggleKeyVis = MakeBtn("显示", "default", 26);
            _btnToggleKeyVis.Dock = DockStyle.None; _btnToggleKeyVis.Width = S(54); _btnToggleKeyVis.Margin = Padding.Empty;
            _btnToggleKeyVis.Click += (s, e) =>
            {
                _txtCfgApiKey.UseSystemPasswordChar = !_txtCfgApiKey.UseSystemPasswordChar;
                _btnToggleKeyVis.Text = _txtCfgApiKey.UseSystemPasswordChar ? (_isZh ? "显示" : "Show") : (_isZh ? "隐藏" : "Hide");
            };
            keyInRow.Controls.Add(_txtCfgApiKey, 0, 0);
            keyInRow.Controls.Add(_btnToggleKeyVis, 1, 0);
            AddStackRow(keyTbl, keyInRow);
            _rowApiKey.Controls.Add(keyTbl);
            AddStackRow(cEdit, _rowApiKey);

            _rowModel = BuildInputRow("模型名称 (Model)", out _lblFieldModel, out _txtCfgModel, true, false);
            AddStackRow(cEdit, _rowModel);

            _rowRegion = BuildInputRow("地域 / API 版本", out _lblFieldRegion, out _txtCfgRegion, true, false);
            AddStackRow(cEdit, _rowRegion);

            _btnToggleEndpointAdv = MakeBtn("▸ 高级接口地址 / 请求头（可选）", "toggle", 26);
            _btnToggleEndpointAdv.Margin = SP(0, 0, 0, 6);
            _btnToggleEndpointAdv.Click += (s, e) =>
            {
                _pnlAdvEndpoint.Visible = !_pnlAdvEndpoint.Visible;
                _btnToggleEndpointAdv.Text = _pnlAdvEndpoint.Visible
                    ? (_isZh ? "▾ 高级接口地址 / 请求头（可选）" : "▾ Advanced Endpoint / Headers")
                    : (_isZh ? "▸ 高级接口地址 / 请求头（可选）" : "▸ Advanced Endpoint / Headers");
            };
            AddStackRow(cEdit, _btnToggleEndpointAdv);

            _pnlAdvEndpoint = new Panel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty };
            var advEpStack = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1 };
            advEpStack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

            _rowBaseUrl = BuildInputRow("接口地址 (Base URL)", out _lblFieldBaseUrl, out _txtCfgBaseUrl, true, false);
            AddStackRow(advEpStack, _rowBaseUrl);

            Label d1, d2, d3;
            _rowBodyTpl = BuildInputRow("自定义 HTTP Body 模板 ({{text}} {{source}} {{target}})", out d1, out _txtCfgBodyTpl, true, false);
            AddStackRow(advEpStack, _rowBodyTpl);

            _rowRespPath = BuildInputRow("响应 JSON 译文路径 (如 data.result.text)", out d2, out _txtCfgRespPath, true, false);
            AddStackRow(advEpStack, _rowRespPath);

            _rowExtraHdr = BuildInputRow("附加请求头 JSON (可选)", out d3, out _txtCfgExtraHdr, true, false);
            AddStackRow(advEpStack, _rowExtraHdr);

            _pnlAdvEndpoint.Controls.Add(advEpStack);
            AddStackRow(cEdit, _pnlAdvEndpoint);

            var cfgBtns = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = SP(0, 6, 0, 4) };
            cfgBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42F));
            cfgBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58F));
            _btnTestApi = MakeBtn(" 测试连接", "default", 34); ApplyBtnIcon(_btnTestApi, "test", ColTeal); _btnTestApi.Click += (s, e) => TestConnectionAsync();
            var bSave = MakeBtn(" 保存并设为当前引擎", "primary", 34); ApplyBtnIcon(bSave, "save", Color.White);
            bSave.Click += (s, e) =>
            {
                _activeProfileId = _editingProfileId;
                SaveAllConfig();
            };
            cfgBtns.Controls.Add(_btnTestApi, 0, 0);
            cfgBtns.Controls.Add(bSave, 1, 0);
            AddStackRow(cEdit, cfgBtns);

            _lblTestRes = new Label { Text = "", AutoSize = true, Font = _fontSmall, UseMnemonic = false, Margin = SP(0, 4, 0, 0) };
            _wrapLabels.Add(_lblTestRes);
            AddStackRow(cEdit, _lblTestRes);

            // Card 2: Quick Vendor Presets (fill template into custom engine or switch built-in preset!)
            TableLayoutPanel cPreset;
            CreateCard(stack, "快速选择 / 套用厂商模板（机翻与大模型）", out cPreset);

            var lblPresetNote = new Label
            {
                Text = "编辑自定义引擎时，点下方模板可直接套用协议与地址（保留您的自定义名称）。",
                AutoSize = true, Font = _fontSmall, ForeColor = ColMuted, UseMnemonic = false, Margin = SP(0, 0, 0, 6)
            };
            _wrapLabels.Add(lblPresetNote);
            AddStackRow(cPreset, lblPresetNote);

            var lblMt = new Label
            {
                Text = "普通机器翻译 API（速度快 · 免 Key / 官方免费额度）",
                AutoSize = true, Font = _fontSmallBold, ForeColor = ColBlue, UseMnemonic = false, Margin = SP(0, 0, 0, 4)
            };
            AddStackRow(cPreset, lblMt);

            var mtGrid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = SP(0, 0, 0, 9) };
            for (int c = 0; c < 3; c++) mtGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33F));
            for (int i = 0; i < MtPresets.GetLength(0); i++)
            {
                string labelZh = MtPresets[i, 0], pid = MtPresets[i, 2], pnameZh = MtPresets[i, 3], ptype = MtPresets[i, 5];
                string burl = MtPresets[i, 6], reg = MtPresets[i, 7], tier = MtPresets[i, 8];
                var b = MakeBtn(labelZh, "mt-chip", 29);
                b.Click += (s, e) => ActivateOrCreatePreset(pid, pnameZh, ptype, burl, "", "", reg, tier);
                _mtPresetBtns.Add(b);
                mtGrid.Controls.Add(b, i % 3, i / 3);
            }
            AddStackRow(cPreset, mtGrid);

            var lblLlm = new Label
            {
                Text = "大模型翻译 LLM（语境理解强 · 术语表与自定义风格）",
                AutoSize = true, Font = _fontSmallBold, ForeColor = ColPurple, UseMnemonic = false, Margin = SP(0, 2, 0, 4)
            };
            AddStackRow(cPreset, lblLlm);

            var llmGrid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = Padding.Empty };
            for (int c = 0; c < 3; c++) llmGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33F));
            for (int i = 0; i < LlmPresets.GetLength(0); i++)
            {
                string labelZh = LlmPresets[i, 0], pid = LlmPresets[i, 2], pnameZh = LlmPresets[i, 3], ptype = LlmPresets[i, 5];
                string burl = LlmPresets[i, 6], mdl = LlmPresets[i, 7], dkey = LlmPresets[i, 8];
                var b = MakeBtn(labelZh, "llm-chip", 29);
                b.Click += (s, e) => ActivateOrCreatePreset(pid, pnameZh, ptype, burl, dkey, mdl, "", "");
                _llmPresetBtns.Add(b);
                llmGrid.Controls.Add(b, i % 3, i / 3);
            }
            AddStackRow(cPreset, llmGrid);

            return page;
        }

        private void ShowEngineCustomHelp()
        {
            string title = _isZh ? "功能指南 — 多自定义引擎与命名" : "Guide — Multiple Custom Engines";
            string body = _isZh
                ? "• 支持保存任意多个自定义引擎（例如同时保存“公司内网 DeepSeek”、“中转站 GPT-4o”、“论文精翻 Claude”与多个自定义 HTTP 接口），所有密钥通过 Windows DPAPI 本机加密保存。\r\n\r\n" +
                  "• 新建方式一：点「+ 新建自定义」，在「引擎名称」里自由起名；可手动选协议填地址，也可直接点下方厂商模板一键填入协议/地址（会保留您起的名字），最后点「保存并设为当前引擎」。\r\n\r\n" +
                  "• 新建方式二：改完任一引擎的参数和名字后，点「另存为新引擎」，会作为独立的新引擎保存，不会覆盖原预设。\r\n\r\n" +
                  "• 已保存的全部自定义引擎会立即出现在首页「翻译引擎」下拉列表中随时切换。"
                : "• Save as many custom engines as you like (e.g. 'Work DeepSeek', 'Proxy GPT-4o', 'Paper Claude', custom HTTP endpoints), encrypted locally via Windows DPAPI.\r\n\r\n" +
                  "• Way 1: Click '+ New Custom', type your own name in 'Engine Name', pick a protocol or click any vendor template below to auto-fill URL/model (keeping your custom name), then click 'Save & Activate'.\r\n\r\n" +
                  "• Way 2: Edit any engine's name/settings and click 'Save As New' to clone it as a separate custom engine without overwriting the original preset.\r\n\r\n" +
                  "• All custom engines immediately appear in the Translate tab dropdown.";
            using (var dlg = new Form
            {
                Text = title, Width = S(440), Height = S(310),
                StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.SizableToolWindow,
                BackColor = ColCard, Font = _fontBase
            })
            {
                var tb = new TextBox
                {
                    Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical,
                    BorderStyle = BorderStyle.None, BackColor = ColCard, ForeColor = ColText, Font = _fontBase, Text = body
                };
                var pad = new Panel { Dock = DockStyle.Fill, Padding = SP(14, 12, 14, 8), BackColor = ColCard };
                pad.Controls.Add(tb);
                var btnOk = MakeBtn(_isZh ? "知道了" : "Got it", "primary", 30);
                btnOk.Dock = DockStyle.Bottom;
                btnOk.Click += (s, e) => dlg.Close();
                var bot = new Panel { Dock = DockStyle.Bottom, Height = S(44), Padding = SP(14, 5, 14, 8), BackColor = ColBg };
                bot.Controls.Add(btnOk);
                dlg.Controls.Add(pad);
                dlg.Controls.Add(bot);
                dlg.ShowDialog(this);
            }
        }

        private Panel BuildGlossaryPage()
        {
            TableLayoutPanel stack;
            var page = CreateScrollPage(out stack);

            var btnResetP = MakeBtn("恢复默认", "link", 22);
            btnResetP.Dock = DockStyle.None; btnResetP.AutoSize = true;
            btnResetP.Click += (s, e) => { _txtCustomPrompt.Text = ""; SaveAllConfig(); };

            TableLayoutPanel cP;
            CreateCard(stack, "自定义系统提示词（仅大模型生效）", out cP, btnResetP);
            var pHint = new Label
            {
                Text = "留空则使用内置专业文档翻译提示词（自动保持语气、不输出多余解释）。",
                AutoSize = true, ForeColor = ColMuted, Font = _fontSmall, UseMnemonic = false, Margin = SP(0, 0, 0, 6)
            };
            _wrapLabels.Add(pHint);
            AddStackRow(cP, pHint);
            _txtCustomPrompt = new TextBox
            {
                Multiline = true, Dock = DockStyle.Fill, Height = S(110),
                ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle, Margin = Padding.Empty
            };
            AddStackRow(cP, _txtCustomPrompt);

            var btnImp = MakeBtn("导入 CSV / TXT", "default", 25);
            btnImp.Dock = DockStyle.None; btnImp.AutoSize = true;
            btnImp.Click += (s, e) =>
            {
                using (var dlg = new OpenFileDialog { Filter = "CSV/TSV/TXT|*.csv;*.tsv;*.txt|All|*.*" })
                {
                    if (dlg.ShowDialog() == DialogResult.OK)
                        _txtGlossary.Text = File.ReadAllText(dlg.FileName, Encoding.UTF8);
                }
            };

            TableLayoutPanel cG;
            CreateCard(stack, "专业术语表（机翻 + 大模型全引擎生效）", out cG, btnImp);
            var gHint = new Label
            {
                Text = "每行一条「原文 => 译文」或 CSV 逗号分隔，如：Force Majeure => 不可抗力。自动防误命中子串（AI 不会误改 said）。",
                AutoSize = true, ForeColor = ColMuted, Font = _fontSmall, UseMnemonic = false, Margin = SP(0, 0, 0, 6)
            };
            _wrapLabels.Add(gHint);
            AddStackRow(cG, gHint);
            _txtGlossary = new TextBox
            {
                Multiline = true, Dock = DockStyle.Fill, Height = S(150),
                Font = _fontMonoSmall, ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.FixedSingle, Margin = SP(0, 0, 0, 9)
            };
            AddStackRow(cG, _txtGlossary);

            var bSaveGl = MakeBtn(" 保存提示词与术语表", "primary", 34); ApplyBtnIcon(bSaveGl, "save", Color.White);
            bSaveGl.Click += (s, e) => SaveAllConfig();
            AddStackRow(cG, bSaveGl);

            return page;
        }

        private Label MakeFieldLabel(string text)
        {
            return new Label { Text = text, AutoSize = true, ForeColor = ColMuted, Font = _fontSmall, UseMnemonic = false, Margin = SP(0, 2, 0, 2) };
        }

        private CheckBox MakeCheck(string text, bool isChecked)
        {
            return new CheckBox { Text = text, AutoSize = true, Checked = isChecked, ForeColor = ColText, Font = _fontBase, UseMnemonic = false, Margin = SP(0, 2, 4, 2), Cursor = Cursors.Hand, AccessibleName = text };
        }

        private Panel BuildInputRow(string labelText, out Label lblOut, out TextBox tbOut, bool mono, bool pwd)
        {
            var wrap = new Panel { Dock = DockStyle.Fill, AutoSize = true, Margin = SP(0, 0, 0, 7) };
            var tbl = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
            tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            lblOut = MakeFieldLabel(labelText);
            tbOut = new TextBox { Dock = DockStyle.Fill, UseSystemPasswordChar = pwd, Font = mono ? _fontMono : _fontBase, Margin = SP(0, 2, 0, 0) };
            AddStackRow(tbl, lblOut);
            AddStackRow(tbl, tbOut);
            wrap.Controls.Add(tbl);
            return wrap;
        }

        private void UpdateToolTips()
        {
            _btnSwapLang.AccessibleName = _isZh ? "互换语言" : "Swap languages";
            _toolTip.SetToolTip(_btnLang, _isZh ? "切换中文 / English 界面" : "Switch Chinese / English UI");
            _toolTip.SetToolTip(_btnOpenLog, _isZh ? "打开插件诊断日志目录" : "Open diagnostic logs folder");
            _toolTip.SetToolTip(_btnSwapLang, _isZh ? "互换源语言与目标语言" : "Swap source and target languages");
            _toolTip.SetToolTip(_btnTransAll, _isZh ? "按段落翻译文档并保格式插到原段下方（单步 Ctrl+Z 可撤销）" : "Translate all paragraphs preserving formatting (single Ctrl+Z)");
            _toolTip.SetToolTip(_btnTransSel, _isZh ? "仅翻译当前鼠标选中的段落" : "Translate currently selected paragraphs only");
            _toolTip.SetToolTip(_lstFailed, _isZh ? "点击任意失败条目即可在文档中定位到该段落" : "Click any failed item to jump to that paragraph");
            _toolTip.SetToolTip(_btnViewTgt, _isZh ? "隐藏原文仅浏览译文（自动关闭隐藏标记显示）" : "Hide original text to read translation only");
            if (_btnNewProfile != null) _toolTip.SetToolTip(_btnNewProfile, _isZh ? "创建一个全新的自定义引擎配置并自由起名" : "Create a new custom-named engine profile");
            if (_btnSaveAsProfile != null) _toolTip.SetToolTip(_btnSaveAsProfile, _isZh ? "把当前表单配置另存为独立的新引擎，不覆盖原预设" : "Clone current settings into a separate custom engine");
            if (_btnEngineHelp != null) _toolTip.SetToolTip(_btnEngineHelp, _isZh ? "查看如何保存和管理多个自定义命名引擎" : "How to save and name multiple custom engines");
            _btnExpTgt.AccessibleName = _isZh ? "导出纯译文" : "Export target only";
            _btnExpBi.AccessibleName = _isZh ? "导出双语" : "Export bilingual copy";
            _toolTip.SetToolTip(_btnExpBi, _isZh ? "另存为双语副本" : "Export a bilingual .docx copy");
            _toolTip.SetToolTip(_btnExpTgt, _isZh ? "无损另存为纯译文副本，不改动当前文档" : "Export clean target-only .docx copy without modifying current doc");
            _toolTip.SetToolTip(_btnRest, _isZh ? "一键删除全部译文段落，完整恢复原文编号与格式" : "Remove all translations and restore original numbering & formatting");
            _toolTip.SetToolTip(_btnQuickTr, _isZh ? "立即翻译原文框内容 (Ctrl+Enter)" : "Translate source box now (Ctrl+Enter)");
        }

        private void PopulateLangCombos(int srcIdx, int tgtIdx)
        {
            _bindingUi = true;
            try
            {
                _cboSrcLang.Items.Clear();
                _cboTgtLang.Items.Clear();
                int col = _isZh ? 1 : 2;
                for (int i = 0; i < LangDefs.GetLength(0); i++)
                {
                    _cboSrcLang.Items.Add(LangDefs[i, col]);
                    if (LangDefs[i, 0] != "auto") _cboTgtLang.Items.Add(LangDefs[i, col]);
                }
                _cboSrcLang.SelectedIndex = Math.Max(0, Math.Min(_cboSrcLang.Items.Count - 1, srcIdx));
                _cboTgtLang.SelectedIndex = Math.Max(0, Math.Min(_cboTgtLang.Items.Count - 1, tgtIdx));
            }
            finally { _bindingUi = false; }
        }

        private void PopulatePlacementAndVisualCombos(int placeIdx, int visIdx, int hlIdx)
        {
            _bindingUi = true;
            try
            {
                _cboPlacement.Items.Clear();
                if (_isZh) _cboPlacement.Items.AddRange(new object[] { "原段正下方（双语）", "原段上方", "直接替换原文" });
                else _cboPlacement.Items.AddRange(new object[] { "Below Original (Bilingual)", "Above Original", "Replace Original" });
                _cboPlacement.SelectedIndex = Math.Max(0, Math.Min(2, placeIdx));

                _cboVisual.Items.Clear();
                if (_isZh) _cboVisual.Items.AddRange(new object[] { "完全沿用原格式", "沿用格式 + 换色", "沿用格式 + 高亮" });
                else _cboVisual.Items.AddRange(new object[] { "Inherit Format", "Inherit + Color", "Inherit + Highlight" });
                _cboVisual.SelectedIndex = Math.Max(0, Math.Min(2, visIdx));

                if (_cboHlColor != null) PopulateHlColorCombo(hlIdx);
            }
            finally { _bindingUi = false; }
        }

        private void PopulateHlColorCombo(int hlIdx)
        {
            _cboHlColor.Items.Clear();
            if (_isZh) _cboHlColor.Items.AddRange(new object[] { "浅黄高亮 (Yellow)", "浅绿高亮 (Green)", "青色高亮 (Turquoise)", "浅灰高亮 (Gray)" });
            else _cboHlColor.Items.AddRange(new object[] { "Yellow Highlight", "Green Highlight", "Turquoise Highlight", "Gray Highlight" });
            _cboHlColor.SelectedIndex = Math.Max(0, Math.Min(3, hlIdx));
        }

        private void PopulateProviderTypeCombo(int selIdx)
        {
            _bindingUi = true;
            try
            {
                _cboProviderType.Items.Clear();
                int col = _isZh ? 1 : 2;
                for (int i = 0; i < ProviderDefs.GetLength(0); i++) _cboProviderType.Items.Add(ProviderDefs[i, col]);
                _cboProviderType.SelectedIndex = Math.Max(0, Math.Min(_cboProviderType.Items.Count - 1, selIdx));
            }
            finally { _bindingUi = false; }
        }

        private void PopulateDeeplTierCombo(int selIdx)
        {
            _bindingUi = true;
            try
            {
                _cboDeeplTier.Items.Clear();
                if (_isZh) _cboDeeplTier.Items.AddRange(new object[] { "DeepL API Free (免费版，密钥常以 :fx 结尾)", "DeepL API Pro (付费版)" });
                else _cboDeeplTier.Items.AddRange(new object[] { "DeepL API Free (key ends with :fx)", "DeepL API Pro (paid)" });
                _cboDeeplTier.SelectedIndex = Math.Max(0, Math.Min(1, selIdx));
            }
            finally { _bindingUi = false; }
        }

        private void UpdateAdvToggleText()
        {
            if (_btnToggleAdv == null) return;
            _btnToggleAdv.Text = _pnlAdvBody.Visible
                ? (_isZh ? "▾ 排版 · 范围 · 高级设置" : "▾ Layout · Scope · Advanced")
                : (_isZh ? "▸ 排版 · 范围 · 高级设置" : "▸ Layout · Scope · Advanced");
        }

        private void UpdateAdvSummary()
        {
            if (_lblAdvSummary == null) return;
            string place = _cboPlacement.SelectedIndex == 1 ? (_isZh ? "原段上方" : "Above")
                : (_cboPlacement.SelectedIndex == 2 ? (_isZh ? "替换原文" : "Replace") : (_isZh ? "原段下方" : "Below"));
            string vis = _cboVisual.SelectedIndex == 1 ? (_isZh ? "换色 " + _translationHexColor : "Color")
                : (_cboVisual.SelectedIndex == 2 ? (_isZh ? "高亮" : "Highlight") : (_isZh ? "沿用格式" : "Inherit"));
            var sc = new List<string>();
            if (_chkBody.Checked) sc.Add(_isZh ? "正文" : "Body");
            if (_chkTables.Checked) sc.Add(_isZh ? "表格" : "Tables");
            if (_chkTextBoxes.Checked) sc.Add(_isZh ? "文本框" : "TextBox");
            if (_chkHeaders.Checked || _chkFooters.Checked) sc.Add(_isZh ? "页眉页脚" : "Hdr/Ftr");
            if (_chkFootnotes.Checked) sc.Add(_isZh ? "脚注" : "Notes");
            string scTxt = sc.Count > 0 ? string.Join("/", sc) : (_isZh ? "未选范围" : "No scope");
            _lblAdvSummary.Text = string.Format(
                _isZh ? "{0} · {1} · {2} · 并发 {3}" : "{0} · {1} · {2} · Workers {3}",
                place, vis, scTxt, (int)_numConcurrency.Value);
        }

        private void RefreshHelperStrip()
        {
            if (_lblHelperStrip == null) return;
            string sName = _cboSrcLang.SelectedItem != null ? _cboSrcLang.SelectedItem.ToString() : "Auto";
            string tName = _cboTgtLang.SelectedItem != null ? _cboTgtLang.SelectedItem.ToString() : "ZH";
            var p = GetProfileById(_activeProfileId);
            string pName = GetLocalizedProfileName(p);
            _lblHelperStrip.Text = string.Format("{0} → {1}  ·  {2}", sName, tName, pName);
        }

        private void ActivateOrCreatePreset(string id, string nameZh, string type, string baseUrl, string defaultKey, string model, string region, string deeplTier)
        {
            CaptureEditorToProfile();
            var cur = FindProfileExact(_editingProfileId);
            if (cur != null && IsCustomProfile(cur))
            {
                // Apply preset template INTO the currently edited custom profile while preserving user's custom name!
                cur["type"] = type;
                cur["baseUrl"] = baseUrl ?? "";
                if (!string.IsNullOrEmpty(defaultKey) && string.IsNullOrWhiteSpace(GetStr(cur, "apiKey")))
                    cur["apiKey"] = defaultKey;
                if (type == "azure-openai")
                {
                    cur["deployment"] = model ?? "";
                    cur["apiVersion"] = string.IsNullOrEmpty(region) ? "2024-06-01" : region;
                }
                else
                {
                    cur["model"] = model ?? "";
                    cur["region"] = region ?? "";
                }
                cur["deeplTier"] = string.IsNullOrEmpty(deeplTier) ? "free" : deeplTier;
                LoadProfileIntoEditor(cur);
                _lblTestRes.Text = "";
                SetStatus(_isZh
                    ? string.Format("已向自定义引擎「{0}」套用模板参数，可修改后点保存", GetLocalizedProfileName(cur))
                    : string.Format("Applied template into custom engine '{0}'; click Save to persist", GetLocalizedProfileName(cur)));
                return;
            }

            var existing = FindProfileExact(id);
            if (existing == null)
            {
                existing = MakeProfile(id, nameZh, type, baseUrl, defaultKey, model, "", region, deeplTier);
                _profiles.Add(existing);
            }
            _editingProfileId = id;
            _activeProfileId = id;
            BindProfileCombos();
            _lblTestRes.Text = "";
            SetStatus((_isZh ? "已切换至：" : "Switched to: ") + GetLocalizedProfileName(existing));
        }

        private void UpdateProviderFieldVisibility()
        {
            int idx = Math.Max(0, _cboProviderType.SelectedIndex);
            string pt = ProviderDefs[idx, 0];

            bool isLlm = IsLlmProvider(pt);
            bool isCustom = pt == "custom-http";
            bool isMsFree = pt == "microsoft-free";
            bool needsExplicitUrl = pt == "openai-compat" || pt == "azure-openai" || isCustom;

            _rowDeeplTier.Visible = pt == "deepl";
            _rowAppId.Visible = NeedsAppId(pt);
            _rowApiKey.Visible = !isMsFree;
            _rowModel.Visible = isLlm || isCustom;
            _rowRegion.Visible = pt == "tencent" || pt == "microsoft" || pt == "azure-openai";
            _rowBaseUrl.Visible = true;
            _rowBodyTpl.Visible = isCustom;
            _rowRespPath.Visible = isCustom;
            _rowExtraHdr.Visible = isCustom || isLlm;

            _btnToggleEndpointAdv.Visible = !needsExplicitUrl;
            _pnlAdvEndpoint.Visible = needsExplicitUrl || !string.IsNullOrWhiteSpace(_txtCfgBaseUrl.Text);
            _btnToggleEndpointAdv.Text = _pnlAdvEndpoint.Visible
                ? (_isZh ? "▾ 高级接口地址 / 请求头（可选）" : "▾ Advanced Endpoint / Headers")
                : (_isZh ? "▸ 高级接口地址 / 请求头（可选）" : "▸ Advanced Endpoint / Headers");

            _pnlProviderHint.BackColor = isMsFree ? ColSoft : (isLlm ? ColLlmBg : ColMtBg);
            _lblProviderHint.ForeColor = isMsFree ? ColTeal : (isLlm ? ColPurple : ColBlue);
            switch (pt)
            {
                case "microsoft-free":
                    _lblProviderHint.Text = _isZh
                        ? "微软翻译（免 Key 免费版 / Edge 接口）：无需注册或密钥，开箱即用，支持保留段内样式与术语表。如需企业 SLA 或每月 200 万字符官方额度请选「Azure 翻译(API)」。"
                        : "Microsoft Free (Edge): No API key required; works out of the box with inline style & glossary support. For enterprise SLA / 2M free chars/mo, select Azure API v3.";
                    _lblFieldBaseUrl.Text = _isZh ? "自定义接口地址 (留空用默认)" : "Custom URL (optional)";
                    break;
                case "microsoft":
                    _lblProviderHint.Text = _isZh
                        ? "Azure 翻译（官方认知服务 API v3）：需填订阅密钥与区域（如 eastasia / global），每月含 F0 免费 200 万字符，企业级零留存。"
                        : "Azure Translator API v3: Requires subscription key & region (e.g. eastasia / global).";
                    _lblFieldApiKey.Text = _isZh ? "Azure 订阅密钥 (Subscription Key)" : "Azure Subscription Key";
                    _lblFieldRegion.Text = _isZh ? "Azure 区域 Region (如 eastasia / global)" : "Azure Region (e.g. eastasia)";
                    _lblFieldBaseUrl.Text = _isZh ? "自定义 Endpoint (可选，中国区填 api.translator.azure.cn)" : "Custom Endpoint (optional)";
                    break;
                case "baidu":
                    _lblProviderHint.Text = _isZh
                        ? "百度翻译开放平台：填写 APP ID 与密钥，内置 MD5 签名，自动支持术语表保护与超长段智能分块。"
                        : "Baidu Translate API: Requires APP ID & Secret Key (MD5 signed, chunking & glossary supported).";
                    _lblFieldAppId.Text = "APP ID";
                    _lblFieldApiKey.Text = _isZh ? "密钥 / Secret Key" : "Secret Key";
                    _lblFieldBaseUrl.Text = _isZh ? "自定义接口地址 (可选)" : "Custom URL (optional)";
                    break;
                case "tencent":
                    _lblProviderHint.Text = _isZh
                        ? "腾讯翻译君 TMT：填写 SecretId 与 SecretKey，内置 TC3-HMAC-SHA256 签名，自动按 1600 字分块防超限。"
                        : "Tencent TMT: Requires SecretId & SecretKey (TC3 signed, auto 1600-char chunking).";
                    _lblFieldAppId.Text = "SecretId";
                    _lblFieldApiKey.Text = "SecretKey";
                    _lblFieldRegion.Text = _isZh ? "地域 Region (默认 ap-beijing)" : "Region (default ap-beijing)";
                    _lblFieldBaseUrl.Text = _isZh ? "自定义接口地址 (可选)" : "Custom URL (optional)";
                    break;
                case "youdao":
                    _lblProviderHint.Text = _isZh
                        ? "有道智云翻译：填写应用 ID (AppKey) 与应用密钥 (AppSecret)，内置 SHA256 v3 签名。"
                        : "Youdao Translate v3: Requires AppKey & AppSecret (SHA256 v3).";
                    _lblFieldAppId.Text = _isZh ? "应用 ID (AppKey)" : "App ID (AppKey)";
                    _lblFieldApiKey.Text = _isZh ? "应用密钥 (AppSecret)" : "App Secret";
                    _lblFieldBaseUrl.Text = _isZh ? "自定义接口地址 (可选)" : "Custom URL (optional)";
                    break;
                case "deepl":
                    _lblProviderHint.Text = _isZh
                        ? "DeepL 官方 API：支持 Free 与 Pro 版，自动启用 XML 标签保格式与 <g> 术语锁定。"
                        : "DeepL API: Supports Free & Pro with XML tag formatting & glossary protection.";
                    _lblFieldApiKey.Text = "DeepL Auth Key";
                    _lblFieldBaseUrl.Text = _isZh ? "自定义代理地址 (可选)" : "Custom Proxy URL (optional)";
                    break;
                case "google":
                    _lblProviderHint.Text = _isZh
                        ? "Google Cloud Translate v2：仅需填写 API Key（通过安全 Header 传递，支持 HTML 样式与术语锁定）。"
                        : "Google Cloud Translate v2: API Key sent via header (HTML inline style supported).";
                    _lblFieldApiKey.Text = "Google Cloud API Key";
                    _lblFieldBaseUrl.Text = _isZh ? "自定义接口地址 (可选)" : "Custom URL (optional)";
                    break;
                case "niutrans":
                    _lblProviderHint.Text = _isZh
                        ? "小牛翻译开放 API：直接填写个人 API Key，无需登录客户端。"
                        : "NiuTrans Open API: Use your own API key directly without client login.";
                    _lblFieldApiKey.Text = _isZh ? "小牛 API Key" : "NiuTrans API Key";
                    _lblFieldBaseUrl.Text = _isZh ? "接口地址 (留空用默认)" : "Endpoint (optional)";
                    break;
                case "anthropic":
                    _lblProviderHint.Text = _isZh
                        ? "Anthropic Claude 原生协议：强语境翻译，支持术语表、上文滑窗与段内样式保留。"
                        : "Anthropic Claude native protocol with glossary & context window.";
                    _lblFieldApiKey.Text = "Anthropic API Key";
                    _lblFieldModel.Text = _isZh ? "模型名 (如 claude-3-5-sonnet-20241022)" : "Model";
                    _lblFieldBaseUrl.Text = _isZh ? "接口地址 (默认 api.anthropic.com)" : "Base URL";
                    break;
                case "gemini":
                    _lblProviderHint.Text = _isZh
                        ? "Google Gemini 原生协议：兼容 Gemini 2.5 思考模型（自动过滤思维链），Key 通过安全 Header 传递。"
                        : "Google Gemini native protocol (header auth, filters thinking tokens).";
                    _lblFieldApiKey.Text = "Gemini API Key";
                    _lblFieldModel.Text = _isZh ? "模型名 (如 gemini-2.5-flash)" : "Model";
                    _lblFieldBaseUrl.Text = _isZh ? "接口地址 (默认 generativelanguage.googleapis.com)" : "Base URL";
                    break;
                case "azure-openai":
                    _lblProviderHint.Text = _isZh
                        ? "Azure OpenAI：填写资源 Endpoint、API Key、Deployment 部署名与 API Version。"
                        : "Azure OpenAI: Requires Endpoint, API Key, Deployment & API Version.";
                    _lblFieldApiKey.Text = "Azure API Key";
                    _lblFieldModel.Text = _isZh ? "Deployment 部署名" : "Deployment Name";
                    _lblFieldRegion.Text = _isZh ? "API Version (如 2024-06-01)" : "API Version";
                    _lblFieldBaseUrl.Text = _isZh ? "Azure Endpoint (https://xxx.openai.azure.com)" : "Azure Endpoint";
                    break;
                case "custom-http":
                    _lblProviderHint.Text = _isZh
                        ? "通用自定义 HTTP：接入任意私有翻译服务，变量支持 {{text}} {{source}} {{target}} {{api_key}}。"
                        : "Custom HTTP template: variables {{text}} {{source}} {{target}} {{api_key}}.";
                    _lblFieldApiKey.Text = _isZh ? "API Key (可选)" : "API Key (optional)";
                    _lblFieldModel.Text = _isZh ? "模型名 (可选)" : "Model (optional)";
                    _lblFieldBaseUrl.Text = _isZh ? "请求 URL" : "Request URL";
                    break;
                default:
                    _lblProviderHint.Text = _isZh
                        ? "OpenAI 兼容大模型接口：支持 DeepSeek / GPT / 通义千问 / Kimi / 豆包 / 硅基流动 / 本地 Ollama 等，自动兼容 o3/R1 思考模型。"
                        : "OpenAI-compatible LLM endpoint (DeepSeek / GPT / Qwen / Ollama / o3 / R1).";
                    _lblFieldApiKey.Text = _isZh ? "API Key (本地 Ollama 可随意填)" : "API Key";
                    _lblFieldModel.Text = _isZh ? "模型名称 (Model)" : "Model";
                    _lblFieldBaseUrl.Text = _isZh ? "接口地址 Base URL (如 https://api.deepseek.com/v1)" : "Base URL";
                    break;
            }
        }

        private void RefreshActiveEngineIndicators()
        {
            var p = GetProfileById(_activeProfileId);
            if (p == null) return;
            string pt = GetStr(p, "type", "microsoft-free");
            bool isLlm = IsLlmProvider(pt);
            bool isMsFree = pt == "microsoft-free";

            _lblEngineBadge.Text = isMsFree
                ? (_isZh ? "免 Key" : "Free MT")
                : (isLlm ? (_isZh ? "大模型" : "LLM") : (pt == "custom-http" ? (_isZh ? "HTTP" : "Custom") : (_isZh ? "机翻" : "MT API")));
            _lblEngineBadge.BackColor = isMsFree ? ColSoft : (isLlm ? ColLlmBg : ColMtBg);
            _lblEngineBadge.ForeColor = isMsFree ? ColTeal : (isLlm ? ColPurple : ColBlue);

            _numContextWin.Enabled = isLlm;
            _lblCtxLabel.Text = isLlm ? (_isZh ? "上文滑窗" : "Context") : (_isZh ? "上文(仅大模型)" : "Context (LLM)");

            bool inlineOk = SupportsInlineMarkup(pt);
            _toolTip.SetToolTip(_chkPreserveInline, inlineOk
                ? (_isZh ? "当前引擎支持通过标签保留段内加粗/斜体/颜色/高亮" : "Current engine supports inline formatting preservation")
                : (_isZh ? "当前机翻引擎不支持 XML/HTML 标签，翻译时将自动回退为纯段落级格式保留" : "Current engine falls back to paragraph-level formatting"));

            bool ready = IsProfileReady(p);
            _pnlKeyWarn.Visible = !ready;
            if (!ready)
            {
                if (NeedsAppId(pt) && string.IsNullOrWhiteSpace(GetStr(p, "appId")))
                {
                    _lblKeyWarn.Text = _isZh
                        ? "当前引擎缺少 APP ID / SecretId 或密钥，请点击右上角「配置引擎」完整填写。"
                        : "Missing APP ID / SecretId or API Key. Click 'Configure' to complete setup.";
                }
                else
                {
                    _lblKeyWarn.Text = _isZh
                        ? "当前引擎尚未填写 API Key，点击右上角「配置引擎」填入密钥，或先切换「微软翻译(免Key)」立即使用。"
                        : "API Key not set. Click 'Configure' or switch to Microsoft Free (No Key).";
                }
            }
            RefreshHelperStrip();
        }

        private Dictionary<string, object> FindProfileExact(string id)
        {
            foreach (var p in _profiles)
                if (Convert.ToString(p["id"]) == id) return p;
            return null;
        }

        private Dictionary<string, object> GetProfileById(string id)
        {
            var exact = FindProfileExact(id);
            return exact ?? (_profiles.Count > 0 ? _profiles[0] : null);
        }

        private string SelectedLangCode(ComboBox cbo, bool includeAuto)
        {
            int idx = cbo.SelectedIndex;
            if (!includeAuto) idx += 1;
            if (idx >= 0 && idx < LangDefs.GetLength(0)) return LangDefs[idx, 0];
            return includeAuto ? "auto" : "zh-CN";
        }

        private void BindProfileCombos()
        {
            _bindingUi = true;
            try
            {
                _cboActiveProfile.Items.Clear();
                _cboEditProfile.Items.Clear();
                int actIdx = 0, editIdx = 0;
                for (int i = 0; i < _profiles.Count; i++)
                {
                    string label = FormatProfileComboLabel(_profiles[i]);
                    string id = Convert.ToString(_profiles[i]["id"]);
                    _cboActiveProfile.Items.Add(label);
                    _cboEditProfile.Items.Add(label);
                    if (id == _activeProfileId) actIdx = i;
                    if (id == _editingProfileId) editIdx = i;
                }
                if (_profiles.Count > 0)
                {
                    _cboActiveProfile.SelectedIndex = actIdx;
                    _cboEditProfile.SelectedIndex = editIdx;
                    LoadProfileIntoEditor(_profiles[editIdx]);
                }
            }
            finally { _bindingUi = false; }
            UpdateEngineCountBadge();
            RefreshActiveEngineIndicators();
        }

        private static string GetStr(Dictionary<string, object> d, string k, string def = "")
        {
            return (d != null && d.ContainsKey(k) && d[k] != null) ? Convert.ToString(d[k]) : def;
        }

        private void LoadProfileIntoEditor(Dictionary<string, object> p)
        {
            if (p == null) return;
            _bindingUi = true;
            try
            {
                _txtCfgName.Text = GetLocalizedProfileName(p);
                string ptype = GetStr(p, "type", "microsoft-free");
                int found = 0;
                for (int i = 0; i < ProviderDefs.GetLength(0); i++)
                {
                    if (ProviderDefs[i, 0] == ptype) { found = i; break; }
                }
                _cboProviderType.SelectedIndex = found;
                _cboDeeplTier.SelectedIndex = GetStr(p, "deeplTier", "free") == "pro" ? 1 : 0;
                _txtCfgBaseUrl.Text = GetStr(p, "baseUrl");
                _txtCfgAppId.Text = GetStr(p, "appId");
                _txtCfgApiKey.Text = GetStr(p, "apiKey");
                _txtCfgModel.Text = ptype == "azure-openai" ? GetStr(p, "deployment", GetStr(p, "model")) : GetStr(p, "model");
                _txtCfgRegion.Text = ptype == "azure-openai" ? GetStr(p, "apiVersion", "2024-06-01") : GetStr(p, "region");
                _txtCfgBodyTpl.Text = GetStr(p, "bodyTemplate", "{\"text\":\"{{text}}\",\"source\":\"{{source}}\",\"target\":\"{{target}}\"}");
                _txtCfgRespPath.Text = GetStr(p, "responsePath", "text");
                _txtCfgExtraHdr.Text = GetStr(p, "extraHeaders");
            }
            finally { _bindingUi = false; }
            UpdateProviderFieldVisibility();
        }

        private void CaptureEditorToProfile()
        {
            var p = GetProfileById(_editingProfileId);
            if (p == null) return;
            string ptype = ProviderDefs[Math.Max(0, _cboProviderType.SelectedIndex), 0];
            string enteredName = string.IsNullOrWhiteSpace(_txtCfgName.Text) ? "Unnamed" : _txtCfgName.Text.Trim();
            p["name"] = enteredName;
            p["type"] = ptype;
            p["deeplTier"] = _cboDeeplTier.SelectedIndex == 1 ? "pro" : "free";
            p["baseUrl"] = _txtCfgBaseUrl.Text.Trim();
            p["appId"] = _txtCfgAppId.Text.Trim();
            p["apiKey"] = _txtCfgApiKey.Text.Trim();
            if (ptype == "azure-openai")
            {
                p["deployment"] = _txtCfgModel.Text.Trim();
                p["apiVersion"] = _txtCfgRegion.Text.Trim();
            }
            else
            {
                p["model"] = _txtCfgModel.Text.Trim();
                p["region"] = _txtCfgRegion.Text.Trim();
            }
            p["bodyTemplate"] = _txtCfgBodyTpl.Text;
            p["responsePath"] = _txtCfgRespPath.Text.Trim();
            p["extraHeaders"] = _txtCfgExtraHdr.Text.Trim();
            _customPrompt = _txtCustomPrompt.Text;
            _glossaryText = _txtGlossary.Text;
        }

        private void CreateNewProfile()
        {
            CaptureEditorToProfile();
            int customNum = 1;
            foreach (var p in _profiles) if (IsCustomProfile(p)) customNum++;
            string defaultName = (_isZh ? "自定义引擎 " : "Custom Engine ") + customNum;
            var np = MakeProfile("custom_" + DateTime.UtcNow.Ticks, defaultName, "openai-compat", "https://api.deepseek.com/v1", "", "deepseek-chat");
            _profiles.Add(np);
            _editingProfileId = Convert.ToString(np["id"]);
            BindProfileCombos();
            _lblTestRes.Text = "";
            if (_txtCfgName != null) { _txtCfgName.Focus(); _txtCfgName.SelectAll(); }
            SetStatus(_isZh
                ? "已新建自定义引擎：请起名并填写参数（也可点下方模板填入），最后点「保存并设为当前引擎」"
                : "New custom engine created: name it & enter credentials (or click a template below), then Save");
        }

        private void SaveAsNewCustomProfile()
        {
            var cur = GetProfileById(_editingProfileId);
            string curDisplay = cur != null ? GetLocalizedProfileName(cur) : "";
            string typed = (_txtCfgName.Text ?? "").Trim();
            string newName = typed;
            bool needFocusRename = false;
            if (string.IsNullOrEmpty(newName) || newName == curDisplay)
            {
                string baseName = string.IsNullOrEmpty(curDisplay) ? (_isZh ? "自定义引擎" : "Custom Engine") : curDisplay;
                string suffix = _isZh ? " (自定义)" : " (Custom)";
                newName = baseName + suffix;
                int n = 2;
                while (_profiles.Exists(x => GetLocalizedProfileName(x) == newName || GetStr(x, "name") == newName))
                {
                    newName = baseName + (_isZh ? (" (自定义" + n + ")") : (" (Custom " + n + ")"));
                    n++;
                }
                needFocusRename = true;
            }

            string ptype = ProviderDefs[Math.Max(0, _cboProviderType.SelectedIndex), 0];
            var np = MakeProfile(
                "custom_" + DateTime.UtcNow.Ticks,
                newName,
                ptype,
                _txtCfgBaseUrl.Text.Trim(),
                _txtCfgApiKey.Text.Trim(),
                ptype == "azure-openai" ? "" : _txtCfgModel.Text.Trim(),
                _txtCfgAppId.Text.Trim(),
                ptype == "azure-openai" ? "" : _txtCfgRegion.Text.Trim(),
                _cboDeeplTier.SelectedIndex == 1 ? "pro" : "free"
            );
            if (ptype == "azure-openai")
            {
                np["deployment"] = _txtCfgModel.Text.Trim();
                np["apiVersion"] = _txtCfgRegion.Text.Trim();
            }
            np["bodyTemplate"] = _txtCfgBodyTpl.Text;
            np["responsePath"] = _txtCfgRespPath.Text.Trim();
            np["extraHeaders"] = _txtCfgExtraHdr.Text.Trim();

            _profiles.Add(np);
            _editingProfileId = Convert.ToString(np["id"]);
            _activeProfileId = _editingProfileId;
            _secretsCorrupt = false;
            _sessionCache = new ConcurrentDictionary<string, string>();
            BindProfileCombos();
            try
            {
                SecretStore.Save(new Dictionary<string, object>
                {
                    { "profiles", _profiles },
                    { "activeProfileId", _activeProfileId },
                    { "customPrompt", _customPrompt },
                    { "glossaryText", _glossaryText },
                    { "prefs", BuildUiPrefsSnapshot() }
                });
                SetStatus(_isZh
                    ? ("已另存为新引擎「" + newName + "」并设为当前引擎")
                    : ("Saved as new engine '" + newName + "' & activated"));
            }
            catch (Exception ex) { SetStatus(ex.Message, true); }

            if (needFocusRename && _txtCfgName != null) { _txtCfgName.Focus(); _txtCfgName.SelectAll(); }
        }

        private void DeleteEditingProfile()
        {
            if (_profiles.Count <= 1) return;
            string msg = _isZh ? "确认删除当前选中的引擎配置？" : "Delete the selected engine profile?";
            if (MessageBox.Show(msg, _isZh ? "确认删除" : "Confirm Delete", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            _profiles.RemoveAll(x => Convert.ToString(x["id"]) == _editingProfileId);
            _editingProfileId = Convert.ToString(_profiles[0]["id"]);
            if (FindProfileExact(_activeProfileId) == null) _activeProfileId = _editingProfileId;
            SaveAllConfig();
        }

        private Dictionary<string, object> BuildUiPrefsSnapshot()
        {
            return new Dictionary<string, object>
            {
                { "isZh", _isZh },
                { "srcLangIdx", _cboSrcLang.SelectedIndex },
                { "tgtLangIdx", _cboTgtLang.SelectedIndex },
                { "placementIdx", _cboPlacement.SelectedIndex },
                { "visualIdx", _cboVisual.SelectedIndex },
                { "translationHexColor", _translationHexColor },
                { "hlColorIdx", _cboHlColor.SelectedIndex },
                { "stripNum", _chkStripNum.Checked },
                { "preserveInline", _chkPreserveInline.Checked },
                { "smartSkip", _chkSmartSkip.Checked },
                { "resume", _chkResume.Checked },
                { "concurrency", (int)_numConcurrency.Value },
                { "contextWin", (int)_numContextWin.Value },
                { "body", _chkBody.Checked },
                { "tables", _chkTables.Checked },
                { "headers", _chkHeaders.Checked },
                { "footers", _chkFooters.Checked },
                { "textBoxes", _chkTextBoxes.Checked },
                { "footnotes", _chkFootnotes.Checked },
                { "autoCopy", _chkAutoCopy.Checked },
                { "grabAutoTr", _chkGrabAutoTr.Checked }
            };
        }

        private void SavePrefsSilently()
        {
            if (_secretsCorrupt) return;
            try
            {
                SecretStore.Save(new Dictionary<string, object>
                {
                    { "profiles", _profiles },
                    { "activeProfileId", _activeProfileId },
                    { "customPrompt", _customPrompt },
                    { "glossaryText", _glossaryText },
                    { "prefs", BuildUiPrefsSnapshot() }
                });
            }
            catch { }
        }

        private void SaveAllConfig()
        {
            CaptureEditorToProfile();
            _secretsCorrupt = false;
            _sessionCache = new ConcurrentDictionary<string, string>();
            BindProfileCombos();
            try
            {
                SecretStore.Save(new Dictionary<string, object>
                {
                    { "profiles", _profiles },
                    { "activeProfileId", _activeProfileId },
                    { "customPrompt", _customPrompt },
                    { "glossaryText", _glossaryText },
                    { "prefs", BuildUiPrefsSnapshot() }
                });
                SetStatus(_isZh ? "配置已通过 Windows DPAPI 加密保存" : "Saved & encrypted via Windows DPAPI");
            }
            catch (Exception ex) { SetStatus(ex.Message, true); }
        }

        private static bool ReadBool(Dictionary<string, object> d, string k, bool def)
        {
            if (d == null || !d.ContainsKey(k) || d[k] == null) return def;
            try { return Convert.ToBoolean(d[k]); } catch { return def; }
        }

        private static int ReadInt(Dictionary<string, object> d, string k, int def)
        {
            if (d == null || !d.ContainsKey(k) || d[k] == null) return def;
            try { return Convert.ToInt32(d[k]); } catch { return def; }
        }

        private void LoadPersistedConfig()
        {
            try
            {
                SecretLoadStatus status;
                var data = SecretStore.TryLoad(out status) as Dictionary<string, object>;
                if (status == SecretLoadStatus.CorruptOrUnreadable)
                {
                    _secretsCorrupt = true;
                    SetStatus(_isZh ? "警告：加密配置文件无法读取（已保留原文件备份），手动保存后将重建" : "Warning: config.dpapi unreadable (backup preserved); manual save required", true);
                    return;
                }
                if (status == SecretLoadStatus.RecoveredFromBackup)
                {
                    SetStatus(_isZh ? "已自动从备份恢复引擎配置" : "Recovered engine configuration from backup");
                }
                if (data == null) return;

                var list = data.ContainsKey("profiles") ? data["profiles"] as IEnumerable : null;
                if (list != null)
                {
                    var loaded = new List<Dictionary<string, object>>();
                    foreach (var o in list)
                        if (o is Dictionary<string, object>) loaded.Add((Dictionary<string, object>)o);
                    if (loaded.Count > 0)
                    {
                        _profiles = loaded;
                        if (FindProfileExact("p_ms_free") == null)
                            _profiles.Insert(0, MakeProfile("p_ms_free", "[机翻] 微软翻译 (免Key免费版)", "microsoft-free"));
                        _activeProfileId = GetStr(data, "activeProfileId", Convert.ToString(_profiles[0]["id"]));
                        _editingProfileId = _activeProfileId;
                    }
                }
                _customPrompt = GetStr(data, "customPrompt");
                _glossaryText = GetStr(data, "glossaryText");
                _txtCustomPrompt.Text = _customPrompt;
                _txtGlossary.Text = _glossaryText;

                var prefs = data.ContainsKey("prefs") ? data["prefs"] as Dictionary<string, object> : null;
                if (prefs != null)
                {
                    _bindingUi = true;
                    try
                    {
                        _isZh = ReadBool(prefs, "isZh", true);
                        int si = ReadInt(prefs, "srcLangIdx", 0); if (si >= 0 && si < _cboSrcLang.Items.Count) _cboSrcLang.SelectedIndex = si;
                        int ti = ReadInt(prefs, "tgtLangIdx", 0); if (ti >= 0 && ti < _cboTgtLang.Items.Count) _cboTgtLang.SelectedIndex = ti;
                        int pi = ReadInt(prefs, "placementIdx", 0); if (pi >= 0 && pi < _cboPlacement.Items.Count) _cboPlacement.SelectedIndex = pi;
                        int vi = ReadInt(prefs, "visualIdx", 0); if (vi >= 0 && vi < _cboVisual.Items.Count) _cboVisual.SelectedIndex = vi;
                        string hex = GetStr(prefs, "translationHexColor", "#1D4ED8");
                        try
                        {
                            var col = ColorTranslator.FromHtml(hex);
                            _translationHexColor = hex;
                            _btnPickColor.BackColor = col;
                            double lum = 0.299 * col.R + 0.587 * col.G + 0.114 * col.B;
                            _btnPickColor.ForeColor = lum > 150 ? Color.Black : Color.White;
                        }
                        catch { }
                        int hi = ReadInt(prefs, "hlColorIdx", 0); if (hi >= 0 && hi < _cboHlColor.Items.Count) _cboHlColor.SelectedIndex = hi;
                        _chkStripNum.Checked = ReadBool(prefs, "stripNum", true);
                        _chkPreserveInline.Checked = ReadBool(prefs, "preserveInline", true);
                        _chkSmartSkip.Checked = ReadBool(prefs, "smartSkip", true);
                        _chkResume.Checked = ReadBool(prefs, "resume", true);
                        int conc = ReadInt(prefs, "concurrency", 3); if (conc >= 1 && conc <= 8) _numConcurrency.Value = conc;
                        int cw = ReadInt(prefs, "contextWin", 1); if (cw >= 0 && cw <= 3) _numContextWin.Value = cw;
                        _chkBody.Checked = ReadBool(prefs, "body", true);
                        _chkTables.Checked = ReadBool(prefs, "tables", true);
                        _chkHeaders.Checked = ReadBool(prefs, "headers", false);
                        _chkFooters.Checked = ReadBool(prefs, "footers", false);
                        _chkTextBoxes.Checked = ReadBool(prefs, "textBoxes", true);
                        _chkFootnotes.Checked = ReadBool(prefs, "footnotes", false);
                        _chkAutoCopy.Checked = ReadBool(prefs, "autoCopy", false);
                        _chkGrabAutoTr.Checked = ReadBool(prefs, "grabAutoTr", false);
                    }
                    finally { _bindingUi = false; }
                    _pnlVisualSub.Visible = _cboVisual.SelectedIndex > 0;
                    _btnPickColor.Visible = _cboVisual.SelectedIndex == 1;
                    _cboHlColor.Visible = _cboVisual.SelectedIndex == 2;
                    _chkStripNum.Enabled = _cboPlacement.SelectedIndex != 2;
                }
                ApplyLanguage(false);
            }
            catch (Exception ex) { DiagLog.Error("TranslatorPane", "LoadPersistedConfig failed", ex); }
        }

        private async Task HonorRateGateAsync(CancellationToken ct)
        {
            long until = Interlocked.Read(ref _rateGateUntilTicks);
            long now = DateTime.UtcNow.Ticks;
            if (until > now)
            {
                int waitMs = (int)Math.Min(30000, (until - now) / TimeSpan.TicksPerMillisecond);
                if (waitMs > 20) await Task.Delay(waitMs, ct).ConfigureAwait(false);
            }
        }

        private void PushRateGate(int delayMs)
        {
            if (delayMs <= 0) return;
            long target = DateTime.UtcNow.Ticks + Math.Min(30000, delayMs) * TimeSpan.TicksPerMillisecond;
            while (true)
            {
                long cur = Interlocked.Read(ref _rateGateUntilTicks);
                if (cur >= target) break;
                if (Interlocked.CompareExchange(ref _rateGateUntilTicks, target, cur) == cur) break;
            }
        }

        private async Task<string> TranslateSingleChunkAsync(
            Dictionary<string, object> profile,
            string text,
            string srcLang,
            string tgtLang,
            bool hasInlineStyles,
            bool hasGlossaryMarkup,
            object matchedTerms,
            List<string> contextPrev,
            bool deferUnescape,
            int retries,
            int timeoutMs,
            CancellationToken ct,
            Func<Action, Task> dispatch = null)
        {
            for (int attempt = 0; ; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                await HonorRateGateAsync(ct).ConfigureAwait(false);

                var reqSpec = RustCoreBridge.Invoke("build_provider_request", new Dictionary<string, object>
                {
                    { "profile", profile },
                    { "request", new Dictionary<string, object>
                        {
                            { "text", text },
                            { "sourceLang", srcLang },
                            { "targetLang", tgtLang },
                            { "customPrompt", _customPrompt },
                            { "hasInlineStyles", hasInlineStyles },
                            { "hasGlossaryMarkup", hasGlossaryMarkup },
                            { "matchedTerms", matchedTerms ?? new List<object>() },
                            { "contextPrev", contextPrev ?? new List<string>() }
                        }
                    }
                }) as Dictionary<string, object>;

                Exception retryErr = null;
                int extraDelayMs = 0;
                try
                {
                    var httpResp = await NativeHttpProxy.SendAsync(reqSpec, ct, timeoutMs, dispatch).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    int status = Convert.ToInt32(httpResp["status"]);
                    string body = Convert.ToString(httpResp["body"]);
                    int retryAfterMs = httpResp.ContainsKey("retryAfterMs") ? Convert.ToInt32(httpResp["retryAfterMs"]) : 0;
                    if (status == 429 || retryAfterMs > 0)
                    {
                        extraDelayMs = Math.Max(retryAfterMs, 1000 * (1 << attempt));
                        PushRateGate(extraDelayMs);
                    }

                    var parsed = RustCoreBridge.Invoke("parse_provider_response", new Dictionary<string, object>
                    {
                        { "profile", profile },
                        { "status", status },
                        { "body", body },
                        { "isHtml", hasInlineStyles || hasGlossaryMarkup },
                        { "deferUnescape", deferUnescape }
                    }) as Dictionary<string, object>;
                    return Convert.ToString(parsed["text"]);
                }
                catch (OperationCanceledException)
                {
                    if (ct.IsCancellationRequested) throw;
                    var tEx = new TimeoutException("HTTP request timed out");
                    if (attempt >= retries) throw tEx;
                    retryErr = tEx;
                }
                catch (Exception ex)
                {
                    bool isRateLimit = Regex.IsMatch(ex.Message, @"HTTP 429|rate|QPS|54003|54005|411|RequestLimitExceeded", RegexOptions.IgnoreCase);
                    bool retryable = isRateLimit
                        || ex is System.Net.Http.HttpRequestException
                        || ex is TimeoutException
                        || Regex.IsMatch(ex.Message, @"HTTP (500|502|503|504)|timeout|network", RegexOptions.IgnoreCase);
                    if (isRateLimit)
                    {
                        extraDelayMs = Math.Max(extraDelayMs, 1100 * (1 << attempt));
                        PushRateGate(extraDelayMs);
                    }
                    if (attempt >= retries || !retryable) throw;
                    retryErr = ex;
                }
                if (retryErr != null)
                {
                    int wait = Math.Max(extraDelayMs, 450 * (1 << attempt));
                    await Task.Delay(Math.Min(20000, wait), ct).ConfigureAwait(false);
                }
            }
        }

        private async Task<string> TranslateParagraphPipelineAsync(
            Dictionary<string, object> profile,
            string sendText,
            string srcLang,
            string tgtLang,
            bool hasInlineStyles,
            IList matchedTerms,
            List<string> contextPrev,
            bool deferUnescape,
            int retries,
            int timeoutMs,
            CancellationToken ct,
            Func<Action, Task> dispatch = null)
        {
            string pType = GetStr(profile, "type", "microsoft-free");
            bool isLlm = IsLlmProvider(pType);
            bool useMtGlossary = !isLlm && pType != "custom-http" && matchedTerms != null && matchedTerms.Count > 0;

            string textToChunk = sendText;
            bool hasGlossaryMarkup = false;
            object mtReplacements = null;

            if (useMtGlossary)
            {
                var prep = RustCoreBridge.Invoke("prepare_mt_glossary", new Dictionary<string, object>
                {
                    { "text", sendText },
                    { "matchedTerms", matchedTerms },
                    { "providerType", pType },
                    { "sourceLang", srcLang },
                    { "targetLang", tgtLang }
                }) as Dictionary<string, object>;
                if (prep != null)
                {
                    textToChunk = Convert.ToString(prep["text"]);
                    hasGlossaryMarkup = prep.ContainsKey("hasMarkup") && Convert.ToBoolean(prep["hasMarkup"]);
                    mtReplacements = prep.ContainsKey("replacements") ? prep["replacements"] : null;
                }
            }

            string translated = await TranslateChunkedAsync(profile, textToChunk, srcLang, tgtLang, hasInlineStyles, hasGlossaryMarkup, isLlm ? matchedTerms : null, contextPrev, deferUnescape, retries, timeoutMs, ct, dispatch).ConfigureAwait(false);

            if (useMtGlossary && mtReplacements != null)
            {
                var rest = RustCoreBridge.Invoke("restore_mt_glossary", new Dictionary<string, object>
                {
                    { "text", translated },
                    { "replacements", mtReplacements }
                }) as Dictionary<string, object>;
                if (rest != null)
                {
                    int missing = rest.ContainsKey("missingCount") ? Convert.ToInt32(rest["missingCount"]) : 0;
                    if (missing == 0) translated = Convert.ToString(rest["text"]);
                    else
                    {
                        DiagLog.Warn("MTGlossary", "Sentinel dropped (" + missing + "); retrying clean text");
                        translated = await TranslateChunkedAsync(profile, sendText, srcLang, tgtLang, hasInlineStyles, false, null, contextPrev, deferUnescape, retries, timeoutMs, ct, dispatch).ConfigureAwait(false);
                    }
                }
            }
            return translated;
        }

        private async Task<string> TranslateChunkedAsync(
            Dictionary<string, object> profile,
            string text,
            string srcLang,
            string tgtLang,
            bool hasInlineStyles,
            bool hasGlossaryMarkup,
            object matchedTerms,
            List<string> contextPrev,
            bool deferUnescape,
            int retries,
            int timeoutMs,
            CancellationToken ct,
            Func<Action, Task> dispatch)
        {
            string pType = GetStr(profile, "type", "microsoft-free");
            var splitRes = RustCoreBridge.Invoke("split_chunks", new Dictionary<string, object>
            {
                { "text", text },
                { "providerType", pType }
            }) as Dictionary<string, object>;
            var chunks = new List<string>();
            if (splitRes != null && splitRes.ContainsKey("chunks"))
            {
                var raw = splitRes["chunks"] as IEnumerable;
                if (raw != null) foreach (var o in raw) chunks.Add(Convert.ToString(o));
            }
            if (chunks.Count <= 1)
                return await TranslateSingleChunkAsync(profile, text, srcLang, tgtLang, hasInlineStyles, hasGlossaryMarkup, matchedTerms, contextPrev, deferUnescape, retries, timeoutMs, ct, dispatch).ConfigureAwait(false);

            var sb = new StringBuilder();
            for (int i = 0; i < chunks.Count; i++)
            {
                string part = await TranslateSingleChunkAsync(profile, chunks[i], srcLang, tgtLang, hasInlineStyles, hasGlossaryMarkup, matchedTerms, i == 0 ? contextPrev : null, deferUnescape, retries, timeoutMs, ct, dispatch).ConfigureAwait(false);
                if (i > 0 && sb.Length > 0 && part.Length > 0)
                {
                    char lastC = sb[sb.Length - 1];
                    char firstC = part[0];
                    if (lastC < 128 && firstC < 128 && !char.IsWhiteSpace(lastC) && !char.IsWhiteSpace(firstC)) sb.Append(' ');
                }
                sb.Append(part);
            }
            return sb.ToString();
        }

        private static string ComputeShortHash(string input)
        {
            if (string.IsNullOrEmpty(input)) return "0";
            using (var sha = SHA256.Create())
            {
                byte[] b = sha.ComputeHash(Encoding.UTF8.GetBytes(input));
                return BitConverter.ToString(b, 0, 8).Replace("-", "");
            }
        }

        // Share in-flight work only within this batch. A later manual retry
        // must never see a reply that was rejected at the write boundary.
        private sealed class BatchCache
        {
            private readonly ConcurrentDictionary<string, string> _committed;
            private readonly ConcurrentDictionary<string, Lazy<Task<string>>> _requests =
                new ConcurrentDictionary<string, Lazy<Task<string>>>();
            private int _hits;

            internal BatchCache(ConcurrentDictionary<string, string> committed) { _committed = committed; }
            internal int Hits { get { return Volatile.Read(ref _hits); } }

            internal async Task<string> GetAsync(string key, Func<Task<string>> translate)
            {
                if (key == null) return await translate().ConfigureAwait(false);
                string text;
                if (!_committed.TryGetValue(key, out text))
                {
                    var mine = new Lazy<Task<string>>(translate);
                    var shared = _requests.GetOrAdd(key, mine);
                    if (mine == shared)
                    {
                        try { return await mine.Value.ConfigureAwait(false); }
                        catch
                        {
                            Lazy<Task<string>> removed;
                            _requests.TryRemove(key, out removed);
                            throw;
                        }
                    }
                    text = await shared.Value.ConfigureAwait(false);
                }
                Interlocked.Increment(ref _hits);
                return text;
            }

            internal void Commit(string key, string text)
            {
                if (key != null) _committed.TryAdd(key, text);
            }
        }

        private Task MarshalToUiAsync(Action action, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource<bool>();
            if (_shuttingDown || IsDisposed || !IsHandleCreated) { tcs.TrySetCanceled(); return tcs.Task; }
            var reg = ct.Register(() => tcs.TrySetCanceled());
            try
            {
                BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (_shuttingDown || IsDisposed || ct.IsCancellationRequested) tcs.TrySetCanceled();
                        else { action(); tcs.TrySetResult(true); }
                    }
                    catch (Exception ex) { tcs.TrySetException(ex); }
                    finally { reg.Dispose(); }
                }));
            }
            catch (Exception ex) { reg.Dispose(); tcs.TrySetException(ex); }
            return tcs.Task;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
        [DllImport("user32.dll")] private static extern IntPtr GetFocus();
        [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);

        internal static IntPtr FocusedDocumentChild(IntPtr documentWindow)
        {
            IntPtr focus = GetFocus();
            return documentWindow != IntPtr.Zero && IsChild(documentWindow, focus) ? focus : IntPtr.Zero;
        }

        private static bool InForegroundFrame(IntPtr target)
        {
            // The WPS frame can belong to a different process. GetActiveWindow
            // only knows the calling thread, and a private desktop may have no foreground.
            IntPtr frame = GetForegroundWindow();
            return frame == IntPtr.Zero || IsChild(frame, target);
        }

        internal void ReturnDocumentFocus(IntPtr documentWindow, IntPtr previous)
        {
            // WPS can retain keyboard focus inside a hidden native task pane.
            // Restore only the editor that owned it when this pane was shown.
            if (previous == IntPtr.Zero || !IsHandleCreated || !ContainsFocus || IsWindowVisible(Handle)) return;
            if (!IsChild(documentWindow, previous) || !IsWindowVisible(previous) || !IsWindowEnabled(previous)) return;
            if (InForegroundFrame(previous)) SetFocus(previous);
        }

        internal bool CanFocusInHost
        {
            get { return CanFocus && InForegroundFrame(Handle); }
        }

        private async void StartTranslationAsync(bool selectionOnly, List<Dictionary<string, object>> retryUnits)
        {
            if (_running || _shuttingDown || _adapter == null) return;
            var profileRef = GetProfileById(_activeProfileId);
            if (profileRef == null) { SetStatus(_isZh ? "请先配置翻译引擎" : "Please configure an engine first", true); return; }

            // COM calls may re-enter the ribbon while document scanning is in progress.
            var newCts = new CancellationTokenSource();
            var ct = newCts.Token;
            _cts = newCts;
            _running = true;
            var trigger = retryUnits != null ? _btnRetryFailed : (selectionOnly ? _btnTransSel : _btnTransAll);
            bool fromButton = trigger.Focused;
            bool keepProgress = _pnlProgress.Visible;

            var adapter = _adapter;
            WordTranslateAdapter.TranslationBatch batch = null;
            try
            {
                var profile = new Dictionary<string, object>(profileRef);
                string pType = GetStr(profile, "type", "microsoft-free");

                string retryId = retryUnits != null && retryUnits.Count > 0 ? GetStr(retryUnits[0], "id") : null;
                var target = adapter.CheckTranslationTarget(retryId);
                ct.ThrowIfCancellationRequested();

                string srcLang = SelectedLangCode(_cboSrcLang, true);
                string tgtLang = SelectedLangCode(_cboTgtLang, false);
                string placement = _cboPlacement.SelectedIndex == 1 ? "above" : (_cboPlacement.SelectedIndex == 2 ? "replace" : "below");
                if (placement == "replace")
                {
                    string warn = _isZh
                        ? "当前插入位置为「直接替换原文」，将覆盖原段落且无法一键还原（仍支持 Ctrl+Z 撤销）。是否继续？"
                        : "Placement is Replace Original (cannot one-click restore, though Ctrl+Z works). Continue?";
                    if (MessageBox.Show(this, warn, _isZh ? "确认替换原文" : "Confirm Replace",
                        MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK)
                        return;
                }

                string visStyle = _cboVisual.SelectedIndex == 1 ? "color" : (_cboVisual.SelectedIndex == 2 ? "highlight" : "inherit");
                string[] hlNames = { "yellow", "green", "turquoise", "gray" };
                string hlColor = hlNames[Math.Max(0, Math.Min(hlNames.Length - 1, _cboHlColor.SelectedIndex))];
                bool stripNum = _chkStripNum.Checked;
                bool preserveInline = _chkPreserveInline.Checked && SupportsInlineMarkup(pType);
                bool smartSkip = _chkSmartSkip.Checked;
                bool resume = _chkResume.Checked;
                int concurrency = (int)_numConcurrency.Value;
                int ctxWin = IsLlmProvider(pType) ? (int)_numContextWin.Value : 0;
                SavePrefsSilently();

                _pnlProgress.Visible = true;
                _btnAbort.Visible = true;
                if (trigger.Focused) _btnAbort.Focus();
                _btnTransAll.Enabled = false;
                _btnTransSel.Enabled = false;

                List<Dictionary<string, object>> units;
                if (retryUnits != null) units = retryUnits;
                else
                {
                    var scan = adapter.ScanUnits(new Dictionary<string, object>
                    {
                        { "selectionOnly", selectionOnly },
                        { "body", _chkBody.Checked }, { "tables", _chkTables.Checked },
                        { "headers", _chkHeaders.Checked }, { "footers", _chkFooters.Checked },
                        { "textBoxes", _chkTextBoxes.Checked }, { "footnotes", _chkFootnotes.Checked },
                        { "includeRuns", preserveInline }
                    }, target, ct) as Dictionary<string, object>;
                    units = new List<Dictionary<string, object>>();
                    var raw = scan != null && scan.ContainsKey("units") ? scan["units"] as IEnumerable : null;
                    if (raw != null) foreach (var o in raw) if (o is Dictionary<string, object>) units.Add((Dictionary<string, object>)o);
                }

                ct.ThrowIfCancellationRequested();
                if (units.Count == 0) { SetStatus(_isZh ? "未检测到可翻译段落" : "No translatable paragraphs found", true); return; }

                batch = new WordTranslateAdapter.TranslationBatch(adapter, target);
                batch.CheckWritable(ct);
                Func<Action, Task> dispatch = send => MarshalToUiAsync(() =>
                {
                    batch.CheckWritable(ct);
                    send();
                }, ct);
                var cache = new BatchCache(_sessionCache);
                object glossaryEntries = RustCoreBridge.Invoke("parse_glossary", new Dictionary<string, object> { { "text", _glossaryText } });
                string cfgHash = ComputeShortHash(GetStr(profile, "id") + "|" + pType + "|" + GetStr(profile, "model") + "|" + srcLang + "|" + tgtLang + "|" + _customPrompt + "|" + _glossaryText);

                _lastFailedUnits.Clear();
                _failedUnitIds.Clear();
                _lstFailed.Items.Clear();
                _lstFailed.Visible = false;
                keepProgress = true;
                _btnRetryFailed.Visible = false;
                _progBar.Maximum = units.Count;
                _progBar.Value = 0;
                _lblProgStats.Text = string.Format(_isZh ? "准备翻译 {0} 段..." : "Preparing {0} paragraphs...", units.Count);

                adapter.BeginUndoGroup(_isZh ? "文档批量翻译" : "Document Translation", batch);

                // Reading inline font properties can return focus to Word while
                // scanning. Recover only in the same, still active host window.
                if (fromButton && !ContainsFocus && _btnAbort.CanFocus && CanFocusInHost)
                    _btnAbort.Focus();

                int done = 0, translated = 0, skipped = 0, failed = 0;
                var runSw = Stopwatch.StartNew();
                bool isHtmlProvider = IsHtmlEntityProvider(pType);

                Action refreshProg = () =>
                {
                    if (_shuttingDown || IsDisposed || !IsHandleCreated) return;
                    try
                    {
                        BeginInvoke(new Action(() =>
                        {
                            if (_shuttingDown || IsDisposed) return;
                            _progBar.Value = Math.Min(_progBar.Maximum, done);
                            int pct = units.Count > 0 ? (done * 100 / units.Count) : 100;
                            double sec = Math.Max(0.1, runSw.Elapsed.TotalSeconds);
                            double speed = done / sec;
                            string eta = "";
                            if (done > 0 && done < units.Count && speed > 0.01)
                            {
                                int remSec = (int)Math.Ceiling((units.Count - done) / speed);
                                eta = _isZh ? (" · 预计剩余 " + remSec + "s") : (" · ETA " + remSec + "s");
                            }
                            int cacheHits = cache.Hits;
                            string cacheStr = cacheHits > 0 ? (_isZh ? (" · 缓存 " + cacheHits) : (" · Cache " + cacheHits)) : "";
                            _lblProgStats.Text = _isZh
                                ? string.Format("{0}% ({1}/{2} · 已译 {3} · 跳过 {4} · 失败 {5}{6} · {7:0.0}段/秒{8})", pct, done, units.Count, translated, skipped, failed, cacheStr, speed, eta)
                                : string.Format("{0}% ({1}/{2} · Done {3} · Skip {4} · Fail {5}{6} · {7:0.0}/s{8})", pct, done, units.Count, translated, skipped, failed, cacheStr, speed, eta);
                        }));
                    }
                    catch { }
                };

                using (var sem = new SemaphoreSlim(concurrency))
                {
                    var tasks = new List<Task>();
                    for (int idx = 0; idx < units.Count; idx++)
                    {
                        int i = idx;
                        var u = units[i];
                        tasks.Add(Task.Run(async () =>
                        {
                            bool acquired = false;
                            string cacheKey = null;
                            string rawTr = null;
                            string plainTr = null;
                            object styledSpans = null;
                            object baseStyle = null;
                            bool shouldWrite = false;

                            try
                            {
                                await sem.WaitAsync(ct).ConfigureAwait(false);
                                acquired = true;
                                if (ct.IsCancellationRequested) return;

                                bool already = u.ContainsKey("alreadyTranslated") && Convert.ToBoolean(u["alreadyTranslated"]);
                                if (resume && already)
                                {
                                    Interlocked.Increment(ref skipped); Interlocked.Increment(ref done); refreshProg(); return;
                                }

                                string txt = GetStr(u, "text");
                                var skipRes = RustCoreBridge.Invoke("should_skip", new Dictionary<string, object>
                                {
                                    { "text", txt }, { "smartSkip", smartSkip }, { "skipTargetLang", true },
                                    { "sourceLang", srcLang }, { "targetLang", tgtLang }
                                }) as Dictionary<string, object>;
                                if (skipRes != null && Convert.ToBoolean(skipRes["skip"]))
                                {
                                    Interlocked.Increment(ref skipped); Interlocked.Increment(ref done); refreshProg(); return;
                                }

                                bool hasInline = false;
                                string sendText = txt;
                                object styleMap = null;
                                if (preserveInline && u.ContainsKey("runs"))
                                {
                                    var enc = RustCoreBridge.Invoke("encode_inline_styles", new Dictionary<string, object> { { "text", txt }, { "runs", u["runs"] } }) as Dictionary<string, object>;
                                    if (enc != null)
                                    {
                                        hasInline = Convert.ToBoolean(enc["hasInlineStyles"]);
                                        sendText = Convert.ToString(enc["taggedText"]);
                                        styleMap = enc["styleMap"];
                                        if (enc.ContainsKey("baseStyle")) baseStyle = enc["baseStyle"];
                                    }
                                }

                                var ctxPrev = new List<string>();
                                for (int c = Math.Max(0, i - ctxWin); c < i; c++)
                                {
                                    string pt = GetStr(units[c], "text").Trim();
                                    if (!string.IsNullOrEmpty(pt)) ctxPrev.Add(pt.Length > 260 ? pt.Substring(0, 260) : pt);
                                }

                                var matchedTerms = RustCoreBridge.Invoke("match_glossary", new Dictionary<string, object> { { "text", txt }, { "entries", glossaryEntries } }) as IList;

                                bool deferUnescape = hasInline && isHtmlProvider;
                                if (ctxPrev.Count == 0)
                                    cacheKey = cfgHash + "|" + (hasInline ? "1" : "0") + "|" + sendText;
                                rawTr = await cache.GetAsync(cacheKey, () => TranslateParagraphPipelineAsync(profile, sendText,
                                    srcLang, tgtLang, hasInline, matchedTerms, ctxPrev, deferUnescape, 2, 60000, ct, dispatch))
                                    .ConfigureAwait(false);

                                if (ct.IsCancellationRequested) return;

                                string normRawTr = rawTr.Replace("\r\n", "\v").Replace("\r", "\v").Replace("\n", "\v");
                                plainTr = normRawTr;
                                if (hasInline && styleMap != null)
                                {
                                    var dec = RustCoreBridge.Invoke("decode_inline_styles", new Dictionary<string, object>
                                    {
                                        { "text", normRawTr }, { "styleMap", styleMap }, { "unescapeHtml", deferUnescape }
                                    }) as Dictionary<string, object>;
                                    if (dec != null)
                                    {
                                        plainTr = Convert.ToString(dec["plainText"]);
                                        styledSpans = dec["styledSpans"];
                                    }
                                }
                                shouldWrite = true;
                            }
                            catch (OperationCanceledException ex)
                            {
                                if (!ct.IsCancellationRequested) { RecordFailedUnit(u, ex.Message); Interlocked.Increment(ref failed); Interlocked.Increment(ref done); refreshProg(); }
                                return;
                            }
                            catch (Exception ex)
                            {
                                DiagLog.Warn("Translator", "Unit " + GetStr(u, "id") + " failed: " + ex.Message);
                                RecordFailedUnit(u, ex.Message);
                                Interlocked.Increment(ref failed); Interlocked.Increment(ref done); refreshProg();
                                return;
                            }
                            finally
                            {
                                if (acquired) { try { sem.Release(); } catch { } }
                            }

                            if (!shouldWrite || ct.IsCancellationRequested || _shuttingDown) return;

                            try
                            {
                                await MarshalToUiAsync(() =>
                                {
                                    var result = adapter.ApplyTranslation(new Dictionary<string, object>
                                    {
                                        { "unitId", u["id"] },
                                        { "payload", new Dictionary<string, object>
                                            {
                                                { "translatedText", plainTr }, { "styledSpans", styledSpans }, { "baseStyle", baseStyle },
                                                { "placement", placement }, { "visualStyle", visStyle },
                                                { "translationColor", _translationHexColor }, { "highlightColor", hlColor }, { "stripNumbering", stripNum }
                                            }
                                        }
                                    }, ct, batch) as Dictionary<string, object>;
                                    if (result == null || !result.ContainsKey("ok") || !object.Equals(result["ok"], true))
                                        throw new InvalidOperationException("未写入译文，请检查原文并重新扫描 / Write failed. Rescan document.");
                                }, ct).ConfigureAwait(false);

                                cache.Commit(cacheKey, rawTr);
                                Interlocked.Increment(ref translated); Interlocked.Increment(ref done); refreshProg();
                            }
                            catch (OperationCanceledException) { }
                            catch (Exception writeEx)
                            {
                                DiagLog.Error("Translator", "COM applyTranslation failed for " + GetStr(u, "id"), writeEx);
                                RecordFailedUnit(u, writeEx.Message);
                                Interlocked.Increment(ref failed); Interlocked.Increment(ref done); refreshProg();
                            }
                        }));
                    }

                    try { await Task.WhenAll(tasks); } catch { }
                }

                runSw.Stop();
                bool wasCanceled = ct.IsCancellationRequested;
                if (!_shuttingDown && !IsDisposed && IsHandleCreated)
                {
                    _btnRetryFailed.Visible = _lastFailedUnits.Count > 0;
                    _lstFailed.Visible = _lstFailed.Items.Count > 0;
                    string summary = wasCanceled
                        ? string.Format(_isZh ? "已中止（已译 {0} 段，下次可断点续翻）" : "Aborted ({0} translated)", translated)
                        : string.Format(_isZh ? "完成：已译 {0} 段 · 跳过 {1} · 失败 {2} · 耗时 {3:0.1}s" : "Done: {0} translated · {1} skipped · {2} failed ({3:0.1}s)", translated, skipped, failed, runSw.Elapsed.TotalSeconds);
                    SetStatus(summary, wasCanceled || failed > 0);
                }
            }
            catch (OperationCanceledException)
            {
                if (!_shuttingDown && !IsDisposed) SetStatus(_isZh ? "已中止翻译" : "Translation stopped", true);
            }
            catch (Exception ex)
            {
                DiagLog.Error("Translator", "StartTranslationAsync failed", ex);
                if (!_shuttingDown && !IsDisposed) SetStatus(ex.Message, true);
            }
            finally
            {
                if (batch != null) adapter.EndUndoGroup(batch);
                var curCts = Interlocked.Exchange(ref _cts, null);
                if (curCts != null) { try { curCts.Dispose(); } catch { } }
                _running = false;
                if (!_shuttingDown && !IsDisposed && IsHandleCreated)
                {
                    _btnTransAll.Enabled = true;
                    _btnTransSel.Enabled = true;
                    // Respect a user who moved to another control or document while waiting.
                    if (_btnAbort.Focused) (trigger.Visible ? trigger : _btnTransAll).Focus();
                    _btnAbort.Visible = false;
                    if (!keepProgress) _pnlProgress.Visible = false;
                }
            }
        }

        private void RecordFailedUnit(Dictionary<string, object> u, string err)
        {
            string line = "[" + GetStr(u, "locationLabel") + "] " + err;
            string uid = GetStr(u, "id");
            lock (_lastFailedUnits) { _lastFailedUnits.Add(u); }
            if (_shuttingDown || IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (_shuttingDown || IsDisposed) return;
                    _failedUnitIds.Add(uid);
                    _lstFailed.Items.Add(line);
                    _lstFailed.Visible = true;
                }));
            }
            catch { }
        }

        private void GrabSelectionText()
        {
            if (_adapter == null) return;
            try
            {
                var r = _adapter.HandleSyncRpc("doc.getSelectionText", null) as Dictionary<string, object>;
                string txt = GetStr(r, "text");
                if (string.IsNullOrEmpty(txt)) { SetStatus(_isZh ? "当前文档未选中文本，请先划选文字" : "No text selected in document", true); return; }
                _txtHelperSrc.Text = txt;
                SetStatus(_isZh ? ("已读取 " + txt.Length + " 字") : ("Grabbed " + txt.Length + " chars"));
                if (_chkGrabAutoTr.Checked) QuickTranslateAsync();
            }
            catch (Exception ex) { SetStatus(ex.Message, true); }
        }

        private void CancelQuickTranslation()
        {
            var pending = Interlocked.Exchange(ref _quickCts, null);
            if (pending == null) return;
            try { pending.Cancel(); } catch (ObjectDisposedException) { }
            if (_shuttingDown || IsDisposed) return;
            if (_btnQuickTr != null) _btnQuickTr.Enabled = true;
            if (!_running && !_testBusy) SetStatus(_isZh ? "就绪" : "Ready");
        }

        private async void QuickTranslateAsync()
        {
            if (_quickCts != null || _shuttingDown) return;
            string src = _txtHelperSrc.Text.Trim();
            if (string.IsNullOrEmpty(src)) return;
            var profileRef = GetProfileById(_activeProfileId);
            if (profileRef == null) return;
            var profile = new Dictionary<string, object>(profileRef);
            var pending = new CancellationTokenSource();
            _quickCts = pending;
            if (_btnQuickTr != null) _btnQuickTr.Enabled = false;
            SetStatus(_isZh ? "划词翻译中..." : "Translating...");
            try
            {
                object glossaryEntries = RustCoreBridge.Invoke("parse_glossary", new Dictionary<string, object> { { "text", _glossaryText } });
                var matched = RustCoreBridge.Invoke("match_glossary", new Dictionary<string, object> { { "text", src }, { "entries", glossaryEntries } }) as IList;
                string dst = await TranslateParagraphPipelineAsync(profile, src, SelectedLangCode(_cboSrcLang, true), SelectedLangCode(_cboTgtLang, false), false, matched, null, false, 1, 30000, pending.Token);
                if (IsDisposed || _shuttingDown || _quickCts != pending) return;
                _txtHelperDst.Text = dst;
                if (_chkAutoCopy.Checked && !string.IsNullOrEmpty(dst)) { try { Clipboard.SetText(dst); } catch { } }
                SetStatus(_isZh ? "划词翻译完成" : "Done");
            }
            catch (Exception ex) { if (!IsDisposed && !_shuttingDown && _quickCts == pending) SetStatus(ex.Message, true); }
            finally
            {
                if (Interlocked.CompareExchange(ref _quickCts, null, pending) == pending &&
                    !IsDisposed && !_shuttingDown && _btnQuickTr != null) _btnQuickTr.Enabled = true;
                pending.Dispose();
            }
        }

        private async void TestConnectionAsync()
        {
            if (_testBusy) return;
            CaptureEditorToProfile();
            var profileRef = GetProfileById(_editingProfileId);
            if (profileRef == null) return;
            var profile = new Dictionary<string, object>(profileRef);
            _testBusy = true;
            if (_btnTestApi != null) _btnTestApi.Enabled = false;
            _lblTestRes.Text = _isZh ? "正在测试连接（超时 20 秒）..." : "Testing connection (20s timeout)...";
            _lblTestRes.ForeColor = ColMuted;
            try
            {
                string outTxt = await TranslateSingleChunkAsync(profile, "Hello, translation works!", "en", "zh-CN", false, false, null, null, false, 0, 20000, CancellationToken.None);
                if (IsDisposed) return;
                _lblTestRes.Text = (_isZh ? "✓ 连接成功: " : "✓ OK: ") + outTxt;
                _lblTestRes.ForeColor = ColTeal;
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                {
                    _lblTestRes.Text = (_isZh ? "✕ 连接失败: " : "✕ Failed: ") + ex.Message;
                    _lblTestRes.ForeColor = ColDanger;
                }
            }
            finally
            {
                _testBusy = false;
                if (!IsDisposed && _btnTestApi != null) _btnTestApi.Enabled = true;
            }
        }

        private void HighlightActiveViewButton(string mode)
        {
            _currentViewMode = mode ?? "bilingual";
            Button[] all = { _btnViewBi, _btnViewSrc, _btnViewTgt };
            string[] modes = { "bilingual", "source", "target" };
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] == null) continue;
                bool active = modes[i] == _currentViewMode;
                all[i].BackColor = active ? ColMtBg : ColCard;
                all[i].ForeColor = active ? ColBlue : ColText;
                all[i].Font = active ? _fontBold : _fontBase;
                all[i].FlatAppearance.BorderColor = active ? ColBlue : ColBorder;
            }
        }

        private void ExecViewMode(string mode)
        {
            if (_adapter == null) return;
            if (_running) { SetStatus(_isZh ? "翻译进行中，请先中止后再切换视图" : "Abort translation before switching view", true); return; }
            try
            {
                _adapter.HandleSyncRpc("doc.setViewMode", new Dictionary<string, object> { { "mode", mode } });
                HighlightActiveViewButton(mode);
                string label = mode == "source" ? (_isZh ? "仅看原文" : "Source Only")
                    : (mode == "target" ? (_isZh ? "仅看译文" : "Target Only") : (_isZh ? "双语对照" : "Bilingual"));
                SetStatus((_isZh ? "已切换视图：" : "View mode: ") + label);
            }
            catch (Exception ex) { SetStatus(ex.Message, true); }
        }

        private void ExecExport(string mode)
        {
            if (_adapter == null) return;
            if (_running) { SetStatus(_isZh ? "翻译进行中，请先完成后再导出" : "Wait for translation to finish before exporting", true); return; }
            try
            {
                var r = _adapter.HandleSyncRpc("doc.exportCopy", new Dictionary<string, object> { { "mode", mode } }) as Dictionary<string, object>;
                if (r != null && r.ContainsKey("ok") && Convert.ToBoolean(r["ok"]) && r.ContainsKey("path"))
                    SetStatus((_isZh ? "已导出副本: " : "Exported: ") + r["path"]);
                else
                    SetStatus(_isZh ? "已取消导出" : "Export cancelled");
            }
            catch (Exception ex) { SetStatus(ex.Message, true); }
        }

        private void ExecRestore()
        {
            if (_adapter == null) return;
            if (_running) { SetStatus(_isZh ? "翻译进行中，请先中止后再还原" : "Abort translation before restoring", true); return; }
            string prompt = _isZh ? "确认一键清除当前文档中的所有译文并恢复原文？\r\n（支持 Ctrl+Z 撤销）" : "Remove all translated paragraphs and restore original document?";
            try
            {
                var adapter = _adapter;
                var r = adapter.RestoreOriginal(() => MessageBox.Show(this, prompt, _isZh ? "确认文档还原" : "Confirm Restore",
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.OK,
                    () => _running || _shuttingDown || adapter != _adapter);
                if (r == null) return;
                HighlightActiveViewButton("bilingual");
                SetStatus(_isZh
                    ? ("文档已还原，清除 " + r["removed"] + " 段译文")
                    : ("Restored original (" + r["removed"] + " translations removed)"));
            }
            catch (Exception ex) { SetStatus(ex.Message, true); }
        }

        private static readonly Dictionary<string, string> DtZhToEn = new Dictionary<string, string>
        {
            { "引擎", "Engine" }, { "配置 ▸", "Configure ▸" },
            { " 开始全文翻译", " Translate All" }, { " 翻译选中区域", " Selection" },
            { "中止翻译 (Esc)", "Abort (Esc)" }, { "重试失败段", "Retry Failed" },
            { "文档视图", "Document view" }, { "原文语言", "From" }, { "译文语言", "To" },
            { "双语对照", "Bilingual" }, { "仅看原文", "Source" }, { "仅看译文", "Target" },
            { "导出副本", "Export a copy" }, { " 导出纯译文", " Target only" }, { " 导出双语", " Bilingual" }, { " 一键还原", " Restore" },
            { "插入位置", "Placement" }, { "译文视觉区分", "Visual Style" },
            { "自动去除译文编号与标题大纲层级", "Strip numbering & heading outline level" },
            { "保留段内加粗 / 斜体 / 颜色 / 高亮", "Preserve inline bold / italic / color / HL" },
            { "智能跳过空段 / 纯数字 / 已是目标语", "Smart-skip empty / numbers / target lang" },
            { "断点续翻（跳过已翻译段落）", "Resume (skip translated paragraphs)" },
            { "并发数", "Workers" }, { "文档扫描范围", "Document Scope" },
            { "正文", "Body" }, { "表格", "Tables" }, { "文本框", "TextBoxes" }, { "页眉", "Headers" }, { "页脚", "Footers" }, { "脚注/尾注", "Notes" },
            { "读取选中文本", "Grab Sel" }, { " 立即翻译", " Translate" }, { "清空", "Clear" },
            { "原文内容（Ctrl+Enter 翻译）", "Source Text (Ctrl+Enter)" }, { "翻译结果", "Translation" },
            { "抓取后自动翻译", "Auto-translate on grab" }, { "译完自动复制", "Auto-copy result" },
            { " 复制译文", " Copy" }, { "插入光标处", "Insert" }, { "替换选中文本", "Replace Sel" },
            { "快速选择 / 套用厂商模板（机翻与大模型）", "Vendor Templates (MT & LLM)" },
            { "编辑自定义引擎时，点下方模板可直接套用协议与地址（保留您的自定义名称）。", "When editing a custom engine, click a template to auto-fill protocol/URL (keeps your custom name)." },
            { "普通机器翻译 API（速度快 · 免 Key / 官方免费额度）", "Machine Translation APIs (Fast / Free Tier)" },
            { "大模型翻译 LLM（语境理解强 · 术语表与自定义风格）", "LLM Translators (Context & Glossary)" },
            { "我的引擎配置（支持多个自定义命名）", "My Engines (Multiple Custom Profiles)" },
            { "+ 新建自定义", "+ New Custom" }, { "另存为新引擎", "Save As New" }, { "删除", "Delete" },
            { "引擎名称（支持自由起名）", "Engine Name (Custom Name)" }, { "接口协议类型", "Protocol" },
            { "DeepL 套餐类型", "DeepL Tier" },
            { "模型名称 (Model)", "Model" },
            { "地域 / API 版本", "Region / API Version" },
            { "自定义 HTTP Body 模板 ({{text}} {{source}} {{target}})", "Custom HTTP Body Template ({{text}} {{source}} {{target}})" },
            { "响应 JSON 译文路径 (如 data.result.text)", "Response JSON Path (e.g. data.result.text)" },
            { "附加请求头 JSON (可选)", "Extra HTTP Headers JSON (optional)" },
            { " 测试连接", " Test API" }, { " 保存并设为当前引擎", " Save & Activate" },
            { "自定义系统提示词（仅大模型生效）", "Custom System Prompt (LLM only)" }, { "恢复默认", "Reset" },
            { "留空则使用内置专业文档翻译提示词（自动保持语气、不输出多余解释）。", "Leave blank to use built-in professional document translation prompt (preserves tone, no extra chatter)." },
            { "专业术语表（机翻 + 大模型全引擎生效）", "Glossary (Works on ALL MT & LLM Engines)" },
            { "每行一条「原文 => 译文」或 CSV 逗号分隔，如：Force Majeure => 不可抗力。自动防误命中子串（AI 不会误改 said）。", "One entry per line 'source => target' or CSV, e.g. Force Majeure => Act of God. Uses word-boundary matching." },
            { "导入 CSV / TXT", "Import CSV/TXT" }, { " 保存提示词与术语表", " Save Prompt & Glossary" },
            { "日志", "Logs" }
        };

        private static void TranslateControls(Control root, bool toZh)
        {
            foreach (Control c in root.Controls)
            {
                if (c is Label || c is Button || c is CheckBox)
                {
                    if (c.Tag == null && !string.IsNullOrEmpty(c.Text) && DtZhToEn.ContainsKey(c.Text))
                        c.Tag = c.Text;
                    string key = c.Tag as string;
                    if (!string.IsNullOrEmpty(key) && DtZhToEn.ContainsKey(key))
                    {
                        c.Text = toZh ? key : DtZhToEn[key];
                        if (c is Button || c is CheckBox) c.AccessibleName = c.Text.Trim();
                    }
                }
                if (c.HasChildren) TranslateControls(c, toZh);
            }
        }

        private void ApplyLanguage(bool persist)
        {
            _lblTitle.Text = _isZh ? "文档翻译" : "Doc Translator";
            _btnLang.Text = _isZh ? "EN" : "中文";
            string[] labels = _isZh
                ? new[] { "文档翻译", "划词助手", "引擎配置", "术语提示" }
                : new[] { "Translate", "Helper", "Engines", "Glossary" };
            for (int i = 0; i < _navBtns.Length; i++) _navBtns[i].AccessibleName = _navBtns[i].Text = labels[i];
            TranslateControls(this, _isZh);

            // Localize ALL 9 MT + 12 LLM preset buttons!
            for (int i = 0; i < _mtPresetBtns.Count && i < MtPresets.GetLength(0); i++)
                _mtPresetBtns[i].Text = _isZh ? MtPresets[i, 0] : MtPresets[i, 1];
            for (int i = 0; i < _llmPresetBtns.Count && i < LlmPresets.GetLength(0); i++)
                _llmPresetBtns[i].Text = _isZh ? LlmPresets[i, 0] : LlmPresets[i, 1];

            // Rebuild ALL ComboBoxes & localized built-in profile names preserving SelectedIndex!
            PopulateLangCombos(_cboSrcLang.SelectedIndex, _cboTgtLang.SelectedIndex);
            PopulatePlacementAndVisualCombos(_cboPlacement.SelectedIndex, _cboVisual.SelectedIndex, _cboHlColor.SelectedIndex);
            PopulateProviderTypeCombo(_cboProviderType.SelectedIndex);
            PopulateDeeplTierCombo(_cboDeeplTier.SelectedIndex);
            BindProfileCombos();
            UiDpi.SetCueBanner(_txtCfgName, _isZh ? "如：公司内网大模型 / 论文专用 Claude / 备用 DeepSeek" : "e.g. Work DeepSeek / Backup OpenAI / Paper Claude");

            _btnToggleKeyVis.Text = _txtCfgApiKey.UseSystemPasswordChar ? (_isZh ? "显示" : "Show") : (_isZh ? "隐藏" : "Hide");
            _btnPickColor.Text = (_isZh ? "译文颜色 (" : "Color (") + _translationHexColor + ")";
            _lblHelperCharCount.Text = _isZh ? (_txtHelperSrc.Text.Length + " 字") : (_txtHelperSrc.Text.Length + " chars");

            UpdateAdvToggleText();
            UpdateAdvSummary();
            UpdateProviderFieldVisibility();
            RefreshActiveEngineIndicators();
            UpdateToolTips();
            HighlightActiveViewButton(_currentViewMode);
            if (_lblStatus.Text.StartsWith("就绪") || _lblStatus.Text.StartsWith("Ready"))
                _lblStatus.Text = _isZh ? "就绪" : "Ready";
            if (persist) SavePrefsSilently();
        }

        private void SetStatus(string msg, bool isErr = false)
        {
            _lblStatus.Text = msg;
            _lblStatus.ForeColor = isErr ? ColDanger : ColTeal;
        }
    }
}
