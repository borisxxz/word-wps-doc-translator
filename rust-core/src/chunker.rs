/// Tag-safe sentence-boundary paragraph chunker for all translation providers.
/// Guarantees we never split inside `<sN>` / `</sN>`, `<mstrans:dictionary>...</mstrans:dictionary>`,
/// `<span class="notranslate">...</span>`, `<g>...</g>`, or `XGL001X` glossary tokens,
/// and automatically closes + reopens active `<sN>` tags across chunk boundaries.

#[derive(Clone, Copy)]
struct ProviderBudget {
    max_units: usize,
    measure_utf8_bytes: bool,
}

fn budget_for_provider(provider_type: &str) -> ProviderBudget {
    match provider_type {
        "baidu" => ProviderBudget { max_units: 4800, measure_utf8_bytes: true },
        "tencent" => ProviderBudget { max_units: 1600, measure_utf8_bytes: false },
        "microsoft-free" => ProviderBudget { max_units: 2500, measure_utf8_bytes: false },
        "microsoft" => ProviderBudget { max_units: 4500, measure_utf8_bytes: false },
        "deepl" => ProviderBudget { max_units: 8000, measure_utf8_bytes: false },
        _ => ProviderBudget { max_units: 4000, measure_utf8_bytes: false },
    }
}

fn measure_len(s: &str, utf8_bytes: bool) -> usize {
    if utf8_bytes { s.len() } else { s.chars().count() }
}

/// Checks if a '.' at byte offset `dot_pos` is a decimal point or common abbreviation (Fig., Dr., e.g.).
fn is_abbrev_or_decimal_dot(text: &str, dot_pos: usize) -> bool {
    let before = &text[..dot_pos];
    let after = &text[dot_pos + 1..];
    let prev_ch = before.chars().next_back();
    let next_ch = after.chars().next();
    if let (Some(p), Some(n)) = (prev_ch, next_ch) {
        if p.is_ascii_digit() && n.is_ascii_digit() {
            return true;
        }
        if n == '.' {
            return true;
        }
    }
    let word_start = before
        .rfind(|c: char| !c.is_ascii_alphabetic() && c != '.')
        .map(|p| p + 1)
        .unwrap_or(0);
    let token = before[word_start..].to_ascii_lowercase();
    matches!(
        token.as_str(),
        "fig" | "eq" | "ref" | "sec" | "ch" | "no" | "vol" | "pp" | "dr" | "mr" | "mrs" | "ms"
        | "prof" | "inc" | "ltd" | "co" | "vs" | "etc" | "al" | "e.g" | "i.e" | "st"
    )
}

#[derive(Clone)]
enum Atom<'a> {
    OpenS(&'a str, String),  // raw "<s1>", id "1"
    CloseS(&'a str, String), // raw "</s1>", id "1"
    Protected(&'a str),      // atomic <g>...</g>, <span ...>...</span>, <mstrans:dictionary>...</mstrans:dictionary>, XGL001X
    Char(&'a str, char),
}

fn tokenize_atoms(text: &str) -> Vec<Atom<'_>> {
    let mut atoms = Vec::with_capacity(text.len() / 2 + 16);
    let bytes = text.as_bytes();
    let mut i = 0usize;

    while i < bytes.len() {
        let rest = &text[i..];
        if bytes[i] == b'<' {
            // Protected full elements first
            let lower_head: String = rest.chars().take(32).collect::<String>().to_ascii_lowercase();
            if lower_head.starts_with("<mstrans:dictionary") {
                if let Some(end) = rest.to_ascii_lowercase().find("</mstrans:dictionary>") {
                    let e = end + "</mstrans:dictionary>".len();
                    atoms.push(Atom::Protected(&rest[..e]));
                    i += e;
                    continue;
                }
            } else if lower_head.starts_with("<span") && lower_head.contains("notranslate") {
                if let Some(end) = rest.to_ascii_lowercase().find("</span>") {
                    let e = end + "</span>".len();
                    atoms.push(Atom::Protected(&rest[..e]));
                    i += e;
                    continue;
                }
            } else if lower_head.starts_with("<g>") {
                if let Some(end) = rest.to_ascii_lowercase().find("</g>") {
                    let e = end + "</g>".len();
                    atoms.push(Atom::Protected(&rest[..e]));
                    i += e;
                    continue;
                }
            }
            // <sN> or </sN>
            if let Some(gt) = rest.find('>') {
                let inside = &rest[1..gt];
                if let Some(id) = inside.strip_prefix("/s").or_else(|| inside.strip_prefix("/S")) {
                    if !id.is_empty() && id.bytes().all(|b| b.is_ascii_digit()) {
                        atoms.push(Atom::CloseS(&rest[..=gt], id.to_string()));
                        i += gt + 1;
                        continue;
                    }
                } else if let Some(id) = inside.strip_prefix('s').or_else(|| inside.strip_prefix('S')) {
                    if !id.is_empty() && id.bytes().all(|b| b.is_ascii_digit()) {
                        atoms.push(Atom::OpenS(&rest[..=gt], id.to_string()));
                        i += gt + 1;
                        continue;
                    }
                }
            }
        }
        // Glossary sentinel XGL001X
        if rest.starts_with("XGL") && rest.len() >= 7 {
            let b = rest.as_bytes();
            let mut k = 3usize;
            while k < b.len() && b[k].is_ascii_digit() { k += 1; }
            if k > 3 && k < b.len() && b[k] == b'X' {
                atoms.push(Atom::Protected(&rest[..=k]));
                i += k + 1;
                continue;
            }
        }
        let ch = rest.chars().next().unwrap();
        let clen = ch.len_utf8();
        atoms.push(Atom::Char(&rest[..clen], ch));
        i += clen;
    }
    atoms
}

fn atom_raw<'a>(a: &Atom<'a>) -> &'a str {
    match a {
        Atom::OpenS(s, _) | Atom::CloseS(s, _) | Atom::Protected(s) | Atom::Char(s, _) => s,
    }
}

pub fn split_paragraph_chunks(tagged_text: &str, provider_type: &str) -> Vec<String> {
    let budget = budget_for_provider(provider_type);
    if measure_len(tagged_text, budget.measure_utf8_bytes) <= budget.max_units {
        return vec![tagged_text.to_string()];
    }

    let atoms = tokenize_atoms(tagged_text);
    // Compute byte offset of each atom for abbreviation checks
    let mut atom_offsets = Vec::with_capacity(atoms.len());
    let mut off = 0usize;
    for a in &atoms {
        atom_offsets.push(off);
        off += atom_raw(a).len();
    }

    let mut chunks = Vec::new();
    let mut open_stack: Vec<String> = Vec::new();
    let mut pos = 0usize;

    while pos < atoms.len() {
        let mut prefix = String::new();
        for id in &open_stack {
            prefix.push_str("<s");
            prefix.push_str(id);
            prefix.push('>');
        }
        let prefix_cost = measure_len(&prefix, budget.measure_utf8_bytes);
        // Reserve ~64 units for closing tags at chunk end
        let limit = budget.max_units.saturating_sub(prefix_cost + 64).max(200);

        let mut acc = 0usize;
        let mut end = pos;
        let mut best_nl = None;
        let mut best_sent = None;
        let mut best_clause = None;
        let mut best_space = None;
        let min_good = limit / 3;

        while end < atoms.len() {
            let cost = measure_len(atom_raw(&atoms[end]), budget.measure_utf8_bytes);
            if acc + cost > limit && end > pos {
                break;
            }
            acc += cost;
            if acc >= min_good {
                if let Atom::Char(_, ch) = atoms[end] {
                    match ch {
                        '\u{000B}' | '\n' => best_nl = Some(end + 1),
                        '。' | '！' | '？' | '!' | '?' | '；' | ';' => best_sent = Some(end + 1),
                        '.' if !is_abbrev_or_decimal_dot(tagged_text, atom_offsets[end]) => {
                            best_sent = Some(end + 1);
                        }
                        '，' | ',' | '、' | '：' | ':' => best_clause = Some(end + 1),
                        ' ' | '\t' => best_space = Some(end + 1),
                        _ => {}
                    }
                }
            }
            end += 1;
        }

        let cut = if end >= atoms.len() {
            atoms.len()
        } else {
            best_nl
                .or(best_sent)
                .or(best_clause)
                .or(best_space)
                .unwrap_or(end.max(pos + 1))
        };

        let mut body = prefix;
        for atom in &atoms[pos..cut] {
            body.push_str(atom_raw(atom));
            match atom {
                Atom::OpenS(_, id) => open_stack.push(id.clone()),
                Atom::CloseS(_, id) => {
                    if let Some(p) = open_stack.iter().rposition(|x| x == id) {
                        open_stack.remove(p);
                    }
                }
                _ => {}
            }
        }
        // Close any still-open <sN> tags in reverse order at chunk boundary
        for id in open_stack.iter().rev() {
            body.push_str("</s");
            body.push_str(id);
            body.push('>');
        }
        if !body.trim().is_empty() {
            chunks.push(body);
        }
        pos = cut;
    }

    if chunks.is_empty() {
        vec![tagged_text.to_string()]
    } else {
        chunks
    }
}
