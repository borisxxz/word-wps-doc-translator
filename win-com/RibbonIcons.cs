using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DocTranslatorAddIn
{
    /// Generates crisp 32-bit alpha vector icons for both Office/WPS Ribbon (PICTYPE_ICON IPictureDisp —
    /// works natively in BOTH Microsoft Word AND WPS Office where imageMso names are blank!) and WinForms buttons.
    internal static class RibbonIcons
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct PICTDESC_ICON
        {
            public int cbSizeofstruct;
            public int picType;
            public IntPtr hicon;
            public int unused1;
            public int unused2;
        }

        [DllImport("oleaut32.dll", PreserveSig = false)]
        private static extern void OleCreatePictureIndirect(
            ref PICTDESC_ICON pictDesc,
            ref Guid iid,
            [MarshalAs(UnmanagedType.Bool)] bool fOwn,
            [MarshalAs(UnmanagedType.IDispatch)] out object ppvObj);

        private static Guid IID_IPictureDisp = new Guid("7BF80981-BF32-101A-8BBB-00AA00300CAB");

        private static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            float d = radius * 2f;
            var path = new GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static object BitmapToPictureDisp(Bitmap bmp)
        {
            var desc = new PICTDESC_ICON
            {
                cbSizeofstruct = Marshal.SizeOf(typeof(PICTDESC_ICON)),
                picType = 3, // PICTYPE_ICON preserves true 32-bit alpha transparency on Word & WPS!
                hicon = bmp.GetHicon()
            };
            object pic;
            OleCreatePictureIndirect(ref desc, ref IID_IPictureDisp, true, out pic);
            return pic;
        }

        public static object GetRibbonPicture(string controlId)
        {
            string kind = "pane";
            if (controlId == "BtnDtAll") kind = "doc";
            else if (controlId == "BtnDtSel") kind = "sel";
            else if (controlId == "BtnDtAbort") kind = "abort";
            else if (controlId == "MenuDtView" || controlId == "BtnDtViewBi") kind = "view_bi";
            else if (controlId == "BtnDtViewSrc") kind = "view_src";
            else if (controlId == "BtnDtViewTgt") kind = "view_tgt";
            else if (controlId == "MenuDtExport" || controlId == "BtnDtExpTgt" || controlId == "BtnDtExpBi") kind = "export";
            else if (controlId == "BtnDtRestore") kind = "restore";
            else if (controlId == "BtnDtHelper") kind = "helper";
            else if (controlId == "BtnDtSettings") kind = "settings";

            using (var bmp = RenderRibbonBitmap(kind, 32))
            {
                return BitmapToPictureDisp(bmp);
            }
        }

        private static Bitmap RenderRibbonBitmap(string kind, int size)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);
                float s = size / 32f;

                if (kind == "pane" || kind == "doc")
                {
                    Color c1 = kind == "pane" ? Color.FromArgb(15, 118, 110) : Color.FromArgb(13, 148, 136);
                    Color c2 = kind == "pane" ? Color.FromArgb(17, 94, 89) : Color.FromArgb(15, 118, 110);
                    using (var path = RoundedRect(new RectangleF(2 * s, 2 * s, 28 * s, 28 * s), 7 * s))
                    using (var br = new LinearGradientBrush(new PointF(0, 0), new PointF(size, size), c1, c2))
                        g.FillPath(br, path);

                    using (var fCn = new Font("Microsoft YaHei UI", 12.5f * s, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var fEn = new Font("Segoe UI", 11.5f * s, FontStyle.Bold, GraphicsUnit.Pixel))
                    {
                        g.DrawString("文", fCn, Brushes.White, 4.5f * s, 4.5f * s);
                        using (var brAcc = new SolidBrush(Color.FromArgb(204, 251, 241)))
                            g.DrawString("A", fEn, brAcc, 17.5f * s, 14.5f * s);
                    }
                    using (var pen = new Pen(Color.FromArgb(204, 251, 241), 1.6f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawLine(pen, 8 * s, 22.5f * s, 14.5f * s, 22.5f * s);
                        g.DrawLine(pen, 12.5f * s, 20.5f * s, 14.8f * s, 22.5f * s);
                        g.DrawLine(pen, 12.5f * s, 24.5f * s, 14.8f * s, 22.5f * s);
                    }
                }
                else if (kind == "sel")
                {
                    using (var path = RoundedRect(new RectangleF(2 * s, 2 * s, 28 * s, 28 * s), 7 * s))
                    using (var br = new SolidBrush(Color.FromArgb(37, 99, 235)))
                        g.FillPath(br, path);
                    using (var pen = new Pen(Color.White, 2f * s) { StartCap = LineCap.Round })
                    {
                        g.DrawLine(pen, 8 * s, 10 * s, 24 * s, 10 * s);
                        g.DrawLine(pen, 8 * s, 16 * s, 20 * s, 16 * s);
                        g.DrawLine(pen, 8 * s, 22 * s, 24 * s, 22 * s);
                    }
                    using (var hl = new SolidBrush(Color.FromArgb(140, 254, 240, 138)))
                        g.FillRectangle(hl, 7 * s, 13 * s, 15 * s, 6 * s);
                }
                else if (kind == "abort")
                {
                    using (var path = RoundedRect(new RectangleF(2 * s, 2 * s, 28 * s, 28 * s), 7 * s))
                    using (var br = new SolidBrush(Color.FromArgb(220, 38, 38)))
                        g.FillPath(br, path);
                    using (var sq = RoundedRect(new RectangleF(10.5f * s, 10.5f * s, 11 * s, 11 * s), 2 * s))
                        g.FillPath(Brushes.White, sq);
                }
                else if (kind == "view_bi" || kind == "view_src" || kind == "view_tgt")
                {
                    using (var path = RoundedRect(new RectangleF(2 * s, 2 * s, 28 * s, 28 * s), 7 * s))
                    using (var br = new SolidBrush(Color.FromArgb(37, 99, 235)))
                        g.FillPath(br, path);
                    Color topCol = kind == "view_tgt" ? Color.FromArgb(120, 255, 255, 255) : Color.White;
                    Color botCol = kind == "view_src" ? Color.FromArgb(120, 255, 255, 255) : Color.FromArgb(191, 219, 254);
                    using (var bTop = new SolidBrush(topCol))
                    using (var bBot = new SolidBrush(botCol))
                    {
                        g.FillRectangle(bTop, 7.5f * s, 8.5f * s, 17 * s, 5.5f * s);
                        g.FillRectangle(bBot, 7.5f * s, 18f * s, 17 * s, 5.5f * s);
                    }
                }
                else if (kind == "export")
                {
                    using (var path = RoundedRect(new RectangleF(2 * s, 2 * s, 28 * s, 28 * s), 7 * s))
                    using (var br = new SolidBrush(Color.FromArgb(22, 163, 74)))
                        g.FillPath(br, path);
                    using (var pen = new Pen(Color.White, 2.3f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawLine(pen, 16 * s, 8 * s, 16 * s, 19.5f * s);
                        g.DrawLine(pen, 11.5f * s, 15 * s, 16 * s, 19.8f * s);
                        g.DrawLine(pen, 20.5f * s, 15 * s, 16 * s, 19.8f * s);
                        g.DrawLine(pen, 8.5f * s, 23.5f * s, 23.5f * s, 23.5f * s);
                    }
                }
                else if (kind == "restore")
                {
                    using (var path = RoundedRect(new RectangleF(2 * s, 2 * s, 28 * s, 28 * s), 7 * s))
                    using (var br = new SolidBrush(Color.FromArgb(234, 88, 12)))
                        g.FillPath(br, path);
                    using (var pen = new Pen(Color.White, 2.4f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawArc(pen, 9 * s, 10 * s, 14 * s, 13 * s, 200, 235);
                        g.DrawLine(pen, 9 * s, 9 * s, 9 * s, 14.5f * s);
                        g.DrawLine(pen, 9 * s, 14.5f * s, 14.5f * s, 14.5f * s);
                    }
                }
                else if (kind == "helper")
                {
                    using (var path = RoundedRect(new RectangleF(2 * s, 2 * s, 28 * s, 28 * s), 7 * s))
                    using (var br = new SolidBrush(Color.FromArgb(109, 40, 217)))
                        g.FillPath(br, path);
                    using (var pen = new Pen(Color.White, 2.2f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawLine(pen, 9 * s, 23 * s, 22 * s, 10 * s);
                    }
                    using (var brStar = new SolidBrush(Color.FromArgb(254, 240, 138)))
                    {
                        g.FillEllipse(brStar, 19.5f * s, 7.5f * s, 5 * s, 5 * s);
                        g.FillEllipse(brStar, 9 * s, 9 * s, 3.2f * s, 3.2f * s);
                    }
                }
                else // settings
                {
                    using (var path = RoundedRect(new RectangleF(2 * s, 2 * s, 28 * s, 28 * s), 7 * s))
                    using (var br = new SolidBrush(Color.FromArgb(71, 85, 105)))
                        g.FillPath(br, path);
                    using (var pen = new Pen(Color.White, 2.2f * s) { StartCap = LineCap.Round })
                    {
                        g.DrawLine(pen, 8 * s, 11 * s, 24 * s, 11 * s);
                        g.DrawLine(pen, 8 * s, 16 * s, 24 * s, 16 * s);
                        g.DrawLine(pen, 8 * s, 21 * s, 24 * s, 21 * s);
                    }
                    g.FillEllipse(Brushes.White, 11 * s, 8.8f * s, 4.4f * s, 4.4f * s);
                    g.FillEllipse(Brushes.White, 17.5f * s, 13.8f * s, 4.4f * s, 4.4f * s);
                    g.FillEllipse(Brushes.White, 12.5f * s, 18.8f * s, 4.4f * s, 4.4f * s);
                }
            }
            return bmp;
        }

        public static Bitmap CreateButtonIcon(string kind, int size, Color color)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);
                float s = size / 16f;
                using (var pen = new Pen(color, Math.Max(1.4f, 1.5f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                using (var br = new SolidBrush(color))
                {
                    if (kind == "translate")
                    {
                        // Language-neutral globe + translate arrow vector glyph (clean in both ZH and EN)
                        g.DrawEllipse(pen, 2.2f * s, 2.2f * s, 11.6f * s, 11.6f * s);
                        g.DrawEllipse(pen, 5.2f * s, 2.2f * s, 5.6f * s, 11.6f * s);
                        g.DrawLine(pen, 2.4f * s, 8f * s, 13.6f * s, 8f * s);
                    }
                    else if (kind == "selection")
                    {
                        g.DrawLine(pen, 2.5f * s, 4.5f * s, 13.5f * s, 4.5f * s);
                        g.DrawLine(pen, 2.5f * s, 8f * s, 10.5f * s, 8f * s);
                        g.DrawLine(pen, 2.5f * s, 11.5f * s, 13.5f * s, 11.5f * s);
                    }
                    else if (kind == "export")
                    {
                        g.DrawLine(pen, 8 * s, 2.5f * s, 8 * s, 10.5f * s);
                        g.DrawLine(pen, 5 * s, 7.8f * s, 8 * s, 10.8f * s);
                        g.DrawLine(pen, 11 * s, 7.8f * s, 8 * s, 10.8f * s);
                        g.DrawLine(pen, 3 * s, 13.5f * s, 13 * s, 13.5f * s);
                    }
                    else if (kind == "restore")
                    {
                        g.DrawArc(pen, 3.5f * s, 4 * s, 9 * s, 8.5f * s, 200, 235);
                        g.DrawLine(pen, 3.5f * s, 3.2f * s, 3.5f * s, 7.2f * s);
                        g.DrawLine(pen, 3.5f * s, 7.2f * s, 7.2f * s, 7.2f * s);
                    }
                    else if (kind == "copy")
                    {
                        g.DrawRectangle(pen, 5 * s, 2.5f * s, 8 * s, 9 * s);
                        g.DrawLine(pen, 3 * s, 5.5f * s, 3 * s, 13.5f * s);
                        g.DrawLine(pen, 3 * s, 13.5f * s, 10 * s, 13.5f * s);
                    }
                    else if (kind == "save")
                    {
                        g.DrawRectangle(pen, 2.5f * s, 2.5f * s, 11 * s, 11 * s);
                        g.DrawRectangle(pen, 5 * s, 2.5f * s, 6 * s, 4 * s);
                    }
                    else if (kind == "test")
                    {
                        g.DrawLine(pen, 3 * s, 8.5f * s, 6.5f * s, 12 * s);
                        g.DrawLine(pen, 6.5f * s, 12 * s, 13 * s, 4.5f * s);
                    }
                }
            }
            return bmp;
        }
    }
}
