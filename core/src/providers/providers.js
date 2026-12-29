(function (root, factory) {
  if (typeof module === 'object' && module.exports) {
    module.exports = factory(
      require('../engine/crypto-sign.js'),
      require('../engine/glossary.js'),
      require('../engine/inline-tags.js')
    );
  } else {
    root.DocTranslatorProviders = factory(
      root.DocTranslatorCrypto,
      root.DocTranslatorGlossary,
      root.DocTranslatorInlineTags
    );
  }
})(typeof globalThis !== 'undefined' ? globalThis : this, function (Crypto, Glossary, InlineTags) {
  'use strict';

  var saltSeq = 1;
  function uniqueSalt() { return String(Date.now()) + String(saltSeq++); }

  var LANGUAGES = [
    { code: 'auto', labelZh: '自动检测', labelEn: 'Auto Detect', promptName: 'the source language' },
    { code: 'zh-CN', labelZh: '简体中文', labelEn: 'Simplified Chinese', promptName: 'Simplified Chinese' },
    { code: 'zh-TW', labelZh: '繁体中文', labelEn: 'Traditional Chinese', promptName: 'Traditional Chinese' },
    { code: 'en', labelZh: '英语', labelEn: 'English', promptName: 'English' },
    { code: 'ja', labelZh: '日语', labelEn: 'Japanese', promptName: 'Japanese' },
    { code: 'ko', labelZh: '韩语', labelEn: 'Korean', promptName: 'Korean' },
    { code: 'fr', labelZh: '法语', labelEn: 'French', promptName: 'French' },
    { code: 'de', labelZh: '德语', labelEn: 'German', promptName: 'German' },
    { code: 'es', labelZh: '西班牙语', labelEn: 'Spanish', promptName: 'Spanish' },
    { code: 'ru', labelZh: '俄语', labelEn: 'Russian', promptName: 'Russian' },
    { code: 'pt', labelZh: '葡萄牙语', labelEn: 'Portuguese', promptName: 'Portuguese' },
    { code: 'ar', labelZh: '阿拉伯语', labelEn: 'Arabic', promptName: 'Arabic' }
  ];

  var OPENAI_PRESETS = [
    { id: 'deepseek', name: 'DeepSeek', baseUrl: 'https://api.deepseek.com/v1', model: 'deepseek-chat' },
    { id: 'openai', name: 'OpenAI', baseUrl: 'https://api.openai.com/v1', model: 'gpt-4o-mini' },
    { id: 'qwen', name: '通义千问', baseUrl: 'https://dashscope.aliyuncs.com/compatible-mode/v1', model: 'qwen-plus' },
    { id: 'kimi', name: 'Kimi', baseUrl: 'https://api.moonshot.cn/v1', model: 'moonshot-v1-8k' },
    { id: 'doubao', name: '豆包/方舟', baseUrl: 'https://ark.cn-beijing.volces.com/api/v3', model: 'doubao-1-5-pro-32k-250115' },
    { id: 'siliconflow', name: '硅基流动', baseUrl: 'https://api.siliconflow.cn/v1', model: 'Qwen/Qwen2.5-72B-Instruct' },
    { id: 'openrouter', name: 'OpenRouter', baseUrl: 'https://openrouter.ai/api/v1', model: 'openai/gpt-4o-mini' },
    { id: 'ollama', name: 'Ollama本地', baseUrl: 'http://127.0.0.1:11434/v1', model: 'qwen2.5:7b' },
    { id: 'lmstudio', name: 'LM Studio', baseUrl: 'http://127.0.0.1:1234/v1', model: 'local-model' }
  ];

  var PROVIDER_CATALOG = [
    { type: 'microsoft-free', group: 'mt', labelZh: '[机翻] 微软翻译（免Key免费版 / Edge）', labelEn: '[MT] Microsoft Translate (Free / No Key)' },
    { type: 'microsoft', group: 'mt', labelZh: '[机翻] Azure 翻译（官方认知服务 API v3）', labelEn: '[MT] Azure AI Translator (Official API)' },
    { type: 'baidu', group: 'mt', labelZh: '[机翻] 百度翻译开放平台', labelEn: '[MT] Baidu Translate' },
    { type: 'tencent', group: 'mt', labelZh: '[机翻] 腾讯翻译君 (TMT v3)', labelEn: '[MT] Tencent Cloud TMT' },
    { type: 'youdao', group: 'mt', labelZh: '[机翻] 有道智云翻译 (v3)', labelEn: '[MT] Youdao Translate' },
    { type: 'deepl', group: 'mt', labelZh: '[机翻] DeepL API (Free / Pro)', labelEn: '[MT] DeepL API' },
    { type: 'google', group: 'mt', labelZh: '[机翻] Google Cloud Translate (v2)', labelEn: '[MT] Google Cloud Translate' },
    { type: 'niutrans', group: 'mt', labelZh: '[机翻] 小牛翻译开放 API (自填 Key)', labelEn: '[MT] NiuTrans Open API' },
    { type: 'openai-compat', group: 'llm', labelZh: '[大模型] OpenAI 兼容 (DeepSeek/GPT/通义/Kimi/Ollama)', labelEn: '[LLM] OpenAI-Compatible' },
    { type: 'anthropic', group: 'llm', labelZh: '[大模型] Anthropic Claude (原生协议)', labelEn: '[LLM] Anthropic Claude' },
    { type: 'gemini', group: 'llm', labelZh: '[大模型] Google Gemini (原生协议)', labelEn: '[LLM] Google Gemini' },
    { type: 'azure-openai', group: 'llm', labelZh: '[大模型] Azure OpenAI', labelEn: '[LLM] Azure OpenAI' },
    { type: 'custom-http', group: 'custom', labelZh: '[通用] 自定义 HTTP 模板', labelEn: '[Custom] Custom HTTP Template' }
  ];

  function isLlmProvider(type) {
    return type === 'openai-compat' || type === 'anthropic' || type === 'gemini' || type === 'azure-openai';
  }

  function supportsInlineMarkup(type) {
    return isLlmProvider(type) || type === 'deepl' || type === 'microsoft-free' || type === 'microsoft' || type === 'google';
  }

  function escapeXmlPreservingMarkup(text) {
    return String(text || '').replace(
      /<mstrans:dictionary[^>]*>[\s\S]*?<\/mstrans:dictionary>|<span[^>]*notranslate[^>]*>[\s\S]*?<\/span>|<g>[\s\S]*?<\/g>|<\/?s\d+>|[&<>]/gi,
      function (m) {
        if (m === '&') return '&amp;';
        if (m === '<') return '&lt;';
        if (m === '>') return '&gt;';
        return m;
      }
    );
  }

  function unescapeHtmlEntities(text) {
    return InlineTags && InlineTags.unescapeHtmlEntitiesFull
      ? InlineTags.unescapeHtmlEntitiesFull(text)
      : String(text || '').replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&quot;/g, '"').replace(/&#39;|&apos;/g, "'").replace(/&amp;/g, '&');
  }

  function cleanLlmOutput(raw) {
    var s = String(raw || '').trim();
    while (true) {
      var lo = s.toLowerCase();
      var st = lo.indexOf('<think>');
      if (st === -1) break;
      var en = lo.indexOf('</think>', st + 7);
      if (en === -1) {
        var before = s.slice(0, st).trim();
        if (!before) throw new Error('Reasoning model returned unclosed <think> block without final translation');
        s = before;
        break;
      }
      s = (s.slice(0, st) + s.slice(en + 8)).trim();
    }
    if (s.startsWith('```') && s.endsWith('```') && s.length >= 6) {
      var nl = s.indexOf('\n');
      if (nl !== -1) {
        var inner = s.slice(nl + 1, s.length - 3).trim();
        if (inner) s = inner;
      }
    }
    return s;
  }

  function isReasoningModelNoTemp(model) {
    var m = String(model || '').trim().toLowerCase();
    return /^o[134]/.test(m) || m.indexOf('deepseek-reasoner') !== -1;
  }

  function getLangPromptName(code) {
    for (var i = 0; i < LANGUAGES.length; i++) {
      if (LANGUAGES[i].code === code) return LANGUAGES[i].promptName;
    }
    return code || 'Simplified Chinese';
  }

  function buildLlmPrompts(req) {
    var tgtName = getLangPromptName(req.targetLang);
    var srcPart = req.sourceLang && req.sourceLang !== 'auto'
      ? 'from ' + getLangPromptName(req.sourceLang) + ' ' : '';
    var baseSys = (req.customPrompt && req.customPrompt.trim())
      ? req.customPrompt.trim()
      : 'You are a professional document translator. Translate the user text ' + srcPart + 'into ' + tgtName + '. Output ONLY the translated text without explanations, notes, quotes, or markdown wrappers.';

    var extras = [];
    if (req.hasInlineStyles) {
      extras.push('CRITICAL: Preserve all inline formatting tags such as <s1>...</s1>, <s2>...</s2> around the corresponding translated phrases accurately. Do not invent or remove tag IDs.');
    }
    var glossaryNote = Glossary.formatGlossaryPrompt(req.matchedTerms);
    if (glossaryNote) extras.push(glossaryNote);

    var sysPrompt = baseSys + (extras.length ? '\n\n' + extras.join('\n\n') : '');
    var userPrompt = req.text;
    if (req.contextPrev && req.contextPrev.length > 0) {
      userPrompt = 'Read-only preceding context for tone & terminology continuity (DO NOT translate this context):\n' +
        req.contextPrev.map(function (c, i) { return '[Prev ' + (i + 1) + ']: ' + c; }).join('\n') +
        '\n\nTranslate ONLY the following target paragraph:\n' + req.text;
    }
    return { system: sysPrompt, user: userPrompt };
  }

  function parseExtraHeaders(raw) {
    if (!raw) return {};
    if (typeof raw === 'object') return Object.assign({}, raw);
    var t = String(raw).trim();
    if (!t) return {};
    try { return JSON.parse(t); }
    catch (e) { throw new Error('Invalid extraHeaders JSON: ' + e.message); }
  }

  function mapLangFor(provider, code, isTarget) {
    var c = code || 'auto';
    if (provider === 'deepl') {
      if (isTarget === false) {
        var base = c.split('-')[0];
        return base.toLowerCase() === 'auto' ? '' : base.toUpperCase();
      }
      var dm = { 'auto': '', 'zh-CN': 'ZH-HANS', 'zh-TW': 'ZH-HANT', 'en': 'EN-US', 'ja': 'JA', 'ko': 'KO', 'fr': 'FR', 'de': 'DE', 'es': 'ES', 'ru': 'RU', 'pt': 'PT-PT', 'ar': 'AR' };
      return dm[c] !== undefined ? dm[c] : c.toUpperCase();
    }
    if (provider === 'baidu') {
      var bm = { 'auto': 'auto', 'zh-CN': 'zh', 'zh-TW': 'cht', 'en': 'en', 'ja': 'jp', 'ko': 'kor', 'fr': 'fra', 'de': 'de', 'es': 'spa', 'ru': 'ru', 'pt': 'pt', 'ar': 'ara' };
      return bm[c] || c;
    }
    if (provider === 'tencent') {
      var tm = { 'auto': 'auto', 'zh-CN': 'zh', 'zh-TW': 'zh-TW' };
      return tm[c] || c;
    }
    if (provider === 'youdao') {
      var ym = { 'auto': 'auto', 'zh-CN': 'zh-CHS', 'zh-TW': 'zh-CHT' };
      return ym[c] || c;
    }
    if (provider === 'microsoft' || provider === 'microsoft-free') {
      var mm = { 'auto': '', 'zh-CN': 'zh-Hans', 'zh-TW': 'zh-Hant' };
      return mm[c] !== undefined ? mm[c] : c;
    }
    if (provider === 'niutrans') {
      var nm = { 'auto': 'auto', 'zh-CN': 'zh', 'zh-TW': 'cht' };
      return nm[c] || c;
    }
    return c;
  }

  function extractJsonPath(obj, pathExpr) {
    if (!pathExpr) return '';
    var clean = String(pathExpr).replace(/^\$\.?/, '');
    var tokens = [];
    clean.replace(/[^.[\]]+|\[(\d+)\]/g, function (m, idx) {
      tokens.push(idx !== undefined ? parseInt(idx, 10) : m);
    });
    var cur = obj;
    for (var i = 0; i < tokens.length; i++) {
      if (cur === null || cur === undefined) return '';
      cur = cur[tokens[i]];
    }
    return cur === null || cur === undefined ? '' : String(cur);
  }

  function formatUtcDate(tsSec) {
    var d = new Date(tsSec * 1000);
    return d.getUTCFullYear() + '-' + ('0' + (d.getUTCMonth() + 1)).slice(-2) + '-' + ('0' + d.getUTCDate()).slice(-2);
  }

  function youdaoTruncate(q) {
    var chars = Array.from(String(q || ''));
    if (chars.length <= 20) return String(q || '');
    return chars.slice(0, 10).join('') + chars.length + chars.slice(chars.length - 10).join('');
  }

  function formEncode(obj) {
    return Object.keys(obj).map(function (k) {
      return encodeURIComponent(k) + '=' + encodeURIComponent(obj[k] === undefined || obj[k] === null ? '' : String(obj[k]));
    }).join('&');
  }

  function buildProviderRequest(profile, req) {
    var type = profile.type || 'openai-compat';
    var extraHeaders = type === 'custom-http' ? {} : parseExtraHeaders(profile.extraHeaders);
    var useMarkup = !!(req.hasInlineStyles || req.hasGlossaryMarkup);
    var temp = typeof profile.temperature === 'number' ? profile.temperature : 0.2;

    if (type === 'openai-compat') {
      var base = String(profile.baseUrl || 'https://api.openai.com/v1').replace(/\/+$/, '');
      var url = /\/chat\/completions$/i.test(base) ? base : (base + '/chat/completions');
      var prompts = buildLlmPrompts(req);
      var headers = Object.assign({ 'Content-Type': 'application/json' }, extraHeaders);
      if (profile.apiKey) headers['Authorization'] = 'Bearer ' + profile.apiKey;
      var model = profile.model || 'gpt-4o-mini';
      var payload = {
        model: model,
        messages: [
          { role: 'system', content: prompts.system },
          { role: 'user', content: prompts.user }
        ]
      };
      if (!isReasoningModelNoTemp(model)) payload.temperature = temp;
      return { method: 'POST', url: url, headers: headers, body: JSON.stringify(payload) };
    }

    if (type === 'anthropic') {
      var aBase = String(profile.baseUrl || 'https://api.anthropic.com').replace(/\/+$/, '');
      var aUrl = /\/v1\/messages$/i.test(aBase) ? aBase : (aBase + '/v1/messages');
      var aPrompts = buildLlmPrompts(req);
      var aHeaders = Object.assign({
        'Content-Type': 'application/json',
        'x-api-key': profile.apiKey || '',
        'anthropic-version': '2023-06-01'
      }, extraHeaders);
      return {
        method: 'POST', url: aUrl, headers: aHeaders,
        body: JSON.stringify({
          model: profile.model || 'claude-3-5-sonnet-20241022',
          max_tokens: profile.maxTokens || 8192,
          temperature: temp,
          system: aPrompts.system,
          messages: [{ role: 'user', content: aPrompts.user }]
        })
      };
    }

    if (type === 'gemini') {
      var gBase = String(profile.baseUrl || 'https://generativelanguage.googleapis.com').replace(/\/+$/, '');
      var gModel = profile.model || 'gemini-2.0-flash';
      var gUrl = gBase + '/v1beta/models/' + encodeURIComponent(gModel) + ':generateContent';
      var gPrompts = buildLlmPrompts(req);
      var gHeaders = Object.assign({ 'Content-Type': 'application/json' }, extraHeaders);
      if (profile.apiKey) gHeaders['x-goog-api-key'] = profile.apiKey;
      return {
        method: 'POST', url: gUrl, headers: gHeaders,
        body: JSON.stringify({
          systemInstruction: { parts: [{ text: gPrompts.system }] },
          contents: [{ role: 'user', parts: [{ text: gPrompts.user }] }],
          generationConfig: { temperature: temp }
        })
      };
    }

    if (type === 'azure-openai') {
      var azBase = String(profile.baseUrl || '').trim().replace(/\/+$/, '');
      if (!azBase) throw new Error('Azure OpenAI requires a non-empty Endpoint Base URL');
      var dep = profile.deployment || profile.model || 'gpt-4o';
      var ver = profile.apiVersion || profile.region || '2024-06-01';
      var azUrl = azBase + '/openai/deployments/' + encodeURIComponent(dep) + '/chat/completions?api-version=' + encodeURIComponent(ver);
      var azPrompts = buildLlmPrompts(req);
      var azBody = {
        messages: [
          { role: 'system', content: azPrompts.system },
          { role: 'user', content: azPrompts.user }
        ]
      };
      if (!isReasoningModelNoTemp(dep)) azBody.temperature = temp;
      return {
        method: 'POST', url: azUrl,
        headers: Object.assign({ 'Content-Type': 'application/json', 'api-key': profile.apiKey || '' }, extraHeaders),
        body: JSON.stringify(azBody)
      };
    }

    if (type === 'deepl') {
      var isFree = profile.deeplTier === 'free' || (profile.apiKey && String(profile.apiKey).endsWith(':fx'));
      var dlUrl = profile.baseUrl && profile.baseUrl.trim()
        ? profile.baseUrl.trim()
        : (isFree ? 'https://api-free.deepl.com/v2/translate' : 'https://api.deepl.com/v2/translate');
      var dlSendText = useMarkup ? escapeXmlPreservingMarkup(req.text) : req.text;
      var dlBody = { text: [dlSendText], target_lang: mapLangFor('deepl', req.targetLang, true) };
      var dlSrc = mapLangFor('deepl', req.sourceLang, false);
      if (dlSrc) dlBody.source_lang = dlSrc;
      if (useMarkup) {
        dlBody.tag_handling = 'xml';
        if (req.hasGlossaryMarkup) dlBody.ignore_tags = ['g'];
      }
      return {
        method: 'POST', url: dlUrl,
        headers: Object.assign({ 'Content-Type': 'application/json', 'Authorization': 'DeepL-Auth-Key ' + (profile.apiKey || '') }, extraHeaders),
        body: JSON.stringify(dlBody)
      };
    }

    if (type === 'baidu') {
      var salt = String(req.salt || uniqueSalt());
      var appId = profile.appId || '';
      var secret = profile.apiKey || '';
      var sign = Crypto.md5Hex(appId + req.text + salt + secret);
      var bUrl = (profile.baseUrl && profile.baseUrl.trim()) || 'https://fanyi-api.baidu.com/api/trans/vip/translate';
      return {
        method: 'POST', url: bUrl,
        headers: Object.assign({ 'Content-Type': 'application/x-www-form-urlencoded' }, extraHeaders),
        body: formEncode({ q: req.text, from: mapLangFor('baidu', req.sourceLang, false), to: mapLangFor('baidu', req.targetLang, true), appid: appId, salt: salt, sign: sign })
      };
    }

    if (type === 'tencent') {
      var ts = req.timestamp || Math.floor(Date.now() / 1000);
      var dateStr = formatUtcDate(ts);
      var tUrl = (profile.baseUrl && profile.baseUrl.trim()) || 'https://tmt.tencentcloudapi.com';
      var host = tUrl.replace(/^https?:\/\//i, '').split('/')[0].toLowerCase();
      var tPayload = JSON.stringify({
        SourceText: req.text,
        Source: mapLangFor('tencent', req.sourceLang, false),
        Target: mapLangFor('tencent', req.targetLang, true),
        ProjectId: parseInt(profile.projectId, 10) || 0
      });
      var ct = 'application/json; charset=utf-8';
      var canonicalHeaders = 'content-type:' + ct + '\nhost:' + host + '\n';
      var signedHeaders = 'content-type;host';
      var hashedPayload = Crypto.sha256Hex(tPayload);
      var canonicalReq = 'POST\n/\n\n' + canonicalHeaders + '\n' + signedHeaders + '\n' + hashedPayload;
      var credScope = dateStr + '/tmt/tc3_request';
      var strToSign = 'TC3-HMAC-SHA256\n' + ts + '\n' + credScope + '\n' + Crypto.sha256Hex(canonicalReq);
      var kDate = Crypto.hmacSha256Bytes('TC3' + (profile.apiKey || ''), dateStr);
      var kService = Crypto.hmacSha256Bytes(kDate, 'tmt');
      var kSigning = Crypto.hmacSha256Bytes(kService, 'tc3_request');
      var sig = Crypto.hmacSha256Hex(kSigning, strToSign);
      var auth = 'TC3-HMAC-SHA256 Credential=' + (profile.appId || '') + '/' + credScope + ', SignedHeaders=' + signedHeaders + ', Signature=' + sig;
      return {
        method: 'POST', url: tUrl,
        headers: Object.assign({
          'Content-Type': ct, 'Host': host, 'X-TC-Action': 'TextTranslate', 'X-TC-Version': '2018-03-21',
          'X-TC-Timestamp': String(ts), 'X-TC-Region': profile.region || 'ap-beijing', 'Authorization': auth
        }, extraHeaders),
        body: tPayload
      };
    }

    if (type === 'youdao') {
      var ySalt = String(req.salt || uniqueSalt());
      var curtime = String(req.timestamp || Math.floor(Date.now() / 1000));
      var yAppKey = profile.appId || '';
      var ySecret = profile.apiKey || '';
      var ySign = Crypto.sha256Hex(yAppKey + youdaoTruncate(req.text) + ySalt + curtime + ySecret);
      var yUrl = (profile.baseUrl && profile.baseUrl.trim()) || 'https://openapi.youdao.com/api';
      return {
        method: 'POST', url: yUrl,
        headers: Object.assign({ 'Content-Type': 'application/x-www-form-urlencoded' }, extraHeaders),
        body: formEncode({
          q: req.text, from: mapLangFor('youdao', req.sourceLang, false), to: mapLangFor('youdao', req.targetLang, true),
          appKey: yAppKey, salt: ySalt, sign: ySign, signType: 'v3', curtime: curtime
        })
      };
    }

    if (type === 'microsoft-free') {
      var mfBase = (profile.baseUrl && profile.baseUrl.trim()) || 'https://edge.microsoft.com/translate/translatetext';
      var mfSrc = mapLangFor('microsoft-free', req.sourceLang, false);
      var mfTgt = mapLangFor('microsoft-free', req.targetLang, true);
      var mfSep = mfBase.indexOf('?') === -1 ? '?' : '&';
      var mfUrl = mfBase + mfSep + 'to=' + encodeURIComponent(mfTgt) + '&isEnterpriseClient=false' +
        (mfSrc ? '&from=' + encodeURIComponent(mfSrc) : '') +
        (useMarkup ? '&textType=html' : '');
      var mfText = useMarkup ? escapeXmlPreservingMarkup(req.text) : req.text;
      return {
        method: 'POST', url: mfUrl,
        headers: Object.assign({
          'Content-Type': 'application/json',
          'User-Agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0'
        }, extraHeaders),
        body: JSON.stringify([mfText])
      };
    }

    if (type === 'microsoft') {
      var msBase = String(profile.baseUrl || 'https://api.cognitive.microsofttranslator.com').replace(/\/+$/, '');
      var msSrc = mapLangFor('microsoft', req.sourceLang, false);
      var msTgt = mapLangFor('microsoft', req.targetLang, true);
      var msUrl = msBase + '/translate?api-version=3.0&to=' + encodeURIComponent(msTgt) +
        (msSrc ? '&from=' + encodeURIComponent(msSrc) : '') +
        (useMarkup ? '&textType=html' : '');
      var msText = useMarkup ? escapeXmlPreservingMarkup(req.text) : req.text;
      var msHeaders = Object.assign({ 'Content-Type': 'application/json', 'Ocp-Apim-Subscription-Key': profile.apiKey || '' }, extraHeaders);
      if (profile.region) msHeaders['Ocp-Apim-Subscription-Region'] = profile.region;
      return { method: 'POST', url: msUrl, headers: msHeaders, body: JSON.stringify([{ Text: msText }]) };
    }

    if (type === 'google') {
      var gcBase = (profile.baseUrl && profile.baseUrl.trim()) || 'https://translation.googleapis.com/language/translate/v2';
      var gcText = useMarkup ? escapeXmlPreservingMarkup(req.text) : req.text;
      var gcBody = { q: gcText, target: req.targetLang || 'zh-CN', format: useMarkup ? 'html' : 'text' };
      if (req.sourceLang && req.sourceLang !== 'auto') gcBody.source = req.sourceLang;
      var gcHeaders = Object.assign({ 'Content-Type': 'application/json' }, extraHeaders);
      if (profile.apiKey) gcHeaders['X-Goog-Api-Key'] = profile.apiKey;
      return { method: 'POST', url: gcBase, headers: gcHeaders, body: JSON.stringify(gcBody) };
    }

    if (type === 'niutrans') {
      var nUrl = (profile.baseUrl && profile.baseUrl.trim()) || 'https://api.niutrans.com/NiuTransServer/translation';
      return {
        method: 'POST', url: nUrl,
        headers: Object.assign({ 'Content-Type': 'application/json' }, extraHeaders),
        body: JSON.stringify({ from: mapLangFor('niutrans', req.sourceLang, false), to: mapLangFor('niutrans', req.targetLang, true), apikey: profile.apiKey || '', src_text: req.text })
      };
    }

    if (type === 'custom-http') {
      if (!profile.baseUrl || !profile.baseUrl.trim()) throw new Error('Custom HTTP requires a non-empty Request URL');
      var cPrompts = buildLlmPrompts(req);
      var vars = {
        text: req.text, source: req.sourceLang || 'auto', target: req.targetLang || 'zh-CN',
        system_prompt: cPrompts.system, api_key: profile.apiKey || '', model: profile.model || ''
      };
      // Single-pass template replacement prevents {{api_key}} in user text from leaking secrets
      var fillTpl = function (tpl, mode) {
        return String(tpl || '').replace(/\{\{(text|source|target|system_prompt|api_key|model)\}\}/g, function (_, k) {
          var v = vars[k] || '';
          if (mode === 'json') return JSON.stringify(v).slice(1, -1);
          if (mode === 'url') return encodeURIComponent(v);
          return v;
        });
      };
      var cMethod = (profile.httpMethod || 'POST').toUpperCase();
      var cUrl = fillTpl(profile.baseUrl, 'url');
      var cHeadersRaw = fillTpl(profile.extraHeaders || '{"Content-Type":"application/json"}', 'json');
      var cHeaders = parseExtraHeaders(cHeadersRaw);
      var cBody = (cMethod === 'GET' || cMethod === 'HEAD') ? null : fillTpl(profile.bodyTemplate || '{"text":"{{text}}","target":"{{target}}"}', 'json');
      return { method: cMethod, url: cUrl, headers: cHeaders, body: cBody };
    }

    throw new Error('Unsupported provider type: ' + type);
  }

  function parseProviderResponse(profile, status, responseText, opts) {
    opts = opts || {};
    if (status < 200 || status >= 300) {
      throw new Error('HTTP ' + status + ': ' + String(responseText || '').slice(0, 300));
    }
    var type = profile.type || 'openai-compat';
    var data;
    try { data = JSON.parse(responseText); }
    catch (e) {
      if (type === 'custom-http' && !profile.responsePath) return String(responseText || '').trim();
      throw new Error('Invalid JSON response: ' + String(responseText || '').slice(0, 200));
    }

    var shouldUnescape = function (defaultHtml) {
      if (opts.deferUnescape) return false;
      return opts.isHtml !== undefined ? !!opts.isHtml : defaultHtml;
    };

    if (type === 'openai-compat' || type === 'azure-openai') {
      var refusal = extractJsonPath(data, 'choices[0].message.refusal');
      if (refusal.trim()) throw new Error('Model refused request: ' + refusal.trim());
      var content = extractJsonPath(data, 'choices[0].message.content');
      if (!content.trim()) {
        var fin = extractJsonPath(data, 'choices[0].finish_reason');
        if (fin && fin !== 'stop') throw new Error('OpenAI API returned empty content (finish_reason=' + fin + ')');
        throw new Error('Empty completion from OpenAI-compatible API');
      }
      var cleaned = cleanLlmOutput(content);
      if (!cleaned) throw new Error('Empty completion after cleaning reasoning tags');
      return cleaned;
    }
    if (type === 'anthropic') {
      var blocks = data.content || [];
      var txt = blocks.filter(function (b) { return b.type === 'text'; }).map(function (b) { return b.text; }).join('');
      if (!txt.trim()) throw new Error('Empty response from Anthropic API');
      return cleanLlmOutput(txt);
    }
    if (type === 'gemini') {
      var block = extractJsonPath(data, 'promptFeedback.blockReason');
      if (block.trim()) throw new Error('Gemini blocked prompt: ' + block);
      var parts = (data.candidates && data.candidates[0] && data.candidates[0].content && data.candidates[0].content.parts) || [];
      var gt = parts.filter(function (p) { return p && !p.thought && typeof p.text === 'string'; }).map(function (p) { return p.text; }).join('');
      if (!gt.trim()) {
        var gfin = extractJsonPath(data, 'candidates[0].finishReason');
        if (gfin && gfin !== 'STOP') throw new Error('Gemini returned no text (finishReason=' + gfin + ')');
        throw new Error('Empty response from Gemini API');
      }
      return cleanLlmOutput(gt);
    }
    if (type === 'deepl') {
      var rawDt = extractJsonPath(data, 'translations[0].text');
      var dt = shouldUnescape(true) ? unescapeHtmlEntities(rawDt) : rawDt;
      if (!dt.trim()) throw new Error('Empty response from DeepL API');
      return dt.trim();
    }
    if (type === 'baidu') {
      if (data.error_code && String(data.error_code) !== '0') {
        throw new Error('Baidu error ' + data.error_code + ': ' + (data.error_msg || ''));
      }
      var arr = data.trans_result || [];
      var bd = arr.map(function (x) { return x.dst; }).join('\n').trim();
      if (!bd) throw new Error('Empty response from Baidu Translate');
      return bd;
    }
    if (type === 'tencent') {
      if (data.Response && data.Response.Error) {
        throw new Error('Tencent error ' + data.Response.Error.Code + ': ' + data.Response.Error.Message);
      }
      var tt = extractJsonPath(data, 'Response.TargetText');
      if (!tt.trim()) throw new Error('Empty response from Tencent TMT');
      return tt.trim();
    }
    if (type === 'youdao') {
      if (data.errorCode !== undefined && data.errorCode !== null && String(data.errorCode) !== '' && String(data.errorCode) !== '0') {
        throw new Error('Youdao error ' + data.errorCode);
      }
      var yd = Array.isArray(data.translation) ? data.translation.join('\n').trim() : '';
      if (!yd) throw new Error('Empty response from Youdao Translate');
      return yd;
    }
    if (type === 'microsoft' || type === 'microsoft-free') {
      var rawMt = extractJsonPath(data, '[0].translations[0].text');
      var mt = shouldUnescape(true) ? unescapeHtmlEntities(rawMt) : rawMt;
      if (!mt.trim()) throw new Error('Empty response from Microsoft/Azure Translator');
      return mt.trim();
    }
    if (type === 'google') {
      var rawGct = extractJsonPath(data, 'data.translations[0].translatedText');
      var gct = shouldUnescape(true) ? unescapeHtmlEntities(rawGct) : rawGct;
      if (!gct.trim()) throw new Error('Empty response from Google Translate');
      return gct.trim();
    }
    if (type === 'niutrans') {
      if (data.error_code && String(data.error_code) !== '0') {
        throw new Error('NiuTrans error ' + data.error_code + ': ' + (data.error_msg || ''));
      }
      var nt = String(data.tgt_text || '').trim();
      if (!nt) throw new Error('Empty response from NiuTrans API');
      return nt;
    }
    if (type === 'custom-http') {
      var out = extractJsonPath(data, profile.responsePath || 'text');
      if (!out.trim()) throw new Error('Empty value at responsePath: ' + (profile.responsePath || 'text'));
      return out.trim();
    }
    throw new Error('Unsupported provider type: ' + type);
  }

  return {
    LANGUAGES: LANGUAGES,
    OPENAI_PRESETS: OPENAI_PRESETS,
    PROVIDER_CATALOG: PROVIDER_CATALOG,
    isLlmProvider: isLlmProvider,
    supportsInlineMarkup: supportsInlineMarkup,
    cleanLlmOutput: cleanLlmOutput,
    buildProviderRequest: buildProviderRequest,
    parseProviderResponse: parseProviderResponse,
    extractJsonPath: extractJsonPath,
    mapLangFor: mapLangFor
  };
});
