using System;

// Replay the COM harness's batch cases without Office. Each document has
// one heading and two cells. Only the "below" insertion path is modeled.
// Each range is local to its paragraph, including the trailing cell marks.
internal sealed class OfflineTableHost
{
    public OfflineTableHost Documents { get { return this; } }
    public int Count { get { return 2; } }
    public Document ActiveDocument;
    public Part Selection;
    public bool ScreenUpdating = true;
    public OfflineTableHost UndoRecord { get { return this; } }
    public int CustomRecordLevel { get; private set; }
    private Document _written;

    public void StartCustomRecord(string label)
    {
        if (CustomRecordLevel != 0) throw new InvalidOperationException("Overlapping undo records");
        CustomRecordLevel = 1;
    }

    public void EndCustomRecord()
    {
        if (CustomRecordLevel != 1) throw new InvalidOperationException("No open undo record");
        _written = null;
        CustomRecordLevel = 0;
    }

    public sealed class Items<T>
    {
        private readonly T[] _items;
        public Items(params T[] items) { _items = items; }
        public int Count { get { return _items.Length; } }
        public T Item(int index) { return _items[index - 1]; }
    }

    public sealed class Table
    {
        public readonly Items<Part> Cells;
        public Table(Part left, Part right) { Cells = new Items<Part>(left, right); }
        public Table Range { get { return this; } }
        public Part Cell(int row, int col) { return Cells.Item(col); }
    }

    public sealed class Document
    {
        private readonly OfflineTableHost _host;
        private string[] _before;
        private string[] _text;
        public readonly string FullName;
        public readonly Items<Part> Paragraphs;
        public readonly Items<Table> Tables;
        public readonly Items<object> Revisions = new Items<object>();
        public readonly OfflineBatchSmoke.BookmarkList Bookmarks = new OfflineBatchSmoke.BookmarkList();
        public int ProtectionType = -1;
        public bool TrackRevisions = true, Final = false, ReadOnly = false;

        public Document(OfflineTableHost host, string side)
        {
            _host = host;
            FullName = @"C:\" + side + @"\fixture.docx";
            _text = new[] { "Heading " + side + "\r", "Left " + side + "\r\a", "Right " + side + "\r\a" };
            Paragraphs = new Items<Part>(new Part(this, 0), new Part(this, 1), new Part(this, 2));
            Tables = new Items<Table>(new Table(Paragraphs.Item(2), Paragraphs.Item(3)));
        }

        public void Activate() { _host.ActiveDocument = this; Select(Paragraphs.Item(1)); }
        internal void Select(Part part) { _host.Selection = part; }
        public Document Range() { return this; }
        public string Text { get { return string.Concat(_text); } }
        internal string Source(int index) { return _text[index]; }

        internal void Insert(int index, int start, string value)
        {
            if (_host.ActiveDocument != this || _host.ScreenUpdating || TrackRevisions || _host.CustomRecordLevel != 1)
                throw new InvalidOperationException("Unexpected host state at write");
            if (start != _text[index].Length - (index == 0 ? 1 : 2))
                throw new InvalidOperationException("Write outside the paragraph or cell boundary");
            // Snapshot at the first write. Starting a second group before
            // Undo would leave the first edit behind, just as in the host.
            if (_host._written == null)
            {
                _host._written = this;
                _before = (string[])_text.Clone();
            }
            if (_host._written != this) throw new InvalidOperationException("Undo record shared by two documents");
            _text[index] = _text[index].Insert(start, value);
        }

        public void Undo(int steps)
        {
            if (steps != 1 || _host.ActiveDocument != this || _host.CustomRecordLevel != 0 || _before == null)
                throw new InvalidOperationException("Unexpected undo");
            _text = _before;
            _before = null;
        }
    }

    public sealed class Part
    {
        private readonly Document _doc;
        public readonly int ColumnIndex;
        public int Start = 0, End, Type = 1, StoryType = 1, RowIndex = 1;
        public Part(Document doc, int index)
        {
            _doc = doc;
            ColumnIndex = index;
            End = doc.Source(index).Length;
        }
        public Items<Part> Paragraphs { get { return new Items<Part>(this); } }
        public Part Range { get { return new Part(_doc, ColumnIndex); } }
        public Part Duplicate { get { return (Part)MemberwiseClone(); } }
        public bool Information(int kind) { return kind == 12 && ColumnIndex > 0; }
        public void SetRange(int start, int end) { Start = start; End = end; }
        public void MoveEnd(int unit, int count) { End += count; }
        public void Select() { _doc.Select(this); }
        public string Text
        {
            get { return _doc.Source(ColumnIndex).Substring(Start, End - Start); }
            set
            {
                if (Start != End) throw new InvalidOperationException("Expected an insertion");
                _doc.Insert(ColumnIndex, Start, value);
                End += value.Length;
            }
        }
    }
}
