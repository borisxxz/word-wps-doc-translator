'use strict';
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const http = require('node:http');
const nodeCrypto = require('node:crypto');

const Crypto = require('../core/src/engine/crypto-sign.js');
const SmartSkip = require('../core/src/engine/smart-skip.js');
const InlineTags = require('../core/src/engine/inline-tags.js');
const Glossary = require('../core/src/engine/glossary.js');
const Providers = require('../core/src/providers/providers.js');
const Queue = require('../core/src/engine/translator-queue.js');

describe('Plugin 2: Doc Translator Core Engine & Providers', () => {
  it('computes exact MD5, SHA-256 and HMAC-SHA256 matching Node crypto', () => {
    const sample = 'Hello 世界 2026!';
    assert.equal(Crypto.md5Hex(sample), nodeCrypto.createHash('md5').update(sample, 'utf8').digest('hex'));
    assert.equal(Crypto.sha256Hex(sample), nodeCrypto.createHash('sha256').update(sample, 'utf8').digest('hex'));
    assert.equal(
      Crypto.hmacSha256Hex('TC3secret-key', '2026-12-28'),
      nodeCrypto.createHmac('sha256', 'TC3secret-key').update('2026-12-28', 'utf8').digest('hex')
    );
  });

  it('smart-skips empty, numeric, URL, and already-target-language paragraphs', () => {
    assert.equal(SmartSkip.shouldSkipParagraph('   ', { targetLang: 'zh-CN' }).skip, true);
    assert.equal(SmartSkip.shouldSkipParagraph('123,456.78%', { targetLang: 'zh-CN' }).skip, true);
    assert.equal(SmartSkip.shouldSkipParagraph('① ② Ⅲ', { targetLang: 'zh-CN' }).skip, true);
    assert.equal(SmartSkip.shouldSkipParagraph('https://example.com/doc', { targetLang: 'zh-CN' }).skip, true);
    assert.equal(SmartSkip.shouldSkipParagraph('这是一段纯简体中文测试段落。', { targetLang: 'zh-CN' }).skip, true);
    assert.equal(SmartSkip.shouldSkipParagraph('这是一段纯简体中文测试段落。', { sourceLang: 'zh-CN', targetLang: 'zh-TW' }).skip, false);
    assert.equal(SmartSkip.shouldSkipParagraph('Résumé über naïve café', { sourceLang: 'fr', targetLang: 'en' }).skip, false);
    assert.equal(SmartSkip.shouldSkipParagraph('This paragraph should be translated.', { targetLang: 'zh-CN' }).skip, false);
  });

  it('encodes & decodes inline formatting tags with graceful recovery on malformed output', () => {
    const text = 'See important notice here.';
    const runs = [
      { start: 0, end: 4, bold: false, italic: false, color: '#000000' },
      { start: 4, end: 13, bold: true, italic: false, color: '#DC2626' },
      { start: 13, end: 26, bold: false, italic: false, color: '#000000' }
    ];
    const enc = InlineTags.encodeInlineStyles(text, runs);
    assert.equal(enc.hasInlineStyles, true);
    assert.equal(enc.taggedText, 'See <s1>important</s1> notice here.');

    const dec = InlineTags.decodeInlineStyles('请查看<s1>重要</s1>通知。', enc.styleMap);
    assert.equal(dec.plainText, '请查看重要通知。');
    assert.equal(dec.styledSpans.length, 1);
    assert.equal(dec.plainText.slice(dec.styledSpans[0].start, dec.styledSpans[0].end), '重要');
    assert.equal(dec.styledSpans[0].style.bold, true);
    assert.equal(dec.styledSpans[0].style.color, '#DC2626');

    // Graceful fallback on broken / unknown tags
    const decBroken = InlineTags.decodeInlineStyles('请查看<s1>重要<s99>通知', enc.styleMap);
    assert.equal(decBroken.plainText, '请查看重要通知');
    assert.equal(decBroken.styledSpans.length, 1);
  });

  it('parses glossary and matches only pertinent terms', () => {
    const list = Glossary.parseGlossaryText('# header\nParty A => 甲方\nQuantum Gate,量子门\nForce Majeure\t不可抗力');
    assert.equal(list.length, 3);
    const hits = Glossary.matchRelevantTerms('Party A shall deliver the Quantum Gate.', list);
    assert.equal(hits.length, 2);
  });

  it('builds valid requests and parses responses for all 13 provider types (incl. Microsoft Free vs Azure)', () => {
    const baseReq = { text: 'Hello world', sourceLang: 'en', targetLang: 'zh-CN', salt: '12345', timestamp: 1766900000 };

    // 0. Microsoft Free (Edge / No Key)
    const rMsFree = Providers.buildProviderRequest({ type: 'microsoft-free' }, Object.assign({}, baseReq, { text: 'A & B <s1>bold</s1>', hasInlineStyles: true }));
    assert.ok(rMsFree.url.startsWith('https://edge.microsoft.com/translate/translatetext?'));
    assert.ok(rMsFree.url.includes('to=zh-Hans'));
    assert.ok(rMsFree.url.includes('textType=html'));
    assert.equal(rMsFree.headers['Ocp-Apim-Subscription-Key'], undefined);
    assert.equal(JSON.parse(rMsFree.body)[0], 'A &amp; B <s1>bold</s1>');
    assert.equal(Providers.parseProviderResponse({ type: 'microsoft-free' }, 200, JSON.stringify([{ translations: [{ text: 'A &amp; B <s1>粗体</s1>' }] }])), 'A & B <s1>粗体</s1>');

    // 1. OpenAI-compat
    const rOpenAi = Providers.buildProviderRequest({ type: 'openai-compat', baseUrl: 'https://api.deepseek.com/v1', apiKey: 'sk-1', model: 'deepseek-chat' }, baseReq);
    assert.equal(rOpenAi.url, 'https://api.deepseek.com/v1/chat/completions');
    assert.equal(Providers.parseProviderResponse({ type: 'openai-compat' }, 200, JSON.stringify({ choices: [{ message: { content: '你好世界' } }] })), '你好世界');

    // 2. Anthropic
    const rAnth = Providers.buildProviderRequest({ type: 'anthropic', apiKey: 'ant-1', model: 'claude-3-5-sonnet-20241022' }, baseReq);
    assert.equal(rAnth.headers['x-api-key'], 'ant-1');
    assert.equal(Providers.parseProviderResponse({ type: 'anthropic' }, 200, JSON.stringify({ content: [{ type: 'text', text: '你好世界' }] })), '你好世界');

    // 3. Gemini (header auth + skips thought:true parts)
    const rGem = Providers.buildProviderRequest({ type: 'gemini', apiKey: 'gm-1', model: 'gemini-2.5-flash' }, baseReq);
    assert.ok(rGem.url.includes('gemini-2.5-flash:generateContent') && !rGem.url.includes('gm-1'));
    assert.equal(rGem.headers['x-goog-api-key'], 'gm-1');
    assert.equal(Providers.parseProviderResponse({ type: 'gemini' }, 200, JSON.stringify({ candidates: [{ content: { parts: [{ thought: true, text: 'thinking' }, { text: '你好世界' }] } }] })), '你好世界');

    // 4. Azure OpenAI
    const rAz = Providers.buildProviderRequest({ type: 'azure-openai', baseUrl: 'https://myres.openai.azure.com', deployment: 'gpt4o', apiVersion: '2024-06-01', apiKey: 'az-1' }, baseReq);
    assert.ok(rAz.url.includes('/deployments/gpt4o/chat/completions?api-version=2024-06-01'));
    assert.equal(rAz.headers['api-key'], 'az-1');

    // 5. DeepL (Free + Pro + source_lang ZH mapping)
    const rDl = Providers.buildProviderRequest({ type: 'deepl', apiKey: 'key:fx' }, Object.assign({}, baseReq, { hasInlineStyles: true }));
    assert.equal(rDl.url, 'https://api-free.deepl.com/v2/translate');
    assert.equal(JSON.parse(rDl.body).tag_handling, 'xml');
    const rDlPro = Providers.buildProviderRequest({ type: 'deepl', apiKey: 'prokey', deeplTier: 'pro' }, { text: '你好', sourceLang: 'zh-CN', targetLang: 'en' });
    assert.equal(rDlPro.url, 'https://api.deepl.com/v2/translate');
    assert.equal(JSON.parse(rDlPro.body).source_lang, 'ZH');
    assert.equal(Providers.parseProviderResponse({ type: 'deepl' }, 200, JSON.stringify({ translations: [{ text: '你好世界' }] })), '你好世界');

    // 6. Baidu
    const rBd = Providers.buildProviderRequest({ type: 'baidu', appId: 'app1', apiKey: 'sec1' }, baseReq);
    assert.ok(rBd.body.includes('sign=' + Crypto.md5Hex('app1Hello world12345sec1')));
    assert.equal(Providers.parseProviderResponse({ type: 'baidu' }, 200, JSON.stringify({ trans_result: [{ dst: '你好世界' }] })), '你好世界');

    // 7. Tencent TC3
    const rTc = Providers.buildProviderRequest({ type: 'tencent', appId: 'AKID1', apiKey: 'SECKEY1', region: 'ap-beijing' }, baseReq);
    assert.ok(rTc.headers['Authorization'].startsWith('TC3-HMAC-SHA256 Credential=AKID1/'));
    assert.equal(Providers.parseProviderResponse({ type: 'tencent' }, 200, JSON.stringify({ Response: { TargetText: '你好世界' } })), '你好世界');

    // 8. Youdao v3
    const rYd = Providers.buildProviderRequest({ type: 'youdao', appId: 'ydApp', apiKey: 'ydSec' }, baseReq);
    assert.ok(rYd.body.includes('signType=v3'));
    assert.equal(Providers.parseProviderResponse({ type: 'youdao' }, 200, JSON.stringify({ errorCode: '0', translation: ['你好世界'] })), '你好世界');

    // 9. Microsoft Translator
    const rMs = Providers.buildProviderRequest({ type: 'microsoft', apiKey: 'msKey', region: 'eastasia' }, baseReq);
    assert.equal(rMs.headers['Ocp-Apim-Subscription-Region'], 'eastasia');
    assert.equal(Providers.parseProviderResponse({ type: 'microsoft' }, 200, JSON.stringify([{ translations: [{ text: '你好世界' }] }])), '你好世界');

    // 10. Google Cloud Translate (header auth)
    const rGc = Providers.buildProviderRequest({ type: 'google', apiKey: 'gKey' }, baseReq);
    assert.ok(!rGc.url.includes('gKey'));
    assert.equal(rGc.headers['X-Goog-Api-Key'], 'gKey');
    assert.equal(Providers.parseProviderResponse({ type: 'google' }, 200, JSON.stringify({ data: { translations: [{ translatedText: '你好世界' }] } })), '你好世界');

    // 11. NiuTrans Open API
    const rNiu = Providers.buildProviderRequest({ type: 'niutrans', apiKey: 'niuKey' }, baseReq);
    assert.equal(JSON.parse(rNiu.body).apikey, 'niuKey');
    assert.equal(Providers.parseProviderResponse({ type: 'niutrans' }, 200, JSON.stringify({ tgt_text: '你好世界' })), '你好世界');

    // 12. Custom HTTP
    const rCust = Providers.buildProviderRequest({
      type: 'custom-http',
      baseUrl: 'http://127.0.0.1:9000/tr',
      bodyTemplate: '{"q":"{{text}}","to":"{{target}}"}',
      responsePath: 'data.items[0].out'
    }, baseReq);
    assert.equal(JSON.parse(rCust.body).q, 'Hello world');
    assert.equal(Providers.parseProviderResponse({ type: 'custom-http', responsePath: 'data.items[0].out' }, 200, JSON.stringify({ data: { items: [{ out: '你好世界' }] } })), '你好世界');
  });

  it('runs concurrent queue with retry, resume skip, smart skip and serialized writes against live local HTTP mock', async () => {
    let callCount = 0;
    const server = http.createServer((req, res) => {
      let body = '';
      req.on('data', c => body += c);
      req.on('end', () => {
        callCount++;
        const parsed = JSON.parse(body);
        const userMsg = parsed.messages[1].content;
        // Inject one transient 429 to test retry backoff
        if (callCount === 1) {
          res.writeHead(429, { 'Content-Type': 'application/json' });
          res.end('{"error":"rate limit"}');
          return;
        }
        const rawLine = userMsg.split('\n').pop();
        res.writeHead(200, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify({ choices: [{ message: { content: '[ZH]' + rawLine } }] }));
      });
    });

    await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
    const port = server.address().port;

    try {
      const applied = [];
      const runner = Queue.createTranslationRunner({
        httpRequest: (httpReq) => new Promise((resolve, reject) => {
          const r = http.request(httpReq.url, { method: httpReq.method, headers: httpReq.headers }, (resp) => {
            let txt = '';
            resp.on('data', d => txt += d);
            resp.on('end', () => resolve({ status: resp.statusCode, body: txt }));
          });
          r.on('error', reject);
          if (httpReq.body) r.write(httpReq.body);
          r.end();
        }),
        applyTranslation: async (unit, payload) => {
          applied.push({ id: unit.id, text: payload.translatedText, spans: payload.styledSpans });
        }
      });

      const units = [
        { id: 'u1', locationLabel: 'P1', text: 'Already done paragraph.', alreadyTranslated: true, runs: [] },
        { id: 'u2', locationLabel: 'P2', text: '123456', alreadyTranslated: false, runs: [] },
        { id: 'u3', locationLabel: 'P3', text: 'Hello bold world.', alreadyTranslated: false, runs: [
          { start: 0, end: 6, bold: false, color: '#000000' },
          { start: 6, end: 10, bold: true, color: '#DC2626' },
          { start: 10, end: 17, bold: false, color: '#000000' }
        ] },
        { id: 'u4', locationLabel: 'P4', text: 'Second paragraph.', alreadyTranslated: false, runs: [] }
      ];

      const stats = await runner.run(units, {
        profile: { type: 'openai-compat', baseUrl: `http://127.0.0.1:${port}/v1`, apiKey: 'test', model: 'mock' },
        sourceLang: 'en',
        targetLang: 'zh-CN',
        concurrency: 2,
        retries: 2,
        resume: true,
        smartSkip: true,
        preserveInline: true
      });

      assert.equal(stats.translated, 2);
      assert.equal(stats.skipped, 2);
      assert.equal(stats.failed, 0);
      assert.equal(applied.length, 2);
      const u3 = applied.find(x => x.id === 'u3');
      assert.ok(u3.text.includes('bold'));
      assert.equal(u3.spans.length, 1);
      assert.equal(u3.spans[0].style.bold, true);
    } finally {
      server.close();
    }
  });

  it('omits <s1> markup for non-XML MT providers like Baidu even when preserveInline is true', async () => {
    let seenBody = '';
    const runner = Queue.createTranslationRunner({
      httpRequest: async (httpReq) => {
        seenBody = httpReq.body;
        return { status: 200, body: JSON.stringify({ trans_result: [{ dst: '粗体世界' }] }) };
      },
      applyTranslation: async () => {}
    });
    const stats = await runner.run([
      {
        id: 'u1', locationLabel: 'P1', text: 'Hello bold world.', alreadyTranslated: false,
        runs: [
          { start: 0, end: 6, bold: false, color: '#000000' },
          { start: 6, end: 10, bold: true, color: '#DC2626' },
          { start: 10, end: 17, bold: false, color: '#000000' }
        ]
      }
    ], {
      profile: { type: 'baidu', appId: 'a', apiKey: 'k' },
      sourceLang: 'en', targetLang: 'zh-CN', preserveInline: true, smartSkip: false, resume: false
    });
    assert.equal(stats.translated, 1);
    assert.ok(!seenBody.includes('%3Cs1%3E') && !seenBody.includes('<s1>'));
  });

  it('verifies WPS JSAPI translate adapter parity (nameToHl none=0, replace visual style & detached exportCopy)', () => {
    const fs = require('node:fs');
    const path = require('node:path');
    const vm = require('node:vm');

    let origClosed = false;
    let savedPath = '';
    let copyClosed = false;
    const copyBookmarks = [];
    const copyDoc = {
      Content: { InsertXML: () => {}, FormattedText: {} },
      Bookmarks: {
        ShowHidden: false,
        get Count() { return copyBookmarks.length; },
        Item: (i) => copyBookmarks[i - 1],
        Exists: (n) => copyBookmarks.some(b => b.Name === n)
      },
      SaveAs2: (p) => { savedPath = p; },
      Close: () => { copyClosed = true; }
    };
    const origDoc = {
      Name: 'demo.docx',
      Path: 'C:\\tmp',
      FullName: 'C:\\tmp\\demo.docx',
      Bookmarks: { Count: 0 },
      WordOpenXML: '<pkg:package/>',
      Close: () => { origClosed = true; }
    };
    const sandbox = {
      Application: {
        ActiveDocument: origDoc,
        Documents: { Add: () => copyDoc }
      },
      console
    };
    sandbox.globalThis = sandbox;
    const code = fs.readFileSync(path.join(__dirname, '../wps-js/wps-translate-adapter.js'), 'utf8');
    vm.runInNewContext(code, sandbox);

    const res = sandbox.WpsTranslateHost.invoke('doc.exportCopy', { mode: 'target' });
    assert.equal(res.ok, true);
    assert.ok(savedPath.endsWith('demo_译文.docx'));
    assert.equal(copyClosed, true);
    assert.equal(origClosed, false);
    assert.ok(code.includes("none: 0") && code.includes("Object.prototype.hasOwnProperty.call(m, k)"));
    assert.ok(code.includes("spaceBefore") && code.includes("spaceAfter"));
  });

  it('enforces MT glossary (word boundary + Baidu/Azure), strips <think>, chunks long paragraphs, and caches duplicates', async () => {
    const Chunker = require('../core/src/engine/chunker.js');
    // 1. Glossary word boundary & MT placeholder roundtrip
    const gl = Glossary.parseGlossaryText('AI => 人工智能\n"Smith, John","约翰·史密斯"');
    assert.equal(Glossary.matchRelevantTerms('He said main email', gl).length, 0);
    const hits = Glossary.matchRelevantTerms('AI by Smith, John', gl);
    assert.equal(hits.length, 2);
    const prepAz = Glossary.prepareMtGlossary('<s1>AI</s1> engine', hits, 'microsoft', 'en', 'zh-CN');
    assert.ok(prepAz.text.includes('<mstrans:dictionary translation="人工智能">AI</mstrans:dictionary>'));
    const prepBd = Glossary.prepareMtGlossary('AI engine', hits, 'baidu', 'en', 'zh-CN');
    const restBd = Glossary.restoreMtGlossary(prepBd.text + ' 引擎', prepBd.replacements);
    assert.equal(restBd.missingCount, 0);
    assert.equal(restBd.text, '人工智能 engine 引擎');

    // 2. <think> + markdown fence stripping + o3 omits temperature
    const rO3 = Providers.buildProviderRequest({ type: 'openai-compat', apiKey: 'sk', model: 'o3-mini' }, { text: 'hi', sourceLang: 'en', targetLang: 'zh-CN' });
    assert.ok(!rO3.body.includes('temperature'));
    assert.equal(Providers.parseProviderResponse({ type: 'openai-compat' }, 200, JSON.stringify({ choices: [{ message: { content: '<think>reasoning</think>\n```\n你好\n```' } }] })), '你好');

    // 3. Tag-safe long paragraph chunker
    const longTxt = 'Intro <s1>' + 'Hybrid engine test sentence. '.repeat(75) + '</s1> End.';
    const chunks = Chunker.splitParagraphChunks(longTxt, 'tencent');
    assert.ok(chunks.length >= 2);
    chunks.forEach(c => assert.equal((c.match(/<s1>/g) || []).length, (c.match(/<\/s1>/g) || []).length));

    // 4. Session cache avoids duplicate HTTP calls on identical repeated table headers
    let httpCalls = 0;
    const runner = Queue.createTranslationRunner({
      httpRequest: async () => {
        httpCalls++;
        return { status: 200, body: JSON.stringify([{ translations: [{ text: '参数' }] }]) };
      },
      applyTranslation: async () => {}
    });
    const st = await runner.run([
      { id: 'u1', locationLabel: 'T1', text: 'Parameter', alreadyTranslated: false, runs: [] },
      { id: 'u2', locationLabel: 'T2', text: 'Parameter', alreadyTranslated: false, runs: [] },
      { id: 'u3', locationLabel: 'T3', text: 'Parameter', alreadyTranslated: false, runs: [] }
    ], { profile: { type: 'microsoft-free' }, sourceLang: 'en', targetLang: 'zh-CN', concurrency: 1, smartSkip: false, resume: false });
    assert.equal(st.translated, 3);
    assert.equal(st.cached, 2);
    assert.equal(httpCalls, 1);
  });
});

describe('Write-back safety', () => {
  it('counts host refusal and exceptions as individual failures without blocking later writes', async () => {
    const writes = [];
    const runner = Queue.createTranslationRunner({
      httpRequest: async () => ({ status: 200, body: JSON.stringify([{ translations: [{ text: '译文' }] }]) }),
      applyTranslation: async unit => {
        writes.push(unit.id);
        if (unit.id === 'a') return { ok: false };
        if (unit.id === 'b') throw new Error('range changed');
        return { ok: true };
      }
    });
    const result = await runner.run(['a', 'b', 'c'].map(id => ({ id, text: 'Sample paragraph', runs: [] })),
      { profile: { type: 'microsoft-free' }, sourceLang: 'en', targetLang: 'zh-CN', smartSkip: false, concurrency: 3 });
    assert.deepEqual(writes, ['a', 'b', 'c']);
    assert.deepEqual(result.failedUnits.map(f => f.unit.id), ['a', 'b']);
    assert.deepEqual([result.done, result.failed, result.translated], [3, 2, 1]);
  });

  it('WPS protects edited text, empty translations and old scan IDs while allowing moved ranges', () => {
    const vm = require('node:vm');
    const fs = require('node:fs');
    const range = { Text: 'Original', StoryType: 1, Start: 0, End: 8, get Duplicate() { return this; }, SetRange() {} };
    const app = { ActiveDocument: { Name: 'Fixture', Bookmarks: { Count: 0 } },
      Selection: { Paragraphs: { Count: 1, Item: () => ({ Range: range }) } } };
    const sandbox = { Application: app };
    vm.runInNewContext(fs.readFileSync(require.resolve('../wps-js/wps-translate-adapter.js'), 'utf8'), sandbox);
    const invoke = sandbox.WpsTranslateHost.invoke;
    const scan = () => invoke('doc.scanUnits', { selectionOnly: true, includeRuns: false }).units[0].id;
    const write = (unitId, translatedText) => invoke('doc.applyTranslation', { unitId, payload: { placement: 'replace', translatedText } });
    const id = scan();
    const original = app.ActiveDocument;
    app.ActiveDocument = { Name: original.Name, Bookmarks: { Count: 0 } };
    assert.throws(() => write(id, 'Wrong document'), /document changed/i);
    assert.equal(range.Text, 'Original');
    app.ActiveDocument = original;
    range.Text = 'Revised!';
    assert.throws(() => write(id, 'New'), /changed/);
    assert.equal(range.Text, 'Revised!');
    const next = scan();
    assert.equal(write(id, 'Old').ok, false);
    assert.equal(write(next, ' \r\n').ok, false);
    assert.equal(range.Text, 'Revised!');
    range.Start = 10; range.End = 18;
    assert.equal(write(next, 'New').ok, true);
    assert.equal(range.Text, 'New');
  });
});

describe('Batch cancellation', () => {
  const config = { profile: { type: 'microsoft-free' }, sourceLang: 'en', targetLang: 'zh-CN', smartSkip: false };
  const units = id => [{ id, text: 'Synthetic source paragraph', runs: [] }];
  const response = text => ({ status: 200, body: JSON.stringify([{ translations: [{ text }] }]) });
  const tick = () => new Promise(resolve => setImmediate(resolve));

  it('resumes after a long run of translated and smart-skipped paragraphs without overflowing the stack', async () => {
    const skipped = Array.from({ length: 15000 }, (_, id) => id % 2 ?
      { id, alreadyTranslated: true, text: 'Already translated' } : { id, text: '12345' });
    let sent = 0;
    const writes = [];
    const runner = Queue.createTranslationRunner({
      httpRequest: async () => { sent++; return response('Fresh'); },
      applyTranslation: unit => writes.push(unit.id)
    });
    const stats = await runner.run(skipped.concat(units('last')), { ...config, smartSkip: true, concurrency: 1 });
    assert.deepEqual([stats.done, stats.skipped, stats.translated, stats.failed, sent], [15001, 15000, 1, 0, 1]);
    assert.deepEqual(writes, ['last']);
  });

  it('lets an abort event interrupt a long resume pass before sending the next paragraph', async () => {
    const runner = Queue.createTranslationRunner({ httpRequest: assert.fail, applyTranslation: assert.fail });
    const skipped = Array(15000).fill({ text: 'Already translated', alreadyTranslated: true });
    const stats = await runner.run(skipped.concat(units('last')), { ...config, concurrency: 2 }, {
      onProgress(progress) { if (progress.done === 1) setTimeout(() => runner.abort(), 0); }
    });
    assert.ok(stats.aborted && stats.done > 0 && stats.done < skipped.length);
    assert.deepEqual([stats.failed, stats.translated, stats.skipped], [0, 0, stats.done]);
  });

  it('never retries or counts an aborted request as a failed paragraph', async () => {
    let sent = 0;
    const runner = Queue.createTranslationRunner({
      httpRequest: async () => {
        sent++;
        runner.abort();
        throw new Error('network timeout');
      },
      applyTranslation: assert.fail
    });
    const stats = await runner.run(units('a'), { ...config, retries: 1 });
    assert.deepEqual([sent, stats.aborted, stats.failed, stats.done], [1, true, 0, 0]);
  });

  it('keeps a late reply out of a restarted batch even for the same text', async () => {
    let reply;
    const writes = [];
    const runner = Queue.createTranslationRunner({
      httpRequest: () => reply ? Promise.resolve(response('fresh')) : new Promise(resolve => { reply = resolve; }),
      applyTranslation: (unit, payload) => writes.push([unit.id, payload.translatedText])
    });
    const first = runner.run(units('old'), config);
    await tick();
    runner.abort();
    const second = runner.run(units('new'), config);
    reply(response('stale'));
    const [oldStats, newStats] = await Promise.all([first, second]);
    assert.deepEqual(writes, [['new', 'fresh']]);
    assert.equal(oldStats.aborted, true);
    assert.equal(newStats.translated, 1);
  });

  function panel(pauseAt, pendingAction, storageAge = 0, documentId = 'one') {
    const nodes = {}, events = {}, calls = [], pending = [], sent = [];
    const element = () => ({
      value: '', textContent: '', options: [{}, {}, {}, {}], style: {},
      classList: { toggle() {}, contains: () => false, add() {}, remove() {} },
      focus() { document.activeElement = this; },
      setAttribute() {}, addEventListener(type, fn) { this[type] = fn; },
      appendChild(child) { this.lastChild = child; }, parentNode: { setAttribute() {} }
    });
    const get = id => nodes[id] || (nodes[id] = element());
    const document = {
      getElementById: get, createElement: element, documentElement: {}, hasFocus: () => true,
      querySelectorAll: () => [], querySelector: element,
      addEventListener: (type, fn) => { events[type] = fn; }
    };
    let hostBridge;
    function connectWps(application) {
      const context = {
        Application: application,
        async fetch(url, opts) {
          sent.push({ url, opts });
          const reply = pauseAt === 'http.request' &&
            await new Promise((resolve, reject) => pending.push({ resolve, reject }));
          const result = reply || response('translated');
          return { status: result.status, text: async () => result.body, json: async () => result };
        }
      };
      context.window = context;
      for (const path of ['../wps-js/wps-translate-adapter.js', '../core/src/bridge/host-bridge.js']) {
        require('node:vm').runInNewContext(require('node:fs').readFileSync(require.resolve(path), 'utf8'), context);
      }
      hostBridge = context.DocTranslatorBridge.createBridge();
      window.WpsTranslateHost = context.WpsTranslateHost;
      bridge.hostType = hostBridge.hostType;
      return hostBridge;
    }
    const bridge = {
      on: (type, fn) => { events[type] = fn; },
      call: async (method, params, batch) => {
        calls.push(method);
        if (hostBridge && method === 'http.request') return hostBridge.call(method, params, batch);
        if (method === pauseAt) {
          const reply = await new Promise((resolve, reject) => pending.push({ resolve, reject, params }));
          if (reply) return reply;
        }
        if (hostBridge && method.startsWith('doc.')) return hostBridge.call(method, params, batch);
        if (method === 'doc.scanUnits') return { units: units('one') };
        if (method === 'http.request') return response('translated');
        return { ok: true };
      }
    };
    const storage = () => ({
      raw: pendingAction && JSON.stringify({ action: pendingAction, ts: Date.now() - storageAge, documentId }),
      getItem() { return this.raw; }, removeItem() { this.raw = null; }
    });
    const localStorage = storage(), pluginStorage = storage();
    const window = {
      localStorage, navigator: {}, wps: { PluginStorage: pluginStorage },
      WpsTranslateHost: { activeDocumentId: () => documentId },
      DocTranslatorProviders: Providers, DocTranslatorQueue: Queue, DocTranslatorGlossary: Glossary,
      DocTranslatorI18n: require('../core/src/i18n/messages.js'), DocTranslatorBridge: { createBridge: () => bridge },
      addEventListener() {}
    };
    const script = require('node:fs').readFileSync(require.resolve('../core/ui/app.js'), 'utf8');
    require('node:vm').runInNewContext(script, { window, document, localStorage, navigator: window.navigator });
    return { window, document, get, events, calls, localStorage, pluginStorage, pending, sent, connectWps, resume: () => pending.shift().resolve() };
  }

  function fixture(side, actions) {
    let text = 'Right ' + side + '\r\x07';
    const range = {
      Start: 0, End: text.length, StoryType: 1,
      get Text() { return text.slice(this.Start, this.End); },
      set Text(value) {
        actions.push('write ' + side);
        text = text.slice(0, this.Start) + value + text.slice(this.End);
      },
      get Duplicate() { return Object.create(this); },
      MoveEnd() { this.End -= 2; },
      SetRange(start, end) { this.Start = start; this.End = end; },
      Select() { actions.push('select ' + side); },
      Information: () => true
    };
    const paragraphs = { Count: 1, Item: () => ({ Range: range }) };
    return {
      Name: 'fixture.docx', FullName: '/' + side + '/fixture.docx', DocID: side,
      TrackRevisions: true, Bookmarks: { Count: 0 }, Paragraphs: paragraphs,
      selection: { Paragraphs: paragraphs }, contents: () => text
    };
  }

  async function pendingSelection(labels, concurrency = 1) {
    const p = panel('http.request');
    await tick();
    const actions = [];
    const a = fixture('A', actions);
    const parts = labels.map(label => fixture(label, actions));
    a.selection.Paragraphs = { Count: parts.length, Item: i => parts[i - 1].Paragraphs.Item(1) };
    const app = {
      ActiveDocument: a, Selection: a.selection, ActiveWindow: { ScrollIntoView() {} },
      UndoRecord: { StartCustomRecord() { actions.push('start'); }, EndCustomRecord() { actions.push('end'); } }
    };
    const bridge = p.connectWps(app);
    p.get('inpConcurrency').value = String(concurrency);
    p.get('btnTranslateSel').onclick();
    await tick();
    assert.equal(p.sent.length, concurrency);
    assert.equal(p.pending.length, concurrency);
    return { p, app, a, actions, bridge };
  }

  for (const change of ['switch', 'close', 'reopen', 'read-only', 'rescan']) {
    it('stops queued WPS requests and late writes after ' + change, async () => {
      const { p, app, a, actions, bridge } = await pendingSelection(['first', 'second', 'third'], 2);
      if (change === 'switch') app.ActiveDocument = fixture('B', actions);
      if (change === 'close') app.ActiveDocument = null;
      if (change === 'reopen') app.ActiveDocument = { ...fixture('A', actions), DocID: 'new' };
      if (change === 'read-only') a.ReadOnly = true;
      if (change === 'rescan') await bridge.call('doc.scanUnits', { selectionOnly: true, includeRuns: false });
      p.pending.pop().resolve();
      await tick();
      p.resume();
      await tick();
      assert.equal(p.sent.length, 2, 'the third paragraph must never reach fetch');
      assert.deepEqual(actions, ['start', 'end']);
      assert.equal(p.get('btnTranslateSel').disabled, false);
      assert.match(p.get('statusText').textContent, /失败 3 段/);
      if (change === 'switch') {
        app.ActiveDocument = a;
        p.get('btnRetryFailed').onclick();
        await tick();
        assert.equal(p.pending.length, 2);
        p.resume();
        p.resume();
        await tick();
        p.resume();
        await tick();
        assert.equal(p.sent.length, 5);
        assert.match(p.get('statusText').textContent, /已译 3 段/);
        assert.deepEqual(actions.slice(0, 3), ['start', 'end', 'start']);
        assert.deepEqual(actions.slice(3, -1).sort(), ['write first', 'write second', 'write third']);
        assert.equal(actions.at(-1), 'end');
      }
    });
  }

  it('does not resume a rejected WPS batch when A becomes active before the last response', async () => {
    const { p, app, a, actions } = await pendingSelection(['first', 'second'], 2);
    app.ActiveDocument = fixture('B', actions);
    p.resume();
    await tick();
    assert.equal(p.calls.filter(c => c === 'doc.applyTranslation').length, 1);
    app.ActiveDocument = a;
    p.resume();
    await tick();
    assert.deepEqual(actions, ['start', 'end']);
    assert.match(p.get('statusText').textContent, /失败 2 段/);
    p.get('btnRetryFailed').onclick();
    await tick();
    assert.equal(p.pending.length, 2);
    p.resume();
    p.resume();
    await tick();
    assert.match(p.get('statusText').textContent, /已译 2 段/);
  });

  it('rechecks the WPS document before the next chunk of a long paragraph', async () => {
    const { p, app, actions } = await pendingSelection(['long sentence. '.repeat(220)]);
    app.ActiveDocument = fixture('B', actions);
    p.resume();
    await tick();
    assert.equal(p.sent.length, 1);
    assert.equal(p.calls.includes('doc.applyTranslation'), false);
    assert.match(p.get('failedLogBox').lastChild.textContent, /原文档/);
    assert.deepEqual(actions, ['start', 'end']);
  });

  for (const change of [false, true]) {
    it('rechecks WPS after 429 backoff with ' + (change ? 'B' : 'A') + ' active', { timeout: 5000 }, async () => {
      const { p, app, actions, bridge } = await pendingSelection(['rate limited']);
      // Wait for the queue to retry at the bridge, regardless of the jitter.
      const retry = new Promise(resolve => {
        const call = bridge.call;
        bridge.call = (method, ...args) => {
          if (method === 'http.request') resolve();
          return call(method, ...args);
        };
      });
      p.pending.shift().resolve({ status: 429, body: '' });
      await tick();
      assert.equal(p.get('btnTranslateSel').disabled, true);
      if (change) app.ActiveDocument = fixture('B', actions);
      await retry;
      await tick();
      assert.equal(p.sent.length, change ? 1 : 2);
      if (change) {
        assert.match(p.get('failedLogBox').lastChild.textContent, /原文档/);
        assert.deepEqual(actions, ['start', 'end']);
      } else {
        p.resume();
        await tick();
        assert.deepEqual(actions, ['start', 'write rate limited', 'end']);
      }
    });
  }

  it('sends the WPS proxy token only in the proxy header and never serializes the batch', async () => {
    const p = panel('http.request');
    await tick();
    const a = fixture('private-document-id', []);
    const app = { ActiveDocument: a, Selection: fixture('Synthetic', []).selection };
    p.connectWps(app);
    p.get('cfgCorsProxy').value = 'https://proxy.invalid/';
    p.get('cfgProxyToken').value = ' sample-token ';
    p.get('btnTranslateSel').onclick();
    await tick();
    const [proxy] = p.sent;
    assert.equal(proxy.url, 'https://proxy.invalid/');
    assert.equal(proxy.opts.headers['X-Proxy-Token'], 'sample-token');
    assert.equal(proxy.opts.redirect, 'error');
    assert.doesNotMatch(proxy.opts.body, /sample-token|private-document-id|fixture\.docx/);
    assert.deepEqual(JSON.parse(JSON.parse(proxy.opts.body).body), ['Right Synthetic']);
    app.ActiveDocument = null;
    p.resume();
    await tick();
    p.get('cfgCorsProxy').value = '';
    p.get('btnTestApi').onclick();
    await tick();
    const direct = p.sent[1];
    assert.notEqual(direct.url, proxy.url);
    assert.doesNotMatch(JSON.stringify(direct), /sample-token|X-Proxy-Token|private-document-id/);
    p.resume();
    await tick();
    assert.match(p.get('testResultBox').textContent, /连接成功/);
  });

  it('requires a current WPS scan for batch HTTP and leaves the helper independent', async () => {
    const p = panel();
    const a = fixture('A', []);
    const app = { ActiveDocument: a, Selection: a.selection };
    const bridge = p.connectWps(app);
    const params = { group: 'batch', request: { url: 'https://service.invalid/' } };
    const send = batch => bridge.call('http.request', params, batch);
    const batch = {};
    await assert.rejects(send(), /Scan expired/);
    await bridge.call('doc.checkWritable', {}, batch);
    await assert.rejects(send(batch), /Scan expired/);
    await bridge.call('doc.scanUnits', { selectionOnly: true, includeRuns: false }, batch);
    Object.defineProperty(a, 'ReadOnly', { get() { batch.aborted = true; return false; } });
    await assert.rejects(send(batch), /Translation cancelled/);
    assert.equal(p.sent.length, 0);
    app.ActiveDocument = null;
    p.get('txtHelperSrc').value = 'Independent text';
    p.get('btnQuickTranslate').onclick();
    await tick();
    assert.equal(p.get('txtHelperDst').value, 'translated');
    assert.equal(p.sent.length, 1);
  });

  for (const phase of ['scan', 'response', 'write']) {
    for (const operation of ['abort', 'switch']) {
      it('WPS panel prevents late writes on ' + operation + ' during ' + phase, async () => {
        const p = panel('http.request');
        await tick();
        const actions = [];
        const a = fixture('A', actions), b = fixture('B', actions);
        let updating = true, fired = false;
        function interrupt() {
          fired = true;
          if (operation === 'abort') p.events.keydown({ key: 'Escape' });
          else app.ActiveDocument = b;
        }
        const app = {
          ActiveDocument: a,
          ActiveWindow: { ScrollIntoView() {} },
          get Selection() {
            if (phase === 'scan') interrupt();
            return this.ActiveDocument.selection;
          },
          get ScreenUpdating() { return updating; },
          set ScreenUpdating(value) {
            updating = value;
            if (phase === 'write' && !value) interrupt();
          },
          UndoRecord: { StartCustomRecord() { actions.push('start'); }, EndCustomRecord() { actions.push('end'); } }
        };
        p.connectWps(app);
        p.get('btnTranslateSel').onclick();
        await tick();
        if (phase !== 'scan') {
          assert.equal(p.pending.length, 1);
          if (phase === 'response') interrupt();
          p.resume();
          await tick();
        }
        assert.ok(fired && !p.get('btnTranslateAll').disabled);
        assert.equal(p.calls.filter(c => c === 'http.request').length, phase === 'scan' ? 0 : 1);
        if (operation === 'switch' && phase !== 'scan') {
          p.get('failedLogBox').lastChild.onclick();
          await tick();
          assert.match(p.get('statusText').textContent, /原文档/);
          p.get('btnRetryFailed').onclick();
          await tick();
          assert.equal(p.pending.length, 0, 'retry must not submit a paragraph under a different document');
        }
        assert.deepEqual(actions, phase === 'scan' ? [] : ['start', 'end']);
        assert.equal(app.ActiveDocument, operation === 'switch' ? b : a);
        assert.ok(a.TrackRevisions && b.TrackRevisions && updating);
        assert.equal(a.contents(), 'Right A\r\x07');
        assert.equal(b.contents(), 'Right B\r\x07');
        if (operation === 'switch' && phase !== 'scan') {
          assert.equal(p.get('failedLogBox').style.display, 'flex');
          app.ActiveDocument = a;
          p.get('failedLogBox').lastChild.onclick();
          await tick();
          assert.deepEqual(actions, ['start', 'end', 'select A']);
        }
      });
    }
  }

  it('checks the original document before scanning and excludes table cells from body-only scans', async () => {
    const p = panel('doc.scanUnits');
    await tick();
    const app = { ActiveDocument: fixture('A', []) };
    const bridge = p.connectWps(app);
    p.get('btnTranslateAll').onclick();
    await tick();
    app.ActiveDocument = fixture('B', []);
    p.resume();
    await tick();
    assert.match(p.get('statusText').textContent, /原文档/);
    assert.ok(!p.calls.includes('http.request'));
    const scan = await bridge.call('doc.scanUnits', { body: true, tables: false, includeRuns: false });
    assert.equal(scan.units.length, 0);
  });

  it('recognizes fresh WPS wrappers without DocID only while the original document window is live', async () => {
    const actions = [];
    function open(side, hwnd) {
      const doc = fixture(side, actions);
      delete doc.DocID;
      const win = { Hwnd: hwnd, Document: doc };
      return { doc, win, close() { win.Hwnd = null; win.Document = null; } };
    }
    const a = open('A', 41), b = open('B', 42);
    let active = a;
    const app = {
      get ActiveDocument() { return { ...active.doc, ActiveWindow: active.win }; },
      get Selection() { return active.doc.selection; },
      ActiveWindow: { ScrollIntoView() {} }
    };
    const bridge = panel().connectWps(app);
    const scan = async () => (await bridge.call('doc.scanUnits', { selectionOnly: true, includeRuns: false })).units[0].id;
    const write = unitId => bridge.call('doc.applyTranslation', {
      unitId, payload: { translatedText: 'Fresh', placement: 'replace' }
    });
    const batch = {};
    await bridge.call('doc.checkWritable', {}, batch);
    const unitId = await scan();
    active = b;
    await assert.rejects(write(unitId), /Active document changed/);
    await assert.rejects(bridge.call('doc.selectUnit', { unitId }), /Active document changed/);
    active = a;
    assert.equal((await bridge.call('doc.selectUnit', { unitId })).ok, true);
    a.close();
    active = open('A', 41); // A newly opened window can reuse a numeric handle.
    await assert.rejects(write(unitId), /Active document changed/);
    await assert.rejects(bridge.call('doc.beginUndoGroup', {}, batch), /Active document changed/);
    assert.deepEqual(actions, ['select A']);
    assert.equal((await write(await scan())).ok, true);
    assert.equal(active.doc.contents(), 'Fresh\r\x07');
    assert.equal(a.doc.contents(), 'Right A\r\x07');
    assert.equal(b.doc.contents(), 'Right B\r\x07');
  });

  it('does not trust a path or an unverified handle when WPS supplies neither DocID nor a stable object', async () => {
    const doc = fixture('A', []);
    doc.DocID = 0;
    for (const win of [null, { Hwnd: 0, Document: doc }, { Hwnd: 101 }, { Hwnd: 101, Document: fixture('B', []) }]) {
      const bridge = panel().connectWps({ get ActiveDocument() { return { ...doc, ActiveWindow: win }; } });
      await assert.rejects(bridge.call('doc.scanUnits', { body: false, tables: false }), /document/i);
    }
    for (const FullName of ['fixture.docx', 'relative/fixture.docx']) {
      const win = { Hwnd: 42, Document: { FullName } };
      const bridge = panel().connectWps({ get ActiveDocument() { return { ...doc, FullName, ActiveWindow: win }; } });
      await assert.rejects(bridge.call('doc.scanUnits', { body: false, tables: false }), /document/i);
    }
  });

  it('refuses coerced or imprecise WPS identifiers from fresh document wrappers', async () => {
    const doc = fixture('A', []);
    const unsafe = Number.MAX_SAFE_INTEGER + 1;
    const scan = { body: false, tables: false };
    const bridgeFor = (DocID, Hwnd) => panel().connectWps({
      get ActiveDocument() { return { ...doc, DocID, ActiveWindow: { Hwnd, Document: doc } }; }
    });
    for (const id of [{}, ['42'], true, '   ', ' 0 ', '0', Infinity, 4.5, unsafe]) {
      await assert.rejects(bridgeFor(id, null).call('doc.scanUnits', scan), /Active document changed/);
    }
    for (const hwnd of [[101], { toString: () => '101' }, unsafe, -unsafe]) {
      await assert.rejects(bridgeFor(null, hwnd).call('doc.scanUnits', scan), /Active document changed/);
    }
    // A decimal string can carry a 64-bit handle without rounding it to a Number.
    for (const bridge of [bridgeFor(null, '9007199254740993'), bridgeFor('A-1', null), bridgeFor(123, null)]) {
      assert.equal((await bridge.call('doc.scanUnits', scan)).units.length, 0);
    }
  });

  it('stops an unverifiable WPS panel batch before reading selection or contacting a provider', async () => {
    const p = panel('http.request');
    await tick();
    const actions = [];
    const a = fixture('A', actions);
    const app = {
      ActiveWindow: { Hwnd: 14, Document: a },
      get ActiveDocument() { return { ...a, DocID: {}, ActiveWindow: { Hwnd: 0, Document: a } }; },
      get Selection() { actions.push('read selection'); return a.selection; }
    };
    p.connectWps(app);
    p.get('btnTranslateSel').onclick();
    await tick();
    assert.ok(p.calls.includes('doc.checkWritable'));
    assert.ok(!p.calls.includes('doc.scanUnits'));
    assert.match(p.get('statusText').textContent, /无法确认原窗口/);
    assert.equal(p.get('btnTranslateSel').disabled, false);
    assert.deepEqual(p.calls.filter(method => ['http.request', 'doc.beginUndoGroup', 'doc.applyTranslation'].includes(method)), []);
    assert.deepEqual(actions, []);
    assert.equal(a.contents(), 'Right A\r\x07');
  });

  it('invalidates old WPS units before checking the new scan document and cancellation', async () => {
    for (const reason of ['switch', 'close', 'cancel']) {
      const actions = [];
      const a = fixture('A', actions);
      const app = { ActiveDocument: a, Selection: a.selection, ActiveWindow: { ScrollIntoView() {} } };
      const bridge = panel().connectWps(app);
      const scan = batch => bridge.call('doc.scanUnits', { selectionOnly: true, includeRuns: false }, batch);
      const unitId = (await scan()).units[0].id;
      const batch = {};
      await bridge.call('doc.checkWritable', {}, batch);
      if (reason === 'switch') app.ActiveDocument = fixture('B', actions);
      if (reason === 'close') app.ActiveDocument = null;
      if (reason === 'cancel') batch.aborted = true;
      await assert.rejects(scan(batch), /Active document changed|No active document|Translation cancelled/);
      app.ActiveDocument = a;
      assert.equal((await bridge.call('doc.selectUnit', { unitId })).ok, false, reason);
      await assert.rejects(bridge.call('doc.checkWritable', { retryUnitId: unitId }), /Paragraph expired/);
      assert.equal((await bridge.call('doc.applyTranslation', {
        unitId, payload: { translatedText: 'Late', placement: 'replace' }
      })).ok, false);
      assert.notEqual((await scan()).units[0].id, unitId);
      assert.deepEqual(actions, []);
    }
  });

  for (const invalid of ['FullName', 'DocID']) {
    it('rejects a reused WPS DocID if the original ' + invalid + ' is no longer readable', async () => {
      const p = panel();
      const actions = [];
      const a = fixture('A', actions);
      let generation = 1;
      const bridge = p.connectWps({
        get ActiveDocument() {
          const opened = generation;
          const doc = { ...a };
          Object.defineProperty(doc, invalid, { get() {
            if (opened !== generation) throw new Error('Closed');
            return a[invalid];
          } });
          return doc;
        },
        Selection: a.selection
      });
      const batch = {};
      await bridge.call('doc.checkWritable', {}, batch);
      const scan = await bridge.call('doc.scanUnits', { selectionOnly: true, includeRuns: false }, batch);
      const unitId = scan.units[0].id;
      generation++;
      await assert.rejects(bridge.call('http.request', {
        group: 'batch', request: { url: 'https://example.invalid/' }
      }, batch), /Active document changed/);
      await assert.rejects(bridge.call('doc.checkWritable', { retryUnitId: unitId }), /Active document changed/);
      await assert.rejects(bridge.call('doc.selectUnit', { unitId }), /Active document changed/);
      await assert.rejects(bridge.call('doc.applyTranslation', {
        unitId, payload: { translatedText: 'Stale', placement: 'replace' }
      }), /Active document changed/);
      assert.equal(p.sent.length, 0);
      assert.deepEqual(actions, []);
    });
  }

  it('blocks old units when the host reuses a window but invalidates the old document', async () => {
    const actions = [];
    const a = fixture('A', actions);
    const win = { Hwnd: -42, Document: a };
    let generation = 1;
    const bridge = panel().connectWps({
      get ActiveDocument() {
        const opened = generation;
        return {
          ...a, ActiveWindow: win,
          get DocID() { throw new Error('Unsupported'); },
          get FullName() {
            if (opened !== generation) throw new Error('Closed');
            return a.FullName;
          }
        };
      },
      Selection: a.selection
    });
    const scan = await bridge.call('doc.scanUnits', { selectionOnly: true, includeRuns: false });
    generation++;
    await assert.rejects(bridge.call('doc.applyTranslation', {
      unitId: scan.units[0].id, payload: { translatedText: 'Stale', placement: 'replace' }
    }), /Active document changed/);
    assert.deepEqual(actions, []);
  });

  it('expires previous WPS paragraph ids even if the replacement scan is interrupted', async () => {
    const actions = [];
    const a = fixture('A', actions), b = fixture('B', actions);
    const app = { ActiveDocument: a, Selection: a.selection };
    const bridge = panel().connectWps(app);
    const scan = () => bridge.call('doc.scanUnits', { selectionOnly: true, includeRuns: false });
    const unitId = (await scan()).units[0].id;
    Object.defineProperty(app, 'Selection', { get() { app.ActiveDocument = b; return b.selection; } });
    await assert.rejects(scan(), /Active document changed/);
    app.ActiveDocument = a;
    const result = await bridge.call('doc.applyTranslation', {
      unitId, payload: { translatedText: 'Late', placement: 'replace' }
    });
    assert.equal(result.ok, false);
    assert.equal((await bridge.call('doc.selectUnit', { unitId })).ok, false);
    assert.deepEqual(actions, []);
  });

  for (const placement of ['below', 'above', 'replace']) {
    it('rechecks WPS write protection after preparing a range for ' + placement, async () => {
      const actions = [];
      const doc = fixture('A', actions);
      const app = { ActiveDocument: doc, Selection: doc.selection, ScreenUpdating: true };
      const bridge = panel().connectWps(app);
      const range = doc.Paragraphs.Item(1).Range;
      const prepare = range.SetRange;
      range.SetRange = function (start, end) {
        prepare.call(this, start, end);
        doc.ReadOnly = true;
      };
      const batch = {};
      await bridge.call('doc.checkWritable', {}, batch);
      const scan = await bridge.call('doc.scanUnits', { selectionOnly: true, includeRuns: false }, batch);
      await assert.rejects(bridge.call('doc.applyTranslation', {
        unitId: scan.units[0].id, payload: { translatedText: 'Late', placement }
      }, batch), /Read-Only/);
      assert.deepEqual(actions, []);
      assert.equal(doc.contents(), 'Right A\r\x07');
      assert.ok(doc.TrackRevisions && app.ScreenUpdating);
    });
  }

  it('rechecks source text after range preparation for every WPS placement', async () => {
    for (const placement of ['below', 'above', 'replace']) {
      const p = panel();
      const actions = [];
      const doc = fixture('A', actions);
      const app = { ActiveDocument: doc, Selection: doc.selection, ScreenUpdating: true };
      const bridge = p.connectWps(app);
      const range = doc.Paragraphs.Item(1).Range;
      const prepare = range.SetRange;
      range.SetRange = function (start, end) {
        prepare.call(this, start, end);
        range.Text = 'Edited!\r\x07';
      };
      const scan = await bridge.call('doc.scanUnits', { selectionOnly: true, includeRuns: false });
      await assert.rejects(bridge.call('doc.applyTranslation', {
        unitId: scan.units[0].id, payload: { translatedText: 'Late', placement }
      }), /Source changed/);
      assert.equal(doc.contents(), 'Edited!\r\x07');
      assert.deepEqual(actions, ['write A']); // only the user's edit
      assert.ok(doc.TrackRevisions && app.ScreenUpdating);
    }
  });

  for (const [phase, cancel] of [
    ['doc.checkWritable', p => p.get('btnAbort').onclick()],
    ['doc.scanUnits', p => p.events.keydown({ key: 'Escape' })],
    ['doc.beginUndoGroup', p => p.events['ribbon.action']({ action: 'abort' })]
  ]) {
    it('honors cancellation during ' + phase, async () => {
      const p = panel(phase);
      await tick();
      p.get('btnTranslateAll').onclick();
      await tick();
      assert.ok(p.calls.includes(phase));
      cancel(p);
      p.resume();
      await tick();
      assert.ok(!p.calls.includes('http.request') && !p.calls.includes('doc.applyTranslation'));
      assert.equal(p.calls.filter(c => c === 'doc.endUndoGroup').length, phase === 'doc.beginUndoGroup' ? 1 : 0);
      assert.equal(p.get('btnTranslateAll').disabled, false);
    });
  }

  it('requires confirmation before clearing all translations', async () => {
    const p = panel();
    await tick();
    p.get('btnRestore').onclick();
    assert.ok(!p.calls.includes('doc.restoreOriginal'));
  });

  for (const action of ['replace', 'restore']) {
    for (const change of ['switch', 'same-path reopen']) {
      it('does not act on another WPS document after a ' + change + ' during ' + action + ' confirmation', async () => {
        const p = panel();
        await tick();
        const events = [];
        const original = fixture('A', events);
        const other = fixture(change === 'switch' ? 'B' : 'A', events);
        other.DocID = 'new';
        const bookmark = {
          Name: '_DT_TR_test', Range: other.Paragraphs.Item(1).Range,
          Delete() { events.push('delete'); }
        };
        if (action === 'restore') other.Bookmarks = { Count: 1, Item: () => bookmark, Exists: name => name === bookmark.Name };
        const app = {
          ActiveDocument: original, ScreenUpdating: true,
          get Selection() { events.push('selection'); return this.ActiveDocument.selection; },
          UndoRecord: { StartCustomRecord() { events.push('start'); }, EndCustomRecord() { events.push('end'); } }
        };
        p.connectWps(app);
        let confirmed = 0;
        p.window.confirm = () => { confirmed++; app.ActiveDocument = other; return true; };
        p.get('selPlacement').value = 'replace';
        p.get(action === 'replace' ? 'btnTranslateSel' : 'btnRestore').onclick();
        await tick();
        assert.equal(confirmed, 1);
        assert.deepEqual(events, []);
        assert.equal(p.sent.length, 0);
        assert.match(p.get('statusText').textContent, /活动文档已切换/);
        assert.ok(!p.get('btnTranslateSel').disabled && original.TrackRevisions && other.TrackRevisions);
      });
    }
  }

  it('pins the WPS document before deferring the first writable check', async () => {
    const p = panel();
    await tick();
    const actions = [];
    const app = {
      ActiveDocument: fixture('A', actions),
      get Selection() { actions.push('selection'); return this.ActiveDocument.selection; }
    };
    p.connectWps(app);
    p.get('btnTranslateSel').onclick();
    app.ActiveDocument = fixture('B', actions);
    await tick();
    assert.deepEqual(actions, []);
    assert.equal(p.sent.length, 0);
    assert.match(p.get('statusText').textContent, /活动文档已切换/);
  });

  it('allows confirmed WPS replacement and restoration while the original document stays active', async () => {
    const p = panel();
    await tick();
    const actions = [];
    const doc = fixture('A', actions);
    const app = {
      ActiveDocument: doc, Selection: doc.selection, ScreenUpdating: true,
      UndoRecord: { StartCustomRecord() { actions.push('start'); }, EndCustomRecord() { actions.push('end'); } }
    };
    p.connectWps(app);
    let confirmed = 0;
    p.window.confirm = () => { confirmed++; return true; };
    p.get('selPlacement').value = 'replace';
    p.get('btnTranslateSel').onclick();
    await tick();
    assert.equal(doc.contents(), 'translated\r\x07');
    assert.equal(p.sent.length, 1);
    p.get('btnRestore').onclick();
    await tick();
    assert.equal(confirmed, 2);
    assert.match(p.get('statusText').textContent, /文档已还原/);
    assert.deepEqual(actions, ['start', 'write A', 'end', 'start', 'end']);
    assert.ok(doc.TrackRevisions && app.ScreenUpdating);
  });

  for (const button of ['btnViewBilingual', 'btnViewTarget', 'btnViewSource', 'btnExportTarget', 'btnExportBilingual']) {
    it('binds ' + button + ' to the clicked WPS document before bridge dispatch', async () => {
      for (const reopen of [false, true]) {
        const p = panel();
        await tick();
        const a = fixture('A', []), b = fixture('B', []);
        if (reopen) b.FullName = a.FullName;
        const view = { ShowHiddenText: true, ShowAll: true };
        let copies = 0;
        const app = {
          ActiveDocument: a, ActiveWindow: { View: view },
          Documents: { Add() { copies++; throw new Error('Unexpected copy'); } }
        };
        p.connectWps(app);
        p.get(button).onclick();
        app.ActiveDocument = b;
        await tick();
        assert.equal(copies, 0);
        assert.ok(view.ShowHiddenText && view.ShowAll);
        assert.match(p.get('statusText').textContent, /Active document changed/);
      }
    });
  }

  it('refuses to restore after the WPS document changes during bookmark inspection', async () => {
    const p = panel();
    await tick();
    const events = [];
    const a = fixture('A', events), b = fixture('B', events);
    const app = { ActiveDocument: a, ScreenUpdating: true };
    a.Bookmarks = {
      get Count() { app.ActiveDocument = b; return 1; },
      Item: () => ({ Name: '_DT_TR_test', Range: a.Paragraphs.Item(1).Range, Delete() { events.push('delete'); } }),
      Exists: name => name === '_DT_TR_test'
    };
    p.connectWps(app);
    p.window.confirm = () => true;
    p.get('btnRestore').onclick();
    await tick();
    assert.match(p.get('statusText').textContent, /活动文档已切换/);
    assert.deepEqual(events, []);
    assert.equal(app.ActiveDocument, b);
    assert.ok(a.TrackRevisions && b.TrackRevisions && app.ScreenUpdating);
  });

  for (const change of ['switch', 'read-only', 'edited', 'moved', 'story', 'missing', 'none']) {
    it('checks the live WPS bookmark just before clearing its translation: ' + change, async () => {
      const p = panel();
      await tick();
      const events = [];
      const a = fixture('A', events), b = fixture('B', events);
      const range = a.Paragraphs.Item(1).Range.Duplicate;
      range.End -= 2;
      const prepare = range.SetRange;
      range.SetRange = function (start, end) {
        prepare.call(this, start, end);
        if (change === 'switch') app.ActiveDocument = b;
        if (change === 'read-only') a.ReadOnly = true;
      };
      const bookmark = {
        Name: '_DT_TR_test', Range: range,
        Delete() { events.push('delete'); }
      };
      const original = { Name: '_DT_ORIG_test', Range: { Start: 0, Font: { Hidden: 1 } }, Delete() { events.push('clear original'); } };
      a.Bookmarks = {
        Count: 2, ShowHidden: false,
        Item: key => key === 1 || key === bookmark.Name ? bookmark : original,
        Exists: name => (name === bookmark.Name && change !== 'missing') || name === original.Name
      };
      const app = {
        ActiveDocument: a, ScreenUpdating: true,
        UndoRecord: {
          StartCustomRecord() {
            if (change === 'moved') range.Start++;
            if (change === 'story') range.StoryType = 7;
            if (change === 'edited') range.Text = 'Altered';
            events.push('start');
          },
          EndCustomRecord() { events.push('end'); }
        }
      };
      const bridge = p.connectWps(app);
      const restore = bridge.call('doc.restoreOriginal', {});
      if (change === 'none') {
        assert.equal((await restore).removed, 1);
        assert.deepEqual(events, ['start', 'write A', 'delete', 'clear original', 'end']);
        assert.equal(original.Range.Font.Hidden, 0);
        assert.equal(a.contents(), '\r\x07');
      } else {
        await assert.rejects(restore, /Active document changed|Read-Only|Source changed/);
        assert.deepEqual(events, change === 'edited' ? ['write A', 'start', 'end'] : ['start', 'end']);
        assert.equal(original.Range.Font.Hidden, 1);
        assert.equal(a.contents(), (change === 'edited' ? 'Altered' : 'Right A') + '\r\x07');
      }
      assert.equal(b.contents(), 'Right B\r\x07');
      assert.ok(a.TrackRevisions && b.TrackRevisions && app.ScreenUpdating && !a.Bookmarks.ShowHidden);
    });
  }

  for (const ending of ['\r', '\r\x07']) {
    it('restores the final translation without clearing the ' + (ending.length === 1 ? 'document' : 'cell') + ' marker', async () => {
      const p = panel();
      await tick();
      const doc = fixture('A', []);
      const end = ending.length === 1 ? 14 : 13;
      let text = 'Source\rTarget' + ending;
      const font = { Hidden: 1 };
      const bookmarks = [
        { Name: '_DT_ORIG_id', Range: { Start: 0, End: 7, Font: font } },
        { Name: '_DT_TR_id', Range: {
          Start: 7, End: end, StoryLength: text.length, StoryType: 1,
          get Duplicate() { return Object.create(this); },
          SetRange(s, e) { this.Start = s; this.End = e; },
          get Text() { return text.slice(this.Start, this.End); },
          set Text(value) {
            assert.equal(doc.TrackRevisions, false);
            text = text.slice(0, this.Start) + value + text.slice(this.End);
          }
        } }
      ];
      bookmarks.forEach(item => { item.Delete = () => bookmarks.splice(bookmarks.indexOf(item), 1); });
      doc.Bookmarks = {
        ShowHidden: false, get Count() { return bookmarks.length; },
        Item: key => typeof key === 'number' ? bookmarks[key - 1] : bookmarks.find(item => item.Name === key),
        Exists: key => bookmarks.some(item => item.Name === key)
      };
      const bridge = p.connectWps({ ActiveDocument: doc });
      assert.equal((await bridge.call('doc.restoreOriginal', {})).removed, 1);
      assert.equal(text, 'Source' + ending);
      assert.equal(font.Hidden, 0);
      assert.equal(bookmarks.length, 0);
      assert.ok(doc.TrackRevisions && !doc.Bookmarks.ShowHidden);
    });
  }

  it('never fills the helper from a different WPS document after clicking Grab', async () => {
    for (const when of ['before dispatch', 'during read', 'none']) {
      const p = panel();
      await tick();
      const a = fixture('A', []), b = fixture('B', []);
      const app = {
        ActiveDocument: a,
        Selection: { Start: 0, End: 7, get Text() {
          if (when === 'during read') app.ActiveDocument = b;
          return app.ActiveDocument.contents();
        } }
      };
      p.connectWps(app);
      p.get('chkGrabAutoTr').checked = false;
      p.get('txtHelperSrc').value = 'Previous';
      p.get('btnGrabSelection').onclick();
      if (when === 'before dispatch') app.ActiveDocument = b;
      await tick();
      assert.equal(p.get('txtHelperSrc').value, when === 'none' ? 'Right A' : 'Previous');
      if (when !== 'none') assert.match(p.get('statusText').textContent, /活动文档已切换/);
      assert.equal(p.sent.length, 0);
    }
  });

  it('preserves a manual edit while the WPS helper prepares a replacement', async () => {
    const events = [];
    const doc = fixture('A', events);
    const range = doc.Paragraphs.Item(1).Range;
    const app = {
      ActiveDocument: doc, Selection: { Range: range, Start: 0, End: range.End },
      UndoRecord: {
        StartCustomRecord() { range.Text = 'Changed\r\x07'; },
        EndCustomRecord() { events.push('end'); }
      }
    };
    const bridge = panel().connectWps(app);
    await assert.rejects(bridge.call('doc.replaceSelection', { text: 'Target' }), /Source changed/);
    assert.deepEqual(events, ['write A', 'end']);
    assert.equal(doc.contents(), 'Changed\r\x07');
    assert.ok(doc.TrackRevisions);
  });

  for (const button of ['btnInsertCursor', 'btnReplaceSelection']) {
    for (const change of ['switch before dispatch', 'switch during preparation', 'protected during preparation', 'none']) {
      it('guards WPS helper ' + button + ' on ' + change, async () => {
        const p = panel();
        await tick();
        const events = [];
        const a = fixture('A', events), b = fixture('B', events);
        let updating = true;
        const app = {
          ActiveDocument: a,
          get Selection() {
            const range = this.ActiveDocument.Paragraphs.Item(1).Range;
            range.Collapse = function () { this.Start = this.End = 0; };
            return { Range: range, Start: 0, End: range.End };
          },
          get ScreenUpdating() { return updating; },
          set ScreenUpdating(value) {
            updating = value;
            if (!value && change === 'switch during preparation') this.ActiveDocument = b;
            if (!value && change === 'protected during preparation') a.ProtectionType = 2;
          }
        };
        p.connectWps(app);
        p.get('txtHelperDst').value = 'Fresh';
        p.get(button).onclick();
        if (change === 'switch before dispatch') app.ActiveDocument = b;
        await tick();
        if (change === 'none') {
          assert.deepEqual(events, ['write A', 'select A']);
          assert.equal(a.contents(), button === 'btnInsertCursor' ? 'FreshRight A\r\x07' : 'Fresh\r\x07');
        } else {
          assert.deepEqual(events, []);
          assert.match(p.get('statusText').textContent, /活动文档已切换|编辑保护/);
          assert.equal(a.contents(), 'Right A\r\x07');
        }
        assert.equal(b.contents(), 'Right B\r\x07');
        assert.ok(updating && a.TrackRevisions && b.TrackRevisions);
      });
    }
  }

  it('loads preferences before a cold-start ribbon translation and consumes both copies once', async () => {
    const p = panel('secrets.load', 'translateAll');
    await tick();
    assert.deepEqual(p.calls, ['secrets.load']);
    p.resume();
    await tick();
    assert.equal(p.localStorage.raw, null);
    assert.equal(p.pluginStorage.raw, null);
    p.events.visibilitychange();
    await tick();
    assert.equal(p.calls.filter(c => c === 'doc.applyTranslation').length, 1);
  });

  it('drops a stale ribbon command left behind by a previous session', async () => {
    const p = panel(null, 'translateAll', 3600000);
    await tick();
    assert.deepEqual(p.calls, ['secrets.load']);
    assert.equal(p.localStorage.raw, null);
    assert.equal(p.pluginStorage.raw, null);
  });

  it('discards a ribbon command when the active document changes during startup', async () => {
    const p = panel('secrets.load');
    p.window.WpsTranslateHost = { activeDocumentId: () => 'two' };
    p.pluginStorage.raw = JSON.stringify({ action: 'translateAll', ts: Date.now(), documentId: 'one' });
    p.resume();
    await tick();
    assert.deepEqual(p.calls, ['secrets.load']);
  });

  it('waits for a manual start if a cold-start ribbon command has no document identity', async () => {
    const p = panel(null, 'translateAll', 0, '');
    await tick();
    assert.deepEqual(p.calls, ['secrets.load']);
    assert.equal(p.pluginStorage.raw, null);
    p.get('btnTranslateAll').onclick();
    await tick();
    assert.equal(p.calls.filter(c => c === 'doc.applyTranslation').length, 1);
  });

  it('omits previous paragraphs when the user sets the context window to zero', async () => {
    const bodies = [];
    const runner = Queue.createTranslationRunner({
      httpRequest: async req => {
        bodies.push(req.body);
        return { status: 200, body: JSON.stringify({ choices: [{ message: { content: 'Result' } }] }) };
      },
      applyTranslation: async () => ({ ok: true })
    });
    const result = await runner.run([{ id: 'a', text: 'Private prior paragraph' }, { id: 'b', text: 'Second paragraph' }],
      { ...config, profile: { type: 'openai-compat', baseUrl: 'https://example.invalid', model: 'mock', apiKey: 'fixture' },
        concurrency: 1, contextWindow: 0 });
    assert.equal(result.translated, 2);
    assert.doesNotMatch(bodies[1], /Private prior paragraph/);
  });

  it('cannot restore a document through the WPS ribbon without confirmation', () => {
    const calls = [];
    const window = { WpsTranslateHost: { invoke: method => calls.push(method) } };
    const script = require('node:fs').readFileSync(require.resolve('../wps-js/main.js'), 'utf8');
    require('node:vm').runInNewContext(script, { window });
    window.OnRestoreOriginal();
    assert.deepEqual(calls, []);
  });

  it('does not refill a cleared helper with a late translation', async () => {
    const p = panel('http.request');
    await tick();
    p.get('txtHelperSrc').value = 'Sample text';
    p.get('btnQuickTranslate').onclick();
    await tick();
    p.get('btnHelperClear').onclick();
    p.resume();
    await tick();
    assert.equal(p.get('txtHelperDst').value, '');
    assert.equal(p.get('btnQuickTranslate').disabled, false);
    assert.equal(p.get('statusText').textContent, '就绪');
  });

  it('returns focus from Abort to the starting button without taking it back from another control', async () => {
    for (const start of ['btnTranslateAll', 'btnTranslateSel']) {
      for (const move of [false, true]) {
        const p = panel('http.request');
        await tick();
        const trigger = p.get(start);
        trigger.focus();
        trigger.onclick();
        await tick();
        assert.equal(p.document.activeElement, p.get('btnAbort'));
        if (move) p.get('selSrcLang').focus();
        p.events.keydown({ key: 'Escape' });
        p.resume();
        await tick();
        assert.equal(p.document.activeElement, move ? p.get('selSrcLang') : trigger);
        assert.ok(!p.calls.includes('doc.applyTranslation'));
      }
    }
  });

  it('keeps a failed selection focused when a replacement retry is cancelled', async () => {
    const p = panel('doc.applyTranslation');
    await tick();
    p.get('btnTranslateSel').focus();
    p.get('btnTranslateSel').onclick();
    await tick();
    p.pending.shift().resolve({ ok: false });
    await tick();
    const retry = p.get('btnRetryFailed');
    retry.focus();
    p.get('selPlacement').value = 'replace';
    let confirmations = 0;
    p.window.confirm = () => { confirmations++; return false; };
    const before = p.calls.slice();
    retry.onclick();
    await tick();
    assert.equal(confirmations, 1);
    assert.deepEqual(p.calls, before);
    assert.equal(p.document.activeElement, retry);
    assert.equal(p.get('failedLogBox').style.display, 'flex');
  });

  it('does not refocus an inactive pane when a request finishes', async () => {
    const p = panel('http.request');
    await tick();
    const trigger = p.get('btnTranslateAll');
    trigger.focus();
    trigger.onclick();
    await tick();
    p.document.hasFocus = () => false;
    trigger.focus = () => assert.fail('another document has focus');
    p.resume();
    await tick();
    assert.equal(trigger.disabled, false);
  });

  it('returns focus to an available translation button when a successful retry disappears', async () => {
    const p = panel('doc.applyTranslation');
    await tick();
    p.get('btnTranslateAll').onclick();
    await tick();
    p.pending.shift().resolve({ ok: false });
    await tick();
    const retry = p.get('btnRetryFailed');
    retry.focus();
    retry.onclick();
    await tick();
    assert.equal(p.document.activeElement, p.get('btnAbort'));
    p.resume();
    await tick();
    assert.equal(retry.style.display, 'none');
    assert.equal(p.document.activeElement, p.get('btnTranslateAll'));
  });

  it('keeps the new helper request, clipboard and document batch independent of a cleared request', async () => {
    const p = panel('http.request');
    const copied = [];
    await tick();
    p.get('chkAutoCopy').checked = true;
    p.window.navigator.clipboard = { writeText: async value => { copied.push(value); } };
    p.get('txtHelperSrc').value = 'Old helper input';
    p.get('btnQuickTranslate').onclick();
    await tick();
    p.get('btnHelperClear').onclick();
    p.get('txtHelperSrc').value = 'New helper input';
    p.get('btnQuickTranslate').onclick();
    p.get('btnTranslateAll').onclick();
    await tick();
    assert.deepEqual(p.pending.map(req => req.params.group), ['helper', 'helper', 'batch']);
    const [old, current, batch] = p.pending;
    old.resolve(response('stale'));
    await tick();
    assert.equal(p.get('txtHelperDst').value, '');
    assert.equal(p.get('btnQuickTranslate').disabled, true);
    assert.equal(p.get('btnTranslateAll').disabled, true);
    assert.deepEqual(copied, []);
    current.resolve(response('fresh'));
    batch.resolve(response('target'));
    await tick();
    assert.equal(p.get('txtHelperDst').value, 'fresh');
    assert.deepEqual(copied, ['fresh']);
    assert.equal(p.calls.filter(c => c === 'doc.applyTranslation').length, 1);
    assert.equal(p.get('btnQuickTranslate').disabled, false);
    assert.equal(p.get('btnTranslateAll').disabled, false);
  });

  it('ignores a selection read error that arrives after clearing the helper', async () => {
    const p = panel('doc.getSelectionText');
    await tick();
    p.get('btnGrabSelection').onclick();
    p.get('btnHelperClear').onclick();
    p.pending[0].reject(new Error('Stale selection'));
    await tick();
    assert.equal(p.get('statusText').textContent, '就绪');
  });

  it('only aborts HTTP belonging to the cancelled batch', async () => {
    const pending = [];
    const sandbox = {
      AbortController, setTimeout, clearTimeout,
      fetch: (url, opts) => new Promise(resolve => {
        pending.push({ signal: opts.signal, finish: () => resolve({ status: 200, text: async () => 'ok' }) });
      })
    };
    const script = require('node:fs').readFileSync(require.resolve('../core/src/bridge/host-bridge.js'), 'utf8');
    require('node:vm').runInNewContext(script, sandbox);
    const bridge = sandbox.DocTranslatorBridge.createBridge();
    const replies = ['batch', 'helper', undefined].map(group =>
      bridge.call('http.request', { request: { url: 'https://example.invalid/' }, group }));
    bridge.abortAllHttp('batch');
    const cancelled = pending.map(p => p.signal.aborted);
    pending.forEach(p => p.finish());
    await Promise.all(replies);
    assert.deepEqual(cancelled, [true, false, false]);
  });

  it('closes the WPS undo group even after the last document closes', () => {
    const records = [];
    const app = { ActiveDocument: {}, UndoRecord: {
      StartCustomRecord: () => records.push('start'), EndCustomRecord: () => records.push('end')
    } };
    const sandbox = { Application: app };
    const script = require('node:fs').readFileSync(require.resolve('../wps-js/wps-translate-adapter.js'), 'utf8');
    require('node:vm').runInNewContext(script, sandbox);
    const invoke = sandbox.WpsTranslateHost.invoke;
    invoke('doc.beginUndoGroup');
    app.ActiveDocument = null;
    invoke('doc.endUndoGroup');
    app.ActiveDocument = {};
    invoke('doc.beginUndoGroup');
    invoke('doc.endUndoGroup');
    assert.deepEqual(records, ['start', 'end', 'start', 'end']);
  });

  it('keeps both WPS revision toggles inside one undo record for standalone and batch writes', async () => {
    for (const mode of ['selection', 'single', 'batch']) {
      const actions = [];
      const doc = fixture('A', actions);
      let track = true;
      Object.defineProperty(doc, 'TrackRevisions', {
        get: () => track, set: value => { track = value; actions.push('track ' + value); }
      });
      const range = doc.Paragraphs.Item(1).Range;
      const bridge = panel().connectWps({
        ActiveDocument: doc, ScreenUpdating: true,
        Selection: { ...doc.selection, Range: range, Start: 0, End: range.End },
        UndoRecord: { StartCustomRecord() { actions.push('start'); }, EndCustomRecord() { actions.push('end'); } }
      });
      const scan = await bridge.call('doc.scanUnits', { selectionOnly: true, includeRuns: false });
      if (mode === 'batch') await bridge.call('doc.beginUndoGroup');
      if (mode === 'selection') await bridge.call('doc.replaceSelection', { text: 'Target' });
      else await bridge.call('doc.applyTranslation', {
        unitId: scan.units[0].id, payload: { translatedText: 'Target', placement: 'replace' }
      });
      if (mode === 'batch') await bridge.call('doc.endUndoGroup');
      assert.deepEqual(actions, ['start', 'track false', 'write A', ...(mode === 'selection' ? ['select A'] : []), 'track true', 'end']);
      assert.equal(doc.contents(), 'Target\r\x07');
    }
  });

  it('preserves single- and double-step cell endings and refuses unsafe ranges', () => {
    const script = require('node:fs').readFileSync(require.resolve('../wps-js/wps-translate-adapter.js'), 'utf8');
    for (const mode of ['selection', 'batch']) {
      for (const step of [1, 2, 0, -1]) {
        let contents = 'Sample\r\x07';
        const range = {
          Start: 0, End: contents.length, StoryType: 1,
          get Text() { return contents.slice(0, this.End); },
          set Text(value) { contents = value + contents.slice(this.End); },
          get Duplicate() { return Object.create(this); },
          MoveEnd() { if (step < 0) throw Error('No range'); this.End -= step; },
          SetRange(start, end) { this.Start = start; this.End = end; }
        };
        const doc = { Name: 'Synthetic', Bookmarks: { Count: 0 }, TrackRevisions: true };
        const selection = { Range: range, Start: 0, End: contents.length, Paragraphs: { Count: 1, Item: () => ({ Range: range }) } };
        const sandbox = { Application: { ActiveDocument: doc, Selection: selection, ScreenUpdating: true } };
        require('node:vm').runInNewContext(script, sandbox);
        const invoke = sandbox.WpsTranslateHost.invoke;
        const id = invoke('doc.scanUnits', { selectionOnly: true, includeRuns: false }).units[0].id;
        const write = () => mode === 'selection' ? invoke('doc.replaceSelection', { text: 'Result' }) :
          invoke('doc.applyTranslation', { unitId: id, payload: { translatedText: 'Result', placement: 'replace' } });
        if (step > 0) assert.equal(write().ok, true);
        else assert.throws(write);
        assert.equal(contents, (step > 0 ? 'Result' : 'Sample') + '\r\x07');
        assert.ok(doc.TrackRevisions && sandbox.Application.ScreenUpdating);
      }
    }
  });
});
