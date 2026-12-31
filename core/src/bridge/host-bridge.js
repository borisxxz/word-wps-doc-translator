(function (root, factory) {
  if (typeof module === 'object' && module.exports) {
    module.exports = factory();
  } else {
    root.DocTranslatorBridge = factory();
  }
})(typeof globalThis !== 'undefined' ? globalThis : this, function () {
  'use strict';

  function parseRetryAfterMs(headerVal) {
    if (!headerVal) return 0;
    var n = Number(String(headerVal).trim());
    if (!isNaN(n) && n >= 0) return Math.min(60000, Math.round(n * 1000));
    var dt = Date.parse(headerVal);
    if (!isNaN(dt)) return Math.max(0, Math.min(60000, dt - Date.now()));
    return 0;
  }

  function createBridge() {
    var pending = Object.create(null);
    var nextId = 1;
    var listeners = Object.create(null);
    var activeControllers = new Map();

    function emit(event, payload) {
      var arr = listeners[event] || [];
      for (var i = 0; i < arr.length; i++) {
        try { arr[i](payload); } catch (e) { /* noop */ }
      }
    }

    function detectHostType() {
      if (typeof window !== 'undefined' && window.chrome && window.chrome.webview) return 'win-com';
      if (typeof window !== 'undefined' && window.WpsTranslateHost) return 'wps-js';
      return 'mock';
    }

    var hostType = detectHostType();

    if (hostType === 'win-com') {
      window.chrome.webview.addEventListener('message', function (ev) {
        var msg = ev.data;
        if (typeof msg === 'string') {
          try { msg = JSON.parse(msg); } catch (e) { return; }
        }
        if (!msg) return;
        if (msg.event) { emit(msg.event, msg.payload); return; }
        if (msg.id && pending[msg.id]) {
          var cb = pending[msg.id];
          delete pending[msg.id];
          if (msg.error) cb.reject(new Error(msg.error));
          else cb.resolve(msg.result);
        }
      });
    }

    function abortAllHttp(group) {
      activeControllers.forEach(function (owner, ctrl) {
        if (group !== undefined && owner !== group) return;
        try { ctrl.abort(); } catch (e) { }
        activeControllers.delete(ctrl);
      });
    }

    function browserHttpRequest(req, corsProxyUrl, corsProxyToken, timeoutMs, group) {
      var ctrl = typeof AbortController !== 'undefined' ? new AbortController() : null;
      var timer = null;
      if (ctrl) {
        activeControllers.set(ctrl, group);
        timer = setTimeout(function () { try { ctrl.abort(); } catch (e) { } }, timeoutMs || 60000);
      }
      function cleanup() {
        if (timer) clearTimeout(timer);
        if (ctrl) activeControllers.delete(ctrl);
      }

      var p;
      if (corsProxyUrl && corsProxyUrl.trim()) {
        var pHeaders = { 'Content-Type': 'application/json' };
        var token = (corsProxyToken || '').trim();
        if (token) pHeaders['X-Proxy-Token'] = token;
        p = fetch(corsProxyUrl.trim(), {
          method: 'POST',
          headers: pHeaders,
          redirect: token ? 'error' : 'follow',
          body: JSON.stringify(req),
          signal: ctrl ? ctrl.signal : undefined
        }).then(function (r) { return r.json(); });
      } else {
        p = fetch(req.url, {
          method: req.method || 'POST',
          headers: req.headers || {},
          body: (req.method === 'GET' || req.method === 'HEAD') ? undefined : req.body,
          signal: ctrl ? ctrl.signal : undefined
        }).then(function (r) {
          var retryAfterMs = parseRetryAfterMs(r.headers && r.headers.get && r.headers.get('retry-after'));
          return r.text().then(function (txt) {
            return { status: r.status, body: txt, retryAfterMs: retryAfterMs };
          });
        });
      }

      return p.then(function (res) {
        cleanup();
        return res;
      }, function (err) {
        cleanup();
        var msg = (err && err.message) || String(err);
        if (err && err.name === 'AbortError') {
          throw new Error('HTTP request timed out or aborted');
        }
        if (/Failed to fetch|NetworkError/i.test(msg) && !(corsProxyUrl && corsProxyUrl.trim())) {
          throw new Error('网络/跨域受阻：请检查网络，或在「引擎配置 -> 本地代理地址」填写 http://127.0.0.1:18923/proxy 并启动 proxy.mjs / CORS or network error');
        }
        throw err;
      });
    }

    var mockUnits = [
      {
        id: 'body:1', storyType: 'body', locationLabel: '正文 P1',
        text: '1. Introduction to Quantum Computing',
        alreadyTranslated: false,
        runs: [{ start: 0, end: 36, bold: true, italic: false, underline: false, color: '#0F172A', highlight: 'none', fontName: 'Calibri', fontSize: 16 }]
      },
      {
        id: 'body:2', storyType: 'body', locationLabel: '正文 P2',
        text: 'This document describes the core architecture and key safety rules.',
        alreadyTranslated: false,
        runs: [
          { start: 0, end: 28, bold: false, italic: false, underline: false, color: '#000000', highlight: 'none', fontName: 'Calibri', fontSize: 11 },
          { start: 28, end: 45, bold: true, italic: false, underline: false, color: '#DC2626', highlight: 'none', fontName: 'Calibri', fontSize: 11 },
          { start: 45, end: 67, bold: false, italic: false, underline: false, color: '#000000', highlight: 'none', fontName: 'Calibri', fontSize: 11 }
        ]
      }
    ];

    function invokeMock(method, params) {
      return new Promise(function (resolve) {
        if (method === 'doc.scanUnits') {
          resolve({ units: JSON.parse(JSON.stringify(mockUnits)) });
        } else if (method === 'doc.applyTranslation' || method === 'doc.selectUnit' || method === 'doc.replaceSelection') {
          resolve({ ok: true });
        } else if (method === 'doc.getSelectionText') {
          resolve({ text: 'Quantum computing leverages superposition and entanglement.' });
        } else if (method === 'secrets.load') {
          try {
            var v = localStorage.getItem('dt_config');
            resolve({ data: v ? JSON.parse(v) : null });
          } catch (e) { resolve({ data: null }); }
        } else if (method === 'secrets.save') {
          try { localStorage.setItem('dt_config', JSON.stringify(params.data)); } catch (e) { }
          resolve({ ok: true });
        } else {
          resolve({ ok: true });
        }
      });
    }

    function call(method, params, batch) {
      if (hostType === 'win-com') {
        return new Promise(function (resolve, reject) {
          var id = 'req_' + (nextId++);
          pending[id] = { resolve: resolve, reject: reject };
          window.chrome.webview.postMessage(JSON.stringify({ id: id, method: method, params: params || {} }));
        });
      }
      if (method === 'http.request') {
        // Check every chunk, retry and queued paragraph immediately before fetch.
        // Keep the live WPS document references out of both HTTP payloads.
        if (hostType === 'wps-js' && params.group === 'batch') {
          try { window.WpsTranslateHost.checkBatchRequest(batch); }
          catch (err) { return Promise.reject(err); }
        }
        return browserHttpRequest(params.request, params.corsProxyUrl, params.corsProxyToken, params.timeoutMs, params.group);
      }
      if (hostType === 'wps-js') {
        return Promise.resolve().then(function () {
          // The live cancellation flag and document reference stay in this JS context.
          return window.WpsTranslateHost.invoke(method, params || {}, batch);
        });
      }
      return invokeMock(method, params || {});
    }

    return {
      hostType: hostType,
      call: call,
      abortAllHttp: abortAllHttp,
      on: function (event, fn) {
        if (!listeners[event]) listeners[event] = [];
        listeners[event].push(fn);
      }
    };
  }

  return { createBridge: createBridge };
});
