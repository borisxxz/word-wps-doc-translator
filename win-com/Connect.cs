using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DocTranslatorAddIn
{
    [ComVisible(true)]
    [Guid("B2F56E20-7D3C-4C0F-8B22-6F91E3020001")]
    [ProgId("DocTranslatorAddIn.Connect")]
    [ClassInterface(ClassInterfaceType.AutoDual)]
    public class Connect : IDTExtensibility2, IRibbonExtensibility, ICustomTaskPaneConsumer
    {
        private class PaneEntry
        {
            public dynamic TaskPane;
            public TranslatorPaneControl Control;
            public IntPtr DocumentFocus;
        }

        private object _application;
        private ICTPFactory _ctpFactory;
        private readonly Dictionary<string, PaneEntry> _panesByWin = new Dictionary<string, PaneEntry>();
        private WordTranslateAdapter _adapter;
        private Form _fallbackWindow;
        private TranslatorPaneControl _fallbackControl;
        private string _initError;

        public void OnConnection(object Application, ext_ConnectMode ConnectMode, object AddInInst, ref Array custom)
        {
            _application = Application;
            try
            {
                NativeBootstrap.EnsureInitialized();
                _initError = null;
            }
            catch (Exception ex)
            {
                _initError = ex.Message;
                DiagLog.Error("Connect", "NativeBootstrap failed during OnConnection", ex);
            }
            _adapter = new WordTranslateAdapter(Application);
            DiagLog.Info("Connect", "DocTranslatorAddIn connected (arch=" + (IntPtr.Size == 8 ? "x64" : "x86") + ")");
        }

        public void OnDisconnection(ext_DisconnectMode RemoveMode, ref Array custom)
        {
            DiagLog.Info("Connect", "DocTranslatorAddIn disconnecting");
            foreach (var kv in _panesByWin)
            {
                try { if (kv.Value.Control != null) kv.Value.Control.BeginShutdown(); } catch { }
                try { if (kv.Value.TaskPane != null) kv.Value.TaskPane.Visible = false; } catch { }
                try { if (kv.Value.Control != null && !kv.Value.Control.IsDisposed) kv.Value.Control.Dispose(); } catch { }
                try { object tp = kv.Value.TaskPane; if (tp != null && Marshal.IsComObject(tp)) Marshal.ReleaseComObject(tp); } catch { }
            }
            _panesByWin.Clear();

            try
            {
                if (_fallbackControl != null) _fallbackControl.BeginShutdown();
                if (_fallbackWindow != null && !_fallbackWindow.IsDisposed)
                {
                    _fallbackWindow.Close();
                    _fallbackWindow.Dispose();
                    _fallbackWindow = null;
                }
                _fallbackControl = null;
            }
            catch { }

            try { if (_adapter != null) { _adapter.Dispose(); _adapter = null; } } catch { }
            try { if (_ctpFactory != null && Marshal.IsComObject(_ctpFactory)) Marshal.ReleaseComObject(_ctpFactory); _ctpFactory = null; } catch { }
            try { if (_application != null && Marshal.IsComObject(_application)) Marshal.ReleaseComObject(_application); _application = null; } catch { }
        }

        public void OnAddInsUpdate(ref Array custom) { }
        public void OnStartupComplete(ref Array custom) { }
        public void OnBeginShutdown(ref Array custom)
        {
            foreach (var kv in _panesByWin)
            {
                try { if (kv.Value.Control != null) kv.Value.Control.BeginShutdown(); } catch { }
            }
            try { if (_fallbackControl != null) _fallbackControl.BeginShutdown(); } catch { }
        }

        public string GetCustomUI(string RibbonID)
        {
            return @"<customUI xmlns='http://schemas.microsoft.com/office/2006/01/customui'>
  <ribbon>
    <tabs>
      <tab id='TabDocTranslator' label='文档翻译'>
        <group id='GrpDtMain' label='翻译'>
          <button id='BtnDtToggle' label='翻译面板' size='large' getImage='GetRibbonImage' onAction='OnTogglePane' screentip='打开或关闭零浏览器文档翻译侧边栏（默认微软免Key开箱即用）' />
          <button id='BtnDtAll' label='开始全文翻译' size='large' getImage='GetRibbonImage' onAction='OnTranslateAll' screentip='逐段翻译当前文档并将译文保格式插入原段落下方' />
          <button id='BtnDtSel' label='翻译选中区域' size='normal' getImage='GetRibbonImage' onAction='OnTranslateSelection' screentip='仅翻译当前选中的段落' />
          <button id='BtnDtAbort' label='中止全部翻译' size='normal' getImage='GetRibbonImage' onAction='OnAbortTranslate' screentip='中止当前应用所有文档窗格中的批量翻译任务' />
        </group>
        <group id='GrpDtView' label='视图与还原'>
          <menu id='MenuDtView' label='显示内容' size='large' getImage='GetRibbonImage' screentip='在双语对照、仅原文、仅译文三种阅读视图间无损切换'>
            <button id='BtnDtViewBi' label='显示双语-上下对照' getImage='GetRibbonImage' onAction='OnViewBilingual' />
            <button id='BtnDtViewSrc' label='仅显示原文' getImage='GetRibbonImage' onAction='OnViewSource' />
            <button id='BtnDtViewTgt' label='仅显示译文' getImage='GetRibbonImage' onAction='OnViewTarget' />
          </menu>
          <menu id='MenuDtExport' label='导出译文' size='large' getImage='GetRibbonImage' screentip='非破坏性另存为干净的纯译文或双语副本（不影响当前打开文档）'>
            <button id='BtnDtExpTgt' label='导出纯译文副本' getImage='GetRibbonImage' onAction='OnExportTarget' />
            <button id='BtnDtExpBi' label='导出双语对照副本' getImage='GetRibbonImage' onAction='OnExportBilingual' />
          </menu>
          <button id='BtnDtRestore' label='文档还原' size='large' getImage='GetRibbonImage' onAction='OnRestoreOriginal' screentip='一键清除文档内所有译文与追踪书签，完整保留原文编号与格式' />
        </group>
        <group id='GrpDtTools' label='工具与引擎'>
          <button id='BtnDtHelper' label='划词助手' size='large' getImage='GetRibbonImage' onAction='OnOpenHelper' screentip='抓取当前选中文本并在侧边栏即席翻译' />
          <button id='BtnDtSettings' label='API 引擎设置' size='large' getImage='GetRibbonImage' onAction='OnOpenSettings' screentip='配置 13 种普通机翻与大模型 API（DPAPI 本地加密存储）' />
        </group>
      </tab>
    </tabs>
  </ribbon>
</customUI>";
        }

        public object GetRibbonImage(IRibbonControl control)
        {
            try { return RibbonIcons.GetRibbonPicture(control != null ? control.Id : ""); }
            catch (Exception ex) { DiagLog.Warn("Ribbon", "GetRibbonImage failed: " + ex.Message); return null; }
        }

        public void CTPFactoryAvailable(ICTPFactory CTPFactoryInst)
        {
            _ctpFactory = CTPFactoryInst;
        }

        private bool CheckInitReady()
        {
            if (string.IsNullOrEmpty(_initError)) return true;
            try
            {
                NativeBootstrap.EnsureInitialized();
                _initError = null;
                return true;
            }
            catch (Exception ex)
            {
                _initError = ex.Message;
                MessageBox.Show(
                    "文档翻译 Rust 核心加载失败：\r\n" + _initError + "\r\n\r\n诊断日志目录：" + DiagLog.LogDir,
                    "文档翻译初始化异常",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return false;
            }
        }

        private string GetActiveWindowKey(out object activeWinObj, out IntPtr documentWindow)
        {
            activeWinObj = Type.Missing;
            documentWindow = IntPtr.Zero;
            try
            {
                dynamic app = _application;
                if (app != null && Convert.ToInt32(app.Windows.Count) > 0)
                {
                    dynamic win = app.ActiveWindow;
                    activeWinObj = win;
                    try
                    {
                        documentWindow = new IntPtr(Convert.ToInt32(win.Hwnd));
                        return "hwnd:" + documentWindow;
                    }
                    catch { }
                    try { return "cap:" + Convert.ToString(win.Caption); } catch { }
                }
            }
            catch { }
            return "default";
        }

        private void PruneDeadPanes()
        {
            var dead = new List<string>();
            foreach (var kv in _panesByWin)
            {
                try { var _ = kv.Value.TaskPane.Visible; }
                catch { dead.Add(kv.Key); }
            }
            foreach (string k in dead)
            {
                var e = _panesByWin[k];
                try { if (e.Control != null) e.Control.BeginShutdown(); } catch { }
                try { if (e.Control != null && !e.Control.IsDisposed) e.Control.Dispose(); } catch { }
                try { object tp = e.TaskPane; if (tp != null && Marshal.IsComObject(tp)) Marshal.ReleaseComObject(tp); } catch { }
                _panesByWin.Remove(k);
            }
        }

        private TranslatorPaneControl ShowPane(bool toggle)
        {
            if (!CheckInitReady()) return null;
            PruneDeadPanes();
            object activeWin;
            IntPtr documentWindow;
            string winKey = GetActiveWindowKey(out activeWin, out documentWindow);

            if (_ctpFactory != null)
            {
                var documentFocus = TranslatorPaneControl.FocusedDocumentChild(documentWindow);
                PaneEntry entry;
                if (_panesByWin.TryGetValue(winKey, out entry))
                {
                    try
                    {
                        bool cur = Convert.ToBoolean(entry.TaskPane.Visible);
                        if (toggle && cur)
                        {
                            entry.TaskPane.Visible = false;
                            if (entry.Control != null)
                                entry.Control.ReturnDocumentFocus(documentWindow, entry.DocumentFocus);
                            return null;
                        }
                        if (!cur) entry.DocumentFocus = documentFocus;
                        entry.TaskPane.Visible = true;
                        return entry.Control;
                    }
                    catch
                    {
                        try { if (entry.Control != null && !entry.Control.IsDisposed) entry.Control.Dispose(); } catch { }
                        try { object tp = entry.TaskPane; if (tp != null && Marshal.IsComObject(tp)) Marshal.ReleaseComObject(tp); } catch { }
                        _panesByWin.Remove(winKey);
                    }
                }

                try
                {
                    dynamic ctp;
                    try { ctp = _ctpFactory.CreateCTP("DocTranslatorAddIn.TaskPaneControl", "文档翻译", activeWin); }
                    catch { ctp = _ctpFactory.CreateCTP("DocTranslatorAddIn.TaskPaneControl", "文档翻译", Type.Missing); }
                    var ctrl = ctp.ContentControl as TranslatorPaneControl;
                    if (ctrl != null && _adapter != null) ctrl.AttachAdapter(_adapter);
                    ApplyComfortablePaneWidth(ctp, ctrl, 490);
                    _panesByWin[winKey] = new PaneEntry { TaskPane = ctp, Control = ctrl, DocumentFocus = documentFocus };
                    return ctrl;
                }
                catch (Exception ex)
                {
                    DiagLog.Warn("Connect", "CreateCTP failed, using floating tool window: " + ex.Message);
                }
            }

            if (_fallbackWindow == null || _fallbackWindow.IsDisposed)
            {
                _fallbackControl = new TranslatorPaneControl();
                if (_adapter != null) _fallbackControl.AttachAdapter(_adapter);
                int fw = UiDpi.RecommendedPaneWidthPx(450);
                int fh = Math.Min((int)(Screen.PrimaryScreen.WorkingArea.Height * 0.88), (int)Math.Round(780 * UiDpi.GetSystemScale()));
                _fallbackWindow = new Form
                {
                    Text = "文档翻译 [Rust Core]",
                    Width = fw,
                    Height = fh,
                    TopMost = true,
                    FormBorderStyle = FormBorderStyle.SizableToolWindow,
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(Math.Max(20, Screen.PrimaryScreen.WorkingArea.Right - fw - 20), 60)
                };
                _fallbackWindow.Controls.Add(_fallbackControl);
                _fallbackWindow.FormClosing += (s, e) =>
                {
                    if (e.CloseReason == CloseReason.UserClosing)
                    {
                        e.Cancel = true;
                        _fallbackWindow.Hide();
                    }
                };
            }
            if (toggle && _fallbackWindow.Visible) { _fallbackWindow.Hide(); return null; }
            _fallbackWindow.Show();
            _fallbackWindow.BringToFront();
            return _fallbackControl;
        }

        private static void ApplyComfortablePaneWidth(dynamic ctp, UserControl ctrl, int targetDip96)
        {
            int targetPx = UiDpi.RecommendedPaneWidthPx(targetDip96);
            try { ctp.Width = targetPx; } catch { }
            try { ctp.Visible = true; } catch { }
            // Set Width AGAIN after Visible=true because Word & WPS ignore Width set prior to first show!
            try { ctp.Width = targetPx; } catch { }

            if (ctrl != null && !ctrl.IsDisposed)
            {
                var timer = new System.Windows.Forms.Timer { Interval = 130 };
                timer.Tick += (s, e) =>
                {
                    timer.Stop();
                    timer.Dispose();
                    try
                    {
                        if (ctrl.IsDisposed) return;
                        int actualPx = ctrl.ClientSize.Width;
                        int desiredPx = UiDpi.RecommendedPaneWidthPx(targetDip96);
                        if (actualPx > 40 && actualPx < (int)(desiredPx * 0.84))
                        {
                            int curCtpW = 0;
                            try { curCtpW = Convert.ToInt32(ctp.Width); } catch { }
                            if (curCtpW < desiredPx - 20)
                            {
                                ctp.Width = desiredPx;
                            }
                            else
                            {
                                int maxCap = Math.Max(desiredPx, (int)(UiDpi.GetPhysicalScreenWidth() * 0.42));
                                int boosted = Math.Min(maxCap, (int)Math.Round(curCtpW * ((double)desiredPx / actualPx)));
                                if (boosted > curCtpW) ctp.Width = boosted;
                            }
                        }
                        else if (actualPx > (int)(desiredPx * 1.45))
                        {
                            ctp.Width = targetDip96;
                        }
                    }
                    catch { }
                };
                timer.Start();
            }
        }

        private TranslatorPaneControl GetActiveControlOrNull()
        {
            object activeWin;
            IntPtr documentWindow;
            string winKey = GetActiveWindowKey(out activeWin, out documentWindow);
            PaneEntry entry;
            if (_panesByWin.TryGetValue(winKey, out entry)) return entry.Control;
            return _fallbackControl;
        }

        private bool IsAnyPaneTranslating()
        {
            foreach (var kv in _panesByWin)
            {
                if (kv.Value.Control != null && kv.Value.Control.IsTranslating) return true;
            }
            return _fallbackControl != null && _fallbackControl.IsTranslating;
        }

        private void RunRibbonAction(string label, Action act)
        {
            if (_adapter == null)
            {
                MessageBox.Show("插件尚未连接到 Word/WPS 文档宿主。", "文档翻译", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (IsAnyPaneTranslating())
            {
                MessageBox.Show("当前正在执行翻译任务，请先点击「中止翻译」后再执行 " + label + "。", "文档翻译", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try { act(); }
            catch (Exception ex)
            {
                DiagLog.Error("Ribbon", label + " failed", ex);
                MessageBox.Show(label + " 失败：\r\n" + ex.Message, "文档翻译", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        public void OnTogglePane(IRibbonControl c)
        {
            var pane = ShowPane(true);
            if (pane == null || pane.IsDisposed || !pane.IsHandleCreated) return;
            // Word restores focus to the document after processing the ribbon
            // callback, even after a queued BeginInvoke. Wait for that handoff.
            var timer = new System.Windows.Forms.Timer { Interval = 160 };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                timer.Dispose();
                if (pane.IsDisposed || !pane.CanFocusInHost || pane.ContainsFocus || GetActiveControlOrNull() != pane) return;
                if (pane.SelectNextControl(null, true, true, true, false) && pane.ActiveControl != null)
                    pane.ActiveControl.Focus();
            };
            try
            {
                if (pane.InvokeRequired) pane.BeginInvoke(new Action(timer.Start));
                else timer.Start();
            }
            catch (InvalidOperationException) { timer.Dispose(); } // Pane closed before its callback ran.
        }
        public void OnTranslateAll(IRibbonControl c) { var ctrl = ShowPane(false); if (ctrl != null) ctrl.TriggerTranslate(false); }
        public void OnTranslateSelection(IRibbonControl c) { var ctrl = ShowPane(false); if (ctrl != null) ctrl.TriggerTranslate(true); }
        public void OnAbortTranslate(IRibbonControl c)
        {
            foreach (var kv in _panesByWin) { if (kv.Value.Control != null) kv.Value.Control.TriggerAbort(); }
            if (_fallbackControl != null) _fallbackControl.TriggerAbort();
        }
        public void OnOpenHelper(IRibbonControl c) { var ctrl = ShowPane(false); if (ctrl != null) ctrl.TriggerGrabHelper(); }
        public void OnOpenSettings(IRibbonControl c) { var ctrl = ShowPane(false); if (ctrl != null) ctrl.SwitchToTab(2); }

        private void ApplyViewFromRibbon(string mode, string label)
        {
            RunRibbonAction(label, () =>
            {
                _adapter.HandleSyncRpc("doc.setViewMode", new Dictionary<string, object> { { "mode", mode } });
                var ctrl = GetActiveControlOrNull();
                if (ctrl != null) ctrl.SyncViewButtonFromRibbon(mode);
            });
        }

        public void OnViewBilingual(IRibbonControl c) { ApplyViewFromRibbon("bilingual", "切换双语视图"); }
        public void OnViewSource(IRibbonControl c) { ApplyViewFromRibbon("source", "切换仅原文视图"); }
        public void OnViewTarget(IRibbonControl c) { ApplyViewFromRibbon("target", "切换仅译文视图"); }
        public void OnExportTarget(IRibbonControl c) { RunRibbonAction("导出纯译文副本", () => _adapter.HandleSyncRpc("doc.exportCopy", new Dictionary<string, object> { { "mode", "target" } })); }
        public void OnExportBilingual(IRibbonControl c) { RunRibbonAction("导出双语对照副本", () => _adapter.HandleSyncRpc("doc.exportCopy", new Dictionary<string, object> { { "mode", "bilingual" } })); }
        public void OnRestoreOriginal(IRibbonControl c)
        {
            if (IsAnyPaneTranslating())
            {
                MessageBox.Show("当前正在执行翻译任务，请先中止翻译后再还原文档。", "文档翻译", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (MessageBox.Show("确认一键清除当前文档中的所有译文并恢复原文？", "文档还原确认",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            RunRibbonAction("一键文档还原", () => _adapter.HandleSyncRpc("doc.restoreOriginal", null));
        }
    }
}
