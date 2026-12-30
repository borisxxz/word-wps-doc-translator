using System;
using System.Collections.Generic;
using DocTranslatorAddIn;
using Payload = System.Collections.Generic.Dictionary<string, object>;

// In-memory host. No Office instance, registry access or network request.
public sealed class WriteBackSmoke
{
    public WriteBackSmoke ActiveDocument, Documents, Selection, Paragraphs, Range, Duplicate;
    public int Type = 1, Count = 1, ProtectionType = -1, Start = 0, End = 8;
    public string Name = "Fixture", Text = "Original";
    public bool Final, ReadOnly, TrackRevisions, ScreenUpdating = true;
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
        }
        Console.WriteLine("[PASS] Simulated Word write-back protection");
    }
}
