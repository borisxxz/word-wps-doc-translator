(function (root, factory) {
  if (typeof module === 'object' && module.exports) {
    module.exports = factory(
      require('./smart-skip.js'),
      require('./inline-tags.js'),
      require('./glossary.js'),
      require('./chunker.js'),
      require('../providers/providers.js')
    );
  } else {
    root.DocTranslatorQueue = factory(
      root.DocTranslatorSmartSkip,
      root.DocTranslatorInlineTags,
      root.DocTranslatorGlossary,
      root.DocTranslatorChunker,
      root.DocTranslatorProviders
    );
  }
})(typeof globalThis !== 'undefined' ? globalThis : this, function (SmartSkip, InlineTags, Glossary, Chunker, Providers) {
  'use strict';

  function sleep(ms, gate) {
    return new Promise(function (resolve) {
      var timer = setTimeout(wake, ms);
      function wake() {
        clearTimeout(timer);
        if (gate.waiters) gate.waiters.delete(wake);
        resolve();
      }
      if (gate.waiters) gate.waiters.add(wake);
    });
  }

  function isRetryableError(err) {
    var msg = String((err && err.message) || err || '');
    return /HTTP (429|500|502|503|504)|timeout|timed out|ECONNRESET|Failed to fetch|network|rate|QPS|54003|54005|411|RequestLimitExceeded/i.test(msg);
  }

  function isRateLimitError(err) {
    var msg = String((err && err.message) || err || '');
    return /HTTP 429|rate|QPS|54003|54005|411|RequestLimitExceeded/i.test(msg);
  }

  function translateSingleText(profile, req, httpFn, retries, rateGate, parseOpts) {
    retries = retries === undefined ? 2 : retries;
    rateGate = rateGate || { untilMs: 0 };

    function attempt(n) {
      var waitMs = Math.max(0, (rateGate.untilMs || 0) - Date.now());
      return (waitMs > 0 ? sleep(waitMs, rateGate) : Promise.resolve()).then(function () {
        if (rateGate.aborted) throw new Error('Translation cancelled');
        // Rebuild request INSIDE retry loop so Baidu/Youdao salts & Tencent TC3 timestamps stay fresh
        var httpReq = Providers.buildProviderRequest(profile, req);
        return httpFn(httpReq);
      }).then(function (resp) {
        if (resp && resp.status === 429 && resp.retryAfterMs) {
          rateGate.untilMs = Math.max(rateGate.untilMs || 0, Date.now() + resp.retryAfterMs);
        }
        return Providers.parseProviderResponse(profile, resp.status, resp.body, parseOpts);
      }).catch(function (err) {
        if (!rateGate.aborted && n < retries && isRetryableError(err)) {
          var jitter = 100 + Math.floor(Math.random() * 400);
          var delay = 450 * Math.pow(2, n) + jitter;
          if (isRateLimitError(err)) {
            rateGate.untilMs = Math.max(rateGate.untilMs || 0, Date.now() + delay);
          }
          return sleep(delay, rateGate).then(function () {
            if (rateGate.aborted) throw err;
            return attempt(n + 1);
          });
        }
        throw err;
      });
    }

    return attempt(0);
  }

  function createTranslationRunner(deps) {
    var activeGate = null;
    var sessionCache = new Map();

    function abort() {
      if (!activeGate) return;
      activeGate.aborted = true;
      activeGate.waiters.forEach(function (wake) { wake(); });
      activeGate = null;
      // Cached promises can resolve with a partial paragraph after cancellation.
      clearCache();
    }
    function clearCache() { sessionCache.clear(); }

    function run(units, config, callbacks) {
      abort();
      callbacks = callbacks || {};
      var profile = config.profile || {};
      var pType = profile.type || 'openai-compat';
      var isLlm = Providers.isLlmProvider ? Providers.isLlmProvider(pType) : (pType === 'openai-compat' || pType === 'anthropic' || pType === 'gemini' || pType === 'azure-openai');
      var concurrency = Math.max(1, Math.min(8, parseInt(config.concurrency, 10) || 3));
      var requestedContext = parseInt(config.contextWindow, 10);
      var contextWindow = isLlm ? Math.max(0, Math.min(3, isNaN(requestedContext) ? 1 : requestedContext)) : 0;
      var preserveInline = config.preserveInline !== false;
      var glossaryEntries = config.glossary || [];
      var rateGate = { untilMs: 0, aborted: false, waiters: new Set() };
      activeGate = rateGate;
      var startedAt = Date.now();

      var stats = {
        total: units.length,
        done: 0,
        translated: 0,
        skipped: 0,
        cached: 0,
        failed: 0,
        aborted: false,
        elapsedMs: 0,
        failedUnits: []
      };

      var writeChain = Promise.resolve();
      function enqueueWrite(fn) {
        var current = writeChain.then(fn);
        // Report a failed write to its worker without poisoning subsequent writes.
        writeChain = current.catch(function () {});
        return current;
      }

      var cursor = 0;

      function emitProgress(lastUnit) {
        stats.elapsedMs = Date.now() - startedAt;
        if (callbacks.onProgress) {
          callbacks.onProgress(Object.assign({}, stats, { lastUnit: lastUnit || null }));
        }
      }

      function translateWithChunkingAndGlossary(sendText, encoded, matchedTerms, contextPrev) {
        var useMtGlossary = !isLlm && pType !== 'custom-http' && matchedTerms.length > 0 && Glossary.prepareMtGlossary;
        var prep = useMtGlossary
          ? Glossary.prepareMtGlossary(sendText, matchedTerms, pType, config.sourceLang || 'auto', config.targetLang || 'zh-CN')
          : { text: sendText, replacements: [], usedMarkup: false };

        var hasHtmlMode = encoded.hasInlineStyles || prep.usedMarkup;
        var chunks = Chunker ? Chunker.splitParagraphChunks(prep.text, pType) : [prep.text];
        var parseOpts = { isHtml: hasHtmlMode, deferUnescape: encoded.hasInlineStyles };

        function runChunks(chunkList, usedGlossaryMarkup) {
          var out = [];
          var p = Promise.resolve();
          chunkList.forEach(function (ck) {
            p = p.then(function () {
              if (rateGate.aborted) return;
              return translateSingleText(profile, {
                text: ck,
                sourceLang: config.sourceLang || 'auto',
                targetLang: config.targetLang || 'zh-CN',
                customPrompt: config.customPrompt || '',
                hasInlineStyles: encoded.hasInlineStyles,
                hasGlossaryMarkup: usedGlossaryMarkup,
                matchedTerms: isLlm ? matchedTerms : [],
                contextPrev: contextPrev
              }, deps.httpRequest, config.retries !== undefined ? config.retries : 2, rateGate, parseOpts).then(function (part) {
                out.push(part);
              });
            });
          });
          return p.then(function () { return out.join(chunks.length > 1 ? ' ' : ''); });
        }

        return runChunks(chunks, prep.usedMarkup).then(function (joined) {
          if (rateGate.aborted || !useMtGlossary || prep.replacements.length === 0) return joined;
          var restored = Glossary.restoreMtGlossary(joined, prep.replacements);
          // Fallback without placeholders if MT engine stripped a sentinel token
          if (restored.missingCount > 0) {
            var fallbackChunks = Chunker ? Chunker.splitParagraphChunks(sendText, pType) : [sendText];
            return runChunks(fallbackChunks, false);
          }
          return restored.text;
        });
      }

      function worker() {
        function next() {
          // A resumed document can have thousands of consecutive skips with
          // no HTTP wait. Bound each turn so WPS can process the abort button.
          var skipped = 0;
          while (true) {
            if (rateGate.aborted || cursor >= units.length) return Promise.resolve();
            var idx = cursor++;
            var unit = units[idx];
            var alreadyDone = config.resume !== false && unit.alreadyTranslated;
            if (!alreadyDone && !SmartSkip.shouldSkipParagraph(unit.text, {
              smartSkip: config.smartSkip !== false,
              skipTargetLang: config.skipTargetLang !== false,
              sourceLang: config.sourceLang || 'auto',
              targetLang: config.targetLang
            }).skip) break;
            stats.skipped++;
            stats.done++;
            emitProgress(unit);
            if (++skipped === 128 && !rateGate.aborted) return sleep(0, rateGate).then(next);
          }

          var canInline = preserveInline && (!Providers.supportsInlineMarkup || Providers.supportsInlineMarkup(pType));
          var encoded = canInline
            ? InlineTags.encodeInlineStyles(unit.text, unit.runs)
            : { hasInlineStyles: false, taggedText: unit.text, baseStyle: null, styleMap: {} };

          var contextPrev = [];
          if (contextWindow > 0) {
            for (var c = Math.max(0, idx - contextWindow); c < idx; c++) {
              if (units[c] && units[c].text && units[c].text.trim()) {
                contextPrev.push(units[c].text.trim().slice(0, 260));
              }
            }
          }

          var matchedTerms = Glossary.matchRelevantTerms(unit.text, glossaryEntries);
          var glKey = matchedTerms.map(function (t) { return t.source + '=' + t.target; }).join('|');
          var cacheKey = [
            pType, profile.model || '', config.sourceLang || 'auto', config.targetLang || 'zh-CN',
            config.customPrompt || '', glKey, encoded.hasInlineStyles ? '1' : '0',
            contextPrev.length ? contextPrev.join('\u0001') : '', encoded.taggedText
          ].join('\u0000');

          var fromCache = false;
          var trPromise;
          if (config.useCache !== false && sessionCache.has(cacheKey)) {
            fromCache = true;
            trPromise = sessionCache.get(cacheKey);
          } else {
            trPromise = translateWithChunkingAndGlossary(encoded.taggedText, encoded, matchedTerms, contextPrev);
            if (config.useCache !== false) {
              sessionCache.set(cacheKey, trPromise);
              trPromise.catch(function () {
                if (sessionCache.get(cacheKey) === trPromise) sessionCache.delete(cacheKey);
              });
            }
          }

          return trPromise.then(function (rawTranslated) {
            if (rateGate.aborted) return;
            // Normalize CRLF / CR / LF -> \v BEFORE decodeInlineStyles so styledSpans offsets align 1:1 with Word/WPS!
            var normTranslated = String(rawTranslated || '').replace(/\r\n/g, '\v').replace(/\r/g, '\v').replace(/\n/g, '\v');
            var unescHtml = encoded.hasInlineStyles && (pType === 'deepl' || pType === 'microsoft-free' || pType === 'microsoft' || pType === 'google');
            var decoded = InlineTags.decodeInlineStyles(normTranslated, encoded.styleMap, unescHtml);
            return enqueueWrite(function () {
              if (rateGate.aborted) return;
              return Promise.resolve(deps.applyTranslation(unit, {
                translatedText: decoded.plainText,
                styledSpans: decoded.styledSpans,
                baseStyle: encoded.baseStyle || null,
                placement: config.placement || 'below',
                visualStyle: config.visualStyle || 'inherit',
                translationColor: config.translationColor || '#1D4ED8',
                highlightColor: config.highlightColor || 'yellow',
                stripNumbering: config.stripNumbering !== false
              })).then(function (result) {
                if (result && result.ok === false) {
                  throw new Error(result.error || '未写入译文，请检查原文并重新扫描 / Write failed. Rescan document.');
                }
                if (fromCache) stats.cached++;
                stats.translated++;
                stats.done++;
                emitProgress(unit);
              });
            });
          }).catch(function (err) {
            if (rateGate.aborted) return;
            stats.failed++;
            stats.done++;
            stats.failedUnits.push({ unit: unit, error: (err && err.message) || String(err) });
            emitProgress(unit);
          }).then(next);
        }
        return next();
      }

      var workers = [];
      for (var w = 0; w < concurrency; w++) workers.push(worker());

      return Promise.all(workers).then(function () {
        return writeChain;
      }).then(function () {
        if (activeGate === rateGate) activeGate = null;
        stats.aborted = rateGate.aborted;
        emitProgress(null);
        return stats;
      });
    }

    return { run: run, abort: abort, clearCache: clearCache };
  }

  return {
    translateSingleText: translateSingleText,
    createTranslationRunner: createTranslationRunner
  };
});
