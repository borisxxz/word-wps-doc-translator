(function (root, factory) {
  if (typeof module === 'object' && module.exports) {
    module.exports = factory();
  } else {
    root.DocTranslatorSmartSkip = factory();
  }
})(typeof globalThis !== 'undefined' ? globalThis : this, function () {
  'use strict';

  var PURE_NON_TRANS_RE = /^[\s\d\uFF10-\uFF19\u2070-\u209F\u2190-\u21FF\u2200-\u22FF.,:;!?()[\]{}<>'"/\\|+=_*&^%$#@~`\-—–…·•¥€£￥℃%°±×÷≠≤≥²³¹µΩ（）【】《》，。：；、！？．－／％①-⑳Ⅰ-Ⅻ\uFFFC\u200B-\u200D\uFEFF]+$/;
  var URL_ONLY_RE = /^(?:https?:\/\/|www\.|mailto:)[^\s]+$/i;
  var EMAIL_ONLY_RE = /^[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}$/;
  var TC_SET = /[體國學點寫網軟電經對說為與於這個們會發實業關開無過還讓進從書車東風龍萬長門問間時機見氣飛馬鳥魚應該條約賠償違後裡麼復繫寶髮乾衝註誌著鬥闆彙儘籤曆檯颱麵週線準衛請確簽備錄報財務總監審執計畫專測維護統構設圖檔資儲運連傳協驗證權員帳號碼冊選顯隱換導譯語標數結郵話稱編額價稅論參獻題頁腳釋單邊紋顏劃齊縮樣綱層較併轉壓裝載級錯訊態評優調決範響議饋絕試繼暫閉]/;
  var OTHER_EURO = { der:1,die:1,das:1,und:1,ist:1,nicht:1,ein:1,eine:1,mit:1,les:1,des:1,est:1,une:1,dans:1,pour:1,avec:1,sont:1,mais:1,los:1,las:1,para:1,por:1,una:1,con:1,del:1,como:1,che:1,non:1,per:1,della:1,sono:1,het:1,van:1,een:1,voor:1 };
  var STRONG_EN = { the:1,and:1,with:1,'this':1,that:1,from:1,which:1,have:1,will:1,would:1,should:1,their:1,there:1,these:1,those:1,between:1,through:1,into:1,about:1 };
  var WEAK_EN = { is:1,are:1,was:1,were:1,of:1,to:1,'for':1,by:1,can:1,not:1,be:1,or:1,as:1,we:1,you:1 };
  var SHORT_EN_HEADINGS = /^(?:\d+[.)\-\s]+)?(abstract|overview|introduction|background|methodology|methods|results|discussion|conclusions?|references|bibliography|appendix|acknowledgements?|summary|contents)$/i;

  function isPathOrStandardCode(s) {
    if (/^[A-Za-z]:[\\/][^\s]+$/.test(s)) return true;
    if (/^\/[^\s]+\/[^\s]+$/.test(s)) return true;
    if (/^(?:ISO|ISBN|ISSN|GB\/T|GB|IEEE|RFC)[\s/][\w\-.:/ ]+$/i.test(s) && /\d/.test(s)) {
      var rest = s.replace(/^(?:ISO|ISBN|ISSN|GB\/T|GB|IEEE|RFC)[\s/]/i, '');
      var words = rest.split(/[^A-Za-z]+/).filter(Boolean);
      if (words.every(function (w) { return w.length <= 4; })) return true;
    }
    return false;
  }

  function countScripts(text) {
    var cjk = 0, kana = 0, hangul = 0, asciiLatin = 0, accentedLatin = 0, cyrillic = 0, arabic = 0, totalLetters = 0;
    for (var i = 0; i < text.length; i++) {
      var c = text.charCodeAt(i);
      if ((c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3400 && c <= 0x4DBF)) { cjk++; totalLetters++; }
      else if ((c >= 0x3040 && c <= 0x30FF)) { kana++; totalLetters++; }
      else if ((c >= 0xAC00 && c <= 0xD7AF)) { hangul++; totalLetters++; }
      else if ((c >= 0x0041 && c <= 0x005A) || (c >= 0x0061 && c <= 0x007A)) { asciiLatin++; totalLetters++; }
      else if ((c >= 0x00C0 && c <= 0x024F)) { accentedLatin++; totalLetters++; }
      else if ((c >= 0x0400 && c <= 0x04FF)) { cyrillic++; totalLetters++; }
      else if ((c >= 0x0600 && c <= 0x06FF)) { arabic++; totalLetters++; }
    }
    return { cjk: cjk, kana: kana, hangul: hangul, asciiLatin: asciiLatin, accentedLatin: accentedLatin, latin: asciiLatin + accentedLatin, cyrillic: cyrillic, arabic: arabic, totalLetters: totalLetters };
  }

  function isAlreadyTargetLang(text, targetLang, sourceLang) {
    if (!targetLang || targetLang === 'auto') return false;
    var tl = String(targetLang).toLowerCase();
    var sl = String(sourceLang || 'auto').toLowerCase();
    if (sl && sl !== 'auto' && sl !== tl) {
      var sameCjk = (sl.startsWith('zh') || sl.startsWith('ja')) && (tl.startsWith('zh') || tl.startsWith('ja'));
      var sameLat = /^(en|fr|de|es|pt)$/.test(sl) && /^(en|fr|de|es|pt)$/.test(tl);
      if (sameCjk || sameLat) return false;
    }

    var s = countScripts(text);
    if (s.totalLetters < 4) return false;

    if (tl === 'zh-cn') {
      if (TC_SET.test(text)) return false;
      return (s.cjk / s.totalLetters) >= 0.78 && s.kana === 0 && s.hangul === 0;
    }
    if (tl === 'zh-tw') return false;
    if (tl.startsWith('en')) {
      if (s.accentedLatin > 0 || s.cjk > 0 || s.kana > 0 || s.hangul > 0 || (s.asciiLatin / s.totalLetters) < 0.90) return false;
      if (SHORT_EN_HEADINGS.test(text.trim())) return true;
      var words = text.toLowerCase().split(/[^a-z']+/).filter(Boolean);
      for (var wi = 0; wi < words.length; wi++) {
        if (OTHER_EURO[words[wi]]) return false;
      }
      var weak = 0;
      for (var w2 = 0; w2 < words.length; w2++) {
        if (STRONG_EN[words[w2]]) return true;
        if (WEAK_EN[words[w2]]) weak++;
      }
      return weak >= 2;
    }
    if (tl.startsWith('ja')) return s.kana > 0 && ((s.kana + s.cjk) / s.totalLetters) >= 0.75;
    if (tl.startsWith('ko')) return (s.hangul / s.totalLetters) >= 0.60;
    if (tl.startsWith('ru')) return (s.cyrillic / s.totalLetters) >= 0.75;
    if (tl.startsWith('ar')) return (s.arabic / s.totalLetters) >= 0.75;
    return false;
  }

  function shouldSkipParagraph(text, options) {
    options = options || {};
    var trimmed = String(text || '').trim();
    if (!trimmed) return { skip: true, reason: 'empty' };

    if (options.smartSkip !== false) {
      if (PURE_NON_TRANS_RE.test(trimmed)) return { skip: true, reason: 'symbols_or_numbers' };
      if (URL_ONLY_RE.test(trimmed)) return { skip: true, reason: 'url' };
      if (EMAIL_ONLY_RE.test(trimmed)) return { skip: true, reason: 'email' };
      if (isPathOrStandardCode(trimmed)) return { skip: true, reason: 'code_or_path' };
      if (options.skipTargetLang !== false && isAlreadyTargetLang(trimmed, options.targetLang, options.sourceLang)) {
        return { skip: true, reason: 'already_target_lang' };
      }
    }
    return { skip: false, reason: '' };
  }

  return {
    countScripts: countScripts,
    isAlreadyTargetLang: isAlreadyTargetLang,
    shouldSkipParagraph: shouldSkipParagraph
  };
});
