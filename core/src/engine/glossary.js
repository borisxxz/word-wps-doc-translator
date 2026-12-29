(function (root, factory) {
  if (typeof module === 'object' && module.exports) {
    module.exports = factory();
  } else {
    root.DocTranslatorGlossary = factory();
  }
})(typeof globalThis !== 'undefined' ? globalThis : this, function () {
  'use strict';

  function splitCsvTwoCols(line) {
    var fields = [], cur = '', inQuotes = false, sawComma = false;
    for (var i = 0; i < line.length; i++) {
      var ch = line[i];
      if (inQuotes) {
        if (ch === '"') {
          if (line[i + 1] === '"') { cur += '"'; i++; }
          else inQuotes = false;
        } else {
          cur += ch;
        }
      } else if (ch === '"' && !cur.trim()) {
        cur = ''; inQuotes = true;
      } else if (ch === ',') {
        sawComma = true; fields.push(cur.trim()); cur = '';
      } else {
        cur += ch;
      }
    }
    fields.push(cur.trim());
    return (sawComma && fields.length >= 2) ? [fields[0], fields[1]] : null;
  }

  function parseGlossaryText(raw) {
    var entries = [];
    var lines = String(raw || '').split(/\r?\n/);
    for (var i = 0; i < lines.length; i++) {
      var line = lines[i].trim();
      if (!line || line.startsWith('#')) continue;
      var parts = null;
      var idx;
      if ((idx = line.indexOf('\t')) !== -1) parts = [line.slice(0, idx), line.slice(idx + 1)];
      else if ((idx = line.indexOf('=>')) !== -1) parts = [line.slice(0, idx), line.slice(idx + 2)];
      else if ((idx = line.indexOf('=')) !== -1) parts = [line.slice(0, idx), line.slice(idx + 1)];
      else parts = splitCsvTwoCols(line);
      if (!parts || parts.length < 2) continue;
      var src = String(parts[0]).trim().replace(/^"+|"+$/g, '');
      var tgt = String(parts[1]).trim().replace(/^"+|"+$/g, '');
      if (src && tgt) entries.push({ source: src, target: tgt });
    }
    return entries;
  }

  function serializeGlossaryCsv(entries) {
    return (entries || []).map(function (e) {
      return '"' + String(e.source || '').replace(/"/g, '""') + '","' + String(e.target || '').replace(/"/g, '""') + '"';
    }).join('\r\n');
  }

  function isAsciiWord(ch) { return !!ch && /[A-Za-z0-9_]/.test(ch); }

  function containsWithBoundary(hayLower, needleLower) {
    if (!needleLower) return false;
    var checkL = isAsciiWord(needleLower[0]);
    var checkR = isAsciiWord(needleLower[needleLower.length - 1]);
    var pos = 0;
    while (pos <= hayLower.length - needleLower.length) {
      var idx = hayLower.indexOf(needleLower, pos);
      if (idx === -1) return false;
      var end = idx + needleLower.length;
      var lOk = !checkL || idx === 0 || !isAsciiWord(hayLower[idx - 1]);
      var rOk = !checkR || end >= hayLower.length || !isAsciiWord(hayLower[end]);
      if (lOk && rOk) return true;
      pos = idx + 1;
    }
    return false;
  }

  function matchRelevantTerms(text, entries) {
    if (!text || !Array.isArray(entries) || entries.length === 0) return [];
    var lowerText = text.toLowerCase();
    var hits = [];
    for (var i = 0; i < entries.length; i++) {
      var e = entries[i];
      if (!e || !e.source || !e.target) continue;
      if (containsWithBoundary(lowerText, String(e.source).toLowerCase())) hits.push(e);
    }
    hits.sort(function (a, b) { return String(b.source).length - String(a.source).length; });
    return hits;
  }

  function formatGlossaryPrompt(matchedTerms) {
    if (!matchedTerms || matchedTerms.length === 0) return '';
    var lines = matchedTerms.map(function (t) { return '- ' + t.source + ' => ' + t.target; });
    return 'Mandatory terminology glossary (use these exact translations):\n' + lines.join('\n');
  }

  function xmlEscAttr(s) {
    return String(s || '').replace(/&/g, '&amp;').replace(/"/g, '&quot;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
  }
  function xmlEscBody(s) {
    return String(s || '').replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
  }

  function prepareMtGlossary(taggedText, matchedTerms, providerType, sourceLang, targetLang) {
    if (!taggedText || !matchedTerms || matchedTerms.length === 0) {
      return { text: taggedText || '', replacements: [], usedMarkup: false };
    }
    var sorted = matchedTerms.slice().sort(function (a, b) { return String(b.source).length - String(a.source).length; });
    var srcL = String(sourceLang || '').toLowerCase();
    var tgtL = String(targetLang || '').toLowerCase();
    var useMsDict = providerType === 'microsoft' && srcL && srcL !== 'auto' && (srcL === 'en' || tgtL === 'en');
    var useDeeplG = providerType === 'deepl';
    var useHtmlNoTr = (providerType === 'microsoft-free' || providerType === 'google' || providerType === 'microsoft') && !useMsDict;

    var replacements = [];
    var seq = 0;
    function nextTok() {
      while (true) {
        seq++;
        var tok = 'XGL' + ('000' + seq).slice(-3) + 'X';
        if (taggedText.indexOf(tok) === -1) return tok;
      }
    }

    var out = '';
    var usedMarkup = false;
    var i = 0;
    var lowerAll = taggedText.toLowerCase();
    while (i < taggedText.length) {
      if (taggedText[i] === '<') {
        var tagM = taggedText.slice(i).match(/^<\/?s\d+>/i);
        if (tagM) {
          out += tagM[0];
          i += tagM[0].length;
          continue;
        }
      }
      var matched = null;
      for (var k = 0; k < sorted.length; k++) {
        var entry = sorted[k];
        var srcLower = String(entry.source).toLowerCase();
        if (!srcLower) continue;
        if (lowerAll.startsWith(srcLower, i)) {
          var end = i + srcLower.length;
          var lOk = !isAsciiWord(srcLower[0]) || i === 0 || !isAsciiWord(taggedText[i - 1]);
          var rOk = !isAsciiWord(srcLower[srcLower.length - 1]) || end >= taggedText.length || !isAsciiWord(taggedText[end]);
          if (lOk && rOk) { matched = { entry: entry, end: end }; break; }
        }
      }
      if (matched) {
        var origSlice = taggedText.slice(i, matched.end);
        if (useMsDict) {
          out += '<mstrans:dictionary translation="' + xmlEscAttr(matched.entry.target) + '">' + xmlEscBody(origSlice) + '</mstrans:dictionary>';
          usedMarkup = true;
        } else {
          var tok = nextTok();
          replacements.push({ token: tok, source: origSlice, target: matched.entry.target });
          if (useDeeplG) { out += '<g>' + tok + '</g>'; usedMarkup = true; }
          else if (useHtmlNoTr) { out += '<span class="notranslate">' + tok + '</span>'; usedMarkup = true; }
          else out += tok;
        }
        i = matched.end;
      } else {
        out += taggedText[i++];
      }
    }
    return { text: out, replacements: replacements, usedMarkup: usedMarkup };
  }

  function restoreMtGlossary(translated, replacements) {
    if (!replacements || replacements.length === 0) return { text: translated || '', missingCount: 0 };
    var cur = String(translated || '')
      .replace(/<\/?g>/gi, '')
      .replace(/<span[^>]*notranslate[^>]*>([\s\S]*?)<\/span>/gi, '$1');
    var missing = 0;
    for (var i = 0; i < replacements.length; i++) {
      var rep = replacements[i];
      var pat = rep.token.split('').map(function (c) { return c.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'); }).join('\\s*');
      var re = new RegExp(pat, 'i');
      if (re.test(cur)) {
        cur = cur.replace(re, function () { return rep.target; });
      } else {
        missing++;
      }
    }
    return { text: cur, missingCount: missing };
  }

  return {
    parseGlossaryText: parseGlossaryText,
    serializeGlossaryCsv: serializeGlossaryCsv,
    matchRelevantTerms: matchRelevantTerms,
    formatGlossaryPrompt: formatGlossaryPrompt,
    prepareMtGlossary: prepareMtGlossary,
    restoreMtGlossary: restoreMtGlossary
  };
});
