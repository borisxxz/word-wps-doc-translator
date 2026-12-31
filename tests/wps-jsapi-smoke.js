// Used only by prepare-wps-jsapi-smoke.py in a disposable WPS profile.
/* global fixtureRoot, loadAdapter */
(function () {
  'use strict';
  let busy = false;
  function check(condition, message) {
    if (!condition) throw new Error(message);
  }

  function maskedScope(app) {
    // Exercise the same live documents, windows and ranges with fresh wrappers.
    return { Application: new Proxy({}, {
      get(_, key) {
        if (key !== 'ActiveDocument') return app[key];
        const doc = app.ActiveDocument;
        return new Proxy({}, {
          get(_, field) { return field === 'DocID' ? undefined : doc[field]; },
          set(_, field, value) { doc[field] = value; return true; }
        });
      },
      set(_, key, value) { app[key] = value; return true; }
    }) };
  }

  async function exercise(mask) {
    const app = window.wps && typeof wps.WpsApplication === 'function' ? wps.WpsApplication() : window.Application;
    const aPath = fixtureRoot + '/A/fixture.docx';
    const bPath = fixtureRoot + '/B/fixture.docx';
    const a = app.ActiveDocument;
    const original = side => 'Heading ' + side + '\rLeft ' + side + '\r\x07Right ' + side + '\r\x07\r\x07\r';
    check(app.Documents.Count === 1 && a.FullName === aPath && a.Saved && a.Content.Text === original('A'),
      '请只打开本次生成的 A/fixture.docx，保持文件未修改。');
    const scope = mask ? maskedScope(app) : window;
    const host = loadAdapter(scope, scope);
    const hasId = !!host.activeDocumentId();
    check(!mask || !hasId, 'DocID masking failed');
    const batch = {};
    const invoke = (method, params, context) => host.invoke('doc.' + method, params || {}, context);
    const scan = context => {
      const units = invoke('scanUnits', { body: true, tables: true, includeRuns: false }, context).units;
      check(units.length === 3 && units[2].text === 'Right A', 'Unexpected table scan');
      return units[2].id;
    };
    const write = (unitId, text) => invoke('applyTranslation', {
      unitId, payload: { translatedText: text, placement: 'replace' }
    });
    const reject = fn => {
      try { fn(); } catch (error) {
        if (/Active document changed/.test(error.message)) return;
        throw error;
      }
      throw new Error('Stale operation accepted');
    };
    async function active(path, count) {
      for (let i = 0; i < 100; i++) {
        await new Promise(resolve => setTimeout(resolve, 80));
        if (app.Documents.Count === count && app.ActiveDocument.FullName === path) return;
      }
      throw new Error('Unexpected active document');
    }
    check(invoke('checkWritable', {}, batch).ok, 'Fixture is read-only');
    const unitId = scan(batch);
    const rejectOld = () => {
      reject(() => write(unitId, 'Late'));
      reject(() => invoke('selectUnit', { unitId }));
      reject(() => invoke('checkWritable', { retryUnitId: unitId }));
      reject(() => invoke('beginUndoGroup', {}, batch));
    };
    const b = app.Documents.Open(bPath, false, false, false);
    await active(bPath, 2);
    rejectOld();
    check(app.ActiveDocument.FullName === bPath && a.Content.Text === original('A') &&
      b.Content.Text === original('B'), 'Cross-document change');
    a.Activate();
    await active(aPath, 2);
    check(invoke('selectUnit', { unitId }).ok && app.Selection.Text.startsWith('Right A'), 'Cannot locate in A');
    check(a.FullName === aPath && a.Saved && a.Content.Text === original('A'), 'A was edited');
    a.Close(0);
    await active(bPath, 1);
    const reopened = app.Documents.Open(aPath, false, false, false);
    await active(aPath, 2);
    rejectOld();
    check(reopened.Content.Text === original('A') && reopened.Saved, 'Unexpected change after reopen');
    check(write(scan(), 'Fresh').ok, 'Rescanned paragraph refused');
    check(reopened.Content.Text === original('A').replace('Right A', 'Fresh') &&
      b.Content.Text === original('B'), 'Unexpected write target');
    return '[PASS] ' + (mask ? 'Masked' : 'Native') + ' DocID=' + (hasId ? 'present' : 'absent') +
      '\n切换及重开时旧写入 0 段。重新扫描后只改了 A 的右侧单元格。请关闭两份文档，不保存。';
  }

  function run(mask) {
    if (busy) return;
    busy = true;
    exercise(mask).then(message => window.alert(message), error => window.alert('[FAIL] ' + error.message))
      .finally(() => { busy = false; });
  }
  window.TestNative = () => run(false);
  window.TestWithoutDocID = () => run(true);
})();
