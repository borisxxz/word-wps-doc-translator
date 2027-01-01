(function () {
  'use strict';

  var Providers = window.DocTranslatorProviders;
  var Queue = window.DocTranslatorQueue;
  var Glossary = window.DocTranslatorGlossary;
  var i18n = window.DocTranslatorI18n.createI18n('zh-CN');
  var bridge = window.DocTranslatorBridge.createBridge();

  var DEFAULT_PROFILES = [
    { id: 'p_ms_free',   name: '[机翻] 微软翻译 (免Key免费版)', type: 'microsoft-free', baseUrl: '', apiKey: '', extraHeaders: '' },
    { id: 'p_microsoft', name: '[机翻] Azure 翻译 (官方API)',   type: 'microsoft',      baseUrl: '', apiKey: '', region: 'eastasia', extraHeaders: '' },
    { id: 'p_baidu',     name: '[机翻] 百度翻译',               type: 'baidu',          baseUrl: '', appId: '', apiKey: '', extraHeaders: '' },
    { id: 'p_tencent',   name: '[机翻] 腾讯翻译君',             type: 'tencent',        baseUrl: '', appId: '', apiKey: '', region: 'ap-beijing', extraHeaders: '' },
    { id: 'p_youdao',    name: '[机翻] 有道智云翻译',           type: 'youdao',         baseUrl: '', appId: '', apiKey: '', extraHeaders: '' },
    { id: 'p_deepl',     name: '[机翻] DeepL API',             type: 'deepl',          baseUrl: '', apiKey: '', deeplTier: 'free', extraHeaders: '' },
    { id: 'p_google',    name: '[机翻] Google 翻译',           type: 'google',         baseUrl: '', apiKey: '', extraHeaders: '' },
    { id: 'p_niutrans',  name: '[机翻] 小牛翻译 API',           type: 'niutrans',       baseUrl: '', apiKey: '', extraHeaders: '' },
    { id: 'p_deepseek',  name: '[大模型] DeepSeek',            type: 'openai-compat',  baseUrl: 'https://api.deepseek.com/v1', apiKey: '', model: 'deepseek-chat', temperature: 0.2, extraHeaders: '' },
    { id: 'p_openai',    name: '[大模型] OpenAI',              type: 'openai-compat',  baseUrl: 'https://api.openai.com/v1', apiKey: '', model: 'gpt-4o-mini', temperature: 0.2, extraHeaders: '' },
    { id: 'p_ollama',    name: '[大模型] 本地 Ollama',          type: 'openai-compat',  baseUrl: 'http://127.0.0.1:11434/v1', apiKey: 'ollama', model: 'qwen2.5:7b', temperature: 0.2, extraHeaders: '' }
  ];

  var MT_PRESETS = [
    { label: '微软翻译(免Key)', labelEn: 'Microsoft (Free)', id: 'p_ms_free',   name: '[机翻] 微软翻译 (免Key免费版)', nameEn: '[MT] Microsoft Free (No Key)',   type: 'microsoft-free' },
    { label: 'Azure 翻译(API)', labelEn: 'Azure API v3',     id: 'p_microsoft', name: '[机翻] Azure 翻译 (官方API)',   nameEn: '[MT] Azure Translator (API v3)', type: 'microsoft', region: 'eastasia' },
    { label: 'DeepL API',      labelEn: 'DeepL API',        id: 'p_deepl',     name: '[机翻] DeepL API',             nameEn: '[MT] DeepL API',                 type: 'deepl', deeplTier: 'free' },
    { label: '百度翻译',        labelEn: 'Baidu MT',         id: 'p_baidu',     name: '[机翻] 百度翻译',               nameEn: '[MT] Baidu Translate',           type: 'baidu' },
    { label: '腾讯翻译君',      labelEn: 'Tencent TMT',      id: 'p_tencent',   name: '[机翻] 腾讯翻译君',             nameEn: '[MT] Tencent TMT',               type: 'tencent', region: 'ap-beijing' },
    { label: '有道智云',        labelEn: 'Youdao MT',        id: 'p_youdao',    name: '[机翻] 有道智云翻译',           nameEn: '[MT] Youdao Translate',          type: 'youdao' },
    { label: 'Google 翻译',    labelEn: 'Google Translate', id: 'p_google',    name: '[机翻] Google 翻译',           nameEn: '[MT] Google Translate',          type: 'google' },
    { label: '小牛开放API',     labelEn: 'NiuTrans API',     id: 'p_niutrans',  name: '[机翻] 小牛翻译 API',           nameEn: '[MT] NiuTrans API',              type: 'niutrans' },
    { label: '自定义 HTTP',     labelEn: 'Custom HTTP',      id: 'p_custom',    name: '[通用] 自定义 HTTP',            nameEn: '[Custom] HTTP Template',         type: 'custom-http', baseUrl: 'https://example.com/translate' }
  ];

  var LLM_PRESETS = [
    { label: 'DeepSeek',   labelEn: 'DeepSeek',     id: 'p_deepseek', name: '[大模型] DeepSeek',   nameEn: '[LLM] DeepSeek',     type: 'openai-compat', baseUrl: 'https://api.deepseek.com/v1', model: 'deepseek-chat' },
    { label: 'OpenAI',     labelEn: 'OpenAI',       id: 'p_openai',   name: '[大模型] OpenAI',     nameEn: '[LLM] OpenAI',       type: 'openai-compat', baseUrl: 'https://api.openai.com/v1', model: 'gpt-4o-mini' },
    { label: '通义千问',    labelEn: 'Qwen',         id: 'p_qwen',     name: '[大模型] 通义千问',    nameEn: '[LLM] Qwen',         type: 'openai-compat', baseUrl: 'https://dashscope.aliyuncs.com/compatible-mode/v1', model: 'qwen-plus' },
    { label: 'Kimi',       labelEn: 'Kimi',         id: 'p_kimi',     name: '[大模型] Kimi',       nameEn: '[LLM] Kimi',         type: 'openai-compat', baseUrl: 'https://api.moonshot.cn/v1', model: 'moonshot-v1-8k' },
    { label: '豆包/方舟',   labelEn: 'Doubao',       id: 'p_doubao',   name: '[大模型] 豆包',       nameEn: '[LLM] Doubao',       type: 'openai-compat', baseUrl: 'https://ark.cn-beijing.volces.com/api/v3', model: 'doubao-1-5-pro-32k-250115' },
    { label: '硅基流动',    labelEn: 'SiliconFlow',  id: 'p_sf',       name: '[大模型] 硅基流动',    nameEn: '[LLM] SiliconFlow',  type: 'openai-compat', baseUrl: 'https://api.siliconflow.cn/v1', model: 'Qwen/Qwen2.5-72B-Instruct' },
    { label: 'OpenRouter', labelEn: 'OpenRouter',   id: 'p_or',       name: '[大模型] OpenRouter', nameEn: '[LLM] OpenRouter',   type: 'openai-compat', baseUrl: 'https://openrouter.ai/api/v1', model: 'openai/gpt-4o-mini' },
    { label: 'Ollama 本地', labelEn: 'Local Ollama', id: 'p_ollama',   name: '[大模型] 本地 Ollama', nameEn: '[LLM] Local Ollama', type: 'openai-compat', baseUrl: 'http://127.0.0.1:11434/v1', model: 'qwen2.5:7b', apiKey: 'ollama' },
    { label: 'LM Studio',  labelEn: 'LM Studio',    id: 'p_lmstudio', name: '[大模型] LM Studio',  nameEn: '[LLM] LM Studio',    type: 'openai-compat', baseUrl: 'http://127.0.0.1:1234/v1', model: 'local-model', apiKey: 'lm-studio' },
    { label: 'Claude',     labelEn: 'Claude',       id: 'p_claude',   name: '[大模型] Claude',     nameEn: '[LLM] Claude',       type: 'anthropic',     baseUrl: 'https://api.anthropic.com', model: 'claude-3-5-sonnet-20241022' },
    { label: 'Gemini',     labelEn: 'Gemini',       id: 'p_gemini',   name: '[大模型] Gemini',     nameEn: '[LLM] Gemini',       type: 'gemini',        baseUrl: 'https://generativelanguage.googleapis.com', model: 'gemini-2.5-flash' },
    { label: 'Azure AI',   labelEn: 'Azure OpenAI', id: 'p_azure',    name: '[大模型] Azure OpenAI',nameEn: '[LLM] Azure OpenAI',type: 'azure-openai',  baseUrl: 'https://YOUR-RESOURCE.openai.azure.com', deployment: 'gpt-4o', apiVersion: '2024-06-01' }
  ];

  var BUILTIN_NAMES = {};
  MT_PRESETS.concat(LLM_PRESETS).forEach(function (pre) {
    BUILTIN_NAMES[pre.id] = { zh: pre.name, en: pre.nameEn };
  });

  function getLocalizedProfileName(p) {
    if (!p) return '';
    var isZh = i18n.getLang() === 'zh-CN';
    var raw = String(p.name || '');
    var entry = BUILTIN_NAMES[p.id];
    if (entry && (raw === entry.zh || raw === entry.en || !raw)) {
      return isZh ? entry.zh : entry.en;
    }
    if (!isZh && raw.indexOf('自定义配置 ') === 0) {
      return 'Custom Profile ' + raw.slice(6);
    }
    return raw;
  }

  var state = {
    profiles: JSON.parse(JSON.stringify(DEFAULT_PROFILES)),
    activeProfileId: 'p_ms_free',
    editingProfileId: 'p_ms_free',
    sourceLang: 'auto',
    targetLang: 'zh-CN',
    customPrompt: '',
    glossaryText: '',
    corsProxyUrl: '',
    proxyToken: '',
    currentView: 'bilingual',
    running: false,
    quickBusy: false,
    helperRevision: 0,
    testBusy: false,
    batch: null,
    initialized: false,
    lastFailedUnits: [],
    lastActionTs: 0
  };

  function $(id) { return document.getElementById(id); }

  function isLlm(t) { return t === 'openai-compat' || t === 'anthropic' || t === 'gemini' || t === 'azure-openai'; }
  function needsAppId(t) { return t === 'baidu' || t === 'tencent' || t === 'youdao'; }

  function isProfileReady(p) {
    if (!p) return false;
    if (p.type === 'microsoft-free') return true;
    var url = String(p.baseUrl || '');
    if (p.type === 'custom-http') return !!url.trim();
    if (/127\.0\.0\.1|localhost/i.test(url)) return true;
    if (!String(p.apiKey || '').trim()) return false;
    if (needsAppId(p.type) && !String(p.appId || '').trim()) return false;
    return true;
  }

  function setStatus(text, kind) {
    var el = $('statusText');
    el.textContent = text;
    el.className = kind === 'err' ? 'status-err' : (kind === 'ok' ? 'status-ok' : '');
  }

  function switchTab(tabName) {
    document.querySelectorAll('.tab-btn').forEach(function (b) {
      var selected = b.getAttribute('data-tab') === tabName;
      b.classList.toggle('active', selected);
      b.setAttribute('aria-selected', String(selected));
      b.tabIndex = selected ? 0 : -1;
    });
    document.querySelectorAll('.tab-pane').forEach(function (p) {
      p.classList.toggle('active', p.id === 'pane-' + tabName);
    });
    document.querySelector('.panel-scroll').scrollTop = 0;
    if (tabName === 'helper') refreshHelperStrip();
  }

  function getProfileById(id) {
    for (var i = 0; i < state.profiles.length; i++) {
      if (state.profiles[i].id === id) return state.profiles[i];
    }
    return state.profiles[0];
  }

  function renderLanguageSelects() {
    var isZh = i18n.getLang() === 'zh-CN';
    var srcSel = $('selSrcLang');
    var tgtSel = $('selTgtLang');
    srcSel.innerHTML = '';
    tgtSel.innerHTML = '';
    Providers.LANGUAGES.forEach(function (l) {
      var o1 = document.createElement('option');
      o1.value = l.code; o1.textContent = isZh ? l.labelZh : l.labelEn;
      srcSel.appendChild(o1);
      if (l.code !== 'auto') {
        var o2 = document.createElement('option');
        o2.value = l.code; o2.textContent = isZh ? l.labelZh : l.labelEn;
        tgtSel.appendChild(o2);
      }
    });
    srcSel.value = state.sourceLang;
    tgtSel.value = state.targetLang;
    refreshHelperStrip();
  }

  function renderPresetGrids() {
    var isZh = i18n.getLang() === 'zh-CN';
    var mtEl = $('mtPresetGrid');
    mtEl.innerHTML = '';
    MT_PRESETS.forEach(function (pre) {
      var b = document.createElement('button');
      b.className = 'chip-mt';
      b.textContent = isZh ? pre.label : pre.labelEn;
      b.title = isZh ? pre.name : pre.nameEn;
      b.onclick = function () { activatePreset(pre); };
      mtEl.appendChild(b);
    });

    var llmEl = $('llmPresetGrid');
    llmEl.innerHTML = '';
    LLM_PRESETS.forEach(function (pre) {
      var b = document.createElement('button');
      b.className = 'chip-llm';
      b.textContent = isZh ? pre.label : pre.labelEn;
      b.title = isZh ? pre.name : pre.nameEn;
      b.onclick = function () { activatePreset(pre); };
      llmEl.appendChild(b);
    });
  }

  function isCustomProfile(p) {
    return !!(p && !BUILTIN_NAMES[p.id]);
  }

  function updateEngineCountBadge() {
    var el = $('engineCountBadge');
    if (!el) return;
    var isZh = i18n.getLang() === 'zh-CN';
    var customCnt = state.profiles.filter(isCustomProfile).length;
    if (customCnt > 0) {
      el.textContent = isZh ? ('共 ' + state.profiles.length + ' 个 · ' + customCnt + ' 自定义') : (state.profiles.length + ' total · ' + customCnt + ' custom');
    } else {
      el.textContent = isZh ? ('已保存 ' + state.profiles.length + ' 个') : (state.profiles.length + ' saved');
    }
  }

  function activatePreset(pre) {
    saveEditorIntoState();
    var isZh = i18n.getLang() === 'zh-CN';
    var cur = getProfileById(state.editingProfileId);
    if (cur && isCustomProfile(cur)) {
      cur.type = pre.type;
      cur.baseUrl = pre.baseUrl || '';
      if (pre.apiKey && !cur.apiKey) cur.apiKey = pre.apiKey;
      if (pre.type === 'azure-openai') {
        cur.deployment = pre.deployment || pre.model || '';
        cur.apiVersion = pre.apiVersion || '2024-06-01';
      } else {
        cur.model = pre.model || '';
        cur.region = pre.region || '';
      }
      cur.deeplTier = pre.deeplTier || 'free';
      loadProfileIntoEditor(cur);
      $('testResultBox').textContent = '';
      setStatus(isZh
        ? ('已向自定义引擎「' + getLocalizedProfileName(cur) + '」套用模板参数，可修改后保存')
        : ('Applied template into custom engine "' + getLocalizedProfileName(cur) + '"'), 'ok');
      return;
    }

    var existing = null;
    for (var i = 0; i < state.profiles.length; i++) {
      if (state.profiles[i].id === pre.id) { existing = state.profiles[i]; break; }
    }
    if (!existing) {
      existing = {
        id: pre.id, name: pre.name, type: pre.type,
        baseUrl: pre.baseUrl || '', apiKey: pre.apiKey || '',
        model: pre.model || '', deployment: pre.deployment || '',
        region: pre.region || '', apiVersion: pre.apiVersion || '',
        deeplTier: pre.deeplTier || 'free', extraHeaders: ''
      };
      state.profiles.push(existing);
    }
    state.editingProfileId = existing.id;
    state.activeProfileId = existing.id;
    renderProfileSelects();
    $('testResultBox').textContent = '';
    setStatus((isZh ? '已切换至：' : 'Switched to: ') + getLocalizedProfileName(existing), 'ok');
  }

  function renderProviderCatalog() {
    var isZh = i18n.getLang() === 'zh-CN';
    var sel = $('cfgType');
    var cur = sel.value;
    sel.innerHTML = '';
    Providers.PROVIDER_CATALOG.forEach(function (p) {
      var o = document.createElement('option');
      o.value = p.type;
      o.textContent = isZh ? p.labelZh : p.labelEn;
      sel.appendChild(o);
    });
    if (cur) sel.value = cur;
  }

  function renderProfileSelects() {
    var s1 = $('selActiveProfile');
    var s2 = $('selEditProfile');
    s1.innerHTML = '';
    s2.innerHTML = '';
    state.profiles.forEach(function (p) {
      var label = (isProfileReady(p) ? '✓ ' : '○ ') + getLocalizedProfileName(p);
      var o1 = document.createElement('option'); o1.value = p.id; o1.textContent = label; s1.appendChild(o1);
      var o2 = document.createElement('option'); o2.value = p.id; o2.textContent = label; s2.appendChild(o2);
    });
    s1.value = state.activeProfileId;
    s2.value = state.editingProfileId;
    loadProfileIntoEditor(getProfileById(state.editingProfileId));
    updateEngineCountBadge();
    refreshActiveEngineIndicators();
  }

  function refreshActiveEngineIndicators() {
    var p = getProfileById(state.activeProfileId);
    if (!p) return;
    var isZh = i18n.getLang() === 'zh-CN';
    var badge = $('engineBadge');
    var llm = isLlm(p.type);
    if (p.type === 'microsoft-free') {
      badge.textContent = isZh ? '免Key免费机翻' : 'Free MT';
      badge.className = 'engine-badge';
    } else if (llm) {
      badge.textContent = isZh ? '大模型 LLM' : 'LLM';
      badge.className = 'engine-badge llm';
    } else {
      badge.textContent = p.type === 'custom-http' ? (isZh ? '自定义 HTTP' : 'Custom') : (isZh ? '机器翻译 API' : 'MT API');
      badge.className = 'engine-badge mt';
    }

    $('inpContextWin').disabled = !llm;
    $('lblContextWin').textContent = llm ? (isZh ? '上文滑窗' : 'Context') : (isZh ? '上文(仅大模型)' : 'Context (LLM)');

    var ready = isProfileReady(p);
    var warn = $('keyWarnBox');
    warn.style.display = ready ? 'none' : 'block';
    if (!ready) {
      if (needsAppId(p.type) && !String(p.appId || '').trim()) {
        warn.textContent = isZh
          ? '当前引擎缺少 APP ID / SecretId 或密钥，请点击右上角「配置」完整填写。'
          : 'Missing APP ID / SecretId or API Key. Click Configure.';
      } else {
        warn.textContent = isZh
          ? '当前引擎尚未填写 API Key，请点击「配置」填入密钥，或切换「微软翻译(免Key)」立即可用。'
          : 'API Key not set. Click Configure or switch to Microsoft Free.';
      }
    }
    refreshHelperStrip();
    updateAdvSummary();
  }

  function refreshHelperStrip() {
    var sSel = $('selSrcLang');
    var tSel = $('selTgtLang');
    var sTxt = sSel.options[sSel.selectedIndex] ? sSel.options[sSel.selectedIndex].textContent : 'Auto';
    var tTxt = tSel.options[tSel.selectedIndex] ? tSel.options[tSel.selectedIndex].textContent : 'ZH';
    var p = getProfileById(state.activeProfileId);
    $('helperStrip').textContent = sTxt + ' → ' + tTxt + '  ·  ' + (p ? getLocalizedProfileName(p) : '');
  }

  function updateAdvSummary() {
    var isZh = i18n.getLang() === 'zh-CN';
    var pv = $('selPlacement').value;
    var vv = $('selVisualStyle').value;
    var place = pv === 'above' ? (isZh ? '原段上方' : 'Above') : (pv === 'replace' ? (isZh ? '替换原文' : 'Replace') : (isZh ? '原段下方' : 'Below'));
    var vis = vv === 'color' ? (isZh ? '换色' : 'Color') : (vv === 'highlight' ? (isZh ? '高亮' : 'Highlight') : (isZh ? '沿用格式' : 'Inherit'));
    var sc = [];
    if ($('scopeBody').checked) sc.push(isZh ? '正文' : 'Body');
    if ($('scopeTables').checked) sc.push(isZh ? '表格' : 'Tables');
    if ($('scopeTextBoxes').checked) sc.push(isZh ? '文本框' : 'TextBox');
    if ($('scopeHeaders').checked || $('scopeFooters').checked) sc.push(isZh ? '页眉页脚' : 'Hdr/Ftr');
    if ($('scopeFootnotes').checked) sc.push(isZh ? '脚注' : 'Notes');
    var conc = $('inpConcurrency').value || '3';
    $('advSummaryLine').textContent = place + ' · ' + vis + ' · ' + (sc.join('/') || '-') + ' · ' + (isZh ? '并发 ' : 'Workers ') + conc;
    $('chkStripNumbering').disabled = pv === 'replace';
  }

  function loadProfileIntoEditor(p) {
    if (!p) return;
    $('cfgName').value = getLocalizedProfileName(p);
    $('cfgType').value = p.type || 'microsoft-free';
    $('cfgBaseUrl').value = p.baseUrl || '';
    $('cfgAppId').value = p.appId || '';
    $('cfgApiKey').value = p.apiKey || '';
    // Keep deployment/apiVersion cleanly separated from model/region!
    $('cfgModel').value = p.type === 'azure-openai' ? (p.deployment || p.model || '') : (p.model || '');
    $('cfgRegion').value = p.type === 'azure-openai' ? (p.apiVersion || '2024-06-01') : (p.region || '');
    $('cfgDeeplTier').value = p.deeplTier || 'free';
    $('cfgExtraHeaders').value = p.extraHeaders || '';
    $('cfgBodyTpl').value = p.bodyTemplate || '{"text":"{{text}}","source":"{{source}}","target":"{{target}}"}';
    $('cfgRespPath').value = p.responsePath || 'text';
    $('cfgCorsProxy').value = state.corsProxyUrl || '';
    $('cfgProxyToken').value = state.proxyToken || '';
    updateProviderFieldVisibility();
  }

  function updateProviderFieldVisibility() {
    var t = $('cfgType').value;
    var isZh = i18n.getLang() === 'zh-CN';
    var llm = isLlm(t);
    var isCustom = t === 'custom-http';
    var isFree = t === 'microsoft-free';
    var needsUrl = t === 'openai-compat' || t === 'azure-openai' || isCustom;

    $('rowAppId').style.display = needsAppId(t) ? 'flex' : 'none';
    $('rowApiKey').style.display = isFree ? 'none' : 'flex';
    $('rowDeeplTier').style.display = t === 'deepl' ? 'flex' : 'none';
    $('rowModel').style.display = (llm || isCustom) ? 'flex' : 'none';
    $('rowRegion').style.display = (t === 'tencent' || t === 'microsoft' || t === 'azure-openai') ? 'flex' : 'none';
    $('rowCustomHttp').style.display = isCustom ? 'flex' : 'none';
    $('rowCorsProxy').style.display = bridge.hostType !== 'win-com' ? 'flex' : 'none';
    $('foldEndpointAdv').open = needsUrl || !!$('cfgBaseUrl').value.trim();

    var hint = $('providerHintBox');
    hint.className = 'provider-hint' + (isFree ? ' free' : (llm ? ' llm' : ''));
    if (isFree) {
      hint.textContent = isZh
        ? '微软翻译（免 Key 免费版 / Edge 接口）：无需密钥开箱即用，支持保留段内样式与术语表。'
        : 'Microsoft Free (Edge): Works out of the box with no API key required.';
    } else if (t === 'microsoft') {
      hint.textContent = isZh
        ? 'Azure 翻译（官方 API v3）：需填订阅密钥与区域（如 eastasia），每月含 200 万字符免费额度。'
        : 'Azure Translator v3: Requires Subscription Key & Region.';
    } else if (t === 'baidu' || t === 'tencent' || t === 'youdao') {
      hint.textContent = isZh
        ? '已内置官方签名算法 + 超长段智能分块 + 术语表保护，填写 AppId/SecretId 与密钥即可使用。'
        : 'Built-in signature + auto chunking + glossary protection. Enter AppId & Key.';
    } else if (llm) {
      hint.textContent = isZh
        ? '大模型翻译：支持上文滑窗、术语表、自定义提示词与思考模型（o3/R1/Gemini 2.5）自动清理。'
        : 'LLM translator: supports context window, glossary, custom prompt & reasoning models.';
    } else {
      hint.textContent = isZh
        ? '填写对应 API Key 后点击「测试连接」验证。'
        : 'Enter your API key and click Test API to verify.';
    }

    $('lblCfgModel').textContent = t === 'azure-openai' ? (isZh ? 'Deployment 部署名' : 'Deployment') : (isZh ? '模型名称 (Model)' : 'Model');
    $('lblCfgRegion').textContent = t === 'azure-openai' ? 'API Version' : (isZh ? '区域 Region' : 'Region');
  }

  function saveEditorIntoState() {
    var p = getProfileById(state.editingProfileId);
    if (!p) return;
    p.name = $('cfgName').value.trim() || 'Unnamed Profile';
    p.type = $('cfgType').value;
    p.baseUrl = $('cfgBaseUrl').value.trim();
    p.appId = $('cfgAppId').value.trim();
    p.apiKey = $('cfgApiKey').value.trim();
    if (p.type === 'azure-openai') {
      p.deployment = $('cfgModel').value.trim();
      p.apiVersion = $('cfgRegion').value.trim();
    } else {
      p.model = $('cfgModel').value.trim();
      p.region = $('cfgRegion').value.trim();
    }
    p.deeplTier = $('cfgDeeplTier').value || 'free';
    p.extraHeaders = $('cfgExtraHeaders').value.trim();
    p.bodyTemplate = $('cfgBodyTpl').value;
    p.responsePath = $('cfgRespPath').value.trim();
    state.customPrompt = $('cfgCustomPrompt').value;
    state.glossaryText = $('cfgGlossary').value;
    state.corsProxyUrl = $('cfgCorsProxy').value.trim();
    state.proxyToken = $('cfgProxyToken').value.trim();
  }

  function buildPrefsSnapshot() {
    return {
      lang: i18n.getLang(),
      placement: $('selPlacement').value,
      visualStyle: $('selVisualStyle').value,
      transColor: $('inpTransColor').value,
      hlColor: $('selHlColor').value,
      stripNumbering: $('chkStripNumbering').checked,
      preserveInline: $('chkPreserveInline').checked,
      smartSkip: $('chkSmartSkip').checked,
      resume: $('chkResume').checked,
      concurrency: parseInt($('inpConcurrency').value, 10) || 3,
      contextWin: parseInt($('inpContextWin').value || '1', 10),
      body: $('scopeBody').checked,
      tables: $('scopeTables').checked,
      headers: $('scopeHeaders').checked,
      footers: $('scopeFooters').checked,
      textBoxes: $('scopeTextBoxes').checked,
      footnotes: $('scopeFootnotes').checked,
      autoCopy: $('chkAutoCopy').checked,
      grabAutoTr: $('chkGrabAutoTr').checked
    };
  }

  function persistConfig() {
    saveEditorIntoState();
    renderProfileSelects();
    return bridge.call('secrets.save', {
      data: {
        profiles: state.profiles,
        activeProfileId: state.activeProfileId,
        sourceLang: state.sourceLang,
        targetLang: state.targetLang,
        customPrompt: state.customPrompt,
        glossaryText: state.glossaryText,
        corsProxyUrl: state.corsProxyUrl,
        proxyToken: state.proxyToken,
        prefs: buildPrefsSnapshot()
      }
    });
  }

  function loadConfig() {
    return bridge.call('secrets.load', {}).then(function (resp) {
      var d = resp && resp.data;
      if (d && Array.isArray(d.profiles) && d.profiles.length) {
        state.profiles = d.profiles;
        // Always ensure Microsoft Free (no-key) is present on migrated configs
        if (!state.profiles.some(function (x) { return x.id === 'p_ms_free'; })) {
          state.profiles.unshift(JSON.parse(JSON.stringify(DEFAULT_PROFILES[0])));
        }
        state.activeProfileId = d.activeProfileId || state.profiles[0].id;
        state.editingProfileId = state.activeProfileId;
        state.sourceLang = d.sourceLang || 'auto';
        state.targetLang = d.targetLang || 'zh-CN';
        state.customPrompt = d.customPrompt || '';
        state.glossaryText = d.glossaryText || '';
        state.corsProxyUrl = d.corsProxyUrl || '';
        state.proxyToken = d.proxyToken || '';
        var pr = d.prefs;
        if (pr) {
          if (pr.lang) i18n.setLang(pr.lang);
          if (pr.placement) $('selPlacement').value = pr.placement;
          if (pr.visualStyle) $('selVisualStyle').value = pr.visualStyle;
          if (pr.transColor) $('inpTransColor').value = pr.transColor;
          if (pr.hlColor) $('selHlColor').value = pr.hlColor;
          if (typeof pr.stripNumbering === 'boolean') $('chkStripNumbering').checked = pr.stripNumbering;
          if (typeof pr.preserveInline === 'boolean') $('chkPreserveInline').checked = pr.preserveInline;
          if (typeof pr.smartSkip === 'boolean') $('chkSmartSkip').checked = pr.smartSkip;
          if (typeof pr.resume === 'boolean') $('chkResume').checked = pr.resume;
          if (pr.concurrency) $('inpConcurrency').value = String(pr.concurrency);
          if (pr.contextWin !== undefined) $('inpContextWin').value = String(pr.contextWin);
          if (typeof pr.body === 'boolean') $('scopeBody').checked = pr.body;
          if (typeof pr.tables === 'boolean') $('scopeTables').checked = pr.tables;
          if (typeof pr.headers === 'boolean') $('scopeHeaders').checked = pr.headers;
          if (typeof pr.footers === 'boolean') $('scopeFooters').checked = pr.footers;
          if (typeof pr.textBoxes === 'boolean') $('scopeTextBoxes').checked = pr.textBoxes;
          if (typeof pr.footnotes === 'boolean') $('scopeFootnotes').checked = pr.footnotes;
          if (typeof pr.autoCopy === 'boolean') $('chkAutoCopy').checked = pr.autoCopy;
          if (typeof pr.grabAutoTr === 'boolean') $('chkGrabAutoTr').checked = pr.grabAutoTr;
        }
      }
      $('cfgCustomPrompt').value = state.customPrompt;
      $('cfgGlossary').value = state.glossaryText;
      syncVisualSubVisibility();
      applyI18n();
      renderProfileSelects();
      return !(resp && resp.status === 'corrupt');
    }).catch(function () {
      applyI18n();
      renderProfileSelects();
      return false;
    });
  }

  function syncVisualSubVisibility() {
    var v = $('selVisualStyle').value;
    $('rowVisualSub').style.display = v === 'inherit' ? 'none' : 'flex';
    $('inpTransColor').style.display = v === 'color' ? 'block' : 'none';
    $('selHlColor').style.display = v === 'highlight' ? 'block' : 'none';
    updateAdvSummary();
  }

  function highlightViewBtn(mode) {
    state.currentView = mode;
    $('btnViewBilingual').classList.toggle('btn-active', mode === 'bilingual');
    $('btnViewSource').classList.toggle('btn-active', mode === 'source');
    $('btnViewTarget').classList.toggle('btn-active', mode === 'target');
    ['btnViewBilingual', 'btnViewSource', 'btnViewTarget'].forEach(function (id) {
      $(id).setAttribute('aria-pressed', String($(id).classList.contains('btn-active')));
    });
  }

  function applyI18n() {
    var isZh = i18n.getLang() === 'zh-CN';
    document.querySelectorAll('[data-i18n]').forEach(function (el) {
      var k = el.getAttribute('data-i18n');
      var tr = i18n.t(k);
      if (tr && tr !== k) el.textContent = tr;
    });
    document.documentElement.lang = i18n.getLang();
    $('txtHelperSrc').setAttribute('aria-label', isZh ? '原文' : 'Source text');
    $('txtHelperDst').setAttribute('aria-label', isZh ? '译文' : 'Translation');
    $('inpTransColor').setAttribute('aria-label', isZh ? '译文颜色' : 'Translation color');
    $('selHlColor').setAttribute('aria-label', isZh ? '高亮颜色' : 'Highlight color');
    $('btnLangToggle').textContent = isZh ? 'EN' : '中文';
    $('hostBadge').textContent = bridge.hostType === 'win-com' ? 'Win COM' : (bridge.hostType === 'wps-js' ? 'WPS JSAPI' : 'Demo');
    $('cfgCustomPrompt').placeholder = i18n.t('customPromptPlaceholder');
    if ($('cfgName')) $('cfgName').placeholder = isZh ? '如：公司内网大模型 / 论文专用 Claude / 备用 DeepSeek' : 'e.g. Work DeepSeek / Backup OpenAI / Paper Claude';
    $('txtHelperSrc').placeholder = isZh ? '粘贴或抓取文档选中文本...' : 'Paste or grab selected text...';
    $('txtHelperDst').placeholder = isZh ? '译文结果将显示在这里...' : 'Translation result appears here...';
    $('cfgGlossary').placeholder = isZh ? 'Large Language Model => 大语言模型\nForce Majeure => 不可抗力' : 'Source Term => Target Term\nForce Majeure => Act of God';
    $('btnSwapLang').title = isZh ? '互换源语言与目标语言' : 'Swap source and target languages';
    $('btnToggleKeyVis').textContent = $('cfgApiKey').type === 'password' ? (isZh ? '显示' : 'Show') : (isZh ? '隐藏' : 'Hide');
    $('helperCharCount').textContent = $('txtHelperSrc').value.length + (isZh ? ' 字' : ' chars');

    // Update static <select> labels
    var pl = $('selPlacement');
    pl.options[0].textContent = isZh ? '原段正下方（双语）' : 'Below Original (Bilingual)';
    pl.options[1].textContent = isZh ? '原段上方' : 'Above Original';
    pl.options[2].textContent = isZh ? '直接替换原文' : 'Replace Original';

    var vs = $('selVisualStyle');
    vs.options[0].textContent = isZh ? '完全沿用原格式' : 'Inherit Format';
    vs.options[1].textContent = isZh ? '沿用格式 + 换色' : 'Inherit + Color';
    vs.options[2].textContent = isZh ? '沿用格式 + 高亮' : 'Inherit + Highlight';

    var hl = $('selHlColor');
    if (hl && hl.options.length >= 4) {
      hl.options[0].textContent = isZh ? '浅黄高亮 (Yellow)' : 'Yellow Highlight';
      hl.options[1].textContent = isZh ? '浅绿高亮 (Green)' : 'Green Highlight';
      hl.options[2].textContent = isZh ? '青色高亮 (Turquoise)' : 'Turquoise Highlight';
      hl.options[3].textContent = isZh ? '浅灰高亮 (Gray)' : 'Gray Highlight';
    }
    var dt = $('cfgDeeplTier');
    if (dt && dt.options.length >= 2) {
      dt.options[0].textContent = isZh ? 'DeepL API Free (免费版 :fx)' : 'DeepL API Free (:fx key)';
      dt.options[1].textContent = isZh ? 'DeepL API Pro (付费版)' : 'DeepL API Pro (Paid)';
    }
    var st = $('statusText');
    if (st && (st.textContent.indexOf('就绪') === 0 || st.textContent.indexOf('Ready') === 0)) {
      st.textContent = i18n.t('statusReadyBar');
    }

    renderLanguageSelects();
    renderProviderCatalog();
    renderPresetGrids();
    renderProfileSelects();
    refreshActiveEngineIndicators();
  }

  function httpForward(httpReq, group, batch) {
    return bridge.call('http.request', {
      group: group,
      request: httpReq,
      corsProxyUrl: state.corsProxyUrl,
      corsProxyToken: state.proxyToken
    }, batch);
  }

  function setRunningUI(isRunning, trigger) {
    var active = document.activeElement;
    var abort = $('btnAbort');
    var retry = $('btnRetryFailed');
    var hasFailures = state.lastFailedUnits.length > 0;
    state.running = isRunning;
    if (!isRunning) state.batch = null;
    $('btnTranslateAll').disabled = isRunning;
    $('btnTranslateSel').disabled = isRunning;
    $('runControlsRow').style.display = (isRunning || hasFailures) ? 'grid' : 'none';
    abort.style.display = isRunning ? 'inline-flex' : 'none';
    retry.style.display = (!isRunning && hasFailures) ? 'inline-flex' : 'none';
    $('failedLogBox').style.display = (!isRunning && hasFailures) ? 'flex' : 'none';

    // Don't move focus back from another pane or document.
    if (!document.hasFocus()) return;
    if (isRunning && active === trigger) abort.focus();
    if (!isRunning && active === abort) {
      var target = trigger === retry && !hasFailures ? $('btnTranslateAll') : trigger;
      target.focus();
    }
  }

  function abortTranslation() {
    var batch = state.batch;
    if (!batch || batch.aborted) return;
    batch.aborted = true;
    if (batch.runner) {
      batch.runner.abort();
      if (bridge.abortAllHttp) bridge.abortAllHttp('batch');
    }
    setStatus(i18n.getLang() === 'zh-CN' ? '正在中止翻译...' : 'Stopping translation...', 'err');
  }

  // Capture the WPS document synchronously. Either a confirmation dialog or
  // the first deferred bridge call can give the host time to activate a file.
  function pinDocument(context) {
    if (bridge.hostType !== 'wps-js') return true;
    try {
      context.target = window.WpsTranslateHost.captureDocument();
      return true;
    } catch (err) {
      setStatus(err.message, 'err');
      return false;
    }
  }

  function startTranslation(selectionOnly, retryUnits) {
    if (!state.initialized || state.running) return;
    var isZh = i18n.getLang() === 'zh-CN';
    var profileRef = getProfileById(state.activeProfileId);
    if (!profileRef) { setStatus('No API profile selected', 'err'); return; }
    var profile = JSON.parse(JSON.stringify(profileRef));

    var batch = { aborted: false, runner: null };
    if (!pinDocument(batch)) return;
    var placement = $('selPlacement').value;
    if (placement === 'replace') {
      if (typeof window.confirm !== 'function') {
        setStatus(isZh ? '无法确认替换，已停止翻译。' : 'Cannot confirm replacement. Translation stopped.', 'err');
        return;
      }
      if (!window.confirm(isZh ? '当前插入位置为「直接替换原文」，将覆盖原段落且无法一键还原。是否继续？' : 'Placement is Replace Original. Continue?')) return;
    }

    state.sourceLang = $('selSrcLang').value;
    state.targetLang = $('selTgtLang').value;
    persistConfig();

    $('progressWrap').style.display = 'flex';
    $('progressFill').style.width = '0%';
    $('progressFill').parentNode.setAttribute('aria-valuenow', '0');
    $('progressPct').textContent = '0%';
    // Preserve location buttons if a retry is refused before it starts.
    if (!retryUnits) {
      state.lastFailedUnits = [];
      $('failedLogBox').innerHTML = '';
    }
    var trigger = retryUnits ? $('btnRetryFailed') : $(selectionOnly ? 'btnTranslateSel' : 'btnTranslateAll');
    state.batch = batch;
    setRunningUI(true, trigger);
    setStatus(i18n.t('statusScanning'));

    var t0 = Date.now();
    var undoOpened = false;
    function checkCancellation() {
      if (batch.aborted) throw new Error(i18n.t('statusAborted', { t: 0 }));
    }

    bridge.call('doc.checkWritable', { retryUnitId: retryUnits && retryUnits[0].id }, batch).then(function (wRes) {
      checkCancellation();
      if (wRes && wRes.ok === false) throw new Error(wRes.reason || 'Document is not writable');
      if (retryUnits) return retryUnits;
      return bridge.call('doc.scanUnits', {
        selectionOnly: !!selectionOnly,
        body: $('scopeBody').checked,
        tables: $('scopeTables').checked,
        headers: $('scopeHeaders').checked,
        footers: $('scopeFooters').checked,
        textBoxes: $('scopeTextBoxes').checked,
        footnotes: $('scopeFootnotes').checked,
        includeRuns: $('chkPreserveInline').checked
      }, batch).then(function (r) { return (r && r.units) || []; });
    }).then(function (units) {
      checkCancellation();
      if (!units.length) {
        setStatus(isZh ? '未检测到可翻译段落' : 'No translatable paragraphs found', 'err');
        return;
      }

      return bridge.call('doc.beginUndoGroup', { label: '文档批量翻译' }, batch).then(function (r) {
        undoOpened = !r || r.ok !== false;
      }).then(function () {
        checkCancellation();
        var runner = Queue.createTranslationRunner({
          httpRequest: function (request) { return httpForward(request, 'batch', batch); },
          applyTranslation: function (unit, payload) {
            return bridge.call('doc.applyTranslation', { unitId: unit.id, payload: payload }, batch);
          }
        });
        batch.runner = runner;

        return runner.run(units, {
          profile: profile,
          sourceLang: state.sourceLang,
          targetLang: state.targetLang,
          placement: placement,
          visualStyle: $('selVisualStyle').value,
          translationColor: $('inpTransColor').value,
          highlightColor: $('selHlColor').value,
          stripNumbering: $('chkStripNumbering').checked,
          preserveInline: $('chkPreserveInline').checked,
          smartSkip: $('chkSmartSkip').checked,
          resume: $('chkResume').checked,
          concurrency: parseInt($('inpConcurrency').value, 10) || 3,
          contextWindow: isLlm(profile.type) ? (parseInt($('inpContextWin').value, 10) || 0) : 0,
          customPrompt: state.customPrompt,
          glossary: Glossary.parseGlossaryText(state.glossaryText)
        }, {
          onProgress: function (st) {
            var pct = st.total > 0 ? Math.round((st.done / st.total) * 100) : 100;
            var sec = Math.max(0.1, (Date.now() - t0) / 1000);
            var spd = st.done / sec;
            var eta = (st.done > 0 && st.done < st.total && spd > 0.01) ? (' · ETA ' + Math.ceil((st.total - st.done) / spd) + 's') : '';
            var ch = st.cacheHits ? (' · ⚡' + st.cacheHits) : '';
            $('progressFill').style.width = pct + '%';
            $('progressFill').parentNode.setAttribute('aria-valuenow', String(pct));
            $('progressPct').textContent = pct + '%';
            $('progressStats').textContent = st.done + '/' + st.total + ' (✓' + st.translated + ' ↷' + st.skipped + ' ✕' + st.failed + ch + ') · ' + spd.toFixed(1) + '/s' + eta;
          }
        });
      }).then(function (finalStats) {
        state.lastFailedUnits = finalStats.failedUnits.map(function (f) { return f.unit; });
        var failBox = $('failedLogBox');
        failBox.innerHTML = '';
        if (finalStats.failedUnits.length > 0) {
          finalStats.failedUnits.forEach(function (f) {
            var btn = document.createElement('button');
            btn.className = 'fail-item';
            btn.textContent = '[' + f.unit.locationLabel + '] ' + f.error;
            btn.title = isZh ? '点击定位到该段落' : 'Click to locate paragraph';
            btn.onclick = function () {
              bridge.call('doc.selectUnit', { unitId: f.unit.id }).then(function (result) {
                if (!result || !result.ok) setStatus(isZh ? '无法定位该段，请切回原文档或重新扫描。' :
                  'Cannot locate the paragraph. Return to the original document or rescan.', 'err');
              }).catch(function (e) { setStatus(e.message, 'err'); });
            };
            failBox.appendChild(btn);
          });
        }
        if (finalStats.aborted) {
          setStatus(i18n.t('statusAborted', { t: finalStats.translated }), 'err');
        } else {
          setStatus(i18n.t('statusDone', { t: finalStats.translated, s: finalStats.skipped, f: finalStats.failed }), finalStats.failed ? 'err' : 'ok');
        }
      });
    }).catch(function (err) {
      setStatus((err && err.message) || String(err), 'err');
    }).then(function () {
      if (undoOpened) return bridge.call('doc.endUndoGroup', {}).catch(function () {});
    }).then(function () {
      setRunningUI(false, trigger);
    });
  }

  function invalidateHelper() {
    state.helperRevision++;
    if (state.quickBusy && bridge.abortAllHttp) bridge.abortAllHttp('helper');
    if (!state.running && !state.testBusy) setStatus(i18n.t('statusReadyBar'));
    state.quickBusy = false;
    $('btnQuickTranslate').disabled = false;
    $('txtHelperDst').value = '';
  }

  function runQuickTranslate() {
    if (state.quickBusy) return;
    var src = $('txtHelperSrc').value.trim();
    if (!src) return;
    var revision = ++state.helperRevision;
    state.quickBusy = true;
    $('btnQuickTranslate').disabled = true;
    setStatus(i18n.getLang() === 'zh-CN' ? '划词翻译中...' : 'Translating...');
    Queue.translateSingleText(getProfileById(state.activeProfileId), {
      text: src,
      sourceLang: $('selSrcLang').value,
      targetLang: $('selTgtLang').value,
      customPrompt: state.customPrompt,
      matchedTerms: Glossary.matchRelevantTerms(src, Glossary.parseGlossaryText(state.glossaryText))
    }, function (request) {
      if (revision !== state.helperRevision) throw new Error('Translation cancelled');
      return httpForward(request, 'helper');
    }, 1).then(function (dst) {
      if (revision !== state.helperRevision) return;
      $('txtHelperDst').value = dst;
      setStatus(i18n.getLang() === 'zh-CN' ? '划词翻译完成' : 'Done', 'ok');
      if ($('chkAutoCopy').checked && navigator.clipboard && navigator.clipboard.writeText) {
        navigator.clipboard.writeText(dst).catch(function () {});
      }
    }).catch(function (e) {
      if (revision !== state.helperRevision) return;
      setStatus((e && e.message) || String(e), 'err');
    }).then(function () {
      if (revision !== state.helperRevision) return;
      state.quickBusy = false;
      $('btnQuickTranslate').disabled = false;
    });
  }

  function bindEvents() {
    document.addEventListener('keydown', function (e) {
      if (e.isComposing || e.keyCode === 229) return;
      if (e.key === 'Escape' && state.running) {
        abortTranslation();
      }
    });

    document.querySelectorAll('.tab-btn').forEach(function (btn) {
      btn.onclick = function () { switchTab(btn.getAttribute('data-tab')); };
      btn.onkeydown = function (event) {
        if (event.ctrlKey || event.altKey || event.metaKey || event.shiftKey) return;
        var tabs = document.querySelectorAll('.tab-btn');
        var index = Array.prototype.indexOf.call(tabs, btn);
        if (event.key === 'ArrowLeft') index = (index + tabs.length - 1) % tabs.length;
        else if (event.key === 'ArrowRight') index = (index + 1) % tabs.length;
        else if (event.key === 'Home') index = 0;
        else if (event.key === 'End') index = tabs.length - 1;
        else return;
        event.preventDefault();
        switchTab(tabs[index].getAttribute('data-tab'));
        tabs[index].focus();
      };
    });

    $('btnLangToggle').onclick = function () {
      i18n.setLang(i18n.getLang() === 'zh-CN' ? 'en-US' : 'zh-CN');
      applyI18n();
      persistConfig();
    };

    $('btnGoConfig').onclick = function () {
      state.editingProfileId = state.activeProfileId;
      renderProfileSelects();
      switchTab('engines');
      $('selEditProfile').focus();
    };

    $('selActiveProfile').onchange = function () {
      state.activeProfileId = this.value;
      refreshActiveEngineIndicators();
      persistConfig();
    };
    $('selSrcLang').onchange = function () { state.sourceLang = this.value; refreshHelperStrip(); persistConfig(); };
    $('selTgtLang').onchange = function () { state.targetLang = this.value; refreshHelperStrip(); persistConfig(); };

    $('btnSwapLang').onclick = function () {
      if ($('selSrcLang').value === 'auto') return;
      var s = $('selSrcLang').value;
      var t = $('selTgtLang').value;
      $('selSrcLang').value = t;
      $('selTgtLang').value = s;
      state.sourceLang = t;
      state.targetLang = s;
      refreshHelperStrip();
      persistConfig();
    };

    $('selPlacement').onchange = function () { updateAdvSummary(); persistConfig(); };
    $('selVisualStyle').onchange = function () { syncVisualSubVisibility(); persistConfig(); };
    ['inpConcurrency', 'scopeBody', 'scopeTables', 'scopeTextBoxes', 'scopeHeaders', 'scopeFooters', 'scopeFootnotes'].forEach(function (id) {
      $(id).onchange = function () { updateAdvSummary(); persistConfig(); };
    });

    $('btnTranslateAll').onclick = function () { startTranslation(false, null); };
    $('btnTranslateSel').onclick = function () { startTranslation(true, null); };
    $('btnAbort').onclick = abortTranslation;
    $('btnRetryFailed').onclick = function () {
      if (state.lastFailedUnits.length) startTranslation(false, state.lastFailedUnits.slice());
    };

    // View, Export & Restore
    function execView(mode, msgZh, msgEn) {
      var isZh = i18n.getLang() === 'zh-CN';
      if (state.running) { setStatus(isZh ? '请先中止翻译后再切换视图' : 'Stop translation before changing view', 'err'); return; }
      bridge.call('doc.setViewMode', { mode: mode }).then(function () {
        highlightViewBtn(mode);
        setStatus(isZh ? msgZh : msgEn, 'ok');
      }).catch(function (e) { setStatus(e.message, 'err'); });
    }
    $('btnViewBilingual').onclick = function () { execView('bilingual', '视图：双语上下对照', 'View: Bilingual'); };
    $('btnViewSource').onclick = function () { execView('source', '视图：仅显示原文', 'View: Source Only'); };
    $('btnViewTarget').onclick = function () { execView('target', '视图：仅显示译文', 'View: Target Only'); };
    $('btnExportTarget').onclick = function () {
      if (state.running) return;
      var isZh = i18n.getLang() === 'zh-CN';
      bridge.call('doc.exportCopy', { mode: 'target' }).then(function (r) {
        if (r && r.path) setStatus((isZh ? '已导出纯译文: ' : 'Exported target copy: ') + r.path, 'ok');
      }).catch(function (e) { setStatus(e.message, 'err'); });
    };
    $('btnExportBilingual').onclick = function () {
      if (state.running) return;
      var isZh = i18n.getLang() === 'zh-CN';
      bridge.call('doc.exportCopy', { mode: 'bilingual' }).then(function (r) {
        if (r && r.path) setStatus((isZh ? '已导出双语副本: ' : 'Exported bilingual copy: ') + r.path, 'ok');
      }).catch(function (e) { setStatus(e.message, 'err'); });
    };
    $('btnRestore').onclick = function () {
      var isZh = i18n.getLang() === 'zh-CN';
      if (state.running) { setStatus(isZh ? '请先中止翻译后再还原' : 'Stop translation before restoring', 'err'); return; }
      if (typeof window.confirm !== 'function') {
        setStatus(isZh ? '无法确认还原，未更改文档。' : 'Cannot confirm restoration. Document unchanged.', 'err');
        return;
      }
      var context = {};
      if (!pinDocument(context)) return;
      if (!window.confirm(isZh ? '确认一键清除当前文档中的所有译文并恢复原文？' : 'Remove all translations and restore original document?')) {
        setStatus(isZh ? '已取消还原，未更改文档。' : 'Restoration cancelled. Document unchanged.');
        return;
      }
      bridge.call('doc.restoreOriginal', {}, context).then(function (r) {
        highlightViewBtn('bilingual');
        var rm = (r && r.removed) || 0;
        setStatus(isZh ? ('文档已还原（清除 ' + rm + ' 段译文）') : ('Document restored (' + rm + ' removed)'), 'ok');
      }).catch(function (e) { setStatus(e.message, 'err'); });
    };

    // Helper tab
    $('btnGrabSelection').onclick = function () {
      var isZh = i18n.getLang() === 'zh-CN';
      var revision = state.helperRevision;
      var context = {};
      if (!pinDocument(context)) return;
      bridge.call('doc.getSelectionText', {}, context).then(function (r) {
        if (revision !== state.helperRevision) return;
        var txt = (r && r.text) || '';
        if (!txt) { setStatus(isZh ? '文档当前未选中文本' : 'No text selected in document', 'err'); return; }
        invalidateHelper();
        $('txtHelperSrc').value = txt;
        $('helperCharCount').textContent = txt.length + (isZh ? ' 字' : ' chars');
        if ($('chkGrabAutoTr').checked) runQuickTranslate();
      }).catch(function (e) { if (revision === state.helperRevision) setStatus(e.message, 'err'); });
    };
    $('btnQuickTranslate').onclick = runQuickTranslate;
    $('btnHelperClear').onclick = function () {
      $('txtHelperSrc').value = '';
      invalidateHelper();
      $('helperCharCount').textContent = i18n.getLang() === 'zh-CN' ? '0 字' : '0 chars';
    };
    $('txtHelperSrc').addEventListener('input', function () {
      invalidateHelper();
      $('helperCharCount').textContent = this.value.length + (i18n.getLang() === 'zh-CN' ? ' 字' : ' chars');
    });
    $('txtHelperSrc').addEventListener('keydown', function (e) {
      if (e.isComposing || e.keyCode === 229) return;
      if ((e.ctrlKey || e.metaKey) && e.key === 'Enter') { e.preventDefault(); runQuickTranslate(); }
    });
    $('btnCopyResult').onclick = function () {
      var v = $('txtHelperDst').value;
      if (!v) return;
      if (navigator.clipboard && navigator.clipboard.writeText) navigator.clipboard.writeText(v);
      else { $('txtHelperDst').select(); document.execCommand('copy'); }
      setStatus(i18n.getLang() === 'zh-CN' ? '已复制译文' : 'Translation copied', 'ok');
    };
    function writeHelperResult(method, zh, en) {
      var v = $('txtHelperDst').value;
      if (!v) return;
      var context = {};
      if (!pinDocument(context)) return;
      bridge.call(method, { text: v }, context).then(function () { setStatus(i18n.getLang() === 'zh-CN' ? zh : en, 'ok'); })
        .catch(function (e) { setStatus(e.message, 'err'); });
    }
    $('btnInsertCursor').onclick = function () {
      writeHelperResult('doc.insertAtCursor', '已插入光标处', 'Inserted at cursor');
    };
    $('btnReplaceSelection').onclick = function () {
      writeHelperResult('doc.replaceSelection', '已替换文档选中文本', 'Selection replaced');
    };

    // Engines tab
    $('selEditProfile').onchange = function () {
      saveEditorIntoState();
      state.editingProfileId = this.value;
      loadProfileIntoEditor(getProfileById(state.editingProfileId));
    };
    $('cfgType').onchange = updateProviderFieldVisibility;
    $('btnToggleKeyVis').onclick = function () {
      var inp = $('cfgApiKey');
      var isPwd = inp.type === 'password';
      inp.type = isPwd ? 'text' : 'password';
      var isZh = i18n.getLang() === 'zh-CN';
      this.textContent = isPwd ? (isZh ? '隐藏' : 'Hide') : (isZh ? '显示' : 'Show');
    };
    $('btnNewProfile').onclick = function () {
      saveEditorIntoState();
      var isZh = i18n.getLang() === 'zh-CN';
      var customNum = state.profiles.filter(isCustomProfile).length + 1;
      var np = {
        id: 'custom_' + Date.now(), name: (isZh ? '自定义引擎 ' : 'Custom Engine ') + customNum,
        type: 'openai-compat', baseUrl: 'https://api.deepseek.com/v1', apiKey: '', model: 'deepseek-chat', extraHeaders: ''
      };
      state.profiles.push(np);
      state.editingProfileId = np.id;
      renderProfileSelects();
      $('cfgName').focus();
      $('cfgName').select();
      setStatus(isZh ? '已新建自定义引擎：请自由起名并填密钥，也可点下方模板填入' : 'New custom engine created: name it & enter key, then Save', 'ok');
    };
    if ($('btnSaveAsProfile')) $('btnSaveAsProfile').onclick = function () {
      var isZh = i18n.getLang() === 'zh-CN';
      var cur = getProfileById(state.editingProfileId);
      var curDisp = cur ? getLocalizedProfileName(cur) : '';
      var typed = ($('cfgName').value || '').trim();
      var newName = typed;
      if (!newName || newName === curDisp) {
        var base = curDisp || (isZh ? '自定义引擎' : 'Custom Engine');
        newName = base + (isZh ? ' (自定义)' : ' (Custom)');
        var n = 2;
        while (state.profiles.some(function (x) { return getLocalizedProfileName(x) === newName || x.name === newName; })) {
          newName = base + (isZh ? (' (自定义' + n + ')') : (' (Custom ' + n + ')'));
          n++;
        }
      }
      var ptype = $('cfgType').value;
      var np = {
        id: 'custom_' + Date.now(),
        name: newName,
        type: ptype,
        baseUrl: $('cfgBaseUrl').value.trim(),
        appId: $('cfgAppId').value.trim(),
        apiKey: $('cfgApiKey').value.trim(),
        model: ptype === 'azure-openai' ? '' : $('cfgModel').value.trim(),
        deployment: ptype === 'azure-openai' ? $('cfgModel').value.trim() : '',
        region: ptype === 'azure-openai' ? '' : $('cfgRegion').value.trim(),
        apiVersion: ptype === 'azure-openai' ? $('cfgRegion').value.trim() : '',
        deeplTier: $('cfgDeeplTier').value || 'free',
        extraHeaders: $('cfgExtraHeaders').value.trim(),
        bodyTemplate: $('cfgBodyTpl').value,
        responsePath: $('cfgRespPath').value.trim()
      };
      state.profiles.push(np);
      state.editingProfileId = np.id;
      state.activeProfileId = np.id;
      persistConfig().then(function () {
        setStatus(isZh ? ('已另存为新引擎「' + newName + '」并设为当前引擎') : ('Saved as new engine "' + newName + '" & activated'), 'ok');
      }).catch(function (e) { setStatus(e.message, 'err'); });
    };
    $('btnDelProfile').onclick = function () {
      if (state.profiles.length <= 1) return;
      var isZh = i18n.getLang() === 'zh-CN';
      if (typeof window.confirm === 'function' && !window.confirm(isZh ? '确认删除当前引擎配置？' : 'Delete this engine profile?')) return;
      state.profiles = state.profiles.filter(function (p) { return p.id !== state.editingProfileId; });
      state.editingProfileId = state.profiles[0].id;
      if (!state.profiles.some(function (p) { return p.id === state.activeProfileId; })) state.activeProfileId = state.profiles[0].id;
      persistConfig();
    };
    $('btnSaveConfig').onclick = function () {
      var isZh = i18n.getLang() === 'zh-CN';
      state.activeProfileId = state.editingProfileId;
      persistConfig().then(function () {
        setStatus(isZh ? '配置已保存并设为当前引擎' : 'Saved & set as active engine', 'ok');
      }).catch(function (e) { setStatus(e.message, 'err'); });
    };
    $('btnTestApi').onclick = function () {
      if (state.testBusy) return;
      var isZh = i18n.getLang() === 'zh-CN';
      saveEditorIntoState();
      var p = getProfileById(state.editingProfileId);
      state.testBusy = true;
      $('btnTestApi').disabled = true;
      $('testResultBox').textContent = isZh ? '正在测试连接...' : 'Testing connection...';
      $('testResultBox').style.color = 'var(--text-muted)';
      Queue.translateSingleText(p, {
        text: 'Hello, document translation works!',
        sourceLang: 'en',
        targetLang: 'zh-CN'
      }, httpForward, 0).then(function (res) {
        $('testResultBox').textContent = (isZh ? '✓ 连接成功: ' : '✓ Connected: ') + res;
        $('testResultBox').style.color = 'var(--success)';
      }).catch(function (e) {
        $('testResultBox').textContent = (isZh ? '✕ 连接失败: ' : '✕ Failed: ') + e.message;
        $('testResultBox').style.color = 'var(--danger)';
      }).then(function () {
        state.testBusy = false;
        $('btnTestApi').disabled = false;
      });
    };

    // Glossary tab
    $('btnResetPrompt').onclick = function () {
      $('cfgCustomPrompt').value = '';
      persistConfig();
      setStatus(i18n.getLang() === 'zh-CN' ? '已恢复默认提示词' : 'Prompt reset to default', 'ok');
    };
    $('btnImportGlossary').onclick = function () { $('fileGlossary').click(); };
    $('fileGlossary').onchange = function (ev) {
      var f = ev.target.files && ev.target.files[0];
      if (!f) return;
      var reader = new FileReader();
      reader.onload = function () {
        $('cfgGlossary').value = String(reader.result || '');
        state.glossaryText = $('cfgGlossary').value;
      };
      reader.readAsText(f);
    };
    $('btnSaveGlossary').onclick = function () {
      var isZh = i18n.getLang() === 'zh-CN';
      persistConfig().then(function () {
        setStatus(isZh ? '提示词与术语表已保存' : 'Prompt & glossary saved', 'ok');
      }).catch(function (e) { setStatus(e.message, 'err'); });
    };

    // Ribbon commands (COM bridge + WPS PluginStorage/localStorage JSON IPC)
    function handleRibbonAction(payload) {
      if (!payload) return;
      if (payload.ts && payload.ts <= state.lastActionTs) return;
      if (payload.ts) state.lastActionTs = payload.ts;
      if (payload.action === 'translateAll') { switchTab('translate'); startTranslation(false, null); }
      else if (payload.action === 'translateSelection') { switchTab('translate'); startTranslation(true, null); }
      else if (payload.action === 'abort') { abortTranslation(); }
      else if (payload.action === 'restoreOriginal') { $('btnRestore').onclick(); }
      else if (payload.action === 'openHelper') { switchTab('helper'); $('btnGrabSelection').click(); }
      else if (payload.action === 'openSettings') { switchTab('engines'); }
    }
    bridge.on('ribbon.action', handleRibbonAction);

    // The ribbon writes the same command to two stores. Consume both in a single
    // pass so recreating the task pane cannot replay the other copy.
    function takeCommand(store) {
      try {
        var raw = store.getItem('dt_pending_action');
        if (!raw) return null;
        store.removeItem('dt_pending_action');
        var command = JSON.parse(raw);
        if (command && typeof command.ts === 'number') return command;
      } catch (e) { }
      return null;
    }
    function consumePendingWpsAction(discard, initial) {
      if (!state.initialized) return;
      var local, plugin;
      try { local = takeCommand(localStorage); } catch (e) { }
      try {
        var host = window.wps || window.Application;
        if (host) plugin = takeCommand(host.PluginStorage);
      } catch (e) { }
      var command = plugin && (!local || plugin.ts > local.ts) ? plugin : local;
      if (discard || !command) return;
      var age = Date.now() - command.ts;
      if (age < 0 || age > 30000) return;
      if (initial && !command.documentId && command.action !== 'abort' && command.action !== 'openSettings') {
        setStatus(i18n.getLang() === 'zh-CN' ? '无法确认原文档，请选中目标文档后在面板重新操作。' :
          'Cannot identify the original document. Select the intended document and retry in the pane.', 'err');
        return;
      }
      if (command.documentId) {
        var currentId = '';
        try { currentId = window.WpsTranslateHost.activeDocumentId(); } catch (e) { }
        if (command.documentId !== currentId) {
          setStatus(i18n.getLang() === 'zh-CN' ? '活动文档已切换，请重新执行操作。' : 'Active document changed. Please try again.', 'err');
          return;
        }
      }
      handleRibbonAction(command);
    }
    window.addEventListener('storage', function (e) { if (e.key === 'dt_pending_action') consumePendingWpsAction(); });
    document.addEventListener('visibilitychange', function () { if (!document.hidden) consumePendingWpsAction(); });
    return consumePendingWpsAction;
  }

  var consumeInitialAction = bindEvents();
  highlightViewBtn(state.currentView);
  loadConfig().then(function (loaded) {
    state.initialized = true;
    consumeInitialAction(!loaded, true);
  });
})();
