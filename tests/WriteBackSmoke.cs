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
    private string _text = "Original";
    public int CellStep;
    public string Text
    {
        get { return CellStep == 0 ? _text : _text.Substring(0, End); }
        set { _text = CellStep == 0 ? value : value + _text.Substring(End); }
    }
    public void MoveEnd(int unit, int count)
    {
        if (CellStep < 0) throw new InvalidOperationException("Cannot move");
        End -= CellStep;
    }
    public bool Final, ReadOnly, TrackRevisions, ScreenUpdating = true;
    public bool Selected;
    public void Select() { Selected = true; }
    public WriteBackSmoke Item(int index) { return this; }
    public void SetRange(int start, int end) { Start = start; End = end; }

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
        var host = new WriteBackSmoke();
        host.ActiveDocument = host.Documents = host.Selection = host.Paragraphs = host.Range = host.Duplicate = host;
        using (var adapter = new WordTranslateAdapter(host))
        {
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
        }
        Console.WriteLine("[PASS] Simulated Word write-back protection");
    }
}
