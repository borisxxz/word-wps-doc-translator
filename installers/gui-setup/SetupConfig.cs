using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace PluginSetup
{
    // build-installer.ps1 supplies Version along with the executable metadata.
    internal static partial class SetupConfig
    {
        public const string AppId = "WordDocTranslator";
        public const string Publisher = "Word/WPS Open Plugins";
        public const string RepoUrl = "https://github.com/borisxxz/word-wps-doc-translator";

        public const string NameZh = "文档翻译 (Word / WPS)";
        public const string NameEn = "Doc Translator (Word / WPS)";
        public const string ShortTitleZh = "文档翻译";
        public const string ShortTitleEn = "Doc Translator";
        public const string RequirementsZh = "仅支持 64 位 Windows 和 64 位 Word 或 WPS，不支持 32 位。";
        public const string RequirementsEn = "64-bit Windows and 64-bit Word or WPS only. No 32-bit support.";
        public const string RibbonTabZh = "文档翻译";
        public const string RibbonTabEn = "Doc Translator";

        public const string FriendlyName = "文档翻译 (Doc Translator)";
        public const string Description = "Word/WPS 内部逐段双语翻译插件：支持免 Key 微软翻译、各大机器翻译与大模型 API，保格式、视图切换与一键还原";

        public const string DefaultDirName = "WordDocTranslator";
        public const string DataDirName = "WordDocTranslator";

        public const string ManagedDllName = "DocTranslatorAddIn.dll";
        public const string NativeDllName = "doc_translator_core.dll";

        public const string ConnectGuid = "{B2F56E20-7D3C-4C0F-8B22-6F91E3020001}";
        public const string ConnectProgId = "DocTranslatorAddIn.Connect";
        public const string ConnectClass = "DocTranslatorAddIn.Connect";

        public const string PaneGuid = "{B2F56E20-7D3C-4C0F-8B22-6F91E3020002}";
        public const string PaneProgId = "DocTranslatorAddIn.TaskPaneControl";
        public const string PaneClass = "DocTranslatorAddIn.TranslatorPaneControl";

        public static readonly Color BrandTop = Color.FromArgb(15, 118, 110);
        public static readonly Color BrandBottom = Color.FromArgb(17, 94, 89);
        public static readonly Color BrandAccent = Color.FromArgb(15, 118, 110);
        public static readonly Color BrandSoftBg = Color.FromArgb(236, 253, 245);
        public static readonly Color BrandSoftBorder = Color.FromArgb(167, 243, 208);

        public static readonly string[] HighlightsZh = {
            "• 内置免密钥微软翻译，支持 13 种机器翻译与大模型 API",
            "• 支持保存多个自定义命名引擎，API 密钥经 Windows DPAPI 本机加密存储",
            "• 在原文下方逐段插入译文，保留加粗、颜色和字号，支持全引擎术语表",
            "• 切换双语、仅原文或仅译文视图，导出副本或一键还原，支持 Ctrl+Z 撤销"
        };

        public static readonly string[] HighlightsEn = {
            "• Free Microsoft translation with no key, plus 12 translation and AI APIs",
            "• Save named profiles. Windows DPAPI protects API keys locally.",
            "• Add translations below the original with inline styles and a glossary",
            "• Switch views, export a copy or restore the original with one click"
        };

        public static void DrawBrandEmblem(Graphics g, float x, float y, float size)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            float s = size / 64f;
            var rect = new RectangleF(x + 2 * s, y + 2 * s, 60 * s, 60 * s);
            using (var path = RoundedRect(rect, 14 * s))
            using (var br = new SolidBrush(Color.FromArgb(46, 255, 255, 255)))
            using (var border = new Pen(Color.FromArgb(120, 255, 255, 255), 1.6f * s))
            {
                g.FillPath(br, path);
                g.DrawPath(border, path);
            }
            using (var fCn = new Font("Microsoft YaHei UI", 24f * s, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fEn = new Font("Segoe UI", 22f * s, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                g.DrawString("文", fCn, Brushes.White, x + 9f * s, y + 9f * s);
                using (var brAcc = new SolidBrush(Color.FromArgb(204, 251, 241)))
                    g.DrawString("A", fEn, brAcc, x + 34f * s, y + 28f * s);
            }
            using (var pen = new Pen(Color.FromArgb(204, 251, 241), 3f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(pen, x + 15 * s, y + 44f * s, x + 28f * s, y + 44f * s);
                g.DrawLine(pen, x + 24f * s, y + 40f * s, x + 28.5f * s, y + 44f * s);
                g.DrawLine(pen, x + 24f * s, y + 48f * s, x + 28.5f * s, y + 44f * s);
            }
        }

        private static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            float d = radius * 2f;
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}
