using System;
using System.Collections.Generic;
using DocTranslatorAddIn;
using Payload = System.Collections.Generic.Dictionary<string, object>;

// In-memory host. No Office instance, registry access or network request.
public sealed class WriteBackSmoke
{
    public WriteBackSmoke ActiveDocument, Documents, Selection, Paragraphs, Range, Duplicate;
    public int Type = 1, Count = 1, ProtectionType = -1, Start = 0, End = 8;
    public string Name = "Fixture";
    public string FullName { get { return Name; } }
    private string _text = "Original";
    public int CellStep;
    private int _writes;
    public WriteBackSmoke UndoRecord { get { return this; } }
    public WriteBackSmoke Bookmarks { get { return this; } }
    public bool ShowHidden;
    private int _started, _ended;
    public void StartCustomRecord(string label) { _started++; if (_onStart != null) _onStart(); }
    public void EndCustomRecord() { _ended++; }
    private Action _onScan, _onSetRange, _onStart;
    public string Text
    {
        get { return CellStep == 0 ? _text : _text.Substring(0, End); }
        set { _writes++; _text = CellStep == 0 ? value : value + _text.Substring(End); }
    }
    public void MoveEnd(int unit, int count)
    {
        if (CellStep < 0) throw new InvalidOperationException("Cannot move");
        End -= CellStep;
    }
    public bool Final, ReadOnly, TrackRevisions, ScreenUpdating = true;
    public bool Selected;
    public void Collapse(int direction) { Start = End; }
    public void Select() { Selected = true; }
    public WriteBackSmoke Item(int index)
    {
        if (_onScan != null) _onScan();
        return this;
    }
    public void SetRange(int start, int end)
    {
        Start = start;
        End = end;
        if (_onSetRange != null) _onSetRange();
    }

    private static string Scan(WordTranslateAdapter adapter)
    {
        var scan = (Payload)adapter.HandleSyncRpc("doc.scanUnits", new Payload {
            { "selectionOnly", true }, { "includeRuns", false }
        });
        return (string)((List<Payload>)scan["units"])[0]["id"];
    }

    private static bool Write(WordTranslateAdapter adapter, string id, string text)
    {
        var result = (Payload)adapter.HandleSyncRpc("doc.applyTranslation", new Payload {
            { "unitId", id }, { "payload", new Payload { { "translatedText", text }, { "placement", "replace" } } }
        });
        return (bool)result["ok"];
    }

    public static void Run()
    {
        CheckDocumentActions();
        var host = new WriteBackSmoke();
        host.ActiveDocument = host.Documents = host.Selection = host.Paragraphs = host.Range = host.Duplicate = host;
        using (var adapter = new WordTranslateAdapter(host))
        {
            adapter.HandleSyncRpc("doc.beginUndoGroup", null);
            Scan(adapter);
            if (host._started != 1 || host._ended != 0) throw new Exception("Scan closed an explicit undo group");
            adapter.HandleSyncRpc("doc.endUndoGroup", null);
            if (host._ended != 1) throw new Exception("Explicit undo group was not closed");
            host._onScan = () => host.ActiveDocument = new WriteBackSmoke();
            try { Scan(adapter); throw new Exception("Returned units after switching during scan"); }
            catch (InvalidOperationException ex) { if (!ex.Message.Contains("Active document changed")) throw; }
            host._onScan = null;
            host.ActiveDocument = host;
            foreach (string reason in new[] { "close", "read-only", "no-active" })
            {
                string stale = Scan(adapter);
                if (reason == "close") host.Count = 0;
                if (reason == "read-only") host.ReadOnly = true;
                if (reason == "no-active") host.ActiveDocument = null;
                try { Scan(adapter); throw new Exception("Accepted rescan after " + reason); }
                catch (InvalidOperationException) { }
                host.Count = 1;
                host.ReadOnly = false;
                host.ActiveDocument = host;
                var selected = (Payload)adapter.HandleSyncRpc("doc.selectUnit", new Payload { { "unitId", stale } });
                if ((bool)selected["ok"] || host.Selected || Write(adapter, stale, "Old") || host._writes != 0)
                    throw new Exception("Old paragraph survived rejected rescan after " + reason);
            }
            string scanned = Scan(adapter);
            host.TrackRevisions = true;
            host._onSetRange = () => host.ActiveDocument = new WriteBackSmoke();
            try { Write(adapter, scanned, "Late"); throw new Exception("Switched during write preparation"); }
            catch (InvalidOperationException ex) { if (!ex.Message.Contains("Active document changed")) throw; }
            host.ActiveDocument = host;
            host._onSetRange = () => host.ReadOnly = true;
            try { Write(adapter, scanned, "Late"); throw new Exception("Wrote after document became read-only during SetRange"); }
            catch (InvalidOperationException ex) { if (!ex.Message.Contains("Read-Only")) throw; }
            host.ReadOnly = false;
            host._onSetRange = () => host._text = "Edited!!";
            try { Write(adapter, scanned, "Late"); throw new Exception("Overwrote text edited during write preparation"); }
            catch (InvalidOperationException ex) { if (!ex.Message.Contains("Source changed")) throw; }
            if (host._writes != 0 || host.Text != "Edited!!" || !host.TrackRevisions || !host.ScreenUpdating)
                throw new Exception("Late write or leaked document state");
            host._onSetRange = null;
            host._text = "Original";
            string first = Scan(adapter);
            host.ActiveDocument = new WriteBackSmoke();
            bool switched = false;
            try { Write(adapter, first, "Wrong document"); }
            catch (InvalidOperationException) { switched = true; }
            if (!switched || host.Text != "Original") throw new Exception("Same-name document switch was not protected");
            adapter.HandleSyncRpc("doc.selectUnit", new Payload { { "unitId", first } });
            if (host.Selected) throw new Exception("Selected an inactive document");
            host.ActiveDocument = host;
            host.Text = "Revised!";
            bool refused = false;
            try { Write(adapter, first, "Old"); }
            catch (InvalidOperationException ex) { refused = ex.Message.Contains("Source changed"); }
            if (!refused || host.Text != "Revised!") throw new Exception("Edited source not protected");
            string next = Scan(adapter);
            if (Write(adapter, first, "Old") || Write(adapter, next, " \r\n") || host.Text != "Revised!")
                throw new Exception("Expired ID or blank translation accepted");
            host.SetRange(10, 18);
            if (!Write(adapter, next, "New") || host.Text != "New" || !host.ScreenUpdating)
                throw new Exception("Unchanged source at a new position was not translated cleanly");
            foreach (int step in new[] { 1, 2, -1 })
            {
                host._text = "Sample\r\x07";
                host.SetRange(0, host._text.Length);
                host.CellStep = step;
                host.TrackRevisions = true;
                bool stopped = false;
                try { adapter.HandleSyncRpc("doc.replaceSelection", new Payload { { "text", "Result" } }); }
                catch (InvalidOperationException) { stopped = true; }
                if (stopped != (step < 0) || host._text != (step < 0 ? "Sample" : "Result") + "\r\x07" ||
                    !host.ScreenUpdating || !host.TrackRevisions)
                    throw new Exception("Cell marker was not preserved, step " + step);
            }
            if (host._started != host._ended) throw new Exception("Unbalanced undo records");
        }
        Console.WriteLine("[PASS] Simulated Word write-back protection");
    }

    private static void CheckDocumentActions()
    {
        foreach (string method in new[] { "doc.restoreOriginal", "doc.insertAtCursor", "doc.replaceSelection",
            "doc.setViewMode", "doc.exportCopy" })
        {
            var host = new WriteBackSmoke { TrackRevisions = true };
            var other = new WriteBackSmoke { TrackRevisions = true };
            host.Documents = host.ActiveDocument = host.Selection = host.Range = host.Duplicate = host;
            other.Range = other.Duplicate = other;
            bool export = method == "doc.exportCopy";
            Action activate = () => { host.ActiveDocument = host.Selection = other; };
            if (export) host._onScan = activate;
            else host._onStart = activate;
            var args = new Payload { { "text", "Late" } };
            if (export) args["targetPath"] = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".docx");
            using (var adapter = new WordTranslateAdapter(host))
            {
                bool refused = false;
                try { adapter.HandleSyncRpc(method, args); }
                catch (InvalidOperationException ex) { refused = ex.Message.Contains("Active document changed"); }
                if (!refused || host._writes != 0 || other._writes != 0 || host.Selected || other.Selected ||
                    !host.TrackRevisions || !other.TrackRevisions || !host.ScreenUpdating || host.ShowHidden ||
                    host._started != (export ? 0 : 1) || host._ended != host._started)
                    throw new Exception("Unsafe document switch during " + method);
            }
        }
        Console.WriteLine("[PASS] Production DLL refuses switched restore, insert, replace, view and export actions");
    }
}
