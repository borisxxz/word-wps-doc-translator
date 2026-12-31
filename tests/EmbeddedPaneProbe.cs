using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Payload = System.Collections.Generic.Dictionary<string, object>;

namespace DocTranslatorAddIn
{
    // Compiled into the temporary add-in only. The real pane and ribbon run on
    // the host's UI thread. Never send keyboard input to the interactive desktop.
    public partial class Connect
    {
        // Created at OnConnection, so even the first command runs on the host
        // thread where GetFocus and Qt widgets are valid, before a pane exists.
        private readonly Control _testThread = new Control();
        private TranslatorPaneControl _testPane;
        private volatile int _ribbonToggles;

        [DllImport("user32.dll")] private static extern IntPtr GetFocus();
        [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] state);
        [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] state);

        private void RecordRibbonToggle(IRibbonControl control)
        {
            if (control != null && control.Id == "BtnDtToggle") _ribbonToggles++;
        }

        public int TestRibbonToggles() { return _ribbonToggles; }

        private T Field<T>(string key)
        {
            return (T)typeof(TranslatorPaneControl).GetField(key, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_testPane);
        }

        private string FocusName()
        {
            var control = _testPane.ActiveControl;
            if (!_testPane.ContainsFocus || control == null) return "";
            foreach (var field in typeof(TranslatorPaneControl).GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
                if (ReferenceEquals(field.GetValue(_testPane), control)) return field.Name;
            return control.Handle.ToString();
        }

        private void Press(Keys key)
        {
            var target = GetFocus();
            if (!IsChild(_testPane.Handle, target)) throw new InvalidOperationException("Focus left the test pane");
            if (key == (Keys.Shift | Keys.Tab))
            {
                // PostMessage alone cannot represent a modifier. Process the key
                // with Shift set only in this private host thread's input state.
                var restore = new byte[256];
                if (!GetKeyboardState(restore)) throw new InvalidOperationException("Unable to read modifiers");
                var shifted = (byte[])restore.Clone();
                shifted[(int)Keys.ShiftKey] = 0x80;
                try
                {
                    if (!SetKeyboardState(shifted)) throw new InvalidOperationException("Unable to set Shift");
                    var msg = Message.Create(target, 0x100, (IntPtr)Keys.Tab, IntPtr.Zero);
                    Control.FromChildHandle(target).PreProcessMessage(ref msg);
                }
                finally { SetKeyboardState(restore); }
                return;
            }
            if (!PostMessage(target, 0x100, (IntPtr)key, (IntPtr)1) ||
                !PostMessage(target, 0x101, (IntPtr)key, (IntPtr)unchecked((int)0xC0000001)))
                throw new InvalidOperationException("Unable to deliver pane key");
        }

        public string TestPane(string operation)
        {
            if (_testThread.InvokeRequired)
                return (string)_testThread.Invoke(new Func<string, string>(TestPane), operation);
            if (operation == "toggle") { OnTogglePane(null); return ""; }
            if (operation == "focusHandle") return GetFocus().ToString();
            if (_testPane == null)
            {
                if (_fallbackControl != null) throw new InvalidOperationException("Unexpected floating window");
                if (_panesByWin.Count != 1) return "";
                _testPane = GetActiveControlOrNull();
                if (_testPane == null) return "";
            }
            switch (operation)
            {
                case "handle": return _testPane.Handle.ToString();
                case "focus": return FocusName();
                case "state":
                    return string.Format("focus={0}, running={1}, pending={2}, status={3}, progress={4}",
                        FocusName(), _testPane.IsTranslating, NativeHttpProxy.Pending.Count,
                        Field<Label>("_lblStatus").Text, Field<Label>("_lblProgStats").Text);
                case "tab": Press(Keys.Tab); break;
                case "back": Press(Keys.Shift | Keys.Tab); break;
                case "space": Press(Keys.Space); break;
                case "escape": Press(Keys.Escape); break;
                case "pending": return NativeHttpProxy.Pending.Count.ToString();
                case "running": return _testPane.IsTranslating.ToString();
                case "cancelled":
                    var source = Field<CancellationTokenSource>("_cts");
                    return (source != null && source.IsCancellationRequested).ToString();
                case "reply":
                    TaskCompletionSource<Payload> pending;
                    if (!NativeHttpProxy.Pending.TryDequeue(out pending)) throw new InvalidOperationException("No request");
                    pending.SetResult(new Payload { { "status", 200 }, { "body", "[{\"translations\":[{\"text\":\"Late\"}]}]" } });
                    break;
                case "failed": return Field<ListBox>("_lstFailed").Items.Count.ToString();
                case "locate": Field<ListBox>("_lstFailed").SelectedIndex = 0; break;
                case "replace":
                    Field<ComboBox>("_cboPlacement").SelectedIndex = 2;
                    Field<Button>("_btnRetryFailed").Focus();
                    break;
                default: throw new ArgumentException("Unexpected pane operation");
            }
            return "";
        }
    }
}
