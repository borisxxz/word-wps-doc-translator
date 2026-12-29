(function (root, factory) {
  if (typeof module === 'object' && module.exports) {
    module.exports = factory();
  } else {
    root.DocTranslatorChunker = factory();
  }
})(typeof globalThis !== 'undefined' ? globalThis : this, function () {
  'use strict';

  var ABBREV = { fig: 1, eq: 1, ref: 1, sec: 1, ch: 1, no: 1, vol: 1, pp: 1, dr: 1, mr: 1, mrs: 1, ms: 1, prof: 1, inc: 1, ltd: 1, co: 1, vs: 1, etc: 1, al: 1, 'e.g': 1, 'i.e': 1, st: 1 };

  function getBudget(providerType) {
    if (providerType === 'baidu') return { max: 4800, utf8: true };
    if (providerType === 'tencent') return { max: 1600, utf8: false };
    if (providerType === 'microsoft-free') return { max: 2500, utf8: false };
    if (providerType === 'microsoft') return { max: 4500, utf8: false };
    if (providerType === 'deepl') return { max: 8000, utf8: false };
    return { max: 4000, utf8: false };
  }

  function measureLen(s, utf8) {
    if (!utf8) return s.length;
    var n = 0;
    for (var i = 0; i < s.length; i++) {
      var c = s.charCodeAt(i);
      if (c < 0x80) n += 1;
      else if (c < 0x800) n += 2;
      else if (c >= 0xd800 && c <= 0xdbff && i + 1 < s.length) { n += 4; i++; }
      else n += 3;
    }
    return n;
  }

  function isAbbrevOrDecimalDot(text, dotPos) {
    var prev = dotPos > 0 ? text[dotPos - 1] : '';
    var next = dotPos + 1 < text.length ? text[dotPos + 1] : '';
    if (/\d/.test(prev) && /\d/.test(next)) return true;
    if (next === '.') return true;
    var j = dotPos - 1;
    while (j >= 0 && /[A-Za-z.]/.test(text[j])) j--;
    var tok = text.slice(j + 1, dotPos).toLowerCase();
    return !!ABBREV[tok];
  }

  function tokenizeAtoms(text) {
    var atoms = [];
    var i = 0;
    while (i < text.length) {
      var rest = text.slice(i);
      if (text[i] === '<') {
        var pm = rest.match(/^(?:<mstrans:dictionary[^>]*>[\s\S]*?<\/mstrans:dictionary>|<span[^>]*notranslate[^>]*>[\s\S]*?<\/span>|<g>[\s\S]*?<\/g>)/i);
        if (pm) { atoms.push({ kind: 'prot', raw: pm[0], off: i }); i += pm[0].length; continue; }
        var sm = rest.match(/^<(\/?)s(\d+)>/i);
        if (sm) {
          atoms.push({ kind: sm[1] ? 'close' : 'open', raw: sm[0], id: sm[2], off: i });
          i += sm[0].length; continue;
        }
      }
      var gm = rest.match(/^XGL\d+X/);
      if (gm) { atoms.push({ kind: 'prot', raw: gm[0], off: i }); i += gm[0].length; continue; }
      var cp = text.codePointAt(i);
      var step = cp > 0xFFFF ? 2 : 1;
      var ch = text.slice(i, i + step);
      atoms.push({ kind: 'char', raw: ch, ch: ch, off: i });
      i += step;
    }
    return atoms;
  }

  function splitParagraphChunks(taggedText, providerType) {
    var text = String(taggedText || '');
    var budget = getBudget(providerType);
    if (measureLen(text, budget.utf8) <= budget.max) return [text];

    var atoms = tokenizeAtoms(text);
    var chunks = [];
    var openStack = [];
    var pos = 0;

    while (pos < atoms.length) {
      var prefix = openStack.map(function (id) { return '<s' + id + '>'; }).join('');
      var limit = Math.max(200, budget.max - measureLen(prefix, budget.utf8) - 64);
      var acc = 0, end = pos;
      var bestNl = -1, bestSent = -1, bestClause = -1, bestSpace = -1;
      var minGood = Math.floor(limit / 3);

      while (end < atoms.length) {
        var cost = measureLen(atoms[end].raw, budget.utf8);
        if (acc + cost > limit && end > pos) break;
        acc += cost;
        if (acc >= minGood && atoms[end].kind === 'char') {
          var ch = atoms[end].ch;
          if (ch === '\v' || ch === '\n') bestNl = end + 1;
          else if ('。！？!?；;'.indexOf(ch) !== -1) bestSent = end + 1;
          else if (ch === '.' && !isAbbrevOrDecimalDot(text, atoms[end].off)) bestSent = end + 1;
          else if ('，,、：:'.indexOf(ch) !== -1) bestClause = end + 1;
          else if (ch === ' ' || ch === '\t') bestSpace = end + 1;
        }
        end++;
      }

      var cut = end >= atoms.length
        ? atoms.length
        : (bestNl !== -1 ? bestNl : (bestSent !== -1 ? bestSent : (bestClause !== -1 ? bestClause : (bestSpace !== -1 ? bestSpace : Math.max(pos + 1, end)))));

      var body = prefix;
      for (var k = pos; k < cut; k++) {
        var a = atoms[k];
        body += a.raw;
        if (a.kind === 'open') openStack.push(a.id);
        else if (a.kind === 'close') {
          for (var si = openStack.length - 1; si >= 0; si--) {
            if (openStack[si] === a.id) { openStack.splice(si, 1); break; }
          }
        }
      }
      for (var r = openStack.length - 1; r >= 0; r--) body += '</s' + openStack[r] + '>';
      if (body.trim()) chunks.push(body);
      pos = cut;
    }

    return chunks.length ? chunks : [text];
  }

  return { splitParagraphChunks: splitParagraphChunks };
});
