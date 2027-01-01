(function (root) {
  'use strict';

  var ORIG_PREFIX = '_DT_ORIG_';
  var TR_PREFIX = '_DT_TR_';
  var unitMap = Object.create(null);
  var scanGeneration = 0;
  var scannedDocument = null;
  var explicitUndoDepth = 0;

  function getApp() {
    if (root.wps && typeof root.wps.WpsApplication === 'function') return root.wps.WpsApplication();
    if (root.Application) return root.Application;
    throw new Error('WPS Application JSAPI is unavailable.');
  }

  function getActiveDoc() {
    var app = getApp();
    var doc = null;
    try { doc = app.ActiveDocument; } catch (e) { doc = null; }
    if (!doc) throw new Error('请先打开一个文档 / No active document open.');
    return { app: app, doc: doc };
  }

  // An object coerced to "[object Object]" or a rounded 64-bit Number can
  // accidentally identify more than one document. Keep exact strings intact.
  function identityToken(value) {
    if (typeof value === 'string') return value === value.trim() && value !== '0' ? value : '';
    if (typeof value === 'bigint' || Number.isSafeInteger(value)) return value ? String(value) : '';
    return '';
  }

  function documentId(doc) {
    try { return identityToken(doc.DocID); } catch (e) { return ''; }
  }

  function windowId(win, path) {
    try {
      var handle = identityToken(win.Hwnd);
      if (/^-?[1-9]\d*$/.test(handle) && String(win.Document.FullName) === path) return handle;
    } catch (e) { }
    return '';
  }

  function documentPath(doc) {
    var full = '';
    try { full = String(doc.FullName || ''); } catch (e) { }
    if (!full) {
      try { full = String(doc.Name || ''); } catch (e) { }
    }
    return full;
  }

  function identifyDocument(doc) {
    var full = documentPath(doc);
    var id = documentId(doc);
    var identity = { path: full, id: id, doc: doc };
    if (!id) {
      // Linux WPS can return a new JS wrapper on every ActiveDocument read.
      // Retain the actual owning window so it can be checked again after close.
      if (/^(?:[a-z]:[\\/]|\/|\\\\)/i.test(full)) {
        try { identity.win = doc.ActiveWindow; } catch (e) { }
        identity.handle = windowId(identity.win, full);
      }
    }
    return identity;
  }

  function sameDocument(doc, expected) {
    var current = identifyDocument(doc);
    if (current.path === expected.path && current.id === expected.id) {
      if (expected.doc === doc) return true;
      // A host may recycle the ID on a same-path reopen. The original
      // wrapper must still report the identity we captured at the start.
      if (expected.id && documentId(expected.doc) === expected.id &&
          documentPath(expected.doc) === expected.path) return true;
      // A reopened file can reuse both the path and the numeric window handle.
      // Check the original document and window, not just the new wrappers.
      if (expected.handle && current.handle === expected.handle) {
        try {
          if (String(expected.doc.FullName) === expected.path &&
              windowId(expected.win, expected.path) === expected.handle) return true;
        } catch (e) { }
      }
    }
    return false;
  }

  function ensureSameDoc(doc, expected) {
    if (!expected || sameDocument(doc, expected)) return;
    throw new Error('活动文档已切换或无法确认原窗口，请切回原文档或重新扫描。 / Active document changed or could not be verified. Switch back or rescan.');
  }

  function checkBatch(batch) {
    if (batch && batch.aborted) throw new Error('已中止翻译 / Translation cancelled');
    if (batch && batch.documentError) throw batch.documentError;
  }

  function getBatchDoc(batch, target) {
    checkBatch(batch);
    try {
      var ctx = getActiveDoc();
      ensureSameDoc(ctx.doc, target || (batch && batch.target));
    } catch (err) {
      // Returning to A must not revive in-flight replies after the batch
      // already observed B. An explicit retry gets a new batch.
      if (batch && batch.target) batch.documentError = err;
      throw err;
    }
    checkBatch(batch);
    return ctx;
  }

  function checkWritable(app, doc) {
    try {
      if (app.ActiveProtectedViewWindow) {
        return { ok: false, reason: '当前文档处于受保护视图（只读），请先启用编辑 / Document is in Protected View.' };
      }
    } catch (e) { }
    try {
      if (doc.Final) {
        return { ok: false, reason: '当前文档已标记为最终状态（只读），请先取消保护 / Document is marked as Final.' };
      }
    } catch (e) { }
    try {
      var pt = Number(doc.ProtectionType);
      if (!isNaN(pt) && pt !== -1) {
        return { ok: false, reason: '当前文档已启用编辑保护，无法写入译文 / Document is protected against editing.' };
      }
    } catch (e) { }
    try {
      if (doc.ReadOnly) {
        return { ok: false, reason: '当前文档为只读状态，请另存为可写副本后再翻译 / Document is Read-Only.' };
      }
    } catch (e) { }
    return { ok: true };
  }

  function ensureWritableDoc(app, doc) {
    var res = checkWritable(app, doc);
    if (!res.ok) throw new Error(res.reason);
  }

  function checkBatchRequest(batch) {
    var ctx = getBatchDoc(batch);
    ensureWritableDoc(ctx.app, ctx.doc);
    // Host property reads may dispatch events. Verify the live document and
    // the completed scan again before the bridge sends any text.
    getBatchDoc(batch);
    if (!batch || !batch.target || !scannedDocument || batch.generation !== scanGeneration) {
      throw new Error('扫描已过期，请重试。 / Scan expired. Please retry.');
    }
  }

  function withDocBatch(app, doc, undoLabel, fn) {
    var prevUpdating = true;
    var changedUpdating = false;
    var prevTrack = false;
    var changedTrack = false;
    var startedUndo = false;
    var undoRec = null;

    try {
      try {
        prevUpdating = !!app.ScreenUpdating;
        if (prevUpdating) {
          app.ScreenUpdating = false;
          changedUpdating = true;
        }
      } catch (e) { }

      if (undoLabel && explicitUndoDepth === 0) {
        try {
          undoRec = app.UndoRecord;
          if (undoRec && typeof undoRec.StartCustomRecord === 'function') {
            undoRec.StartCustomRecord(undoLabel);
            startedUndo = true;
          }
        } catch (e) { startedUndo = false; }
      }

      // WPS may otherwise record restoring tracking as a separate undo step.
      try {
        prevTrack = !!doc.TrackRevisions;
        if (prevTrack) {
          doc.TrackRevisions = false;
          changedTrack = true;
        }
      } catch (e) { }

      return fn();
    } finally {
      if (changedTrack) {
        try { doc.TrackRevisions = prevTrack; } catch (e) { }
      }
      if (startedUndo && undoRec) {
        try { undoRec.EndCustomRecord(); } catch (e) { }
      }
      if (changedUpdating) {
        try { app.ScreenUpdating = prevUpdating; } catch (e) { }
      }
    }
  }

  function cleanText(raw) {
    return String(raw || '').replace(/[\r\n\x07]+$/, '');
  }

  function sanitizeParagraphText(raw) {
    return String(raw || '').replace(/\r\n|\r|\n/g, '\v');
  }

  // Hosts move past a CR + cell marker in either one or two steps. Never
  // guess document positions from string length (fields may have hidden codes).
  function trimRangeEnd(rng, raw) {
    var expected = raw.replace(/\r\x07$|[\r\x07]$/, '');
    var unsafe = '无法确认单元格或段落边界，未写入 / Cannot safely determine paragraph or cell boundaries.';
    if (!expected || expected.indexOf('\x07') !== -1) throw new Error(unsafe);
    if (expected === raw) return;
    var before = Number(rng.End);
    rng.MoveEnd(1, -1);
    if (raw.endsWith('\r\x07') && rng.Text === expected + '\r') rng.MoveEnd(1, -1);
    if (rng.Text !== expected || !(Number(rng.End) < before && Number(rng.End) > Number(rng.Start))) {
      throw new Error(unsafe);
    }
  }

  function wordColorToHex(bgr) {
    if (bgr === null || bgr === undefined || bgr < 0 || bgr === 9999999) return 'AUTO';
    var r = bgr & 0xFF, g = (bgr >> 8) & 0xFF, b = (bgr >> 16) & 0xFF;
    function h(n) { return (n < 16 ? '0' : '') + n.toString(16).toUpperCase(); }
    return '#' + h(r) + h(g) + h(b);
  }

  function hexToWordColor(hex) {
    var s = String(hex || '').replace(/^#/, '').trim();
    if (s.length === 3) {
      s = s[0] + s[0] + s[1] + s[1] + s[2] + s[2];
    }
    if (s.length !== 6) return 0;
    var r = parseInt(s.slice(0, 2), 16);
    var g = parseInt(s.slice(2, 4), 16);
    var b = parseInt(s.slice(4, 6), 16);
    if (isNaN(r) || isNaN(g) || isNaN(b)) return 0;
    return (b << 16) | (g << 8) | r;
  }

  function hlIndexToName(idx) {
    var m = { 0: 'none', 7: 'yellow', 4: 'green', 3: 'turquoise', 5: 'pink', 6: 'red', 2: 'blue', 16: 'gray' };
    return m[idx] || (idx > 0 && idx !== 9999999 ? 'highlighted' : 'none');
  }

  function nameToHl(name) {
    var m = { none: 0, yellow: 7, green: 4, turquoise: 3, pink: 5, red: 6, blue: 2, gray: 16 };
    var k = String(name || 'yellow').toLowerCase();
    return Object.prototype.hasOwnProperty.call(m, k) ? m[k] : 7;
  }

  function readRunMeta(rng, start, end) {
    var bold = false, italic = false, underline = false, sup = false, sub = false, color = 'AUTO', hl = 'none', fn = '', sz = 0;
    try { var v = Number(rng.Font.Bold); bold = v !== 0 && v !== 9999999; } catch (e) { }
    try { var v2 = Number(rng.Font.Italic); italic = v2 !== 0 && v2 !== 9999999; } catch (e) { }
    try { var v3 = Number(rng.Font.Underline); underline = v3 !== 0 && v3 !== 9999999; } catch (e) { }
    try { var v4 = Number(rng.Font.Superscript); sup = v4 !== 0 && v4 !== 9999999; } catch (e) { }
    try { var v5 = Number(rng.Font.Subscript); sub = v5 !== 0 && v5 !== 9999999; } catch (e) { }
    try { color = wordColorToHex(Number(rng.Font.Color)); } catch (e) { }
    try { hl = hlIndexToName(Number(rng.HighlightColorIndex)); } catch (e) { }
    try { fn = String(rng.Font.Name || ''); } catch (e) { }
    try { var fsz = Number(rng.Font.Size); if (fsz > 0 && fsz < 10000) sz = fsz; } catch (e) { }
    return { start: start, end: end, bold: bold, italic: italic, underline: underline, superscript: sup, subscript: sub, color: color, highlight: hl, fontName: fn, fontSize: sz };
  }

  function isRangeMixed(rng) {
    try {
      return Number(rng.Font.Bold) === 9999999 || Number(rng.Font.Italic) === 9999999 ||
        Number(rng.Font.Underline) === 9999999 || Number(rng.Font.Superscript) === 9999999 ||
        Number(rng.Font.Subscript) === 9999999 || Number(rng.Font.Color) === 9999999 ||
        Number(rng.HighlightColorIndex) === 9999999;
    } catch (e) { return false; }
  }

  function extractRuns(rng, len) {
    if (len <= 0) return [];
    if (!isRangeMixed(rng)) return [readRunMeta(rng, 0, len)];
    var runs = [];
    try {
      var bs = Number(rng.Start);
      for (var i = 1; i <= rng.Words.Count; i++) {
        var wr = rng.Words.Item(i);
        var ws = Math.max(0, Number(wr.Start) - bs);
        var we = Math.min(len, Number(wr.End) - bs);
        if (we <= ws) continue;
        if (isRangeMixed(wr) && wr.Characters) {
          for (var ci = 1; ci <= wr.Characters.Count; ci++) {
            var cr = wr.Characters.Item(ci);
            var cs = Math.max(0, Number(cr.Start) - bs);
            var ce = Math.min(len, Number(cr.End) - bs);
            if (ce > cs) runs.push(readRunMeta(cr, cs, ce));
          }
        } else {
          runs.push(readRunMeta(wr, ws, we));
        }
      }
    } catch (e) {
      runs.push(readRunMeta(rng, 0, len));
    }
    return runs;
  }

  function getBookmarks(doc, prefix) {
    var out = [];
    var prev = false;
    try { prev = !!doc.Bookmarks.ShowHidden; doc.Bookmarks.ShowHidden = true; } catch (e) { }
    try {
      for (var i = 1; i <= doc.Bookmarks.Count; i++) {
        var bm = doc.Bookmarks.Item(i);
        var name = String(bm.Name || '');
        if (name.indexOf(prefix) === 0) out.push(bm);
      }
    } finally {
      try { doc.Bookmarks.ShowHidden = prev; } catch (e) { }
    }
    return out;
  }

  function setVisibility(doc, mode, check) {
    function apply(prefix, hidden) {
      getBookmarks(doc, prefix).forEach(function (b) {
        var font = b.Range.Font;
        check();
        font.Hidden = hidden ? 1 : 0;
      });
    }
    apply(ORIG_PREFIX, mode === 'target');
    apply(TR_PREFIX, mode === 'source');
    check();
  }

  function captureFmt(rng) {
    var sample = rng;
    try { if (rng.Characters.Count > 0) sample = rng.Characters.Item(1); } catch (e) { }
    var f = { fontSize: -1, bold: 9999999, italic: 9999999, underline: 9999999, color: 9999999, alignment: -1, outlineLevel: 10 };
    try { f.fontName = String(sample.Font.Name || ''); } catch (e) { }
    try { f.fontNameFarEast = String(sample.Font.NameFarEast || ''); } catch (e) { }
    try { f.fontNameAscii = String(sample.Font.NameAscii || ''); } catch (e) { }
    try { var sz = Number(sample.Font.Size); if (sz > 0 && sz < 1000) f.fontSize = sz; } catch (e) { }
    try { var b = Number(rng.Font.Bold); if (b !== 9999999) f.bold = b; } catch (e) { }
    try { var it = Number(rng.Font.Italic); if (it !== 9999999) f.italic = it; } catch (e) { }
    try { var ul = Number(rng.Font.Underline); if (ul !== 9999999) f.underline = ul; } catch (e) { }
    try { var col = Number(rng.Font.Color); if (col !== 9999999) f.color = col; } catch (e) { }
    try { f.alignment = Number(rng.ParagraphFormat.Alignment); } catch (e) { }
    try { f.leftIndent = Number(rng.ParagraphFormat.LeftIndent); } catch (e) { }
    try { f.rightIndent = Number(rng.ParagraphFormat.RightIndent); } catch (e) { }
    try { f.firstLineIndent = Number(rng.ParagraphFormat.FirstLineIndent); } catch (e) { }
    try { f.lineSpacingRule = Number(rng.ParagraphFormat.LineSpacingRule); } catch (e) { }
    try { f.lineSpacing = Number(rng.ParagraphFormat.LineSpacing); } catch (e) { }
    try { f.spaceBefore = Number(rng.ParagraphFormat.SpaceBefore); } catch (e) { }
    try { f.spaceAfter = Number(rng.ParagraphFormat.SpaceAfter); } catch (e) { }
    try { f.hadList = Number(rng.ListFormat.ListType) !== 0; } catch (e) { }
    try { f.outlineLevel = Number(rng.ParagraphFormat.OutlineLevel); } catch (e) { }
    return f;
  }

  function applyFmt(txtRng, paraRng, f, stripNumbering) {
    if (stripNumbering) {
      try { if (Number(paraRng.ListFormat.ListType) !== 0) paraRng.ListFormat.RemoveNumbers(); } catch (e) { }
      try { if (f.outlineLevel < 10) paraRng.ParagraphFormat.OutlineLevel = 10; } catch (e) { }
    }
    try { if (f.fontName) txtRng.Font.Name = f.fontName; } catch (e) { }
    try { if (f.fontNameFarEast) txtRng.Font.NameFarEast = f.fontNameFarEast; } catch (e) { }
    try { if (f.fontNameAscii) txtRng.Font.NameAscii = f.fontNameAscii; } catch (e) { }
    try { if (f.fontSize > 0) txtRng.Font.Size = f.fontSize; } catch (e) { }
    try { if (f.bold !== 9999999) txtRng.Font.Bold = f.bold; } catch (e) { }
    try { if (f.italic !== 9999999) txtRng.Font.Italic = f.italic; } catch (e) { }
    try { if (f.underline !== 9999999) txtRng.Font.Underline = f.underline; } catch (e) { }
    try { if (f.color !== 9999999) txtRng.Font.Color = f.color; } catch (e) { }
    try { if (f.alignment >= 0) paraRng.ParagraphFormat.Alignment = f.alignment; } catch (e) { }
    try { paraRng.ParagraphFormat.LeftIndent = f.leftIndent; } catch (e) { }
    try { paraRng.ParagraphFormat.RightIndent = f.rightIndent; } catch (e) { }
    try { paraRng.ParagraphFormat.FirstLineIndent = f.hadList ? 0 : f.firstLineIndent; } catch (e) { }
    try { paraRng.ParagraphFormat.LineSpacingRule = f.lineSpacingRule; } catch (e) { }
    try { if (f.lineSpacing > 0 && f.lineSpacing < 1000) paraRng.ParagraphFormat.LineSpacing = f.lineSpacing; } catch (e) { }
    try { if (f.spaceBefore >= 0 && f.spaceBefore < 1000) paraRng.ParagraphFormat.SpaceBefore = f.spaceBefore; } catch (e) { }
    try { if (f.spaceAfter >= 0 && f.spaceAfter < 1000) paraRng.ParagraphFormat.SpaceAfter = f.spaceAfter; } catch (e) { }
  }

  function applyInlineSpans(txtRng, spans, len, baseStyle, visualStyle) {
    if (baseStyle) {
      try { txtRng.Font.Bold = baseStyle.bold ? 1 : 0; } catch (e) { }
      try { txtRng.Font.Italic = baseStyle.italic ? 1 : 0; } catch (e) { }
      try { txtRng.Font.Underline = baseStyle.underline ? 1 : 0; } catch (e) { }
      try { txtRng.Font.Superscript = baseStyle.superscript ? 1 : 0; } catch (e) { }
      try { txtRng.Font.Subscript = baseStyle.subscript ? 1 : 0; } catch (e) { }
      if (visualStyle !== 'color' && baseStyle.color && baseStyle.color !== 'AUTO') {
        try { txtRng.Font.Color = hexToWordColor(baseStyle.color); } catch (e) { }
      }
      if (visualStyle !== 'highlight' && baseStyle.highlight && baseStyle.highlight !== 'none') {
        try { txtRng.HighlightColorIndex = nameToHl(baseStyle.highlight); } catch (e) { }
      }
    }
    if (!Array.isArray(spans) || !spans.length) return;
    var bs = Number(txtRng.Start);
    spans.forEach(function (sp) {
      var s = Math.max(0, sp.start), e = Math.min(len, sp.end);
      if (e <= s || !sp.style) return;
      try {
        var sub = txtRng.Duplicate;
        sub.SetRange(bs + s, bs + e);
        if (sp.style.bold !== undefined) sub.Font.Bold = sp.style.bold ? 1 : 0;
        if (sp.style.italic !== undefined) sub.Font.Italic = sp.style.italic ? 1 : 0;
        if (sp.style.underline !== undefined) sub.Font.Underline = sp.style.underline ? 1 : 0;
        if (sp.style.superscript !== undefined) sub.Font.Superscript = sp.style.superscript ? 1 : 0;
        if (sp.style.subscript !== undefined) sub.Font.Subscript = sp.style.subscript ? 1 : 0;
        if (visualStyle !== 'color' && sp.style.color && sp.style.color !== 'AUTO') {
          sub.Font.Color = hexToWordColor(sp.style.color);
        }
        if (visualStyle !== 'highlight' && sp.style.highlight && sp.style.highlight !== 'none') {
          sub.HighlightColorIndex = nameToHl(sp.style.highlight);
        }
      } catch (err) { }
    });
  }

  function sourceChanged() {
    return new Error('原文已修改，请重新扫描 / Source changed. Rescan document.');
  }

  function buildSafeDeletePlan(doc, targetPrefix, pairPrefix) {
    var plan = [];
    var prevShow = false;
    try { prevShow = !!doc.Bookmarks.ShowHidden; doc.Bookmarks.ShowHidden = true; } catch (e) { }
    try {
      var list = getBookmarks(doc, targetPrefix);
      for (var i = 0; i < list.length; i++) {
        var bm = list[i];
        var name = String(bm.Name || '');
        var rng = bm.Range.Duplicate;
        var s = Number(rng.Start);
        var e = Number(rng.End);
        var rawT = String(rng.Text || '');
        var suffixId = name.substring(targetPrefix.length);
        var pairName = pairPrefix + suffixId;
        var isPlacedAbove = false;
        try {
          if (doc.Bookmarks.Exists(pairName)) {
            var pairS = Number(doc.Bookmarks.Item(pairName).Range.Start);
            if (pairS >= e - 1) isPlacedAbove = true;
          }
        } catch (ePair) { }
        var mustDelPrevCr = false;
        if (!isPlacedAbove) {
          var lastCh = rawT.length ? rawT.charCodeAt(rawT.length - 1) : 0;
          var endsWithCr = lastCh === 13;
          var storyEnd = 1e9;
          try { storyEnd = Number(rng.StoryLength); } catch (eLen) { try { storyEnd = Number(doc.Content.End); } catch (eLen2) { } }
          mustDelPrevCr = (!endsWithCr) || (e >= storyEnd);
        }
        var delStart = s;
        var delEnd = e;
        if (mustDelPrevCr && s > 0) {
          var hasPrevCr = false;
          try {
            var pc = rng.Duplicate;
            pc.SetRange(s - 1, s);
            hasPrevCr = String(pc.Text) === '\r';
          } catch (ePrev) { }
          if (hasPrevCr) {
            delStart = s - 1;
            if (rawT.length && rawT.charCodeAt(rawT.length - 1) === 13) delEnd = e - 1;
          }
        }
        plan.push({
          name: name, start: s, end: e, delStart: delStart, delEnd: delEnd, storyType: Number(rng.StoryType) || 0,
          text: (delStart < s ? '\r' : '') + (delEnd < e ? rawT.slice(0, -1) : rawT)
        });
      }
    } finally {
      try { doc.Bookmarks.ShowHidden = prevShow; } catch (e) { }
    }
    plan.sort(function (a, b) { return b.start - a.start; });
    return plan;
  }

  function storyLength(range) {
    try { return Number(range.StoryLength) || 0; } catch (e) { return 0; }
  }

  function executeDeletePlan(doc, plan, verify, exporting) {
    var removed = 0;
    for (var i = 0; i < plan.length; i++) {
      var item = plan[i];
      if (!doc.Bookmarks.Exists(item.name)) throw sourceChanged();
      var bm = doc.Bookmarks.Item(item.name);
      var rng = bm.Range.Duplicate;
      // Never apply precomputed offsets to a moved or edited bookmark.
      if (Number(rng.Start) !== item.start || Number(rng.End) !== item.end ||
          (Number(rng.StoryType) || 0) !== item.storyType) {
        throw sourceChanged();
      }
      if (item.delEnd > item.delStart) {
        rng.SetRange(item.delStart, item.delEnd);
        if (String(rng.Text || '') !== item.text ||
            Number(rng.Start) !== item.delStart || Number(rng.End) !== item.delEnd) {
          throw sourceChanged();
        }
        var before = exporting && storyLength(rng);
        verify();
        rng.Text = '';
        if (exporting) {
          // Compare host positions, including a preceding paragraph break.
          // Without StoryLength require an empty range at the planned start.
          var after = storyLength(rng);
          var exact = before > 0
            ? after > 0 && before - after === item.delEnd - item.delStart
            : Number(rng.Start) === item.delStart && Number(rng.End) === item.delStart && !rng.Text;
          if (!exact) {
            throw new Error('无法确认原文已准确移除，未保存副本。 / Original text was not removed as expected. Copy not saved.');
          }
        }
        removed++;
      } else if (exporting) {
        throw bookmarkError();
      }
      if (doc.Bookmarks.Exists(item.name)) {
        bm = doc.Bookmarks.Item(item.name);
        verify();
        bm.Delete();
      }
    }
    return removed;
  }

  function bookmarkError() {
    return new Error('原文和译文书签不完整，未导出副本。 / Incomplete translation bookmarks. Copy not saved.');
  }

  function exportBookmarks(doc, targetOnly) {
    var names = Object.create(null);
    getBookmarks(doc, '_DT_').forEach(function (bm) {
      var name = String(bm.Name);
      if (name.indexOf(ORIG_PREFIX) === 0 || name.indexOf(TR_PREFIX) === 0) names[name] = true;
    });
    var list = Object.keys(names).sort();
    if (targetOnly) {
      list.forEach(function (name) {
        var orig = name.indexOf(ORIG_PREFIX) === 0;
        var pair = (orig ? TR_PREFIX : ORIG_PREFIX) + name.slice((orig ? ORIG_PREFIX : TR_PREFIX).length);
        if (!names[pair]) throw bookmarkError();
      });
    }
    return list;
  }

  function exportCopy(app, doc, mode, batch) {
    var source = identifyDocument(doc);
    var full = String(doc.FullName || '');
    if (!full || !/[\\/]/.test(full)) {
      throw new Error('请先保存当前文档后再导出副本 / Please save the document first.');
    }
    var targetOnly = mode === 'target';
    var targetPath = full.replace(/\.docx?$/i, '') + (targetOnly ? '_译文.docx' : '_双语对照.docx');
    var names = exportBookmarks(doc, targetOnly);
    getBatchDoc(batch, source);
    var xml = '';
    try { xml = String(doc.WordOpenXML || ''); } catch (e) { }
    var docs = app.Documents;
    function count() {
      try { return Number(docs.Count); } catch (e) { return NaN; }
    }
    var before = count();
    var copy;
    getBatchDoc(batch, source);
    try { copy = docs.Add('', false, 0, false); }
    catch (err) {
      // Older builds only accept Add() without arguments. Do not retry a
      // partially successful call or start a new export from another window.
      if (isFinite(before) && count() !== before) throw err;
      getBatchDoc(batch, source);
      copy = docs.Add();
    }

    var stage = copy && identifyDocument(copy);
    if (!copy || copy === doc || stage.path === source.path || (stage.id && stage.id === source.id) ||
        (isFinite(before) ? count() !== before + 1 : /^(?:[a-z]:[\\/]|\/|\\\\)/i.test(stage.path))) {
      throw new Error('无法确认副本独立，已停止导出。 / Could not verify a separate copy.');
    }
    function checkCopy() {
      checkBatch(batch);
      ensureSameDoc(doc, source);
      ensureSameDoc(copy, stage);
      // Some WPS builds activate even a hidden copy. Only these two
      // documents may participate and all mutations use the captured copy.
      var active = getActiveDoc().doc;
      if (!sameDocument(active, source)) ensureSameDoc(active, stage);
    }
    try {
      checkCopy();
      try { copy.TrackRevisions = false; } catch (e) { }
      var inserted = false;
      if (xml) {
        checkCopy();
        try { copy.Content.InsertXML(xml); inserted = true; } catch (e) { }
      }
      if (!inserted) {
        checkCopy();
        var formatted = doc.Content.FormattedText;
        var content = copy.Content;
        checkCopy();
        content.FormattedText = formatted;
      }
      checkCopy();
      try { copy.TrackRevisions = false; } catch (e) { }
      if (targetOnly && copy.TrackRevisions) throw new Error('无法关闭副本修订。 / Copy is tracking changes.');
      try { copy.Bookmarks.ShowHidden = true; } catch (e) { }
      // FormattedText can omit hidden bookmarks. Without them an apparent
      // target-only export could still contain the entire source text.
      var copied = exportBookmarks(copy, targetOnly);
      if (names.length !== copied.length || names.some(function (n, i) { return n !== copied[i]; })) {
        throw bookmarkError();
      }
      checkCopy();
      setVisibility(copy, 'bilingual', checkCopy);
      if (targetOnly) {
        var plan = buildSafeDeletePlan(copy, ORIG_PREFIX, TR_PREFIX);
        if (plan.length * 2 !== names.length) throw bookmarkError();
        executeDeletePlan(copy, plan, checkCopy, true);
      }
      names.forEach(function (name) {
        if (!copy.Bookmarks.Exists(name)) return;
        var bm = copy.Bookmarks.Item(name);
        checkCopy();
        bm.Delete();
      });
      if (exportBookmarks(copy, false).length) throw bookmarkError();
      // A cancelled or failed save must not trigger a second save attempt.
      var useSaveAs2 = typeof copy.SaveAs2 === 'function';
      checkCopy();
      if (useSaveAs2) copy.SaveAs2(targetPath, 16);
      else copy.SaveAs(targetPath, 16);
    } finally {
      copy.Close(false);
    }
    return { ok: true, path: targetPath };
  }

  function scanShapeRecursive(shp, prefix, pushUnit) {
    try {
      if (shp.GroupItems && Number(shp.GroupItems.Count) > 0) {
        var gc = Number(shp.GroupItems.Count);
        for (var gi = 1; gi <= gc; gi++) {
          try {
            scanShapeRecursive(shp.GroupItems.Item(gi), prefix + 'g' + gi + '_', pushUnit);
          } catch (e) { }
        }
        return;
      }
    } catch (e) { }
    try {
      if (shp.TextFrame && shp.TextFrame.HasText) {
        var tr = shp.TextFrame.TextRange;
        var pc = Number(tr.Paragraphs.Count);
        for (var tp = 1; tp <= pc; tp++) {
          pushUnit('tb_' + prefix + '_' + tp, 'textbox', '文本框 #' + prefix, tr.Paragraphs.Item(tp).Range);
        }
      }
    } catch (e) { }
  }

  function invoke(method, params, batch) {
    params = params || {};
    if (method === 'secrets.load') {
      try {
        var raw = localStorage.getItem('dt_wps_config');
        return { data: raw ? JSON.parse(raw) : null, status: raw ? 'ok' : 'missing' };
      } catch (e) { return { data: null, status: 'corrupt' }; }
    }
    if (method === 'secrets.save') {
      try { localStorage.setItem('dt_wps_config', JSON.stringify(params.data)); } catch (e) { }
      return { ok: true };
    }

    // A batch can finish after its last document was closed. The undo record
    // belongs to the application and must be balanced without an active file.
    if (method === 'doc.endUndoGroup') {
      if (explicitUndoDepth > 0 && --explicitUndoDepth === 0) {
        try { getApp().UndoRecord.EndCustomRecord(); } catch (e) { }
      }
      return { ok: true };
    }

    // A failed rescan must expire old units too, even if there is no active
    // document or the batch is rejected before we read the first paragraph.
    var generation;
    if (method === 'doc.scanUnits') {
      generation = ++scanGeneration;
      unitMap = Object.create(null);
      scannedDocument = null;
    }
    var ctx = getBatchDoc(batch);
    var app = ctx.app;
    var doc = ctx.doc;

    if (method === 'doc.checkWritable') {
      if (batch && !batch.target) batch.target = identifyDocument(doc);
      if (params.retryUnitId) {
        ensureSameDoc(doc, scannedDocument);
        if (!unitMap[params.retryUnitId]) throw new Error('段落已失效，请重新扫描。 / Paragraph expired. Rescan the document.');
        if (batch) batch.generation = scanGeneration;
      }
      return checkWritable(app, doc);
    }

    if (method === 'doc.beginUndoGroup') {
      var label = String(params.label || params.name || '文档批量翻译');
      try {
        if (explicitUndoDepth === 0 && app.UndoRecord && typeof app.UndoRecord.StartCustomRecord === 'function') {
          app.UndoRecord.StartCustomRecord(label);
        }
        explicitUndoDepth++;
      } catch (e) { }
      return { ok: true };
    }

    if (method === 'doc.scanUnits') {
      var nextMap = Object.create(null);
      var target = identifyDocument(doc);
      function finishScan() {
        getBatchDoc(batch, target);
        if (generation !== scanGeneration) throw new Error('扫描已过期，请重试。 / Scan expired. Please retry.');
        unitMap = nextMap;
        scannedDocument = target;
        if (batch) batch.generation = generation;
        return { units: units };
      }
      var trList = getBookmarks(doc, TR_PREFIX).map(function (b) {
        return { id: String(b.Name).slice(TR_PREFIX.length), st: Number(b.Range.StoryType), s: Number(b.Range.Start), e: Number(b.Range.End) };
      });
      var trIds = Object.create(null);
      trList.forEach(function (x) { trIds[x.id] = true; });
      var origList = getBookmarks(doc, ORIG_PREFIX).map(function (b) {
        return { id: String(b.Name).slice(ORIG_PREFIX.length), st: Number(b.Range.StoryType), s: Number(b.Range.Start) };
      });

      function isTr(rng) {
        var st = Number(rng.StoryType), s = Number(rng.Start), e = Number(rng.End);
        return trList.some(function (t) { return t.st === st && s >= t.s && s < t.e && e <= t.e + 2; });
      }
      function isDone(rng) {
        var st = Number(rng.StoryType), s = Number(rng.Start);
        return origList.some(function (o) { return trIds[o.id] && o.st === st && Math.abs(o.s - s) <= 1; });
      }

      var units = [];
      var incRuns = params.includeRuns !== false;
      function pushUnit(id, storyType, label, rng) {
        if (isTr(rng)) return;
        var raw = String(rng.Text || '');
        var text = cleanText(raw);
        if (!text) return;
        id = generation + '_' + id;
        nextMap[id] = { range: rng.Duplicate, source: raw };
        units.push({
          id: id, storyType: storyType, locationLabel: label, text: text,
          alreadyTranslated: isDone(rng),
          runs: incRuns ? extractRuns(rng, text.length) : []
        });
      }

      if (params.selectionOnly) {
        var selection = app.Selection;
        getBatchDoc(batch, target);
        for (var sp = 1; sp <= selection.Paragraphs.Count; sp++)
          pushUnit('sel_' + sp, 'selection', '选区 P' + sp, selection.Paragraphs.Item(sp).Range);
        return finishScan();
      }

      if (params.body !== false) {
        var bIdx = 0;
        for (var i = 1; i <= doc.Paragraphs.Count; i++) {
          var pr = doc.Paragraphs.Item(i).Range;
          var inTbl = false;
          try { inTbl = !!pr.Information(12); } catch (e) { }
          if (inTbl) continue;
          bIdx++;
          pushUnit('body_' + i, 'body', '正文 P' + bIdx, pr);
        }
      }
      if (params.tables !== false) {
        try {
          for (var t = 1; t <= doc.Tables.Count; t++) {
            var tbl = doc.Tables.Item(t);
            var cells = tbl.Range.Cells;
            for (var ci = 1; ci <= cells.Count; ci++) {
              var cell;
              try { cell = cells.Item(ci); } catch (e) { continue; }
              var r = 0, c = 0;
              try { r = Number(cell.RowIndex); c = Number(cell.ColumnIndex); } catch (e) { }
              for (var cp = 1; cp <= cell.Range.Paragraphs.Count; cp++)
                pushUnit('tbl_' + t + '_' + ci + '_' + r + '_' + c + '_' + cp, 'table', '表' + t + ' R' + r + 'C' + c, cell.Range.Paragraphs.Item(cp).Range);
            }
          }
        } catch (e) { }
      }
      if (params.headers || params.footers) {
        try {
          for (var s = 1; s <= doc.Sections.Count; s++) {
            var sec = doc.Sections.Item(s);
            for (var hi = 1; hi <= 3; hi++) {
              if (params.headers) {
                try {
                  var h = sec.Headers.Item(hi);
                  if (h.Exists && (s === 1 || !h.LinkToPrevious)) for (var hp = 1; hp <= h.Range.Paragraphs.Count; hp++) pushUnit('hdr_' + s + '_' + hi + '_' + hp, 'header', '页眉 S' + s, h.Range.Paragraphs.Item(hp).Range);
                } catch (e) { }
              }
              if (params.footers) {
                try {
                  var f = sec.Footers.Item(hi);
                  if (f.Exists && (s === 1 || !f.LinkToPrevious)) for (var fp = 1; fp <= f.Range.Paragraphs.Count; fp++) pushUnit('ftr_' + s + '_' + hi + '_' + fp, 'footer', '页脚 S' + s, f.Range.Paragraphs.Item(fp).Range);
                } catch (e) { }
              }
            }
          }
        } catch (e) { }
      }
      if (params.textBoxes !== false) {
        try {
          for (var sh = 1; sh <= doc.Shapes.Count; sh++) {
            scanShapeRecursive(doc.Shapes.Item(sh), String(sh), pushUnit);
          }
        } catch (e) { }
      }
      if (params.footnotes) {
        try {
          for (var fn = 1; fn <= doc.Footnotes.Count; fn++) {
            var fObj = doc.Footnotes.Item(fn);
            for (var fnp = 1; fnp <= fObj.Range.Paragraphs.Count; fnp++) pushUnit('fn_' + fn + '_' + fnp, 'footnote', '脚注 #' + fn, fObj.Range.Paragraphs.Item(fnp).Range);
          }
        } catch (e) { }
        try {
          for (var en = 1; en <= doc.Endnotes.Count; en++) {
            var eObj = doc.Endnotes.Item(en);
            for (var enp = 1; enp <= eObj.Range.Paragraphs.Count; enp++) pushUnit('en_' + en + '_' + enp, 'endnote', '尾注 #' + en, eObj.Range.Paragraphs.Item(enp).Range);
          }
        } catch (e) { }
      }
      return finishScan();
    }

    if (method === 'doc.selectUnit') {
      ensureSameDoc(doc, scannedDocument);
      var targetRng = unitMap[params.unitId] && unitMap[params.unitId].range;
      if (!targetRng) return { ok: false };
      try {
        var st = Number(targetRng.StoryType);
        if (st >= 6 && st <= 11) {
          try { app.ActiveWindow.ActivePane.View.SeekView = (st === 6 || st === 8 || st === 10) ? 9 : 10; } catch (eSeek) { }
        } else {
          try { if (Number(app.ActiveWindow.ActivePane.View.SeekView) !== 0) app.ActiveWindow.ActivePane.View.SeekView = 0; } catch (eSeek2) { }
        }
        ensureSameDoc(getActiveDoc().doc, scannedDocument);
        if (!unitMap[params.unitId]) return { ok: false };
        targetRng.Select();
        app.ActiveWindow.ScrollIntoView(targetRng, true);
        return { ok: true };
      } catch (e) { return { ok: false }; }
    }

    if (method === 'doc.applyTranslation') {
      var scanned = scannedDocument;
      ensureSameDoc(doc, scanned);
      ensureWritableDoc(app, doc);
      var unit = unitMap[params.unitId];
      var pl = params.payload || {};
      if (!unit || !String(pl.translatedText || '').trim()) return { ok: false };
      var origRng = unit.range;
      var raw = String(origRng.Text || '');
      if (raw !== unit.source) {
        throw sourceChanged();
      }

      return withDocBatch(app, doc, '写入段落译文', function () {
        var text = sanitizeParagraphText(pl.translatedText);
        var fmt = captureFmt(origRng);
        var isCellEnd = raw.length > 0 && raw.charCodeAt(raw.length - 1) === 7;
        var origStart = Number(origRng.Start);
        var origEnd = Number(origRng.End);
        var insPos = origEnd;
        if (raw.endsWith('\r') || raw.indexOf('\x07') !== -1) {
          var endProbe = origRng.Duplicate;
          trimRangeEnd(endProbe, raw);
          insPos = Number(endProbe.End);
        }
        if (insPos < origStart) insPos = origStart;
        var cleanLen = insPos - origStart;
        var tagId = Date.now().toString(36) + Math.floor(Math.random() * 10000).toString(36);

        function checkWrite() {
          // SetRange and the tracking toggle can both dispatch host events.
          ensureWritableDoc(app, doc);
          if (String(origRng.Text || '') !== raw ||
              Number(origRng.Start) !== origStart || Number(origRng.End) !== origEnd) {
            throw sourceChanged();
          }
          getBatchDoc(batch, scanned);
          if (scannedDocument !== scanned || unitMap[params.unitId] !== unit) {
            throw new Error('扫描已过期，请重试。 / Scan expired. Please retry.');
          }
        }

        if (pl.placement === 'replace') {
          var rRng = origRng.Duplicate;
          rRng.SetRange(origStart, insPos);
          checkWrite();
          rRng.Text = text;
          if (pl.visualStyle === 'color') try { rRng.Font.Color = hexToWordColor(pl.translationColor); } catch (e) { }
          else if (pl.visualStyle === 'highlight') try { rRng.HighlightColorIndex = nameToHl(pl.highlightColor); } catch (e) { }
          applyInlineSpans(rRng, pl.styledSpans, text.length, pl.baseStyle, pl.visualStyle);
          return { ok: true };
        }

        if (pl.placement === 'above') {
          var ab = origRng.Duplicate;
          ab.SetRange(origStart, origStart);
          checkWrite();
          ab.Text = text + '\r';
          var abTxt = origRng.Duplicate; abTxt.SetRange(origStart, origStart + text.length);
          var abPara = origRng.Duplicate; abPara.SetRange(origStart, origStart + text.length + 1);
          applyFmt(abTxt, abPara, fmt, pl.stripNumbering !== false);
          if (pl.visualStyle === 'color') try { abTxt.Font.Color = hexToWordColor(pl.translationColor); } catch (e) { }
          else if (pl.visualStyle === 'highlight') try { abTxt.HighlightColorIndex = nameToHl(pl.highlightColor); } catch (e) { }
          applyInlineSpans(abTxt, pl.styledSpans, text.length, pl.baseStyle, pl.visualStyle);
          var newOrig = origRng.Duplicate; newOrig.SetRange(origStart + text.length + 1, origStart + text.length + 1 + cleanLen + (isCellEnd ? 0 : 1));
          try { doc.Bookmarks.Add(TR_PREFIX + tagId, abPara); } catch (e) { }
          try { doc.Bookmarks.Add(ORIG_PREFIX + tagId, newOrig); } catch (e) { }
          return { ok: true };
        }

        // Default: below
        var ins = origRng.Duplicate;
        ins.SetRange(insPos, insPos);
        checkWrite();
        ins.Text = '\r' + text;

        var trStart = insPos + 1;
        var trEnd = trStart + text.length;
        var trTxt = origRng.Duplicate; trTxt.SetRange(trStart, trEnd);
        var trFull = origRng.Duplicate; trFull.SetRange(trStart, trEnd + (isCellEnd ? 0 : 1));

        applyFmt(trTxt, trFull, fmt, pl.stripNumbering !== false);
        if (pl.visualStyle === 'color') try { trTxt.Font.Color = hexToWordColor(pl.translationColor); } catch (e) { }
        else if (pl.visualStyle === 'highlight') try { trTxt.HighlightColorIndex = nameToHl(pl.highlightColor); } catch (e) { }
        applyInlineSpans(trTxt, pl.styledSpans, text.length, pl.baseStyle, pl.visualStyle);

        var origTrack = origRng.Duplicate; origTrack.SetRange(origStart, insPos + 1);
        try { doc.Bookmarks.Add(ORIG_PREFIX + tagId, origTrack); } catch (e) { }
        try { doc.Bookmarks.Add(TR_PREFIX + tagId, trFull); } catch (e) { }
        return { ok: true };
      });
    }

    if (method === 'doc.setViewMode') {
      var viewTarget = identifyDocument(doc);
      function checkView() {
        ensureWritableDoc(app, doc);
        getBatchDoc(batch, viewTarget);
      }
      checkView();
      return withDocBatch(app, doc, '切换双语视图', function () {
        var mode = params.mode || 'bilingual';
        checkView();
        setVisibility(doc, mode, checkView);
        var view;
        try { view = app.ActiveWindow.View; } catch (e) { }
        checkView();
        if (view) {
          try { view.ShowHiddenText = false; } catch (e) { }
          checkView();
          if (mode !== 'bilingual') {
            try { view.ShowAll = false; } catch (e) { }
            checkView();
          }
        }
        return { ok: true, mode: mode };
      });
    }

    if (method === 'doc.restoreOriginal') {
      var restoreTarget = identifyDocument(doc);
      function checkRestore() {
        ensureWritableDoc(app, doc);
        getBatchDoc(batch, restoreTarget);
      }
      checkRestore();
      // Pre-probe safe deletion ranges BEFORE UndoRecord & mutations (WPS crash safety)
      var plan = buildSafeDeletePlan(doc, TR_PREFIX, ORIG_PREFIX);
      checkRestore();
      return withDocBatch(app, doc, '一键还原原文', function () {
        var prevShow = false;
        try { prevShow = !!doc.Bookmarks.ShowHidden; doc.Bookmarks.ShowHidden = true; } catch (e) { }
        try {
          checkRestore();
          // Leave the current view intact if the deletion is refused.
          var removed = executeDeletePlan(doc, plan, checkRestore);
          getBookmarks(doc, ORIG_PREFIX).forEach(function (b) {
            var font = b.Range.Font;
            checkRestore();
            font.Hidden = 0;
          });
          getBookmarks(doc, ORIG_PREFIX).map(function (b) { return String(b.Name); }).forEach(function (n) {
            if (!doc.Bookmarks.Exists(n)) return;
            var bm = doc.Bookmarks.Item(n);
            checkRestore();
            bm.Delete();
          });
          checkRestore();
          return { ok: true, removed: removed };
        } finally {
          try { doc.Bookmarks.ShowHidden = prevShow; } catch (e) { }
        }
      });
    }

    if (method === 'doc.exportCopy') return exportCopy(app, doc, params.mode, batch);

    if (method === 'doc.getSelectionText') {
      var selTxt = '';
      var selectionDoc = identifyDocument(doc);
      try {
        if (Number(app.Selection.End) > Number(app.Selection.Start)) {
          selTxt = cleanText(app.Selection.Text);
        }
      } catch (e) { selTxt = ''; }
      getBatchDoc(batch, selectionDoc);
      return { text: selTxt };
    }

    if (method === 'doc.insertAtCursor') {
      var insertDoc = identifyDocument(doc);
      ensureWritableDoc(app, doc);
      if (params.text) {
        var cursor = app.Selection.Range.Duplicate;
        cursor.Collapse(0);
        return withDocBatch(app, doc, '插入译文', function () {
          ensureWritableDoc(app, doc);
          getBatchDoc(batch, insertDoc);
          cursor.Text = sanitizeParagraphText(params.text);
          try { ensureSameDoc(getActiveDoc().doc, insertDoc); cursor.Collapse(0); cursor.Select(); } catch (e) { }
          return { ok: true };
        });
      }
      return { ok: true };
    }

    if (method === 'doc.replaceSelection') {
      var originalDoc = identifyDocument(doc);
      ensureWritableDoc(app, doc);
      var sel = app.Selection;
      if (Number(sel.End) <= Number(sel.Start)) {
        throw new Error('请先在文档中选中要替换的文本 / Please select text in the document first.');
      }
      var selected = sel.Range.Duplicate;
      trimRangeEnd(selected, String(selected.Text || ''));
      var selectedText = String(selected.Text || '');
      return withDocBatch(app, doc, '替换选中译文', function () {
        ensureWritableDoc(app, doc);
        if (String(selected.Text || '') !== selectedText) {
          throw sourceChanged();
        }
        getBatchDoc(batch, originalDoc);
        selected.Text = sanitizeParagraphText(params.text || '');
        try { ensureSameDoc(getActiveDoc().doc, originalDoc); selected.Select(); } catch (e) { }
        return { ok: true };
      });
    }

    return { ok: true };
  }

  root.WpsTranslateHost = {
    invoke: invoke,
    checkBatchRequest: checkBatchRequest,
    captureDocument: function () { return identifyDocument(getActiveDoc().doc); },
    activeDocumentId: function () { return documentId(getActiveDoc().doc); }
  };
})(typeof globalThis !== 'undefined' ? globalThis : window);
