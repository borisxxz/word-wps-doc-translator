(function (root, factory) {
  if (typeof module === 'object' && module.exports) {
    module.exports = factory();
  } else {
    root.DocTranslatorInlineTags = factory();
  }
})(typeof globalThis !== 'undefined' ? globalThis : this, function () {
  'use strict';

  function styleSignature(run) {
    return [
      run.bold ? '1' : '0',
      run.italic ? '1' : '0',
      run.underline ? '1' : '0',
      run.superscript ? '1' : '0',
      run.subscript ? '1' : '0',
      String(run.color || 'AUTO').toUpperCase(),
      String(run.highlight || 'none').toLowerCase()
    ].join('|');
  }

  function extractStyleProps(run) {
    return {
      bold: !!run.bold,
      italic: !!run.italic,
      underline: !!run.underline,
      superscript: !!run.superscript,
      subscript: !!run.subscript,
      color: run.color || 'AUTO',
      highlight: run.highlight || 'none',
      fontName: run.fontName || '',
      fontSize: run.fontSize || 0
    };
  }

  function unescapeHtmlEntitiesFull(s) {
    if (!s || s.indexOf('&') === -1) return String(s || '');
    return String(s).replace(/&(#x[0-9a-fA-F]+|#\d+|lt|gt|amp|quot|apos|nbsp);/g, function (m, ent) {
      if (ent === 'lt') return '<';
      if (ent === 'gt') return '>';
      if (ent === 'amp') return '&';
      if (ent === 'quot') return '"';
      if (ent === 'apos') return "'";
      if (ent === 'nbsp') return '\u00A0';
      if (ent[0] === '#') {
        var cp = (ent[1] === 'x' || ent[1] === 'X') ? parseInt(ent.slice(2), 16) : parseInt(ent.slice(1), 10);
        if (!isNaN(cp) && cp > 0 && cp <= 0x10FFFF) {
          try { return String.fromCodePoint(cp); } catch (e) { return m; }
        }
      }
      return m;
    });
  }

  function encodeInlineStyles(text, runs) {
    if (!text || !Array.isArray(runs) || runs.length <= 1) {
      return {
        hasInlineStyles: false,
        taggedText: text || '',
        baseStyle: runs && runs[0] ? extractStyleProps(runs[0]) : null,
        styleMap: {}
      };
    }

    var sorted = runs.filter(function (r) { return r && r.end > r.start; }).slice().sort(function (a, b) { return a.start - b.start; });
    var merged = [];
    var maxEnd = 0;
    for (var i = 0; i < sorted.length; i++) {
      var r = sorted[i];
      var s = Math.max(r.start, maxEnd);
      var e = Math.min(r.end, text.length);
      if (e <= s) continue;
      maxEnd = e;
      var sig = styleSignature(r);
      if (merged.length > 0 && merged[merged.length - 1].sig === sig && merged[merged.length - 1].end === s) {
        merged[merged.length - 1].end = e;
      } else {
        merged.push({ start: s, end: e, sig: sig, style: extractStyleProps(r) });
      }
    }

    // Merge identical styles bridged by whitespace-only run
    var coalesced = [];
    for (var ci = 0; ci < merged.length; ) {
      if (ci + 2 < merged.length && merged[ci].sig === merged[ci + 2].sig && !text.slice(merged[ci + 1].start, merged[ci + 1].end).trim()) {
        var comb = { start: merged[ci].start, end: merged[ci + 2].end, sig: merged[ci].sig, style: merged[ci].style };
        ci += 3;
        while (ci + 1 < merged.length && merged[ci + 1].sig === comb.sig && !text.slice(merged[ci].start, merged[ci].end).trim()) {
          comb.end = merged[ci + 1].end;
          ci += 2;
        }
        coalesced.push(comb);
      } else {
        coalesced.push(merged[ci++]);
      }
    }

    if (coalesced.length <= 1) {
      return {
        hasInlineStyles: false,
        taggedText: text,
        baseStyle: coalesced[0] ? coalesced[0].style : null,
        styleMap: {}
      };
    }

    var counts = Object.create(null);
    var bestSig = coalesced[0].sig;
    var bestLen = -1;
    var bestStyle = coalesced[0].style;
    for (var m = 0; m < coalesced.length; m++) {
      var item = coalesced[m];
      counts[item.sig] = (counts[item.sig] || 0) + (item.end - item.start);
      if (counts[item.sig] > bestLen) {
        bestLen = counts[item.sig];
        bestSig = item.sig;
        bestStyle = item.style;
      }
    }

    var sigToId = Object.create(null);
    var styleMap = Object.create(null);
    var nextId = 1;
    var out = '';
    var cursor = 0;

    for (var k = 0; k < coalesced.length; k++) {
      var seg = coalesced[k];
      if (seg.start > cursor) out += text.slice(cursor, seg.start);
      var chunk = text.slice(seg.start, seg.end);
      if (seg.sig === bestSig || !chunk.trim()) {
        out += chunk;
      } else {
        var leadM = chunk.match(/^\s*/);
        var trailM = chunk.match(/\s*$/);
        var lead = leadM ? leadM[0] : '';
        var trail = trailM ? trailM[0] : '';
        var core = chunk.slice(lead.length, chunk.length - trail.length);
        if (!sigToId[seg.sig]) {
          var id = String(nextId++);
          sigToId[seg.sig] = id;
          styleMap[id] = seg.style;
        }
        var tagId = sigToId[seg.sig];
        out += lead + '<s' + tagId + '>' + core + '</s' + tagId + '>' + trail;
      }
      cursor = seg.end;
    }
    if (cursor < text.length) out += text.slice(cursor);

    var hasTags = Object.keys(styleMap).length > 0;
    return {
      hasInlineStyles: hasTags,
      taggedText: hasTags ? out : text,
      baseStyle: bestStyle,
      styleMap: styleMap
    };
  }

  /**
   * Decodes <sN>...</sN> (tolerating full-width ＜S1＞ and spaces < s1 >) back to plainText + styledSpans.
   * When styleMap is empty, preserves literal <sN> in user text!
   */
  function decodeInlineStyles(translatedText, styleMap, unescapeHtml) {
    var raw = String(translatedText || '');
    if (!styleMap || Object.keys(styleMap).length === 0) {
      return { plainText: unescapeHtml ? unescapeHtmlEntitiesFull(raw) : raw, styledSpans: [] };
    }

    var tokenRe = /[<＜]\s*(\/?)\s*s\s*(\d+)\s*[>＞]/gi;
    var plain = '';
    var spans = [];
    var stack = [];
    var lastIdx = 0;
    var m;

    function pushText(seg) {
      if (!seg) return;
      plain += unescapeHtml ? unescapeHtmlEntitiesFull(seg) : seg;
    }

    while ((m = tokenRe.exec(raw)) !== null) {
      if (m.index > lastIdx) pushText(raw.slice(lastIdx, m.index));
      var isClose = m[1] === '/';
      var id = m[2];
      if (!isClose) {
        if (styleMap[id]) stack.push({ id: id, start: plain.length });
      } else {
        for (var si = stack.length - 1; si >= 0; si--) {
          if (stack[si].id === id) {
            var opened = stack.splice(si, 1)[0];
            if (plain.length > opened.start) {
              spans.push({ start: opened.start, end: plain.length, style: styleMap[id] });
            }
            break;
          }
        }
      }
      lastIdx = tokenRe.lastIndex;
    }
    if (lastIdx < raw.length) pushText(raw.slice(lastIdx));

    while (stack.length > 0) {
      var rem = stack.pop();
      if (plain.length > rem.start && styleMap[rem.id]) {
        spans.push({ start: rem.start, end: plain.length, style: styleMap[rem.id] });
      }
    }

    spans.sort(function (a, b) { return a.start - b.start || a.end - b.end; });
    var coalesced = [];
    for (var j = 0; j < spans.length; j++) {
      var sp = spans[j];
      if (coalesced.length > 0 && coalesced[coalesced.length - 1].end === sp.start &&
        styleSignature(coalesced[coalesced.length - 1].style) === styleSignature(sp.style)) {
        coalesced[coalesced.length - 1].end = sp.end;
      } else {
        coalesced.push(sp);
      }
    }
    return { plainText: plain, styledSpans: coalesced };
  }

  return {
    encodeInlineStyles: encodeInlineStyles,
    decodeInlineStyles: decodeInlineStyles,
    unescapeHtmlEntitiesFull: unescapeHtmlEntitiesFull
  };
});
