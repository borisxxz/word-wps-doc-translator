pub mod chunker;
pub mod crypto_sign;
pub mod glossary;
pub mod inline_tags;
pub mod providers;
pub mod smart_skip;

use serde::{Deserialize, Serialize};
use serde_json::{json, Value};
use std::collections::HashMap;
use std::ffi::{CStr, CString};
use std::os::raw::c_char;

use crate::chunker::split_paragraph_chunks;
use crate::glossary::{
    match_relevant_terms, parse_glossary_text, prepare_mt_glossary, restore_mt_glossary,
    GlossaryEntry, MtGlossaryReplacement,
};
use crate::inline_tags::{decode_inline_styles_ext, encode_inline_styles, RunInput, RunStyle};
use crate::providers::{build_provider_request, parse_provider_response_ext, ProviderProfile, TranslateReq};
use crate::smart_skip::should_skip_paragraph_with_src;

#[derive(Deserialize)]
struct RpcRequest {
    method: String,
    #[serde(default)]
    params: Value,
}

#[derive(Serialize)]
struct RpcResponse {
    ok: bool,
    #[serde(skip_serializing_if = "Option::is_none")]
    result: Option<Value>,
    #[serde(skip_serializing_if = "Option::is_none")]
    error: Option<String>,
}

pub fn dispatch_json(req_str: &str) -> String {
    let resp = match serde_json::from_str::<RpcRequest>(req_str) {
        Err(e) => RpcResponse { ok: false, result: None, error: Some(format!("Invalid JSON: {}", e)) },
        Ok(req) => match handle_method(&req.method, req.params) {
            Ok(val) => RpcResponse { ok: true, result: Some(val), error: None },
            Err(err) => RpcResponse { ok: false, result: None, error: Some(err) },
        },
    };
    serde_json::to_string(&resp).unwrap_or_else(|_| r#"{"ok":false,"error":"Serialization error"}"#.to_string())
}

fn handle_method(method: &str, params: Value) -> Result<Value, String> {
    match method {
        "should_skip" => {
            #[derive(Deserialize)]
            #[serde(rename_all = "camelCase")]
            struct P {
                text: String,
                #[serde(default = "d_true")]
                smart_skip: bool,
                #[serde(default = "d_true")]
                skip_target_lang: bool,
                #[serde(default = "d_auto")]
                source_lang: String,
                #[serde(default)]
                target_lang: String,
            }
            fn d_true() -> bool { true }
            fn d_auto() -> String { "auto".to_string() }
            let p: P = serde_json::from_value(params).map_err(|e| e.to_string())?;
            let r = should_skip_paragraph_with_src(&p.text, p.smart_skip, p.skip_target_lang, &p.source_lang, &p.target_lang);
            serde_json::to_value(r).map_err(|e| e.to_string())
        }
        "encode_inline_styles" => {
            #[derive(Deserialize)]
            struct P { text: String, #[serde(default)] runs: Vec<RunInput> }
            let p: P = serde_json::from_value(params).map_err(|e| e.to_string())?;
            serde_json::to_value(encode_inline_styles(&p.text, &p.runs)).map_err(|e| e.to_string())
        }
        "decode_inline_styles" => {
            #[derive(Deserialize)]
            #[serde(rename_all = "camelCase")]
            struct P {
                text: String,
                #[serde(default)]
                style_map: HashMap<String, RunStyle>,
                #[serde(default)]
                unescape_html: bool,
            }
            let p: P = serde_json::from_value(params).map_err(|e| e.to_string())?;
            serde_json::to_value(decode_inline_styles_ext(&p.text, &p.style_map, p.unescape_html)).map_err(|e| e.to_string())
        }
        "parse_glossary" => {
            #[derive(Deserialize)]
            struct P { text: String }
            let p: P = serde_json::from_value(params).map_err(|e| e.to_string())?;
            serde_json::to_value(parse_glossary_text(&p.text)).map_err(|e| e.to_string())
        }
        "match_glossary" => {
            #[derive(Deserialize)]
            struct P { text: String, #[serde(default)] entries: Vec<GlossaryEntry> }
            let p: P = serde_json::from_value(params).map_err(|e| e.to_string())?;
            serde_json::to_value(match_relevant_terms(&p.text, &p.entries)).map_err(|e| e.to_string())
        }
        "prepare_mt_glossary" => {
            #[derive(Deserialize)]
            #[serde(rename_all = "camelCase")]
            struct P {
                text: String,
                #[serde(default)]
                matched_terms: Vec<GlossaryEntry>,
                #[serde(default)]
                provider_type: String,
                #[serde(default)]
                source_lang: String,
                #[serde(default)]
                target_lang: String,
            }
            let p: P = serde_json::from_value(params).map_err(|e| e.to_string())?;
            serde_json::to_value(prepare_mt_glossary(&p.text, &p.matched_terms, &p.provider_type, &p.source_lang, &p.target_lang))
                .map_err(|e| e.to_string())
        }
        "restore_mt_glossary" => {
            #[derive(Deserialize)]
            #[serde(rename_all = "camelCase")]
            struct P {
                text: String,
                #[serde(default)]
                replacements: Vec<MtGlossaryReplacement>,
            }
            let p: P = serde_json::from_value(params).map_err(|e| e.to_string())?;
            serde_json::to_value(restore_mt_glossary(&p.text, &p.replacements)).map_err(|e| e.to_string())
        }
        "split_chunks" => {
            #[derive(Deserialize)]
            #[serde(rename_all = "camelCase")]
            struct P {
                text: String,
                #[serde(default)]
                provider_type: String,
            }
            let p: P = serde_json::from_value(params).map_err(|e| e.to_string())?;
            let chunks = split_paragraph_chunks(&p.text, &p.provider_type);
            Ok(json!({ "chunks": chunks }))
        }
        "build_provider_request" => {
            #[derive(Deserialize)]
            struct P { profile: ProviderProfile, request: TranslateReq }
            let p: P = serde_json::from_value(params).map_err(|e| e.to_string())?;
            let spec = build_provider_request(&p.profile, &p.request)?;
            serde_json::to_value(spec).map_err(|e| e.to_string())
        }
        "parse_provider_response" => {
            #[derive(Deserialize)]
            #[serde(rename_all = "camelCase")]
            struct P {
                profile: ProviderProfile,
                status: u16,
                body: String,
                #[serde(default)]
                is_html: Option<bool>,
                #[serde(default)]
                defer_unescape: bool,
            }
            let p: P = serde_json::from_value(params).map_err(|e| e.to_string())?;
            let text = parse_provider_response_ext(&p.profile, p.status, &p.body, p.is_html, p.defer_unescape)?;
            Ok(json!({ "text": text }))
        }
        "get_catalog" => Ok(crate::providers::get_catalog_json()),
        _ => Err(format!("Unknown method: {}", method)),
    }
}

/// Single JSON-FFI entry point for C# / native callers.
#[no_mangle]
pub extern "C" fn dt_invoke(req_json: *const c_char) -> *mut c_char {
    let out = if req_json.is_null() {
        r#"{"ok":false,"error":"Null request pointer"}"#.to_string()
    } else {
        unsafe {
            match CStr::from_ptr(req_json).to_str() {
                Ok(s) => dispatch_json(s),
                Err(e) => format!(r#"{{"ok":false,"error":"UTF-8 error: {}"}}"#, e),
            }
        }
    };
    CString::new(out)
        .unwrap_or_else(|_| CString::new(r#"{"ok":false,"error":"NUL byte in response"}"#).unwrap())
        .into_raw()
}

/// Releases strings allocated by `dt_invoke`.
#[no_mangle]
pub extern "C" fn dt_free(ptr: *mut c_char) {
    if !ptr.is_null() {
        unsafe {
            let _ = CString::from_raw(ptr);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::crypto_sign::{hmac_sha256_hex, md5_hex, sha256_hex};
    use crate::inline_tags::decode_inline_styles;
    use crate::providers::parse_provider_response;
    use crate::smart_skip::should_skip_paragraph;

    #[test]
    fn test_crypto_rfc_vectors() {
        assert_eq!(md5_hex(b"abc"), "900150983cd24fb0d6963f7d28e17f72");
        assert_eq!(
            sha256_hex(b"abc"),
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"
        );
        assert_eq!(
            hmac_sha256_hex(b"key", b"The quick brown fox jumps over the lazy dog"),
            "f7bc83f430538424b13298e6aa6fb143ef4d59a14946175997479dbc2d1a3cd8"
        );
    }

    #[test]
    fn test_smart_skip_and_inline_tags() {
        assert!(should_skip_paragraph("123,456.78%", true, true, "zh-CN").skip);
        assert!(should_skip_paragraph("这是一段简体中文测试。", true, true, "zh-CN").skip);
        assert!(!should_skip_paragraph("Translate this paragraph.", true, true, "zh-CN").skip);

        let runs = vec![
            RunInput { start: 0, end: 4, color: "#000000".into(), ..Default::default() },
            RunInput { start: 4, end: 13, bold: true, color: "#DC2626".into(), ..Default::default() },
            RunInput { start: 13, end: 26, color: "#000000".into(), ..Default::default() },
        ];
        let enc = encode_inline_styles("See important notice here.", &runs);
        assert!(enc.has_inline_styles);
        assert_eq!(enc.tagged_text, "See <s1>important</s1> notice here.");

        let dec = decode_inline_styles("请查看<s1>重要</s1>通知。", &enc.style_map);
        assert_eq!(dec.plain_text, "请查看重要通知。");
        assert_eq!(dec.styled_spans.len(), 1);
        assert_eq!(dec.styled_spans[0].start, 3);
        assert_eq!(dec.styled_spans[0].end, 5);
        assert!(dec.styled_spans[0].style.bold);
    }

    #[test]
    fn test_all_13_providers_build_and_parse() {
        let req = TranslateReq {
            text: "Hello world".into(),
            source_lang: "en".into(),
            target_lang: "zh-CN".into(),
            salt: Some("12345".into()),
            timestamp: Some(1766900000),
            ..Default::default()
        };

        let p_oai = ProviderProfile { provider_type: "openai-compat".into(), base_url: "https://api.deepseek.com/v1".into(), api_key: "sk-1".into(), model: "deepseek-chat".into(), ..Default::default() };
        assert_eq!(build_provider_request(&p_oai, &req).unwrap().url, "https://api.deepseek.com/v1/chat/completions");
        assert_eq!(parse_provider_response(&p_oai, 200, r#"{"choices":[{"message":{"content":"你好世界"}}]}"#).unwrap(), "你好世界");

        let p_tc = ProviderProfile { provider_type: "tencent".into(), app_id: "AKID".into(), api_key: "SECRET".into(), region: "ap-beijing".into(), ..Default::default() };
        let tc_req = build_provider_request(&p_tc, &req).unwrap();
        assert!(tc_req.headers.get("Authorization").unwrap().starts_with("TC3-HMAC-SHA256 Credential=AKID/"));
        assert_eq!(parse_provider_response(&p_tc, 200, r#"{"Response":{"TargetText":"你好世界"}}"#).unwrap(), "你好世界");

        let p_bd = ProviderProfile { provider_type: "baidu".into(), app_id: "app1".into(), api_key: "sec1".into(), ..Default::default() };
        assert!(build_provider_request(&p_bd, &req).unwrap().body.unwrap().contains(&md5_hex(b"app1Hello world12345sec1")));
        assert_eq!(parse_provider_response(&p_bd, 200, r#"{"trans_result":[{"dst":"你好世界"}]}"#).unwrap(), "你好世界");

        let p_yd = ProviderProfile { provider_type: "youdao".into(), app_id: "yd1".into(), api_key: "ydsec".into(), ..Default::default() };
        assert!(build_provider_request(&p_yd, &req).unwrap().body.unwrap().contains("signType=v3"));
        assert_eq!(parse_provider_response(&p_yd, 200, r#"{"errorCode":"0","translation":["你好世界"]}"#).unwrap(), "你好世界");

        let p_dl = ProviderProfile { provider_type: "deepl".into(), api_key: "abc:fx".into(), ..Default::default() };
        assert_eq!(build_provider_request(&p_dl, &req).unwrap().url, "https://api-free.deepl.com/v2/translate");
        assert_eq!(parse_provider_response(&p_dl, 200, r#"{"translations":[{"text":"你好世界"}]}"#).unwrap(), "你好世界");

        let p_niu = ProviderProfile { provider_type: "niutrans".into(), api_key: "niu1".into(), ..Default::default() };
        assert_eq!(parse_provider_response(&p_niu, 200, r#"{"tgt_text":"你好世界"}"#).unwrap(), "你好世界");

        let p_cust = ProviderProfile {
            provider_type: "custom-http".into(),
            base_url: "http://127.0.0.1:9000/tr".into(),
            body_template: r#"{"q":"{{text}}","to":"{{target}}"}"#.into(),
            response_path: "data.items[0].out".into(),
            ..Default::default()
        };
        assert_eq!(parse_provider_response(&p_cust, 200, r#"{"data":{"items":[{"out":"你好世界"}]}}"#).unwrap(), "你好世界");

        let p_ms_free = ProviderProfile { provider_type: "microsoft-free".into(), ..Default::default() };
        let r_ms_free = build_provider_request(&p_ms_free, &req).unwrap();
        assert!(r_ms_free.url.starts_with("https://edge.microsoft.com/translate/translatetext"));
        assert_eq!(r_ms_free.body.as_deref(), Some(r#"["Hello world"]"#));
        assert_eq!(parse_provider_response(&p_ms_free, 200, r#"[{"translations":[{"text":"你好世界"}]}]"#).unwrap(), "你好世界");

        let p_ms = ProviderProfile { provider_type: "microsoft".into(), api_key: "ms-1".into(), region: "eastasia".into(), ..Default::default() };
        let r_ms = build_provider_request(&p_ms, &req).unwrap();
        assert!(r_ms.url.starts_with("https://api.cognitive.microsofttranslator.com/translate?api-version=3.0"));
        assert_eq!(r_ms.headers.get("Ocp-Apim-Subscription-Region").map(String::as_str), Some("eastasia"));
        assert_eq!(parse_provider_response(&p_ms, 200, r#"[{"translations":[{"text":"你好世界"}]}]"#).unwrap(), "你好世界");

        let p_anth = ProviderProfile { provider_type: "anthropic".into(), api_key: "ant-1".into(), model: "claude-3-5-sonnet-20241022".into(), ..Default::default() };
        let r_anth = build_provider_request(&p_anth, &req).unwrap();
        assert_eq!(r_anth.headers.get("x-api-key").map(String::as_str), Some("ant-1"));
        assert_eq!(parse_provider_response(&p_anth, 200, r#"{"content":[{"type":"text","text":"你好"},{"type":"text","text":"世界"}]}"#).unwrap(), "你好世界");

        // Gemini & Google now send API keys via headers (never URL query strings)
        let p_gem = ProviderProfile { provider_type: "gemini".into(), api_key: "gm-1".into(), model: "gemini-2.5-flash".into(), ..Default::default() };
        let r_gem = build_provider_request(&p_gem, &req).unwrap();
        assert!(!r_gem.url.contains("gm-1"));
        assert_eq!(r_gem.headers.get("x-goog-api-key").map(String::as_str), Some("gm-1"));
        // Gemini 2.5 thinking part skipped!
        assert_eq!(
            parse_provider_response(&p_gem, 200, r#"{"candidates":[{"content":{"parts":[{"thought":true,"text":"internal reasoning"},{"text":"你好世界"}]}}]}"#).unwrap(),
            "你好世界"
        );

        let p_az = ProviderProfile { provider_type: "azure-openai".into(), base_url: "https://myres.openai.azure.com".into(), deployment: "gpt4o".into(), api_version: "2024-06-01".into(), api_key: "az-1".into(), ..Default::default() };
        assert!(build_provider_request(&p_az, &req).unwrap().url.ends_with("/openai/deployments/gpt4o/chat/completions?api-version=2024-06-01"));
        assert_eq!(parse_provider_response(&p_az, 200, r#"{"choices":[{"message":{"content":"你好世界"}}]}"#).unwrap(), "你好世界");

        let p_gc = ProviderProfile { provider_type: "google".into(), api_key: "g-1".into(), ..Default::default() };
        let r_gc = build_provider_request(&p_gc, &req).unwrap();
        assert!(!r_gc.url.contains("g-1"));
        assert_eq!(r_gc.headers.get("X-Goog-Api-Key").map(String::as_str), Some("g-1"));
        assert_eq!(parse_provider_response(&p_gc, 200, r#"{"data":{"translations":[{"translatedText":"你好 &amp; 世界"}]}}"#).unwrap(), "你好 & 世界");
    }

    #[test]
    fn test_deepl_reasoning_mt_glossary_chunking_and_smart_skip() {
        // 1. DeepL EN-US target + ignore_tags ["g"]
        let req_dl = TranslateReq { text: "A & B <s1>important</s1> <g>XGL001X</g>".into(), source_lang: "zh-CN".into(), target_lang: "en".into(), has_inline_styles: true, has_glossary_markup: true, ..Default::default() };
        let pro = ProviderProfile { provider_type: "deepl".into(), api_key: "pro-key".into(), deepl_tier: "pro".into(), ..Default::default() };
        let r_pro = build_provider_request(&pro, &req_dl).unwrap();
        let b_pro: Value = serde_json::from_str(r_pro.body.as_deref().unwrap()).unwrap();
        assert_eq!(b_pro["source_lang"], "ZH");
        assert_eq!(b_pro["target_lang"], "EN-US");
        assert_eq!(b_pro["ignore_tags"][0], "g");
        assert_eq!(b_pro["text"][0], "A &amp; B <s1>important</s1> <g>XGL001X</g>");

        // 2. Reasoning model <think> stripping + fence stripping + o3 omitting temperature
        let p_o3 = ProviderProfile { provider_type: "openai-compat".into(), api_key: "sk".into(), model: "o3-mini".into(), ..Default::default() };
        let r_o3 = build_provider_request(&p_o3, &TranslateReq { text: "hi".into(), ..Default::default() }).unwrap();
        assert!(!r_o3.body.unwrap().contains("temperature"));
        assert_eq!(
            parse_provider_response(&p_o3, 200, r#"{"choices":[{"message":{"content":"<think>Let me translate carefully...</think>\n```text\n你好\n```"}}]}"#).unwrap(),
            "你好"
        );

        // 3. MT Glossary word boundary + Azure mstrans:dictionary + Baidu placeholder roundtrip
        let entries = parse_glossary_text("AI => 人工智能\n\"Smith, John\",\"约翰·史密斯\"");
        assert_eq!(entries.len(), 2);
        assert_eq!(match_relevant_terms("He said main email", &entries).len(), 0); // AI must NOT trigger on said/main/email!
        let m_terms = match_relevant_terms("AI by Smith, John", &entries);
        assert_eq!(m_terms.len(), 2);

        let prep_az = prepare_mt_glossary("<s1>AI</s1> tool", &m_terms, "microsoft", "en", "zh-CN");
        assert!(prep_az.text.contains("<mstrans:dictionary translation=\"人工智能\">AI</mstrans:dictionary>"));
        let prep_bd = prepare_mt_glossary("AI tool", &m_terms, "baidu", "en", "zh-CN");
        assert!(prep_bd.text.contains("XGL001X"));
        let rest_bd = restore_mt_glossary("XGL 001 X 工具", &prep_bd.replacements);
        assert_eq!(rest_bd.missing_count, 0);
        assert_eq!(rest_bd.text, "人工智能 工具");

        // 4. Tag-safe long-paragraph chunking (Tencent 1600-char limit) preserves <s1> balance
        let long_para = format!("Intro <s1>{}</s1> tail.", "This is a long sentence about hybrid engine calibration. ".repeat(45));
        let chunks = split_paragraph_chunks(&long_para, "tencent");
        assert!(chunks.len() >= 2);
        for c in &chunks {
            assert_eq!(c.matches("<s1>").count(), c.matches("</s1>").count());
        }

        // 5. Deferred HTML entity unescaping prevents `&lt;s1&gt;` from becoming a fake bold tag!
        let mut sm = HashMap::new();
        sm.insert("1".into(), RunStyle { bold: true, ..Default::default() });
        let dec_safe = decode_inline_styles_ext("Literal &lt;s1&gt; vs <s1>real &#x26; bold</s1>", &sm, true);
        assert_eq!(dec_safe.plain_text, "Literal <s1> vs real & bold");
        assert_eq!(dec_safe.styled_spans.len(), 1);
        assert_eq!(dec_safe.styled_spans[0].start, 16);

        // 6. Smart-skip precision: TC->zh-CN, unaccented FR/DE->EN, "产品@3.5元" NOT skipped; ISO/path/heading skipped
        assert!(!should_skip_paragraph("請確認合約內容並簽署備忘錄。", true, true, "zh-CN").skip);
        assert!(!should_skip_paragraph("Das Haus ist in Berlin und man hat ein Buch.", true, true, "en").skip);
        assert!(!should_skip_paragraph("产品@3.5元", true, true, "zh-CN").skip);
        assert!(!should_skip_paragraph_with_src("会社概要", true, true, "ja", "zh-CN").skip);
        assert!(should_skip_paragraph("ISO/IEC 27001:2022", true, true, "zh-CN").skip);
        assert!(should_skip_paragraph("C:\\Users\\admin\\doc_v2.docx", true, true, "zh-CN").skip);
        assert!(should_skip_paragraph("1. Overview", true, true, "en").skip);
    }
}
