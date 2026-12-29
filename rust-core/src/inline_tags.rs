use serde::{Deserialize, Serialize};
use std::collections::HashMap;

#[derive(Debug, Clone, Default, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct RunStyle {
    #[serde(default)]
    pub bold: bool,
    #[serde(default)]
    pub italic: bool,
    #[serde(default)]
    pub underline: bool,
    #[serde(default)]
    pub superscript: bool,
    #[serde(default)]
    pub subscript: bool,
    #[serde(default = "default_auto")]
    pub color: String,
    #[serde(default = "default_none")]
    pub highlight: String,
    #[serde(default)]
    pub font_name: String,
    #[serde(default)]
    pub font_size: f64,
}

fn default_auto() -> String { "AUTO".to_string() }
fn default_none() -> String { "none".to_string() }

#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct RunInput {
    pub start: usize,
    pub end: usize,
    #[serde(default)]
    pub bold: bool,
    #[serde(default)]
    pub italic: bool,
    #[serde(default)]
    pub underline: bool,
    #[serde(default)]
    pub superscript: bool,
    #[serde(default)]
    pub subscript: bool,
    #[serde(default = "default_auto")]
    pub color: String,
    #[serde(default = "default_none")]
    pub highlight: String,
    #[serde(default)]
    pub font_name: String,
    #[serde(default)]
    pub font_size: f64,
}

impl RunInput {
    fn to_style(&self) -> RunStyle {
        RunStyle {
            bold: self.bold,
            italic: self.italic,
            underline: self.underline,
            superscript: self.superscript,
            subscript: self.subscript,
            color: self.color.clone(),
            highlight: self.highlight.clone(),
            font_name: self.font_name.clone(),
            font_size: self.font_size,
        }
    }

    fn sig(&self) -> String {
        format!(
            "{}|{}|{}|{}|{}|{}|{}",
            self.bold as u8,
            self.italic as u8,
            self.underline as u8,
            self.superscript as u8,
            self.subscript as u8,
            self.color.to_ascii_uppercase(),
            self.highlight.to_ascii_lowercase()
        )
    }
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct EncodeResult {
    pub has_inline_styles: bool,
    pub tagged_text: String,
    pub style_map: HashMap<String, RunStyle>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub base_style: Option<RunStyle>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct StyledSpan {
    pub start: usize,
    pub end: usize,
    pub style: RunStyle,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct DecodeResult {
    pub plain_text: String,
    pub styled_spans: Vec<StyledSpan>,
}

/// O(1) UTF-16 code-unit -> UTF-8 byte slicer.
struct U16Table<'a> {
    text: &'a str,
    total_u16: usize,
    start_b: Vec<usize>,
    end_b: Vec<usize>,
}

impl<'a> U16Table<'a> {
    fn new(text: &'a str) -> Self {
        let mut total_u16 = 0usize;
        let mut start_b = Vec::with_capacity(text.len() + 1);
        let mut end_b = Vec::with_capacity(text.len() + 1);
        for (bi, ch) in text.char_indices() {
            let nb = bi + ch.len_utf8();
            if ch.len_utf16() == 1 {
                start_b.push(bi);
                end_b.push(bi);
                total_u16 += 1;
            } else {
                start_b.push(bi);
                end_b.push(bi);
                start_b.push(nb);
                end_b.push(bi);
                total_u16 += 2;
            }
        }
        start_b.push(text.len());
        end_b.push(text.len());
        Self { text, total_u16, start_b, end_b }
    }

    fn slice(&self, s: usize, e: usize) -> &'a str {
        if s >= e || s >= self.total_u16 {
            return "";
        }
        let bs = self.start_b[s.min(self.total_u16)];
        let be = self.end_b[e.min(self.total_u16)];
        if bs < be { &self.text[bs..be] } else { "" }
    }
}

pub fn unescape_html_entities_full(s: &str) -> String {
    if !s.contains('&') {
        return s.to_string();
    }
    let bytes = s.as_bytes();
    let mut out = String::with_capacity(s.len());
    let mut i = 0usize;
    while i < bytes.len() {
        if bytes[i] == b'&' {
            let rest = &s[i..];
            if let Some(semi) = rest[..rest.len().min(12)].find(';') {
                let ent = &rest[1..semi];
                let decoded = match ent {
                    "lt" => Some('<'),
                    "gt" => Some('>'),
                    "amp" => Some('&'),
                    "quot" => Some('"'),
                    "apos" => Some('\''),
                    "nbsp" => Some('\u{00A0}'),
                    _ if ent.starts_with("#x") || ent.starts_with("#X") => {
                        u32::from_str_radix(&ent[2..], 16).ok().and_then(char::from_u32)
                    }
                    _ if ent.starts_with('#') => {
                        ent[1..].parse::<u32>().ok().and_then(char::from_u32)
                    }
                    _ => None,
                };
                if let Some(ch) = decoded {
                    out.push(ch);
                    i += semi + 1;
                    continue;
                }
            }
        }
        let ch = s[i..].chars().next().unwrap();
        out.push(ch);
        i += ch.len_utf8();
    }
    out
}

pub fn encode_inline_styles(text: &str, runs: &[RunInput]) -> EncodeResult {
    if text.is_empty() || runs.len() <= 1 {
        return EncodeResult {
            has_inline_styles: false,
            tagged_text: text.to_string(),
            style_map: HashMap::new(),
            base_style: None,
        };
    }

    let tbl = U16Table::new(text);
    let mut sorted_runs: Vec<&RunInput> = runs.iter().filter(|r| r.end > r.start).collect();
    sorted_runs.sort_by_key(|r| r.start);

    struct Merged { start: usize, end: usize, sig: String, style: RunStyle }
    let mut merged: Vec<Merged> = Vec::new();
    let mut max_end = 0usize;
    for r in sorted_runs {
        let s = r.start.max(max_end).min(tbl.total_u16);
        let e = r.end.min(tbl.total_u16);
        if e <= s { continue; }
        max_end = e;
        let sig = r.sig();
        if let Some(last) = merged.last_mut() {
            if last.sig == sig && last.end == s {
                last.end = e;
                continue;
            }
        }
        merged.push(Merged { start: s, end: e, sig, style: r.to_style() });
    }

    // Merge identical styles separated ONLY by whitespace (prevents `<s1>foo</s1> <s1>bar</s1>` tag bloat)
    let mut coalesced: Vec<Merged> = Vec::with_capacity(merged.len());
    let mut idx = 0usize;
    while idx < merged.len() {
        if idx + 2 < merged.len()
            && merged[idx].sig == merged[idx + 2].sig
            && tbl.slice(merged[idx + 1].start, merged[idx + 1].end).trim().is_empty()
        {
            let mut combined = Merged {
                start: merged[idx].start,
                end: merged[idx + 2].end,
                sig: merged[idx].sig.clone(),
                style: merged[idx].style.clone(),
            };
            idx += 3;
            while idx + 1 < merged.len()
                && merged[idx + 1].sig == combined.sig
                && tbl.slice(merged[idx].start, merged[idx].end).trim().is_empty()
            {
                combined.end = merged[idx + 1].end;
                idx += 2;
            }
            coalesced.push(combined);
        } else {
            let m = &merged[idx];
            coalesced.push(Merged { start: m.start, end: m.end, sig: m.sig.clone(), style: m.style.clone() });
            idx += 1;
        }
    }

    if coalesced.len() <= 1 {
        return EncodeResult {
            has_inline_styles: false,
            tagged_text: text.to_string(),
            style_map: HashMap::new(),
            base_style: None,
        };
    }

    let mut counts: HashMap<&str, usize> = HashMap::new();
    let mut best_sig = coalesced[0].sig.as_str();
    let mut best_style = coalesced[0].style.clone();
    let mut best_len = 0usize;
    for m in &coalesced {
        let entry = counts.entry(m.sig.as_str()).or_insert(0);
        *entry += m.end - m.start;
        if *entry > best_len {
            best_len = *entry;
            best_sig = m.sig.as_str();
            best_style = m.style.clone();
        }
    }

    let mut sig_to_id: HashMap<String, String> = HashMap::new();
    let mut style_map: HashMap<String, RunStyle> = HashMap::new();
    let mut next_id = 1usize;
    let mut out = String::with_capacity(text.len() + 32);
    let mut cursor = 0usize;

    for seg in &coalesced {
        if seg.start > cursor {
            out.push_str(tbl.slice(cursor, seg.start));
        }
        let chunk = tbl.slice(seg.start, seg.end);
        if seg.sig == best_sig || chunk.trim().is_empty() {
            out.push_str(chunk);
        } else {
            // Peel leading/trailing whitespace outside <sN>...</sN> so MT never drops adjacent spaces
            let lead_len = chunk.len() - chunk.trim_start().len();
            let trail_start = chunk.trim_end().len();
            let lead = &chunk[..lead_len];
            let core = &chunk[lead_len..trail_start];
            let trail = &chunk[trail_start..];
            let id = sig_to_id.entry(seg.sig.clone()).or_insert_with(|| {
                let s = next_id.to_string();
                next_id += 1;
                style_map.insert(s.clone(), seg.style.clone());
                s
            });
            out.push_str(lead);
            out.push_str("<s");
            out.push_str(id);
            out.push('>');
            out.push_str(core);
            out.push_str("</s");
            out.push_str(id);
            out.push('>');
            out.push_str(trail);
        }
        cursor = seg.end;
    }
    if cursor < tbl.total_u16 {
        out.push_str(tbl.slice(cursor, tbl.total_u16));
    }

    let has = !style_map.is_empty();
    EncodeResult {
        has_inline_styles: has,
        tagged_text: if has { out } else { text.to_string() },
        style_map,
        base_style: if has { Some(best_style) } else { None },
    }
}

pub fn decode_inline_styles(translated: &str, style_map: &HashMap<String, RunStyle>) -> DecodeResult {
    decode_inline_styles_ext(translated, style_map, false)
}

pub fn decode_inline_styles_ext(
    translated: &str,
    style_map: &HashMap<String, RunStyle>,
    unescape_entities: bool,
) -> DecodeResult {
    // When style_map is empty, never strip literal `<s1>` tokens that belong to the user's document!
    if style_map.is_empty() {
        let plain = if unescape_entities {
            unescape_html_entities_full(translated)
        } else {
            translated.to_string()
        };
        return DecodeResult { plain_text: plain, styled_spans: Vec::new() };
    }

    let bytes = translated.as_bytes();
    let mut plain = String::with_capacity(translated.len());
    let mut plain_u16_len = 0usize;
    let mut spans: Vec<StyledSpan> = Vec::new();
    let mut stack: Vec<(String, usize)> = Vec::new();
    let mut text_buf = String::new();
    let mut i = 0usize;

    let flush_text = |buf: &mut String, plain: &mut String, plain_u16_len: &mut usize| {
        if buf.is_empty() { return; }
        let piece = if unescape_entities {
            unescape_html_entities_full(buf)
        } else {
            std::mem::take(buf)
        };
        buf.clear();
        for ch in piece.chars() {
            *plain_u16_len += ch.len_utf16();
        }
        plain.push_str(&piece);
    };

    while i < bytes.len() {
        let rest = &translated[i..];
        let open_len = if rest.starts_with('<') {
            Some(1usize)
        } else if rest.starts_with('＜') {
            Some('＜'.len_utf8())
        } else {
            None
        };
        if let Some(olen) = open_len {
            let after_open = &rest[olen..];
            let close_pos = after_open
                .char_indices()
                .take(16)
                .find(|&(_, c)| c == '>' || c == '＞');
            if let Some((cl_off, cl_ch)) = close_pos {
                let inside = after_open[..cl_off].trim();
                let (is_close, digits) = if let Some(after_slash) = inside.strip_prefix('/') {
                    let t = after_slash.trim();
                    (true, t.strip_prefix('s').or_else(|| t.strip_prefix('S')).map(|d| d.trim()))
                } else {
                    (false, inside.strip_prefix('s').or_else(|| inside.strip_prefix('S')).map(|d| d.trim()))
                };
                if let Some(id) = digits {
                    if !id.is_empty() && id.bytes().all(|b| b.is_ascii_digit()) {
                        flush_text(&mut text_buf, &mut plain, &mut plain_u16_len);
                        if !is_close {
                            if style_map.contains_key(id) {
                                stack.push((id.to_string(), plain_u16_len));
                            }
                        } else if let Some(pos) = stack.iter().rposition(|(sid, _)| sid == id) {
                            let (sid, start_u16) = stack.remove(pos);
                            if plain_u16_len > start_u16 {
                                if let Some(st) = style_map.get(&sid) {
                                    spans.push(StyledSpan { start: start_u16, end: plain_u16_len, style: st.clone() });
                                }
                            }
                        }
                        i += olen + cl_off + cl_ch.len_utf8();
                        continue;
                    }
                }
            }
        }
        let ch = translated[i..].chars().next().unwrap();
        text_buf.push(ch);
        i += ch.len_utf8();
    }
    flush_text(&mut text_buf, &mut plain, &mut plain_u16_len);

    // Gracefully close unclosed tags
    while let Some((sid, start_u16)) = stack.pop() {
        if plain_u16_len > start_u16 {
            if let Some(st) = style_map.get(&sid) {
                spans.push(StyledSpan { start: start_u16, end: plain_u16_len, style: st.clone() });
            }
        }
    }

    spans.sort_by_key(|s| (s.start, s.end));
    // Coalesce adjacent spans with identical styles (e.g., rejoined across chunk boundaries)
    let mut merged_spans: Vec<StyledSpan> = Vec::with_capacity(spans.len());
    for sp in spans {
        if let Some(last) = merged_spans.last_mut() {
            if last.end == sp.start && last.style == sp.style {
                last.end = sp.end;
                continue;
            }
        }
        merged_spans.push(sp);
    }

    DecodeResult { plain_text: plain, styled_spans: merged_spans }
}
