using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using DocTranslatorAddIn;
using Payload = System.Collections.Generic.Dictionary<string, object>;

// A package generated from constants, never from an installed Office template.
// The same checks read both synthetic controls and actual saved host outputs.
internal static class OfflineExportFixture
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace Ct = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly XNamespace V = "urn:schemas-microsoft-com:vml";
    internal const string Keep = "Untouched Ω";
    internal const string Mark = "UserKeep";
    internal const string Header = "Header sample";
    internal const string Footer = "Footer sample";
    internal const string Box = "Text box sample";
    internal static readonly string[] Original = { "Source body", "Source merged", "Source last" };
    internal static readonly string[] Target = { "译文 Body", "译文 Merged", "译文 Last" };

    private static XElement Paragraph(string text)
    {
        return new XElement(W + "p", new XElement(W + "r", new XElement(W + "t", text)));
    }

    private static XElement Cell(int columns, params string[] lines)
    {
        return new XElement(W + "tc", new XElement(W + "tcPr",
            new XElement(W + "tcW", new XAttribute(W + "w", 2400 * columns), new XAttribute(W + "type", "dxa")),
            columns == 1 ? null : new XElement(W + "gridSpan", new XAttribute(W + "val", columns))),
            lines.Select(Paragraph));
    }

    private static XElement Relationship(string id, string type, string target)
    {
        return new XElement(Rel + "Relationship", new XAttribute("Id", id),
            new XAttribute("Type", R.NamespaceName + "/" + type), new XAttribute("Target", target));
    }

    private static XElement ContentType(string part, string type)
    {
        return new XElement(Ct + "Override", new XAttribute("PartName", "/word/" + part + ".xml"),
            new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.wordprocessingml." + type + "+xml"));
    }

    private static void Write(ZipArchive zip, string name, XElement data)
    {
        using (var stream = zip.CreateEntry(name).Open()) data.Save(stream, SaveOptions.DisableFormatting);
    }

    internal static void Create(string path)
    {
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
        {
            Write(zip, "[Content_Types].xml", new XElement(Ct + "Types",
                new XElement(Ct + "Default", new XAttribute("Extension", "rels"),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                new XElement(Ct + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                ContentType("document", "document.main"), ContentType("header1", "header"), ContentType("footer1", "footer")));
            Write(zip, "_rels/.rels", new XElement(Rel + "Relationships", Relationship("rId1", "officeDocument", "word/document.xml")));
            Write(zip, "word/_rels/document.xml.rels", new XElement(Rel + "Relationships",
                Relationship("rId1", "header", "header1.xml"), Relationship("rId2", "footer", "footer1.xml")));
            Write(zip, "word/header1.xml", new XElement(W + "hdr", new XAttribute(XNamespace.Xmlns + "w", W), Paragraph(Header)));
            Write(zip, "word/footer1.xml", new XElement(W + "ftr", new XAttribute(XNamespace.Xmlns + "w", W), Paragraph(Footer)));
            var user = new XElement(W + "p",
                new XElement(W + "bookmarkStart", new XAttribute(W + "id", 1), new XAttribute(W + "name", Mark)),
                new XElement(W + "r", new XElement(W + "rPr", new XElement(W + "b")), new XElement(W + "t", Keep)),
                new XElement(W + "bookmarkEnd", new XAttribute(W + "id", 1)));
            var review = new XElement(W + "p", new XElement(W + "ins", new XAttribute(W + "id", 2),
                new XAttribute(W + "author", "Fixture"), new XAttribute(W + "date", "2020-01-01T00:00:00Z"),
                new XElement(W + "r", new XElement(W + "t", "Reviewed"))));
            var table = new XElement(W + "tbl",
                new XElement(W + "tblPr", new XElement(W + "tblW", new XAttribute(W + "w", 7200), new XAttribute(W + "type", "dxa"))),
                new XElement(W + "tblGrid", Enumerable.Range(0, 3).Select(i => new XElement(W + "gridCol", new XAttribute(W + "w", 2400)))),
                new XElement(W + "tr", Cell(2, Original[1]), Cell(1, "First line", "Second line")),
                new XElement(W + "tr", Cell(1, "Left"), Cell(1, "Middle"), Cell(1, Original[2])));
            var box = new XElement(W + "p", new XElement(W + "r", new XElement(W + "pict",
                new XElement(V + "rect", new XAttribute("id", "DtFixtureBox"),
                    new XAttribute("style", "position:absolute;margin-left:0;margin-top:12pt;width:180pt;height:40pt"),
                    new XElement(V + "textbox", new XElement(W + "txbxContent", Paragraph(Box)))))));
            // WPS 12.1 can drop both referenced parts on import when the
            // sample leaves the page size and page margins implicit.
            var section = new XElement(W + "sectPr",
                new XElement(W + "headerReference", new XAttribute(W + "type", "default"), new XAttribute(R + "id", "rId1")),
                new XElement(W + "footerReference", new XAttribute(W + "type", "default"), new XAttribute(R + "id", "rId2")),
                new XElement(W + "pgSz", new XAttribute(W + "w", 11906), new XAttribute(W + "h", 16838)),
                new XElement(W + "pgMar", new XAttribute(W + "top", 1440), new XAttribute(W + "bottom", 1440),
                    new XAttribute(W + "left", 1440), new XAttribute(W + "right", 1440), new XAttribute(W + "gutter", 0),
                    new XAttribute(W + "header", 720), new XAttribute(W + "footer", 720)));
            Write(zip, "word/document.xml", new XElement(W + "document",
                new XAttribute(XNamespace.Xmlns + "w", W), new XAttribute(XNamespace.Xmlns + "r", R),
                new XAttribute(XNamespace.Xmlns + "v", V),
                new XElement(W + "body", user, review, Paragraph(Original[0]), table, box, section)));
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException("DOCX check: " + message);
    }

    private static XElement Read(ZipArchive zip, string part)
    {
        var entry = zip.GetEntry(part);
        Require(entry != null, "missing " + part);
        using (var stream = entry.Open()) return XElement.Load(stream);
    }

    private static string Text(XElement el)
    {
        return String.Concat(el.Descendants(W + "t").Select(t => t.Value));
    }

    private static string Paragraphs(XElement el)
    {
        return String.Join("\r", el.Elements(W + "p").Select(Text));
    }

    internal static string Expected(int index, string mode)
    {
        if (mode == "original") return Original[index];
        if (mode == "target") return Target[index];
        Require(mode == "bilingual", "unknown layout");
        return index == 1 ? Target[index] + "\r" + Original[index] : Original[index] + "\r" + Target[index];
    }

    internal static void VerifyPackage(string path, string mode)
    {
        using (var file = File.OpenRead(path))
        using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
        {
            var body = Read(zip, "word/document.xml").Element(W + "body");
            VerifyBody(body, mode);
            var links = Read(zip, "word/_rels/document.xml.rels").Elements(Rel + "Relationship");
            foreach (var part in new[] { "header", "footer" })
            {
                // Do not accept a disconnected part that happens to contain the sample.
                var reference = body.Elements(W + "sectPr").Elements(W + (part + "Reference"))
                    .Single(e => (string)e.Attribute(W + "type") == "default");
                string id = (string)reference.Attribute(R + "id");
                var link = links.Single(e => (string)e.Attribute("Id") == id);
                Require((string)link.Attribute("Type") == R.NamespaceName + "/" + part &&
                    (string)link.Attribute("TargetMode") != "External", "invalid " + part + " link");
                string target = (string)link.Attribute("Target");
                string pathInZip = target.StartsWith("/") ? target.Substring(1) : "word/" + target;
                string expected = part == "header" ? Header : Footer;
                Require(Text(Read(zip, pathInZip)) == expected, "wrong " + part);
            }
        }
    }

    private static void VerifyBody(XElement body, string mode)
    {
        Require(body != null, "missing body");
        var marks = body.Descendants(W + "bookmarkStart").Select(b => (string)b.Attribute(W + "name") ?? "").ToArray();
        Require(marks.Contains(Mark) && !marks.Any(n => n.StartsWith("_DT_TR_") || n.StartsWith("_DT_ORIG_")),
            "lost user bookmark or leaked translation bookmark");
        Require(body.Descendants(W + "ins").Any(r => Text(r) == "Reviewed"), "reviewed insertion lost");
        Require(body.Descendants(W + "txbxContent").Any(b => Text(b) == Box), "text box lost");
        Require(!body.Descendants(W + "r").Any(r => Text(r).Length != 0 &&
            r.Elements(W + "rPr").Elements(W + "vanish").Any(h =>
                !new[] { "0", "false", "off" }.Contains((string)h.Attribute(W + "val")))), "hidden text in copy");
        var words = body.Elements(W + "p").Where(p => !p.Descendants(W + "txbxContent").Any())
            .Select(Text).Where(t => t.Length != 0);
        Require(String.Join("\r", words) == Keep + "\rReviewed\r" + Expected(0, mode), "unexpected body text");
        var tables = body.Elements(W + "tbl").ToList();
        Require(tables.Count == 1, "expected one table");
        var rows = tables[0].Elements(W + "tr").ToArray();
        var cells = rows.SelectMany(row => row.Elements(W + "tc")).ToList();
        Require(rows.Length == 2 && rows[0].Elements(W + "tc").Count() == 2 && cells.Count == 5 &&
            cells[0].Descendants(W + "gridSpan").Any(span => (int?)span.Attribute(W + "val") == 2), "merged table changed");
        var values = new[] { Expected(1, mode), "First line\rSecond line", "Left", "Middle", Expected(2, mode) };
        Require(cells.Select(Paragraphs).SequenceEqual(values), "table text or paragraph boundary changed");
    }

    internal static void SelfTest()
    {
        string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "check.docx");
        Create(path);
        try
        {
            VerifyPackage(path, "original");
            using (var file = File.OpenRead(path))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
            {
                var original = Read(zip, "word/document.xml").Element(W + "body");
                foreach (string mode in new[] { "target", "bilingual" })
                {
                    var body = new XElement(original);
                    for (int i = 0; i < 3; i++)
                    {
                        var p = body.Descendants(W + "p").Single(el => Text(el) == Original[i]);
                        if (mode == "target") p.ReplaceWith(Paragraph(Target[i]));
                        else if (i == 1) p.AddBeforeSelf(Paragraph(Target[i]));
                        else p.AddAfterSelf(Paragraph(Target[i]));
                    }
                    VerifyBody(body, mode);
                    foreach (Action<XElement> damage in new Action<XElement>[] {
                        b => b.AddFirst(Paragraph(Original[0])),
                        b => b.Descendants(W + "tc").Last().Remove(),
                        b => b.Descendants(W + "gridSpan").Remove(),
                        b => b.Descendants(W + "ins").Remove(),
                        b => b.Descendants(W + "txbxContent").Remove(),
                        b => b.Descendants(W + "bookmarkStart").Remove(),
                        b => b.Descendants(W + "rPr").First().Add(new XElement(W + "vanish")),
                        b => b.Add(new XElement(W + "bookmarkStart", new XAttribute(W + "name", "_DT_ORIG_1")))
                    })
                    {
                        var broken = new XElement(body);
                        damage(broken);
                        try { VerifyBody(broken, mode); }
                        catch (InvalidDataException) { continue; }
                        throw new InvalidOperationException("Accepted a damaged " + mode + " copy");
                    }
                }
            }
        }
        finally { File.Delete(path); }
        Console.WriteLine("[PASS] DOCX fixture, two export layouts and 16 deliberately damaged controls");
    }
}

public sealed partial class OfflineComSmoke
{
    private static string RangeText(dynamic range)
    {
        return ((string)range.Text).TrimEnd('\r', '\a');
    }

    private static void CheckLayout(dynamic doc, string mode, int revisions)
    {
        Check(doc.Tables.Count == 1, "Wrong table count");
        dynamic cells = doc.Tables.Item(1).Range.Cells;
        Check(cells.Count == 5, "Wrong merged cell count");
        var expected = new[] { OfflineExportFixture.Expected(1, mode), "First line\rSecond line",
            "Left", "Middle", OfflineExportFixture.Expected(2, mode) };
        for (int i = 0; i < expected.Length; i++)
        {
            string value = cells.Item(i + 1).Range.Text;
            Check(value == expected[i] + "\r\a", "Wrong " + mode + " cell text or end marker at " + (i + 1));
        }
        string body = doc.Range().Text;
        Check(body.StartsWith(OfflineExportFixture.Keep + "\rReviewed\r" + OfflineExportFixture.Expected(0, mode) + "\r",
            StringComparison.Ordinal), "Wrong " + mode + " body or reviewed text");
        Check(doc.Revisions.Count == revisions && revisions > 0, "Existing revision changed");
        Check(doc.Bookmarks.Exists(OfflineExportFixture.Mark), "User bookmark missing");
        dynamic mark = doc.Bookmarks.Item(OfflineExportFixture.Mark).Range;
        int bold = Convert.ToInt32(mark.Font.Bold);
        Check(RangeText(mark) == OfflineExportFixture.Keep && (bold == -1 || bold == 1),
            "User bookmark text or bold formatting changed");
        dynamic section = doc.Sections.Item(1);
        string header = RangeText(section.Headers.Item(1).Range);
        string footer = RangeText(section.Footers.Item(1).Range);
        Check(header == OfflineExportFixture.Header && footer == OfflineExportFixture.Footer, "Header or footer changed");
        Check(doc.Shapes.Count == 1 && RangeText(doc.Shapes.Item(1).TextFrame.TextRange) == OfflineExportFixture.Box,
            "Text box changed");
    }

    private static List<Payload> ScanLayout(WordTranslateAdapter adapter)
    {
        var scan = (Payload)adapter.HandleSyncRpc("doc.scanUnits", new Payload {
            { "includeRuns", false }, { "body", true }, { "tables", true },
            { "headers", true }, { "footers", true }, { "textBoxes", true }
        });
        return (List<Payload>)scan["units"];
    }

    private static Payload FindUnit(List<Payload> units, string text, string story)
    {
        var matches = units.Where(u => (string)u["text"] == text).ToList();
        Check(matches.Count == 1 && (string)matches[0]["storyType"] == story, "Wrong scan result for " + story + " / " + text);
        return matches[0];
    }

    private static void WriteUnit(WordTranslateAdapter adapter, Payload unit, string translated, string placement)
    {
        var result = (Payload)adapter.HandleSyncRpc("doc.applyTranslation", new Payload {
            { "unitId", unit["id"] }, { "payload", new Payload { { "placement", placement },
                { "translatedText", translated }, { "visualStyle", "none" } } }
        });
        Check((bool)result["ok"], "Could not translate " + unit["storyType"]);
    }

    private static void Populate(WordTranslateAdapter adapter, dynamic source, int revisions)
    {
        var scan = ScanLayout(adapter);
        string[] extras = { OfflineExportFixture.Header, OfflineExportFixture.Footer, OfflineExportFixture.Box };
        string[] stories = { "header", "footer", "textbox" };
        FindUnit(scan, "First line", "table");
        FindUnit(scan, "Second line", "table");
        adapter.HandleSyncRpc("doc.beginUndoGroup", null);
        try
        {
            for (int i = 0; i < extras.Length; i++)
                WriteUnit(adapter, FindUnit(scan, extras[i], stories[i]), "Updated " + stories[i], "replace");
        }
        finally { adapter.HandleSyncRpc("doc.endUndoGroup", null); }
        var edited = ScanLayout(adapter);
        foreach (string story in stories) FindUnit(edited, "Updated " + story, story);
        Check(source.TrackRevisions && source.Revisions.Count == revisions, "Story writes affected tracking");
        source.Undo(1);
        CheckLayout(source, "original", revisions);
        Console.WriteLine("[PASS] Header, footer and text box scanned and translated, one undo preserved the existing revision");

        scan = ScanLayout(adapter);
        adapter.HandleSyncRpc("doc.beginUndoGroup", null);
        try
        {
            for (int i = 2; i >= 0; i--)
            {
                var unit = FindUnit(scan, OfflineExportFixture.Original[i], i == 0 ? "body" : "table");
                WriteUnit(adapter, unit, OfflineExportFixture.Target[i], i == 1 ? "above" : "below");
            }
        }
        finally { adapter.HandleSyncRpc("doc.endUndoGroup", null); }
        CheckLayout(source, "bilingual", revisions);
        Check(source.TrackRevisions && TranslationBookmarks(source) == 6, "Missing pairs or tracking after writes");
        Console.WriteLine("[PASS] Mixed layout, body and two table cells, three bookmark pairs, five cells intact");
    }

    private static void CheckView(WordTranslateAdapter adapter, dynamic source, string mode, int revisions)
    {
        var result = (Payload)adapter.HandleSyncRpc("doc.setViewMode", new Payload { { "mode", mode } });
        Check((bool)result["ok"] && (string)result["mode"] == mode, "View change failed");
        CheckVisibility(source, mode, revisions);
        Console.WriteLine("[PASS] View {0}, six bookmark ranges and unmarked text checked", mode);
    }

    private static void CheckVisibility(dynamic source, string mode, int revisions)
    {
        bool show = source.Bookmarks.ShowHidden;
        var found = new HashSet<string>();
        try
        {
            source.Bookmarks.ShowHidden = true;
            for (int i = 1; i <= source.Bookmarks.Count; i++)
            {
                dynamic bm = source.Bookmarks.Item(i);
                string name = bm.Name;
                bool original = name.StartsWith("_DT_ORIG_", StringComparison.Ordinal);
                if (!original && !name.StartsWith("_DT_TR_", StringComparison.Ordinal)) continue;
                bool hidden = original ? mode == "target" : mode == "source";
                int value = Convert.ToInt32(bm.Range.Font.Hidden);
                Check(hidden ? value == -1 || value == 1 : value == 0, "Unexpected visibility for " + mode + ": " + value);
                found.Add(name);
            }
        }
        finally { source.Bookmarks.ShowHidden = show; }
        Check(found.Count == 6 && source.TrackRevisions && source.Revisions.Count == revisions, "View changed marks or tracking");
        Check(Convert.ToInt32(source.Bookmarks.Item(OfflineExportFixture.Mark).Range.Font.Hidden) == 0,
            "View hid the user bookmark");
    }

    private dynamic OpenFixture(string path, bool readOnly, List<object> docs, Action checkWindow)
    {
        object m = Type.Missing;
        dynamic opened = app.Documents.Open(path, false, readOnly, false, m, m, false, m, m, m, m, false);
        Check(opened != null && app.Documents.Count == docs.Count + 1 &&
            String.Equals((string)opened.FullName, path, StringComparison.OrdinalIgnoreCase), "Unexpected test document");
        docs.Add(opened);
        opened.Activate();
        checkWindow();
        Check((bool)opened.ReadOnly == readOnly, "Unexpected document access mode");
        return opened;
    }

    private static void CloseFixture(List<object> docs, object expected)
    {
        Check(ReferenceEquals(docs.Last(), expected), "Unexpected document before close");
        ((dynamic)expected).Close(0);
        docs.RemoveAt(docs.Count - 1);
    }

    private static byte[] Snapshot(string path)
    {
        using (var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var buffer = new MemoryStream())
        {
            file.CopyTo(buffer);
            return buffer.ToArray();
        }
    }

    private void ExportAndReopen(WordTranslateAdapter adapter, dynamic source, string dir, string label, string mode, string view,
        int revisions, List<object> docs, Action checkWindow)
    {
        string output = Path.Combine(dir, label + ".docx");
        Check(!File.Exists(output), "Export already exists");
        string input = source.FullName;
        var before = Snapshot(input);
        var result = adapter.ExportCopy(new Payload { { "mode", mode }, { "targetPath", output } });
        Check((bool)result["ok"] && (string)result["path"] == output && File.Exists(output), "Missing saved copy");
        Check(app.Documents.Count == docs.Count && !app.Visible, "Copy left open or application shown");
        source.Activate();
        checkWindow();
        Check(source.FullName == input && before.SequenceEqual(Snapshot(input)), "Export overwrote or renamed its source");
        CheckVisibility(source, view, revisions);
        OfflineExportFixture.VerifyPackage(output, mode);
        dynamic copy = OpenFixture(output, true, docs, checkWindow);
        try
        {
            CheckLayout(copy, mode, revisions);
            Check(TranslationBookmarks(copy) == 0 && !copy.TrackRevisions, "Tracking left in copy");
        }
        finally { CloseFixture(docs, (object)copy); }
        source.Activate();
        checkWindow();
        Console.WriteLine("[PASS] {0}, DOCX and read-only reopen verified, user bookmark and review intact", label);
    }

    private void CheckExports(string kind, List<object> docs, Action checkWindow)
    {
        string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, kind, "Export");
        Check(!Directory.Exists(dir), "Export test directory already exists");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "input.docx");
        OfflineExportFixture.Create(file);
        OfflineExportFixture.VerifyPackage(file, "original");
        dynamic a = docs[0], b = docs[1];
        string beforeA = a.Range().Text, beforeB = b.Range().Text;
        dynamic source = OpenFixture(file, false, docs, checkWindow);
        int revisions = source.Revisions.Count;
        CheckLayout(source, "original", revisions);
        source.TrackRevisions = true;
        using (var adapter = new WordTranslateAdapter(this))
        {
            Populate(adapter, source, revisions);
            CheckView(adapter, source, "target", revisions);
            CheckView(adapter, source, "bilingual", revisions);

            bool refused = false;
            try { adapter.ExportCopy(null, name => { b.Activate(); return Path.Combine(dir, "wrong.docx"); }); }
            catch (InvalidOperationException ex) { refused = ex.Message.Contains("Active document changed"); }
            Check(refused && app.ActiveDocument.FullName == b.FullName && !File.Exists(Path.Combine(dir, "wrong.docx")),
                "Switched export created a file");
            source.Activate();
            checkWindow();
            Check(!(bool)adapter.ExportCopy(null, name => null)["ok"] && TranslationBookmarks(source) == 6,
                "Cancelled export changed the source");
            Console.WriteLine("[PASS] Switch and cancel during export path selection, no output");

            var restored = adapter.RestoreOriginal();
            Check((int)restored["removed"] == 3 && TranslationBookmarks(source) == 0 && source.TrackRevisions,
                "Incomplete restore in the merged table");
            CheckLayout(source, "original", revisions);
            source.Undo(1);
            CheckLayout(source, "bilingual", revisions);
            Check(TranslationBookmarks(source) == 6 && source.TrackRevisions, "Undo lost mixed bookmark pairs");
            Console.WriteLine("[PASS] Mixed layout restored and undone, merged cell, user bookmark and revision intact");

            // Exercise the unsaved copy path before saving the generated file.
            Check(!source.Saved, "Expected an edited document");
            ExportAndReopen(adapter, source, dir, "edited-bilingual", "bilingual", "bilingual", revisions, docs, checkWindow);
            Check(!source.Saved, "Export saved the source");
            CheckView(adapter, source, "source", revisions);
            source.Save();
            Check(source.Saved, "Could not save the test source");
            ExportAndReopen(adapter, source, dir, "saved-target", "target", "source", revisions, docs, checkWindow);
            CloseFixture(docs, (object)source);
        }

        var saved = File.ReadAllBytes(file);
        source = OpenFixture(file, true, docs, checkWindow);
        using (var adapter = new WordTranslateAdapter(this))
        {
            ExportAndReopen(adapter, source, dir, "readonly-bilingual", "bilingual", "source", revisions, docs, checkWindow);
        }
        CloseFixture(docs, (object)source);
        a.Activate();
        checkWindow();
        Check(File.ReadAllBytes(file).SequenceEqual(saved), "Read-only export rewrote the source file");
        CheckDocument(a, beforeA);
        CheckDocument(b, beforeB);
        Check(docs.Count == 2 && app.UndoRecord.CustomRecordLevel == 0 && NativeHttpProxy.Pending.IsEmpty,
            "Export left a document, undo group or request");
        Console.WriteLine("[PASS] Source file bytes and both neighboring documents preserved, no pending work");
    }
}
