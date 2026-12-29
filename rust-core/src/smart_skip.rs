use serde::Serialize;

#[derive(Debug, Clone, Serialize)]
pub struct SkipResult {
    pub skip: bool,
    pub reason: &'static str,
}

fn is_non_trans_char(ch: char) -> bool {
    let u = ch as u32;
    ch.is_whitespace()
        || ch.is_ascii_digit()
        || (0xFF10..=0xFF19).contains(&u) // full-width digits ０-９
        || (0x2070..=0x209F).contains(&u) // superscripts/subscripts ⁰-⁹₀-₉
        || (0x2190..=0x21FF).contains(&u) // arrows →↔
        || (0x2200..=0x22FF).contains(&u) // mathematical operators ∀∃∈∑√∞≈
        || (0x2460..=0x2473).contains(&u) // ①-⑳
        || (0x2160..=0x216B).contains(&u) // Ⅰ-Ⅻ
        || matches!(
            ch,
            '.' | ',' | ':' | ';' | '!' | '?' | '(' | ')' | '[' | ']' | '{' | '}' | '<' | '>'
            | '\'' | '"' | '/' | '\\' | '|' | '+' | '=' | '_' | '*' | '&' | '^' | '%' | '$' | '#'
            | '@' | '~' | '`' | '-' | '—' | '–' | '…' | '·' | '•' | '¥' | '€' | '£' | '￥' | '℃'
            | '°' | '±' | '×' | '÷' | '≠' | '≤' | '≥' | '²' | '³' | '¹' | 'µ' | 'Ω'
            | '（' | '）' | '【' | '】' | '《' | '》' | '，' | '。' | '：' | '；' | '、' | '！' | '？'
            | '．' | '－' | '／' | '％' | '\u{FFFC}' | '\u{200B}' | '\u{200C}' | '\u{200D}' | '\u{FEFF}'
        )
}

/// Strictly Traditional-only characters (every char differs from its Simplified form) so zh-TW -> zh-CN is never skipped.
fn contains_traditional_marker(text: &str) -> bool {
    const TC_SET: &str = "體國學點寫網軟電經對說為與於這個們會發實業關開無過還讓進從書車東風龍萬長門問間時機見氣飛馬鳥魚應該條約賠償違後裡麼復繫寶髮乾衝註誌著鬥闆彙儘籤曆檯颱麵週線準衛請確簽備錄報財務總監審執計畫專測維護統構設圖檔資儲運連傳協驗證權員帳號碼冊選顯隱換導譯語標數結郵話稱編額價稅論參獻題頁腳釋單邊紋顏劃齊縮樣綱層較併轉壓裝載級錯訊態評優調決範響議饋絕試繼暫閉";
    text.chars().any(|c| TC_SET.contains(c))
}

fn is_strict_email(s: &str) -> bool {
    if s.contains(char::is_whitespace) || !s.is_ascii() {
        return false;
    }
    let parts: Vec<&str> = s.split('@').collect();
    if parts.len() != 2 || parts[0].is_empty() || parts[1].is_empty() {
        return false;
    }
    let local_ok = parts[0].bytes().all(|b| b.is_ascii_alphanumeric() || matches!(b, b'.' | b'_' | b'%' | b'+' | b'-'));
    let domain = parts[1];
    let domain_ok = domain.contains('.')
        && !domain.starts_with('.')
        && !domain.ends_with('.')
        && domain.bytes().all(|b| b.is_ascii_alphanumeric() || b == b'.' || b == b'-')
        && domain.rsplit('.').next().map(|tld| tld.len() >= 2 && tld.bytes().all(|b| b.is_ascii_alphabetic())).unwrap_or(false);
    local_ok && domain_ok
}

fn is_path_or_standard_code(s: &str) -> bool {
    if s.contains(char::is_whitespace) && !s.to_ascii_uppercase().starts_with("ISO") && !s.to_ascii_uppercase().starts_with("ISBN") && !s.to_ascii_uppercase().starts_with("GB/T") {
        return false;
    }
    // Windows drive path (C:\Users\...) or POSIX path (/usr/local/...)
    let b = s.as_bytes();
    if b.len() >= 4 && b[0].is_ascii_alphabetic() && b[1] == b':' && (b[2] == b'\\' || b[2] == b'/') && !s.contains(char::is_whitespace) {
        return true;
    }
    if s.starts_with('/') && s.matches('/').count() >= 2 && !s.contains(char::is_whitespace) {
        return true;
    }
    // Standard / identifier codes: ISO/IEC 27001:2022, ISBN 978-7-..., GB/T 19001-2016
    let up = s.to_ascii_uppercase();
    if up.starts_with("ISO ") || up.starts_with("ISO/") || up.starts_with("ISBN ") || up.starts_with("ISSN ") || up.starts_with("GB/T ") || up.starts_with("GB ") || up.starts_with("IEEE ") || up.starts_with("RFC ") {
        let rest = up.splitn(2, |c: char| c.is_whitespace() || c == '/').nth(1).unwrap_or("");
        let has_digit = rest.bytes().any(|x| x.is_ascii_digit());
        let no_long_word = rest.split(|c: char| !c.is_ascii_alphabetic()).all(|w| w.len() <= 4);
        if has_digit && no_long_word {
            return true;
        }
    }
    false
}

fn is_short_en_heading(trimmed: &str) -> bool {
    let lower = trimmed.to_ascii_lowercase();
    let stripped = lower.trim_start_matches(|c: char| c.is_ascii_digit() || matches!(c, '.' | ')' | '(' | '-' | ' '));
    matches!(
        stripped,
        "abstract" | "overview" | "introduction" | "background" | "methodology" | "methods"
        | "results" | "discussion" | "conclusion" | "conclusions" | "references" | "bibliography"
        | "appendix" | "acknowledgments" | "acknowledgements" | "summary" | "contents"
    )
}

pub fn is_already_target_lang(text: &str, source_lang: &str, target_lang: &str) -> bool {
    let tl = target_lang.to_ascii_lowercase();
    let sl = source_lang.to_ascii_lowercase();
    if tl.is_empty() || tl == "auto" {
        return false;
    }
    // If user explicitly chose a DIFFERENT source language in the same script family, never auto-skip!
    if !sl.is_empty() && sl != "auto" && sl != tl {
        let same_cjk = (sl.starts_with("zh") || sl.starts_with("ja")) && (tl.starts_with("zh") || tl.starts_with("ja"));
        let same_latin = matches!(sl.as_str(), "en" | "fr" | "de" | "es" | "pt") && matches!(tl.as_str(), "en" | "fr" | "de" | "es" | "pt");
        if same_cjk || same_latin {
            return false;
        }
    }

    let (mut cjk, mut kana, mut hangul, mut ascii_latin, mut accented_latin, mut cyrillic, mut arabic, mut total) =
        (0usize, 0usize, 0usize, 0usize, 0usize, 0usize, 0usize, 0usize);

    for ch in text.chars() {
        let u = ch as u32;
        if (0x4E00..=0x9FFF).contains(&u) || (0x3400..=0x4DBF).contains(&u) {
            cjk += 1; total += 1;
        } else if (0x3040..=0x30FF).contains(&u) {
            kana += 1; total += 1;
        } else if (0xAC00..=0xD7AF).contains(&u) {
            hangul += 1; total += 1;
        } else if (0x0041..=0x005A).contains(&u) || (0x0061..=0x007A).contains(&u) {
            ascii_latin += 1; total += 1;
        } else if (0x00C0..=0x024F).contains(&u) {
            accented_latin += 1; total += 1;
        } else if (0x0400..=0x04FF).contains(&u) {
            cyrillic += 1; total += 1;
        } else if (0x0600..=0x06FF).contains(&u) {
            arabic += 1; total += 1;
        }
    }
    if total < 4 {
        return false;
    }
    let t = total as f64;
    if tl == "zh-cn" {
        !contains_traditional_marker(text) && (cjk as f64 / t) >= 0.78 && kana == 0 && hangul == 0
    } else if tl == "zh-tw" {
        false
    } else if tl.starts_with("en") {
        if accented_latin > 0 || cjk > 0 || kana > 0 || hangul > 0 || (ascii_latin as f64 / t) < 0.90 {
            return false;
        }
        if is_short_en_heading(text) {
            return true;
        }
        // Tokenize punctuation -> spaces so `"Why not?"` matches cleanly
        let words: Vec<String> = text
            .to_ascii_lowercase()
            .split(|c: char| !c.is_ascii_alphabetic() && c != '\'')
            .filter(|w| !w.is_empty())
            .map(|w| w.to_string())
            .collect();
        const OTHER_EURO: &[&str] = &[
            "der", "die", "das", "und", "ist", "nicht", "ein", "eine", "mit", "für",
            "les", "des", "est", "une", "dans", "pour", "avec", "sont", "mais",
            "los", "las", "para", "por", "una", "con", "del", "como",
            "che", "non", "per", "della", "sono", "het", "van", "een", "voor",
        ];
        if words.iter().any(|w| OTHER_EURO.contains(&w.as_str())) {
            return false;
        }
        const STRONG_EN: &[&str] = &[
            "the", "and", "with", "this", "that", "from", "which", "have", "will", "would",
            "should", "their", "there", "these", "those", "between", "through", "into", "about",
        ];
        if words.iter().any(|w| STRONG_EN.contains(&w.as_str())) {
            return true;
        }
        const WEAK_EN: &[&str] = &["is", "are", "was", "were", "of", "to", "for", "by", "can", "not", "be", "or", "as", "we", "you"];
        let weak_hits = words.iter().filter(|w| WEAK_EN.contains(&w.as_str())).count();
        weak_hits >= 2
    } else if tl.starts_with("ja") {
        kana > 0 && ((kana + cjk) as f64 / t) >= 0.75
    } else if tl.starts_with("ko") {
        (hangul as f64 / t) >= 0.60
    } else if tl.starts_with("ru") {
        (cyrillic as f64 / t) >= 0.75
    } else if tl.starts_with("ar") {
        (arabic as f64 / t) >= 0.75
    } else {
        false
    }
}

pub fn should_skip_paragraph_with_src(
    text: &str,
    smart_skip: bool,
    skip_target_lang: bool,
    source_lang: &str,
    target_lang: &str,
) -> SkipResult {
    let trimmed = text.trim();
    if trimmed.is_empty() {
        return SkipResult { skip: true, reason: "empty" };
    }
    if !smart_skip {
        return SkipResult { skip: false, reason: "" };
    }
    if trimmed.chars().all(is_non_trans_char) {
        return SkipResult { skip: true, reason: "symbols_or_numbers" };
    }
    let lower = trimmed.to_ascii_lowercase();
    if !trimmed.contains(char::is_whitespace)
        && (lower.starts_with("http://") || lower.starts_with("https://") || lower.starts_with("www.") || lower.starts_with("mailto:"))
    {
        return SkipResult { skip: true, reason: "url" };
    }
    if is_strict_email(trimmed) {
        return SkipResult { skip: true, reason: "email" };
    }
    if is_path_or_standard_code(trimmed) {
        return SkipResult { skip: true, reason: "code_or_path" };
    }
    if skip_target_lang && is_already_target_lang(trimmed, source_lang, target_lang) {
        return SkipResult { skip: true, reason: "already_target_lang" };
    }
    SkipResult { skip: false, reason: "" }
}

pub fn should_skip_paragraph(text: &str, smart_skip: bool, skip_target_lang: bool, target_lang: &str) -> SkipResult {
    should_skip_paragraph_with_src(text, smart_skip, skip_target_lang, "auto", target_lang)
}
