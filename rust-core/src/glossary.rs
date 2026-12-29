use serde::{Deserialize, Serialize};

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct GlossaryEntry {
    pub source: String,
    pub target: String,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct MtGlossaryReplacement {
    pub token: String,
    pub source: String,
    pub target: String,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct MtGlossaryPrepared {
    pub text: String,
    pub replacements: Vec<MtGlossaryReplacement>,
    pub used_markup: bool,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct MtGlossaryRestored {
    pub text: String,
    pub missing_count: usize,
}

/// RFC-4180 aware two-column CSV splitter (handles `"Smith, John","约翰·史密斯"`).
fn split_csv_two_cols(line: &str) -> Option<(String, String)> {
    let mut fields = Vec::new();
    let mut cur = String::new();
    let mut chars = line.chars().peekable();
    let mut in_quotes = false;
    let mut saw_comma = false;

    while let Some(ch) = chars.next() {
        if in_quotes {
            if ch == '"' {
                if chars.peek() == Some(&'"') {
                    cur.push('"');
                    chars.next();
                } else {
                    in_quotes = false;
                }
            } else {
                cur.push(ch);
            }
        } else if ch == '"' && cur.trim().is_empty() {
            cur.clear();
            in_quotes = true;
        } else if ch == ',' {
            saw_comma = true;
            fields.push(cur.trim().to_string());
            cur.clear();
        } else {
            cur.push(ch);
        }
    }
    fields.push(cur.trim().to_string());
    if saw_comma && fields.len() >= 2 {
        Some((fields[0].clone(), fields[1].clone()))
    } else {
        None
    }
}

pub fn parse_glossary_text(raw: &str) -> Vec<GlossaryEntry> {
    let mut entries = Vec::new();
    for line in raw.lines() {
        let trimmed = line.trim();
        if trimmed.is_empty() || trimmed.starts_with('#') {
            continue;
        }
        let parsed = if let Some((a, b)) = trimmed.split_once('\t') {
            Some((a.trim().trim_matches('"').to_string(), b.trim().trim_matches('"').to_string()))
        } else if let Some((a, b)) = trimmed.split_once("=>") {
            Some((a.trim().trim_matches('"').to_string(), b.trim().trim_matches('"').to_string()))
        } else if let Some((a, b)) = trimmed.split_once('=') {
            Some((a.trim().trim_matches('"').to_string(), b.trim().trim_matches('"').to_string()))
        } else {
            split_csv_two_cols(trimmed)
        };

        if let Some((src, tgt)) = parsed {
            if !src.is_empty() && !tgt.is_empty() {
                entries.push(GlossaryEntry { source: src, target: tgt });
            }
        }
    }
    entries
}

fn is_ascii_word_char(b: u8) -> bool {
    b.is_ascii_alphanumeric() || b == b'_'
}

/// Checks if `needle_lower` occurs in `hay_lower` respecting ASCII word boundaries on ASCII-alnum edges.
fn contains_with_boundary(hay_lower: &str, needle_lower: &str) -> bool {
    if needle_lower.is_empty() {
        return false;
    }
    let nb = needle_lower.as_bytes();
    let check_left = is_ascii_word_char(nb[0]);
    let check_right = is_ascii_word_char(nb[nb.len() - 1]);
    let hb = hay_lower.as_bytes();

    let mut offset = 0usize;
    while let Some(pos) = hay_lower[offset..].find(needle_lower) {
        let abs = offset + pos;
        let end = abs + nb.len();
        let left_ok = !check_left || abs == 0 || !is_ascii_word_char(hb[abs - 1]);
        let right_ok = !check_right || end >= hb.len() || !is_ascii_word_char(hb[end]);
        if left_ok && right_ok {
            return true;
        }
        offset = abs + hay_lower[abs..].chars().next().map(|c| c.len_utf8()).unwrap_or(1);
    }
    false
}

pub fn match_relevant_terms(text: &str, entries: &[GlossaryEntry]) -> Vec<GlossaryEntry> {
    if text.is_empty() || entries.is_empty() {
        return Vec::new();
    }
    let lower = text.to_lowercase();
    let mut matched: Vec<GlossaryEntry> = entries
        .iter()
        .filter(|e| !e.source.is_empty() && !e.target.is_empty() && contains_with_boundary(&lower, &e.source.to_lowercase()))
        .cloned()
        .collect();
    // Longest source terms first so multi-word terms take precedence over sub-terms
    matched.sort_by(|a, b| b.source.chars().count().cmp(&a.source.chars().count()));
    matched
}

pub fn format_glossary_prompt(matched: &[GlossaryEntry]) -> String {
    if matched.is_empty() {
        return String::new();
    }
    let lines: Vec<String> = matched
        .iter()
        .map(|t| format!("- {} => {}", t.source, t.target))
        .collect();
    format!(
        "Mandatory terminology glossary (use these exact translations):\n{}",
        lines.join("\n")
    )
}

fn xml_escape_attr(s: &str) -> String {
    s.replace('&', "&amp;")
        .replace('"', "&quot;")
        .replace('<', "&lt;")
        .replace('>', "&gt;")
}

fn xml_escape_body(s: &str) -> String {
    s.replace('&', "&amp;")
        .replace('<', "&lt;")
        .replace('>', "&gt;")
}

/// Applies glossary enforcement for ALL 8 Machine Translation engines while skipping inside `<sN>` tags.
pub fn prepare_mt_glossary(
    tagged_text: &str,
    matched_terms: &[GlossaryEntry],
    provider_type: &str,
    source_lang: &str,
    target_lang: &str,
) -> MtGlossaryPrepared {
    if tagged_text.is_empty() || matched_terms.is_empty() {
        return MtGlossaryPrepared {
            text: tagged_text.to_string(),
            replacements: Vec::new(),
            used_markup: false,
        };
    }

    let mut sorted = matched_terms.to_vec();
    sorted.sort_by(|a, b| b.source.chars().count().cmp(&a.source.chars().count()));

    let use_mstrans_dict = provider_type == "microsoft"
        && !source_lang.is_empty()
        && source_lang != "auto"
        && (source_lang.eq_ignore_ascii_case("en") || target_lang.eq_ignore_ascii_case("en"));
    let use_deepl_g = provider_type == "deepl";
    let use_html_notranslate = matches!(provider_type, "microsoft-free" | "google" | "microsoft") && !use_mstrans_dict;

    let mut replacements: Vec<MtGlossaryReplacement> = Vec::new();
    let mut token_seq = 0usize;
    let mut make_token = |hay: &str| -> String {
        loop {
            token_seq += 1;
            let tok = format!("XGL{:03}X", token_seq);
            if !hay.contains(&tok) {
                return tok;
            }
        }
    };

    // Split into <sN> / </sN> tag spans vs plain text spans so we NEVER touch tag markup.
    let mut out = String::with_capacity(tagged_text.len() + 64);
    let mut used_markup = false;
    let bytes = tagged_text.as_bytes();
    let mut i = 0usize;

    while i < bytes.len() {
        // Check if current position is a valid <sN> or </sN> tag
        if bytes[i] == b'<' {
            if let Some(gt) = tagged_text[i..].find('>') {
                let inside = &tagged_text[i + 1..i + gt];
                let d = inside
                    .strip_prefix("/s")
                    .or_else(|| inside.strip_prefix("/S"))
                    .or_else(|| inside.strip_prefix('s'))
                    .or_else(|| inside.strip_prefix('S'));
                if let Some(id) = d {
                    if !id.is_empty() && id.bytes().all(|b| b.is_ascii_digit()) {
                        out.push_str(&tagged_text[i..=i + gt]);
                        i += gt + 1;
                        continue;
                    }
                }
            }
        }

        // Try longest glossary match at position `i` (case-insensitive with ASCII word boundaries)
        let mut matched_here: Option<(&GlossaryEntry, usize)> = None;
        for entry in &sorted {
            let slen = entry.source.len();
            if slen == 0 { continue; }
            // Match char-by-char case-insensitively so Unicode length differences stay safe
            let src_chars: Vec<char> = entry.source.chars().collect();
            let mut cur_b = i;
            let mut ok = true;
            for &sc in &src_chars {
                if let Some(tc) = tagged_text[cur_b..].chars().next() {
                    if tc.to_lowercase().to_string() != sc.to_lowercase().to_string() {
                        ok = false;
                        break;
                    }
                    cur_b += tc.len_utf8();
                } else {
                    ok = false;
                    break;
                }
            }
            if !ok { continue; }
            let sb = entry.source.as_bytes();
            let check_left = is_ascii_word_char(sb[0]);
            let check_right = is_ascii_word_char(sb[sb.len() - 1]);
            let left_ok = !check_left || i == 0 || !is_ascii_word_char(bytes[i - 1]);
            let right_ok = !check_right || cur_b >= bytes.len() || !is_ascii_word_char(bytes[cur_b]);
            if left_ok && right_ok {
                matched_here = Some((entry, cur_b));
                break;
            }
        }

        if let Some((entry, next_i)) = matched_here {
            let orig_slice = &tagged_text[i..next_i];
            if use_mstrans_dict {
                out.push_str("<mstrans:dictionary translation=\"");
                out.push_str(&xml_escape_attr(&entry.target));
                out.push_str("\">");
                out.push_str(&xml_escape_body(orig_slice));
                out.push_str("</mstrans:dictionary>");
                used_markup = true;
            } else {
                let tok = make_token(tagged_text);
                replacements.push(MtGlossaryReplacement {
                    token: tok.clone(),
                    source: orig_slice.to_string(),
                    target: entry.target.clone(),
                });
                if use_deepl_g {
                    out.push_str("<g>");
                    out.push_str(&tok);
                    out.push_str("</g>");
                    used_markup = true;
                } else if use_html_notranslate {
                    out.push_str("<span class=\"notranslate\">");
                    out.push_str(&tok);
                    out.push_str("</span>");
                    used_markup = true;
                } else {
                    out.push_str(&tok);
                }
            }
            i = next_i;
        } else {
            let ch = tagged_text[i..].chars().next().unwrap();
            out.push(ch);
            i += ch.len_utf8();
        }
    }

    MtGlossaryPrepared {
        text: out,
        replacements,
        used_markup,
    }
}

/// Restores MT glossary placeholders (cleaning wrapper `<g>`/`<span class="notranslate">` tags too).
pub fn restore_mt_glossary(translated: &str, replacements: &[MtGlossaryReplacement]) -> MtGlossaryRestored {
    if replacements.is_empty() {
        return MtGlossaryRestored {
            text: translated.to_string(),
            missing_count: 0,
        };
    }

    let mut cur = translated.to_string();
    // Strip wrapper <g>...</g> and <span class="notranslate">...</span> left by XML/HTML engines
    cur = strip_wrapper_tag(&cur, "g");
    cur = strip_notranslate_span(&cur);

    let mut missing = 0usize;
    for rep in replacements {
        // Case-insensitive search allowing optional spaces that MT engines sometimes insert around tokens
        if let Some((s, e)) = find_token_ci(&cur, &rep.token) {
            let mut next = String::with_capacity(cur.len() + rep.target.len());
            next.push_str(&cur[..s]);
            next.push_str(&rep.target);
            next.push_str(&cur[e..]);
            cur = next;
        } else {
            missing += 1;
        }
    }

    MtGlossaryRestored {
        text: cur,
        missing_count: missing,
    }
}

fn strip_wrapper_tag(input: &str, tag: &str) -> String {
    let open = format!("<{}>", tag);
    let close = format!("</{}>", tag);
    let open_u = format!("<{}>", tag.to_ascii_uppercase());
    let close_u = format!("</{}>", tag.to_ascii_uppercase());
    input
        .replace(&open, "")
        .replace(&close, "")
        .replace(&open_u, "")
        .replace(&close_u, "")
}

fn strip_notranslate_span(input: &str) -> String {
    let mut out = String::with_capacity(input.len());
    let mut rest = input;
    while let Some(pos) = rest.to_ascii_lowercase().find("<span") {
        let after = &rest[pos..];
        if let Some(gt) = after.find('>') {
            let tag = &after[..=gt];
            if tag.to_ascii_lowercase().contains("notranslate") {
                out.push_str(&rest[..pos]);
                let after_open = &after[gt + 1..];
                if let Some(cl) = after_open.to_ascii_lowercase().find("</span>") {
                    out.push_str(&after_open[..cl]);
                    rest = &after_open[cl + 7..];
                    continue;
                }
                rest = after_open;
                continue;
            }
        }
        out.push_str(&rest[..pos + 5]);
        rest = &rest[pos + 5..];
    }
    out.push_str(rest);
    out
}

fn find_token_ci(hay: &str, token: &str) -> Option<(usize, usize)> {
    let tok_chars: Vec<char> = token.to_ascii_uppercase().chars().collect();
    if tok_chars.is_empty() {
        return None;
    }
    let hay_indices: Vec<(usize, char)> = hay.char_indices().collect();
    for start_idx in 0..hay_indices.len() {
        if hay_indices[start_idx].1.to_ascii_uppercase() != tok_chars[0] {
            continue;
        }
        let mut ti = 1usize;
        let mut hi = start_idx + 1;
        while ti < tok_chars.len() && hi < hay_indices.len() {
            let ch = hay_indices[hi].1;
            if ch.is_whitespace() {
                hi += 1;
                continue;
            }
            if ch.to_ascii_uppercase() == tok_chars[ti] {
                ti += 1;
                hi += 1;
            } else {
                break;
            }
        }
        if ti == tok_chars.len() {
            let byte_s = hay_indices[start_idx].0;
            let byte_e = if hi < hay_indices.len() { hay_indices[hi].0 } else { hay.len() };
            return Some((byte_s, byte_e));
        }
    }
    None
}
