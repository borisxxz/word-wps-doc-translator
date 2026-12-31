// Used only by prepare-wps-jsapi-smoke.py in a disposable WPS profile.
/* global fixtureRoot, loadAdapter, loadBridge */
(function () {
  'use strict';
  let busy = false;

  function check(condition, message) {
    if (condition) return;
    const error = new Error(message);
    error.smoke = true;
    throw error;
  }

  function maskedScope(app) {
    // Exercise the same live documents, windows and ranges with fresh wrappers.
    return { Application: new Proxy({}, {
      get(_, key) {
        if (key !== 'ActiveDocument') return app[key];
        const doc = app.ActiveDocument;
        if (!doc) return doc;
        return new Proxy({}, {
          get(_, field) { return field === 'DocID' ? undefined : doc[field]; },
          set(_, field, value) { doc[field] = value; return true; }
        });
      },
      set(_, key, value) { app[key] = value; return true; }
    }) };
  }

  // Report availability only. Never include handles, IDs, paths or document text.
  function windowStatus(source, path) {
    try {
      const win = source.ActiveWindow;
      const hwnd = win && win.Hwnd;
      if (hwnd == null || hwnd === '' || hwnd === 0 || hwnd === '0') return 'absent';
      if ((typeof hwnd === 'number' && !Number.isSafeInteger(hwnd)) ||
          !['number', 'string', 'bigint'].includes(typeof hwnd) || !/^-?[1-9]\d*$/.test(String(hwnd))) return 'invalid';
      if (!win.Document || win.Document.FullName !== path) return 'owner-mismatch';
      return typeof hwnd;
    } catch (_) { return 'unreadable'; }
  }

  function identityError(error) {
    return /Active document changed/.test(error && error.message);
  }

  async function exercise(mask, report) {
    const app = window.wps && typeof wps.WpsApplication === 'function' ? wps.WpsApplication() : window.Application;
    const aPath = fixtureRoot + '/A/fixture.docx';
    const bPath = fixtureRoot + '/B/fixture.docx';
    const original = side => 'Heading ' + side + '\rLeft ' + side + '\r\x07Right ' + side + '\r\x07\r\x07\r';
    const pristine = (doc, side) => doc && doc.FullName === (side === 'A' ? aPath : bPath) &&
      doc.Saved && doc.Content.Text === original(side);

    check(app && app.Documents, '未检测到 WPS 文字接口，请在 WPS 文字的「JSAPI 验收」选项卡中运行。');
    check(app.Documents.Count === 1, '请只打开本次生成的 A/fixture.docx。');
    const a = app.ActiveDocument;
    check(pristine(a, 'A'), '请使用本次生成且未编辑的 A/fixture.docx。');
    const scope = mask ? maskedScope(app) : window;
    const host = loadAdapter(scope, scope);
    const hasId = !!host.activeDocumentId();
    check(!mask || !hasId, '未能屏蔽 DocID。');
    report.mode += ' DocID=' + (hasId ? 'present' : 'absent');
    report.windows = 'Hwnd(doc/app)=' + windowStatus(a, aPath) + '/' + windowStatus(app, aPath);
    const batch = {};
    const invoke = (method, params, context) => host.invoke('doc.' + method, params || {}, context);
    const scan = context => {
      const units = invoke('scanUnits', { body: true, tables: true, includeRuns: false }, context).units;
      check(units.length === 3 && units[2].text === 'Right A', '扫描结果与测试表格不符。');
      return units[2].id;
    };
    const write = (unitId, text) => invoke('applyTranslation', {
      unitId, payload: { translatedText: text, placement: 'replace' }
    });
    const reject = async (operation, fn) => {
      try { await fn(); } catch (error) {
        if (identityError(error)) return;
        throw error;
      }
      check(false, '未拦截旧批次的' + operation + '。');
    };
    async function active(path, count) {
      for (let i = 0; i < 100; i++) {
        await new Promise(resolve => setTimeout(resolve, 80));
        if (app.Documents.Count === count && app.ActiveDocument && app.ActiveDocument.FullName === path) return;
      }
      check(false, '文档数量或活动文档不符，请关闭其他文档后重试。');
    }

    report.phase = '扫描 A';
    check(invoke('checkWritable', {}, batch).ok, '测试文档为只读，请使用可编辑的副本。');
    const stable = !mask && batch.target.doc === app.ActiveDocument;
    const unverified = !hasId && !stable && !batch.target.handle;
    let unitId;
    try { unitId = scan(batch); } catch (error) {
      if (!unverified || !identityError(error)) throw error;
      // An unsupported host must stop before opening B or writing anything.
      check(app.Documents.Count === 1 && pristine(app.ActiveDocument, 'A'), '拦截后 A 的状态已变化。');
      return '[BLOCKED] ' + report.mode + '\n' + report.windows +
        '\n无法确认原窗口，扫描已停止。A 未变，B 未打开，写入 0 段。本轮未完成切换与重开验收。';
    }
    check(!unverified, '无法确认原窗口，扫描却返回了段落。');
    // Change the active document while a real bridge request is waiting for
    // its in-memory response. Any subsequent fetch is a test failure.
    async function checkPending(context, useProxy, changeDocument) {
      let sent = 0;
      // Keep the undo probe independent of a failed request's batch state.
      const undoBatch = {};
      check(invoke('checkWritable', {}, undoBatch).ok, '测试文档已无法编辑。');
      const bridge = loadBridge(host, async () => {
        check(++sent === 1, '文档变化后仍在发送旧批次的请求。');
        await changeDocument();
        return {
          status: 200,
          text: async () => 'Late',
          json: async () => ({ status: 200, body: 'Late' })
        };
      });
      const send = () => bridge.call('http.request', {
        group: 'batch', request: { url: 'https://service.invalid/', body: 'Synthetic' },
        corsProxyUrl: useProxy ? 'https://proxy.invalid/' : ''
      }, context);
      const reply = await send();
      check(sent === 1 && reply.body === 'Late', '未收到预期的模拟回复。');
      await reject('后续请求', send);
      await reject('写入', () => write(unitId, reply.body));
      await reject('定位', () => invoke('selectUnit', { unitId }));
      await reject('重试', () => invoke('checkWritable', { retryUnitId: unitId }));
      try { await reject('撤销组', () => invoke('beginUndoGroup', {}, undoBatch)); }
      finally { invoke('endUndoGroup'); }
    }

    report.phase = '切到同名的 B';
    let b;
    await checkPending(batch, false, async () => {
      b = app.Documents.Open(bPath, false, false, false);
      await active(bPath, 2);
      check(pristine(b, 'B') && pristine(a, 'A'), '测试文档已变化，请重新生成 A 和 B。');
    });
    check(app.ActiveDocument.FullName === bPath && pristine(a, 'A') && pristine(b, 'B'), '切换后文档发生了变化。');

    report.phase = '切回 A 并定位';
    a.Activate();
    await active(aPath, 2);
    check(invoke('selectUnit', { unitId }).ok && app.Selection.Text.startsWith('Right A'), '无法定位原段落。');
    check(pristine(a, 'A') && pristine(b, 'B') && app.ActiveDocument.FullName === aPath,
      '文档状态已变化，已停止关闭 A。');

    report.phase = '重试期间同路径重开 A';
    const retry = {};
    check(invoke('checkWritable', { retryUnitId: unitId }, retry).ok, '切回 A 后无法重试。');
    let reopened;
    await checkPending(retry, true, async () => {
      check(app.Documents.Count === 2 && pristine(a, 'A') && pristine(b, 'B') && app.ActiveDocument.FullName === aPath,
        '文档状态已变化，已停止关闭 A。');
      a.Close(0);
      await active(bPath, 1);
      reopened = app.Documents.Open(aPath, false, false, false);
      await active(aPath, 2);
      check(pristine(reopened, 'A') && pristine(b, 'B'), '重开后文档与测试样本不符。');
    });
    check(app.ActiveDocument.FullName === aPath && pristine(reopened, 'A') && pristine(b, 'B'),
      '重开后旧操作改变了文档。');

    report.phase = '重新扫描并写入 A';
    check(write(scan(), 'Fresh').ok, '重新扫描后的写入被拒绝。');
    check(app.ActiveDocument.FullName === aPath && reopened.Content.Text === original('A').replace('Right A', 'Fresh') &&
      pristine(b, 'B'), '写入结果与目标单元格不符。');
    return '[PASS] ' + report.mode + '\n' + report.windows +
      '\n模拟请求 2 次，未连接翻译服务。' +
      '\n切到 B 和重开 A 后，旧批次均未再发送请求，写入 0 段。重新扫描后仅写入 A 的右侧单元格 1 段。' +
      '\n请关闭两份文档，不保存。';
  }

  async function run(mask) {
    if (busy) return;
    busy = true;
    const report = { mode: mask ? 'Masked' : 'Native', phase: '检查测试文档', windows: '' };
    try {
      window.alert(await exercise(mask, report));
    } catch (error) {
      const reason = error && error.smoke ? error.message :
        identityError(error) ? '文档身份核对失败。' : '宿主调用失败，请检查 WPS 版本和测试环境。';
      window.alert(['[FAIL] ' + report.mode, report.windows, report.phase + '时出错。' + reason,
        '请检查测试文档，勿保存测试改动。'].filter(Boolean).join('\n'));
    } finally { busy = false; }
  }
  window.TestNative = () => run(false);
  window.TestWithoutDocID = () => run(true);
})();
