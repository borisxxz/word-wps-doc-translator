use serde::{Deserialize, Serialize};
use serde_json::{json, Value};
use std::collections::HashMap;
use std::sync::atomic::{AtomicU64, Ordering};
use std::time::{SystemTime, UNIX_EPOCH};

use crate::crypto_sign::{hmac_sha256_bytes, hmac_sha256_hex, md5_hex, sha256_hex};
use crate::glossary::{format_glossary_prompt, GlossaryEntry};
use crate::inline_tags::unescape_html_entities_full;

static SALT_SEQ: AtomicU64 = AtomicU64::new(1);

fn unique_salt() -> String {
    let n = SALT_SEQ.fetch_add(1, Ordering::Relaxed);
    let ms = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_millis())
        .unwrap_or(1766900000000);
    format!("{}{}", ms, n)
}

/// Escapes &, <, > outside valid inline `<sN>` / `</sN>` and MT glossary tags
/// (`<mstrans:dictionary ...>...</mstrans:dictionary>`, `<span class="notranslate">...</span>`, `<g>...</g>`).
fn escape_xml_preserving_markup(input: &str) -> String {
    let bytes = input.as_bytes();
    let mut out = String::with_capacity(input.len() + 16);
    let mut i = 0usize;
    while i < bytes.len() {
        if bytes[i] == b'<' {
            let rest = &input[i..];
            let lower_head: String = rest.chars().take(32).collect::<String>().to_ascii_lowercase();
            // Pass through already-escaped glossary tags intact
            if lower_head.starts_with("<mstrans:dictionary") {
                if let Some(end) = rest.to_ascii_lowercase().find("</mstrans:dictionary>") {
                    let e = end + "</mstrans:dictionary>".len();
                    out.push_str(&rest[..e]);
                    i += e;
                    continue;
                }
            } else if lower_head.starts_with("<span") && lower_head.contains("notranslate") {
                if let Some(end) = rest.to_ascii_lowercase().find("</span>") {
                    let e = end + "</span>".len();
                    out.push_str(&rest[..e]);
                    i += e;
                    continue;
                }
            } else if lower_head.starts_with("<g>") {
                if let Some(end) = rest.to_ascii_lowercase().find("</g>") {
                    let e = end + "</g>".len();
                    out.push_str(&rest[..e]);
                    i += e;
                    continue;
                }
            }
            if let Some(gt) = rest.find('>') {
                let inside = &rest[1..gt];
                let d = inside
                    .strip_prefix("/s")
                    .or_else(|| inside.strip_prefix("/S"))
                    .or_else(|| inside.strip_prefix('s'))
                    .or_else(|| inside.strip_prefix('S'));
                if let Some(id) = d {
                    if !id.is_empty() && id.bytes().all(|b| b.is_ascii_digit()) {
                        out.push_str(&rest[..=gt]);
                        i += gt + 1;
                        continue;
                    }
                }
            }
            out.push_str("&lt;");
            i += 1;
        } else if bytes[i] == b'>' {
            out.push_str("&gt;");
            i += 1;
        } else if bytes[i] == b'&' {
            out.push_str("&amp;");
            i += 1;
        } else {
            let ch = input[i..].chars().next().unwrap();
            out.push(ch);
            i += ch.len_utf8();
        }
    }
    out
}

/// Cleans reasoning-model `<think>...</think>` blocks and accidental outer Markdown code fences.
pub fn clean_llm_output(raw: &str) -> Result<String, String> {
    let mut s = raw.trim().to_string();
    // Strip all <think>...</think> blocks (DeepSeek-R1, QwQ, Qwen3, Ollama reasoning models)
    loop {
        let lower = s.to_ascii_lowercase();
        if let Some(start) = lower.find("<think>") {
            if let Some(rel_end) = lower[start + 7..].find("</think>") {
                let end = start + 7 + rel_end + 8;
                let mut rebuilt = String::with_capacity(s.len());
                rebuilt.push_str(&s[..start]);
                rebuilt.push_str(&s[end..]);
                s = rebuilt.trim().to_string();
                continue;
            } else {
                // Unclosed <think> -> model ran out of tokens while reasoning
                let before = s[..start].trim();
                if before.is_empty() {
                    return Err("Reasoning model returned unclosed <think> block without final translation (increase max_tokens or switch model)".into());
                }
                s = before.to_string();
                break;
            }
        }
        break;
    }

    // Strip wrapping ```lang ... ``` markdown fences if model wrapped its output
    if s.starts_with("```") && s.ends_with("```") && s.len() >= 6 {
        if let Some(nl) = s.find('\n') {
            let inner = &s[nl + 1..s.len() - 3];
            let trimmed_inner = inner.trim();
            if !trimmed_inner.is_empty() {
                s = trimmed_inner.to_string();
            }
        }
    }
    Ok(s)
}

fn is_reasoning_model_no_temp(model: &str) -> bool {
    let m = model.trim().to_ascii_lowercase();
    m.starts_with("o1") || m.starts_with("o3") || m.starts_with("o4") || m.contains("deepseek-reasoner")
}

pub fn get_catalog_json() -> Value {
    json!({
        "providers": [
            { "type": "microsoft-free", "group": "mt", "labelZh": "[机翻] 微软翻译（免Key免费版 / Edge）", "labelEn": "[MT] Microsoft Translate (Free / No Key)" },
            { "type": "microsoft",      "group": "mt", "labelZh": "[机翻] Azure 翻译（官方认知服务 API v3）", "labelEn": "[MT] Azure AI Translator (Official API)" },
            { "type": "baidu",          "group": "mt", "labelZh": "[机翻] 百度翻译开放平台", "labelEn": "[MT] Baidu Translate" },
            { "type": "tencent",        "group": "mt", "labelZh": "[机翻] 腾讯翻译君 (TMT v3)", "labelEn": "[MT] Tencent Cloud TMT" },
            { "type": "youdao",         "group": "mt", "labelZh": "[机翻] 有道智云翻译 (v3)", "labelEn": "[MT] Youdao Translate" },
            { "type": "deepl",          "group": "mt", "labelZh": "[机翻] DeepL API (Free / Pro)", "labelEn": "[MT] DeepL API" },
            { "type": "google",         "group": "mt", "labelZh": "[机翻] Google Cloud Translate (v2)", "labelEn": "[MT] Google Cloud Translate" },
            { "type": "niutrans",       "group": "mt", "labelZh": "[机翻] 小牛翻译开放 API", "labelEn": "[MT] NiuTrans Open API" },
            { "type": "openai-compat",  "group": "llm", "labelZh": "[大模型] OpenAI 兼容 (DeepSeek/GPT/通义/Kimi/Ollama)", "labelEn": "[LLM] OpenAI-Compatible" },
            { "type": "anthropic",      "group": "llm", "labelZh": "[大模型] Anthropic Claude", "labelEn": "[LLM] Anthropic Claude" },
            { "type": "gemini",         "group": "llm", "labelZh": "[大模型] Google Gemini", "labelEn": "[LLM] Google Gemini" },
            { "type": "azure-openai",   "group": "llm", "labelZh": "[大模型] Azure OpenAI", "labelEn": "[LLM] Azure OpenAI" },
            { "type": "custom-http",    "group": "custom", "labelZh": "[通用] 自定义 HTTP 模板", "labelEn": "[Custom] Custom HTTP" }
        ]
    })
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ProviderProfile {
    #[serde(default)]
    pub id: String,
    #[serde(default)]
    pub name: String,
    #[serde(rename = "type", default = "default_openai")]
    pub provider_type: String,
    #[serde(default)]
    pub base_url: String,
    #[serde(default)]
    pub app_id: String,
    #[serde(default)]
    pub api_key: String,
    #[serde(default)]
    pub model: String,
    #[serde(default)]
    pub deployment: String,
    #[serde(default)]
    pub api_version: String,
    #[serde(default)]
    pub region: String,
    #[serde(default)]
    pub project_id: i64,
    #[serde(default)]
    pub deepl_tier: String,
    #[serde(default)]
    pub temperature: Option<f64>,
    #[serde(default)]
    pub max_tokens: Option<u32>,
    #[serde(default)]
    pub extra_headers: String,
    #[serde(default)]
    pub http_method: String,
    #[serde(default)]
    pub body_template: String,
    #[serde(default)]
    pub response_path: String,
}

fn default_openai() -> String { "openai-compat".to_string() }

#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct TranslateReq {
    pub text: String,
    #[serde(default = "default_auto")]
    pub source_lang: String,
    #[serde(default = "default_zh")]
    pub target_lang: String,
    #[serde(default)]
    pub custom_prompt: String,
    #[serde(default)]
    pub has_inline_styles: bool,
    #[serde(default)]
    pub has_glossary_markup: bool,
    #[serde(default)]
    pub matched_terms: Vec<GlossaryEntry>,
    #[serde(default)]
    pub context_prev: Vec<String>,
    pub salt: Option<String>,
    pub timestamp: Option<u64>,
}

fn default_auto() -> String { "auto".to_string() }
fn default_zh() -> String { "zh-CN".to_string() }

#[derive(Debug, Clone, Serialize)]
pub struct HttpRequestSpec {
    pub method: String,
    pub url: String,
    pub headers: HashMap<String, String>,
    pub body: Option<String>,
}

fn now_unix_secs() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_secs())
        .unwrap_or(1766900000)
}

fn format_utc_date(ts_sec: u64) -> String {
    let z = (ts_sec / 86400) as i64 + 719468;
    let era = if z >= 0 { z } else { z - 146096 } / 146097;
    let doe = (z - era * 146097) as u64;
    let yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;
    let y = yoe as i64 + era * 400;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let d = doy - (153 * mp + 2) / 5 + 1;
    let m = if mp < 10 { mp + 3 } else { mp - 9 };
    let year = if m <= 2 { y + 1 } else { y };
    format!("{:04}-{:02}-{:02}", year, m, d)
}

fn lang_prompt_name(code: &str) -> &str {
    match code {
        "auto" => "the source language",
        "zh-CN" => "Simplified Chinese",
        "zh-TW" => "Traditional Chinese",
        "en" => "English",
        "ja" => "Japanese",
        "ko" => "Korean",
        "fr" => "French",
        "de" => "German",
        "es" => "Spanish",
        "ru" => "Russian",
        "pt" => "Portuguese",
        "ar" => "Arabic",
        other => other,
    }
}

fn map_lang(provider: &str, code: &str, is_target: bool) -> String {
    match provider {
        "deepl" => {
            if !is_target {
                let base = code.split('-').next().unwrap_or(code);
                if base.eq_ignore_ascii_case("auto") { return String::new(); }
                return base.to_ascii_uppercase();
            }
            match code {
                "auto" => "",
                "zh-CN" => "ZH-HANS",
                "zh-TW" => "ZH-HANT",
                "en" => "EN-US",
                "ja" => "JA",
                "ko" => "KO",
                "fr" => "FR",
                "de" => "DE",
                "es" => "ES",
                "ru" => "RU",
                "pt" => "PT-PT",
                "ar" => "AR",
                _ => return code.to_ascii_uppercase(),
            }.to_string()
        }
        "baidu" => match code {
            "auto" => "auto", "zh-CN" => "zh", "zh-TW" => "cht", "en" => "en",
            "ja" => "jp", "ko" => "kor", "fr" => "fra", "de" => "de", "es" => "spa",
            "ru" => "ru", "pt" => "pt", "ar" => "ara", _ => code,
        }.to_string(),
        "tencent" => match code {
            "auto" => "auto", "zh-CN" => "zh", "zh-TW" => "zh-TW", _ => code,
        }.to_string(),
        "youdao" => match code {
            "auto" => "auto", "zh-CN" => "zh-CHS", "zh-TW" => "zh-CHT", _ => code,
        }.to_string(),
        "microsoft" | "microsoft-free" => match code {
            "auto" => "", "zh-CN" => "zh-Hans", "zh-TW" => "zh-Hant", _ => code,
        }.to_string(),
        "niutrans" => match code {
            "auto" => "auto", "zh-CN" => "zh", "zh-TW" => "cht", _ => code,
        }.to_string(),
        _ => code.to_string(),
    }
}

fn build_llm_prompts(req: &TranslateReq) -> (String, String) {
    let tgt = lang_prompt_name(&req.target_lang);
    let src_part = if !req.source_lang.is_empty() && req.source_lang != "auto" {
        format!("from {} ", lang_prompt_name(&req.source_lang))
    } else {
        String::new()
    };

    let base_sys = if !req.custom_prompt.trim().is_empty() {
        req.custom_prompt.trim().to_string()
    } else {
        format!(
            "You are a professional document translator. Translate the user text {}into {}. Output ONLY the translated text without explanations, notes, quotes, or markdown wrappers.",
            src_part, tgt
        )
    };

    let mut extras = Vec::new();
    if req.has_inline_styles {
        extras.push("CRITICAL: Preserve all inline formatting tags such as <s1>...</s1>, <s2>...</s2> around the corresponding translated phrases accurately. Do not invent or remove tag IDs.".to_string());
    }
    let gl = format_glossary_prompt(&req.matched_terms);
    if !gl.is_empty() {
        extras.push(gl);
    }

    let sys = if extras.is_empty() {
        base_sys
    } else {
        format!("{}\n\n{}", base_sys, extras.join("\n\n"))
    };

    let user = if req.context_prev.is_empty() {
        req.text.clone()
    } else {
        let ctx_lines: Vec<String> = req
            .context_prev
            .iter()
            .enumerate()
            .map(|(i, c)| format!("[Prev {}]: {}", i + 1, c))
            .collect();
        format!(
            "Read-only preceding context for tone & terminology continuity (DO NOT translate this context):\n{}\n\nTranslate ONLY the following target paragraph:\n{}",
            ctx_lines.join("\n"),
            req.text
        )
    };
    (sys, user)
}

fn parse_extra_headers(raw: &str) -> Result<HashMap<String, String>, String> {
    if raw.trim().is_empty() {
        return Ok(HashMap::new());
    }
    serde_json::from_str::<HashMap<String, String>>(raw)
        .map_err(|e| format!("Invalid extraHeaders JSON: {}", e))
}

fn percent_encode(s: &str) -> String {
    const HEX: &[u8; 16] = b"0123456789ABCDEF";
    let mut out = String::with_capacity(s.len() * 2);
    for &b in s.as_bytes() {
        if b.is_ascii_alphanumeric() || matches!(b, b'-' | b'_' | b'.' | b'~') {
            out.push(b as char);
        } else {
            out.push('%');
            out.push(HEX[(b >> 4) as usize] as char);
            out.push(HEX[(b & 0x0f) as usize] as char);
        }
    }
    out
}

fn form_encode(pairs: &[(&str, &str)]) -> String {
    pairs
        .iter()
        .map(|(k, v)| format!("{}={}", percent_encode(k), percent_encode(v)))
        .collect::<Vec<_>>()
        .join("&")
}

fn youdao_truncate(q: &str) -> String {
    let chars: Vec<char> = q.chars().collect();
    if chars.len() <= 20 {
        return q.to_string();
    }
    let head: String = chars[..10].iter().collect();
    let tail: String = chars[chars.len() - 10..].iter().collect();
    format!("{}{}{}", head, chars.len(), tail)
}

pub fn extract_json_path(val: &Value, path_expr: &str) -> String {
    let clean = path_expr.trim().trim_start_matches('$').trim_start_matches('.');
    let mut cur = val;
    let bytes = clean.as_bytes();
    let mut i = 0;

    while i < bytes.len() {
        if bytes[i] == b'.' {
            i += 1;
            continue;
        }
        if bytes[i] == b'[' {
            if let Some(close) = clean[i + 1..].find(']') {
                let idx_str = &clean[i + 1..i + 1 + close];
                if let Ok(idx) = idx_str.parse::<usize>() {
                    match cur.get(idx) {
                        Some(next) => cur = next,
                        None => return String::new(),
                    }
                } else {
                    return String::new();
                }
                i += close + 2;
                continue;
            }
            return String::new();
        }
        let start = i;
        while i < bytes.len() && bytes[i] != b'.' && bytes[i] != b'[' {
            i += 1;
        }
        let key = &clean[start..i];
        match cur.get(key) {
            Some(next) => cur = next,
            None => return String::new(),
        }
    }

    match cur {
        Value::String(s) => s.clone(),
        Value::Null => String::new(),
        other => other.to_string(),
    }
}

pub fn build_provider_request(profile: &ProviderProfile, req: &TranslateReq) -> Result<HttpRequestSpec, String> {
    let ptype = if profile.provider_type.is_empty() { "openai-compat" } else { profile.provider_type.as_str() };
    let extra = if ptype == "custom-http" { HashMap::new() } else { parse_extra_headers(&profile.extra_headers)? };
    let temp = profile.temperature.unwrap_or(0.2);
    let use_markup = req.has_inline_styles || req.has_glossary_markup;

    match ptype {
        "openai-compat" => {
            let base = if profile.base_url.trim().is_empty() { "https://api.openai.com/v1" } else { profile.base_url.trim().trim_end_matches('/') };
            let url = if base.to_ascii_lowercase().ends_with("/chat/completions") {
                base.to_string()
            } else {
                format!("{}/chat/completions", base)
            };
            let (sys, usr) = build_llm_prompts(req);
            let mut headers = HashMap::new();
            headers.insert("Content-Type".into(), "application/json".into());
            if !profile.api_key.is_empty() {
                headers.insert("Authorization".into(), format!("Bearer {}", profile.api_key));
            }
            headers.extend(extra);
            let model = if profile.model.is_empty() { "gpt-4o-mini" } else { &profile.model };
            let mut body_obj = serde_json::Map::new();
            body_obj.insert("model".into(), json!(model));
            if !is_reasoning_model_no_temp(model) {
                body_obj.insert("temperature".into(), json!(temp));
            }
            body_obj.insert("messages".into(), json!([
                { "role": "system", "content": sys },
                { "role": "user", "content": usr }
            ]));
            Ok(HttpRequestSpec { method: "POST".into(), url, headers, body: Some(Value::Object(body_obj).to_string()) })
        }
        "anthropic" => {
            let base = if profile.base_url.trim().is_empty() { "https://api.anthropic.com" } else { profile.base_url.trim().trim_end_matches('/') };
            let url = if base.to_ascii_lowercase().ends_with("/v1/messages") { base.to_string() } else { format!("{}/v1/messages", base) };
            let (sys, usr) = build_llm_prompts(req);
            let mut headers = HashMap::new();
            headers.insert("Content-Type".into(), "application/json".into());
            headers.insert("x-api-key".into(), profile.api_key.clone());
            headers.insert("anthropic-version".into(), "2023-06-01".into());
            headers.extend(extra);
            let model = if profile.model.is_empty() { "claude-3-5-sonnet-20241022" } else { &profile.model };
            let body = json!({
                "model": model,
                "max_tokens": profile.max_tokens.unwrap_or(8192),
                "temperature": temp,
                "system": sys,
                "messages": [{ "role": "user", "content": usr }]
            }).to_string();
            Ok(HttpRequestSpec { method: "POST".into(), url, headers, body: Some(body) })
        }
        "gemini" => {
            let base = if profile.base_url.trim().is_empty() { "https://generativelanguage.googleapis.com" } else { profile.base_url.trim().trim_end_matches('/') };
            let model = if profile.model.is_empty() { "gemini-2.0-flash" } else { &profile.model };
            // Send API key in header instead of URL query string to prevent secret leakage in error logs
            let url = format!("{}/v1beta/models/{}:generateContent", base, percent_encode(model));
            let (sys, usr) = build_llm_prompts(req);
            let mut headers = HashMap::new();
            headers.insert("Content-Type".into(), "application/json".into());
            if !profile.api_key.is_empty() {
                headers.insert("x-goog-api-key".into(), profile.api_key.clone());
            }
            headers.extend(extra);
            let body = json!({
                "systemInstruction": { "parts": [{ "text": sys }] },
                "contents": [{ "role": "user", "parts": [{ "text": usr }] }],
                "generationConfig": { "temperature": temp }
            }).to_string();
            Ok(HttpRequestSpec { method: "POST".into(), url, headers, body: Some(body) })
        }
        "azure-openai" => {
            let base = profile.base_url.trim().trim_end_matches('/');
            if base.is_empty() {
                return Err("Azure OpenAI requires a non-empty Endpoint Base URL".into());
            }
            let dep = if !profile.deployment.is_empty() { &profile.deployment } else if !profile.model.is_empty() { &profile.model } else { "gpt-4o" };
            let ver = if !profile.api_version.is_empty() { &profile.api_version } else if !profile.region.is_empty() { &profile.region } else { "2024-06-01" };
            let url = format!("{}/openai/deployments/{}/chat/completions?api-version={}", base, percent_encode(dep), percent_encode(ver));
            let (sys, usr) = build_llm_prompts(req);
            let mut headers = HashMap::new();
            headers.insert("Content-Type".into(), "application/json".into());
            headers.insert("api-key".into(), profile.api_key.clone());
            headers.extend(extra);
            let mut body_obj = serde_json::Map::new();
            if !is_reasoning_model_no_temp(dep) {
                body_obj.insert("temperature".into(), json!(temp));
            }
            body_obj.insert("messages".into(), json!([
                { "role": "system", "content": sys },
                { "role": "user", "content": usr }
            ]));
            Ok(HttpRequestSpec { method: "POST".into(), url, headers, body: Some(Value::Object(body_obj).to_string()) })
        }
        "deepl" => {
            let is_free = profile.deepl_tier == "free" || profile.api_key.ends_with(":fx");
            let url = if !profile.base_url.trim().is_empty() {
                profile.base_url.trim().to_string()
            } else if is_free {
                "https://api-free.deepl.com/v2/translate".to_string()
            } else {
                "https://api.deepl.com/v2/translate".to_string()
            };
            let send_text = if use_markup { escape_xml_preserving_markup(&req.text) } else { req.text.clone() };
            let mut obj = serde_json::Map::new();
            obj.insert("text".into(), json!([send_text]));
            obj.insert("target_lang".into(), json!(map_lang("deepl", &req.target_lang, true)));
            let src = map_lang("deepl", &req.source_lang, false);
            if !src.is_empty() { obj.insert("source_lang".into(), json!(src)); }
            if use_markup {
                obj.insert("tag_handling".into(), json!("xml"));
                if req.has_glossary_markup {
                    obj.insert("ignore_tags".into(), json!(["g"]));
                }
            }
            let mut headers = HashMap::new();
            headers.insert("Content-Type".into(), "application/json".into());
            headers.insert("Authorization".into(), format!("DeepL-Auth-Key {}", profile.api_key));
            headers.extend(extra);
            Ok(HttpRequestSpec { method: "POST".into(), url, headers, body: Some(Value::Object(obj).to_string()) })
        }
        "baidu" => {
            let salt = req.salt.clone().unwrap_or_else(unique_salt);
            let sign_raw = format!("{}{}{}{}", profile.app_id, req.text, salt, profile.api_key);
            let sign = md5_hex(sign_raw.as_bytes());
            let url = if profile.base_url.trim().is_empty() {
                "https://fanyi-api.baidu.com/api/trans/vip/translate".to_string()
            } else {
                profile.base_url.trim().to_string()
            };
            let from = map_lang("baidu", &req.source_lang, false);
            let to = map_lang("baidu", &req.target_lang, true);
            let body = form_encode(&[
                ("q", &req.text), ("from", &from), ("to", &to),
                ("appid", &profile.app_id), ("salt", &salt), ("sign", &sign),
            ]);
            let mut headers = HashMap::new();
            headers.insert("Content-Type".into(), "application/x-www-form-urlencoded".into());
            headers.extend(extra);
            Ok(HttpRequestSpec { method: "POST".into(), url, headers, body: Some(body) })
        }
        "tencent" => {
            let ts = req.timestamp.unwrap_or_else(now_unix_secs);
            let date_str = format_utc_date(ts);
            let url = if profile.base_url.trim().is_empty() {
                "https://tmt.tencentcloudapi.com".to_string()
            } else {
                profile.base_url.trim().to_string()
            };
            let host = url
                .trim_start_matches("https://")
                .trim_start_matches("http://")
                .split('/')
                .next()
                .unwrap_or("tmt.tencentcloudapi.com")
                .to_ascii_lowercase();
            let payload = json!({
                "SourceText": req.text,
                "Source": map_lang("tencent", &req.source_lang, false),
                "Target": map_lang("tencent", &req.target_lang, true),
                "ProjectId": profile.project_id
            }).to_string();
            let ct = "application/json; charset=utf-8";
            let canonical_headers = format!("content-type:{}\nhost:{}\n", ct, host);
            let signed_headers = "content-type;host";
            let hashed_payload = sha256_hex(payload.as_bytes());
            let canonical_req = format!("POST\n/\n\n{}\n{}\n{}", canonical_headers, signed_headers, hashed_payload);
            let cred_scope = format!("{}/tmt/tc3_request", date_str);
            let str_to_sign = format!("TC3-HMAC-SHA256\n{}\n{}\n{}", ts, cred_scope, sha256_hex(canonical_req.as_bytes()));

            let k_date = hmac_sha256_bytes(format!("TC3{}", profile.api_key).as_bytes(), date_str.as_bytes());
            let k_service = hmac_sha256_bytes(&k_date, b"tmt");
            let k_signing = hmac_sha256_bytes(&k_service, b"tc3_request");
            let sig = hmac_sha256_hex(&k_signing, str_to_sign.as_bytes());
            let auth = format!(
                "TC3-HMAC-SHA256 Credential={}/{}, SignedHeaders={}, Signature={}",
                profile.app_id, cred_scope, signed_headers, sig
            );

            let region = if profile.region.is_empty() { "ap-beijing" } else { &profile.region };
            let mut headers = HashMap::new();
            headers.insert("Content-Type".into(), ct.into());
            headers.insert("Host".into(), host);
            headers.insert("X-TC-Action".into(), "TextTranslate".into());
            headers.insert("X-TC-Version".into(), "2018-03-21".into());
            headers.insert("X-TC-Timestamp".into(), ts.to_string());
            headers.insert("X-TC-Region".into(), region.into());
            headers.insert("Authorization".into(), auth);
            headers.extend(extra);
            Ok(HttpRequestSpec { method: "POST".into(), url, headers, body: Some(payload) })
        }
        "youdao" => {
            let ts = req.timestamp.unwrap_or_else(now_unix_secs);
            let curtime = ts.to_string();
            let salt = req.salt.clone().unwrap_or_else(unique_salt);
            let sign_raw = format!("{}{}{}{}{}", profile.app_id, youdao_truncate(&req.text), salt, curtime, profile.api_key);
            let sign = sha256_hex(sign_raw.as_bytes());
            let url = if profile.base_url.trim().is_empty() {
                "https://openapi.youdao.com/api".to_string()
            } else {
                profile.base_url.trim().to_string()
            };
            let from = map_lang("youdao", &req.source_lang, false);
            let to = map_lang("youdao", &req.target_lang, true);
            let body = form_encode(&[
                ("q", &req.text), ("from", &from), ("to", &to),
                ("appKey", &profile.app_id), ("salt", &salt), ("sign", &sign),
                ("signType", "v3"), ("curtime", &curtime),
            ]);
            let mut headers = HashMap::new();
            headers.insert("Content-Type".into(), "application/x-www-form-urlencoded".into());
            headers.extend(extra);
            Ok(HttpRequestSpec { method: "POST".into(), url, headers, body: Some(body) })
        }
        "microsoft-free" => {
            let base = if profile.base_url.trim().is_empty() {
                "https://edge.microsoft.com/translate/translatetext"
            } else {
                profile.base_url.trim()
            };
            let src = map_lang("microsoft-free", &req.source_lang, false);
            let tgt = map_lang("microsoft-free", &req.target_lang, true);
            let sep = if base.contains('?') { '&' } else { '?' };
            let mut url = format!("{}{}to={}&isEnterpriseClient=false", base, sep, percent_encode(&tgt));
            if !src.is_empty() { url.push_str(&format!("&from={}", percent_encode(&src))); }
            let send_text = if use_markup {
                url.push_str("&textType=html");
                escape_xml_preserving_markup(&req.text)
            } else {
                req.text.clone()
            };
            let mut headers = HashMap::new();
            headers.insert("Content-Type".into(), "application/json".into());
            headers.insert("User-Agent".into(), "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0".into());
            headers.extend(extra);
            let body = json!([send_text]).to_string();
            Ok(HttpRequestSpec { method: "POST".into(), url, headers, body: Some(body) })
        }
        "microsoft" => {
            let base = if profile.base_url.trim().is_empty() {
                "https://api.cognitive.microsofttranslator.com"
            } else {
                profile.base_url.trim().trim_end_matches('/')
            };
            let src = map_lang("microsoft", &req.source_lang, false);
            let tgt = map_lang("microsoft", &req.target_lang, true);
            let mut url = format!("{}/translate?api-version=3.0&to={}", base, percent_encode(&tgt));
            if !src.is_empty() { url.push_str(&format!("&from={}", percent_encode(&src))); }
            let send_text = if use_markup {
                url.push_str("&textType=html");
                escape_xml_preserving_markup(&req.text)
            } else {
                req.text.clone()
            };
            let mut headers = HashMap::new();
            headers.insert("Content-Type".into(), "application/json".into());
            headers.insert("Ocp-Apim-Subscription-Key".into(), profile.api_key.clone());
            if !profile.region.is_empty() {
                headers.insert("Ocp-Apim-Subscription-Region".into(), profile.region.clone());
            }
            headers.extend(extra);
            let body = json!([{ "Text": send_text }]).to_string();
            Ok(HttpRequestSpec { method: "POST".into(), url, headers, body: Some(body) })
        }
        "google" => {
            let base = if profile.base_url.trim().is_empty() {
                "https://translation.googleapis.com/language/translate/v2"
            } else {
                profile.base_url.trim()
            };
            let url = base.to_string();
            let send_text = if use_markup { escape_xml_preserving_markup(&req.text) } else { req.text.clone() };
            let mut obj = serde_json::Map::new();
            obj.insert("q".into(), json!(send_text));
            obj.insert("target".into(), json!(req.target_lang));
            obj.insert("format".into(), json!(if use_markup { "html" } else { "text" }));
            if !req.source_lang.is_empty() && req.source_lang != "auto" {
                obj.insert("source".into(), json!(req.source_lang));
            }
            let mut headers = HashMap::new();
            headers.insert("Content-Type".into(), "application/json".into());
            if !profile.api_key.is_empty() {
                headers.insert("X-Goog-Api-Key".into(), profile.api_key.clone());
            }
            headers.extend(extra);
            Ok(HttpRequestSpec { method: "POST".into(), url, headers, body: Some(Value::Object(obj).to_string()) })
        }
        "niutrans" => {
            let url = if profile.base_url.trim().is_empty() {
                "https://api.niutrans.com/NiuTransServer/translation".to_string()
            } else {
                profile.base_url.trim().to_string()
            };
            let mut headers = HashMap::new();
            headers.insert("Content-Type".into(), "application/json".into());
            headers.extend(extra);
            let body = json!({
                "from": map_lang("niutrans", &req.source_lang, false),
                "to": map_lang("niutrans", &req.target_lang, true),
                "apikey": profile.api_key,
                "src_text": req.text
            }).to_string();
            Ok(HttpRequestSpec { method: "POST".into(), url, headers, body: Some(body) })
        }
        "custom-http" => {
            if profile.base_url.trim().is_empty() {
                return Err("Custom HTTP requires a non-empty Request URL".into());
            }
            let (sys, _) = build_llm_prompts(req);
            let json_esc = |v: &str| {
                let s = serde_json::to_string(v).unwrap_or_default();
                s[1..s.len().saturating_sub(1)].to_string()
            };
            let fill = |tpl: &str, mode: u8| -> String {
                let mut out = String::with_capacity(tpl.len() + 32);
                let mut rest = tpl;
                while let Some(pos) = rest.find("{{") {
                    out.push_str(&rest[..pos]);
                    let after = &rest[pos + 2..];
                    if let Some(end) = after.find("}}") {
                        let key = &after[..end];
                        let val_opt = match key {
                            "text" => Some(req.text.as_str()),
                            "source" => Some(req.source_lang.as_str()),
                            "target" => Some(req.target_lang.as_str()),
                            "system_prompt" => Some(sys.as_str()),
                            "api_key" => Some(profile.api_key.as_str()),
                            "model" => Some(profile.model.as_str()),
                            _ => None,
                        };
                        if let Some(v) = val_opt {
                            match mode {
                                1 => out.push_str(&json_esc(v)),
                                2 => out.push_str(&percent_encode(v)),
                                _ => out.push_str(v),
                            }
                            rest = &after[end + 2..];
                            continue;
                        }
                    }
                    out.push_str("{{");
                    rest = after;
                }
                out.push_str(rest);
                out
            };
            let method = if profile.http_method.trim().is_empty() { "POST".to_string() } else { profile.http_method.trim().to_ascii_uppercase() };
            let url = fill(&profile.base_url, 2);
            let hdr_raw = if profile.extra_headers.trim().is_empty() { r#"{"Content-Type":"application/json"}"# } else { &profile.extra_headers };
            let headers = parse_extra_headers(&fill(hdr_raw, 1))?;
            let body_tpl = if profile.body_template.trim().is_empty() { r#"{"text":"{{text}}","target":"{{target}}"}"# } else { &profile.body_template };
            let body = if method == "GET" || method == "HEAD" { None } else { Some(fill(body_tpl, 1)) };
            Ok(HttpRequestSpec { method, url, headers, body })
        }
        other => Err(format!("Unsupported provider type: {}", other)),
    }
}

pub fn parse_provider_response(profile: &ProviderProfile, status: u16, response_text: &str) -> Result<String, String> {
    parse_provider_response_ext(profile, status, response_text, None, false)
}

/// Parses provider responses with optional HTML-entity decoding control (`is_html` / `defer_unescape`).
/// When `defer_unescape == true` (e.g. inline `<sN>` styles active), HTML entities remain escaped
/// until `decode_inline_styles_ext(..., true)` decodes them safely per text span!
pub fn parse_provider_response_ext(
    profile: &ProviderProfile,
    status: u16,
    response_text: &str,
    is_html: Option<bool>,
    defer_unescape: bool,
) -> Result<String, String> {
    if !(200..300).contains(&status) {
        let preview: String = response_text.chars().take(300).collect();
        return Err(format!("HTTP {}: {}", status, preview));
    }
    let ptype = if profile.provider_type.is_empty() { "openai-compat" } else { profile.provider_type.as_str() };
    let data: Value = match serde_json::from_str(response_text) {
        Ok(v) => v,
        Err(_) => {
            if ptype == "custom-http" && profile.response_path.trim().is_empty() {
                return Ok(response_text.trim().to_string());
            }
            let preview: String = response_text.chars().take(200).collect();
            return Err(format!("Invalid JSON response: {}", preview));
        }
    };

    let should_unescape = |default_html: bool| -> bool {
        !defer_unescape && is_html.unwrap_or(default_html)
    };

    match ptype {
        "openai-compat" | "azure-openai" => {
            let refusal = extract_json_path(&data, "choices[0].message.refusal");
            if !refusal.trim().is_empty() {
                return Err(format!("Model refused request: {}", refusal.trim()));
            }
            let s = extract_json_path(&data, "choices[0].message.content");
            if s.trim().is_empty() {
                let reason = extract_json_path(&data, "choices[0].finish_reason");
                if !reason.is_empty() && reason != "stop" {
                    return Err(format!("OpenAI API returned empty content (finish_reason={})", reason));
                }
                return Err("Empty completion from OpenAI-compatible API".into());
            }
            let cleaned = clean_llm_output(&s)?;
            if cleaned.is_empty() { Err("Empty completion after cleaning reasoning tags".into()) } else { Ok(cleaned) }
        }
        "anthropic" => {
            let mut out = String::new();
            if let Some(arr) = data.get("content").and_then(|v| v.as_array()) {
                for blk in arr {
                    if blk.get("type").and_then(|v| v.as_str()) == Some("text") {
                        if let Some(t) = blk.get("text").and_then(|v| v.as_str()) {
                            out.push_str(t);
                        }
                    }
                }
            }
            if out.trim().is_empty() {
                return Err("Empty response from Anthropic API".into());
            }
            let cleaned = clean_llm_output(&out)?;
            if cleaned.is_empty() { Err("Empty response from Anthropic API".into()) } else { Ok(cleaned) }
        }
        "gemini" => {
            let block = extract_json_path(&data, "promptFeedback.blockReason");
            if !block.trim().is_empty() {
                return Err(format!("Gemini blocked prompt: {}", block));
            }
            let mut out = String::new();
            if let Some(parts) = data.pointer("/candidates/0/content/parts").and_then(|v| v.as_array()) {
                for p in parts {
                    // Skip Gemini 2.5 thinking parts (`"thought": true`)
                    if p.get("thought").and_then(|v| v.as_bool()) == Some(true) {
                        continue;
                    }
                    if let Some(t) = p.get("text").and_then(|v| v.as_str()) {
                        out.push_str(t);
                    }
                }
            }
            if out.trim().is_empty() {
                let fin = extract_json_path(&data, "candidates[0].finishReason");
                if !fin.is_empty() && fin != "STOP" {
                    return Err(format!("Gemini returned no text (finishReason={})", fin));
                }
                return Err("Empty response from Gemini API".into());
            }
            let cleaned = clean_llm_output(&out)?;
            if cleaned.is_empty() { Err("Empty response from Gemini API".into()) } else { Ok(cleaned) }
        }
        "deepl" => {
            let raw = extract_json_path(&data, "translations[0].text");
            let s = if should_unescape(true) { unescape_html_entities_full(&raw) } else { raw };
            if s.trim().is_empty() { Err("Empty response from DeepL API".into()) } else { Ok(s.trim().into()) }
        }
        "baidu" => {
            if let Some(code) = data.get("error_code").filter(|v| !v.is_null() && v.as_str() != Some("") && v.as_str() != Some("0") && v.as_i64() != Some(0)) {
                return Err(format!("Baidu error {}: {}", code, data.get("error_msg").and_then(|v| v.as_str()).unwrap_or("")));
            }
            let parts: Vec<String> = data
                .get("trans_result")
                .and_then(|v| v.as_array())
                .map(|arr| arr.iter().filter_map(|x| x.get("dst").and_then(|d| d.as_str()).map(|s| s.to_string())).collect())
                .unwrap_or_default();
            let joined = parts.join("\n");
            if joined.trim().is_empty() { Err("Empty response from Baidu Translate".into()) } else { Ok(joined.trim().to_string()) }
        }
        "tencent" => {
            if let Some(err) = data.pointer("/Response/Error") {
                return Err(format!(
                    "Tencent error {}: {}",
                    err.get("Code").and_then(|v| v.as_str()).unwrap_or(""),
                    err.get("Message").and_then(|v| v.as_str()).unwrap_or("")
                ));
            }
            let s = extract_json_path(&data, "Response.TargetText");
            if s.trim().is_empty() { Err("Empty response from Tencent TMT".into()) } else { Ok(s.trim().into()) }
        }
        "youdao" => {
            if let Some(v) = data.get("errorCode").filter(|v| !v.is_null()) {
                let code_s = v.as_str().map(|s| s.to_string()).unwrap_or_else(|| v.to_string());
                if !code_s.is_empty() && code_s != "0" {
                    return Err(format!("Youdao error {}", code_s));
                }
            }
            let parts: Vec<String> = data
                .get("translation")
                .and_then(|v| v.as_array())
                .map(|arr| arr.iter().filter_map(|x| x.as_str().map(|s| s.to_string())).collect())
                .unwrap_or_default();
            let joined = parts.join("\n");
            if joined.trim().is_empty() { Err("Empty response from Youdao Translate".into()) } else { Ok(joined.trim().to_string()) }
        }
        "microsoft" | "microsoft-free" => {
            let raw = extract_json_path(&data, "[0].translations[0].text");
            let s = if should_unescape(true) { unescape_html_entities_full(&raw) } else { raw };
            if s.trim().is_empty() { Err("Empty response from Microsoft/Azure Translator".into()) } else { Ok(s.trim().into()) }
        }
        "google" => {
            let raw = extract_json_path(&data, "data.translations[0].translatedText");
            let s = if should_unescape(true) { unescape_html_entities_full(&raw) } else { raw };
            if s.trim().is_empty() { Err("Empty response from Google Translate".into()) } else { Ok(s.trim().into()) }
        }
        "niutrans" => {
            if let Some(code) = data.get("error_code").filter(|v| !v.is_null() && v.as_str() != Some("") && v.as_str() != Some("0") && v.as_i64() != Some(0)) {
                return Err(format!("NiuTrans error {}: {}", code, data.get("error_msg").and_then(|v| v.as_str()).unwrap_or("")));
            }
            let s = extract_json_path(&data, "tgt_text");
            if s.trim().is_empty() { Err("Empty response from NiuTrans API".into()) } else { Ok(s.trim().into()) }
        }
        "custom-http" => {
            let path = if profile.response_path.trim().is_empty() { "text" } else { profile.response_path.trim() };
            let s = extract_json_path(&data, path);
            if s.trim().is_empty() { Err(format!("Empty value at responsePath: {}", path)) } else { Ok(s.trim().into()) }
        }
        other => Err(format!("Unsupported provider type: {}", other)),
    }
}
