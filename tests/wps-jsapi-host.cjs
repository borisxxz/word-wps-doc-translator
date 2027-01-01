// Driven by test_wps_jsapi_kit.py with the test.js emitted by the portable kit.
'use strict';
const assert = require('node:assert/strict');
const { readFileSync, writeFileSync } = require('node:fs');
const { after, test } = require('node:test');
const vm = require('node:vm');

const plugin = readFileSync(process.argv[2], 'utf8');
const verifiedModes = new Set();

function host(options = {}) {
  const messages = [], events = [], rejected = [], requests = [], docs = [];
  let active, generation = 0;
  const app = {
    Documents: {
      get Count() { return docs.length; },
      Open(path) {
        if (options.denyOpen) throw new Error('Private handle, failed to open ' + path);
        const side = path === pathFor('A') ? 'A' : 'B';
        assert.equal(path, pathFor(side));
        return open(side);
      }
    },
    get ActiveDocument() {
      if (options.fresh && active) return Object.create(active);
      return active;
    },
    get ActiveWindow() { return active && active.window; },
    Selection: {},
    ScreenUpdating: true,
    UndoRecord: {
      StartCustomRecord() { events.push('start'); },
      EndCustomRecord() { events.push('end'); }
    }
  };
  const sandbox = {
    wps: { WpsApplication: () => app },
    alert: message => messages.push(message),
    setTimeout: callback => setImmediate(callback),
    fetch() { events.push('request'); throw new Error('No network'); }
  };
  if (options.applicationOnly) {
    delete sandbox.wps;
    sandbox.Application = app;
  }
  if (options.noHost) delete sandbox.wps;
  sandbox.window = sandbox;
  vm.runInNewContext(plugin, sandbox, { filename: 'test.js' });
  // No writes alone would also pass if a probe stopped attempting stale calls.
  // Record the real adapter's rejections and which open document received them.
  const load = sandbox.loadAdapter;
  sandbox.loadAdapter = (...args) => {
    const host = load(...args);
    function record(method, call) {
      try { return call(); }
      catch (error) {
        if (/Active document changed/.test(error.message)) rejected.push(active.key + '/' + method);
        throw error;
      }
    }
    const { invoke, checkBatchRequest } = host;
    host.invoke = (method, params, batch) => {
      if (options.forgetSwitch && method === 'doc.applyTranslation' && active.key === 'A1' && batch) {
        // Simulate an implementation that only compares the active document
        // now and forgets it already rejected a reply in B.
        delete batch.documentError;
      }
      return record(method, () => invoke(method, params, batch));
    };
    host.checkBatchRequest = batch => {
      if (options.skipRequestCheck === active.key) return;
      return record('checkBatchRequest', () => checkBatchRequest(batch));
    };
    return host;
  };
  const create = sandbox.loadBridge;
  sandbox.loadBridge = (host, fetch) => create(host, (url, init) => {
    const body = url === 'https://proxy.invalid/' ? JSON.parse(init.body).body : init.body;
    requests.push([active.key, url, JSON.parse(body).text]);
    assert.doesNotMatch(init.body, /fixture\.docx|private-id|765432[12]/);
    if (options.editOnRequest === requests.length) active.Saved = false;
    return fetch(url, init);
  });
  const pathFor = side => sandbox.fixtureRoot + '/' + side + '/fixture.docx';
  const collection = items => ({ Count: items.length, Item: index => items[index - 1] });

  function open(side) {
    events.push('open ' + side);
    const instance = ++generation;
    let tracking = true;
    const doc = {
      key: side + instance,
      DocID: options.noId ? undefined : options.badId ? {} : 'private-id-' + (options.reuseId ? side : instance),
      get FullName() {
        if (!docs.includes(doc)) throw new Error('Closed');
        return options.foreign ? '/other/fixture.docx' : pathFor(side);
      },
      Saved: true, ReadOnly: !!options.readOnly, Bookmarks: { Count: 0 },
      get TrackRevisions() { return tracking; },
      set TrackRevisions(value) { tracking = value; },
      Activate() { active = doc; events.push('activate ' + side); },
      Close(save) {
        assert.equal(save, 0);
        assert.equal(doc.Saved, true);
        docs.splice(docs.indexOf(doc), 1);
        active = docs[0];
        events.push('close ' + side);
      }
    };
    // Same numeric window handle when A is reopened, but the old document is dead.
    doc.window = { Hwnd: side === 'A' ? 7654321 : 7654322, Document: doc, ScrollIntoView() {} };
    const win = options.noWindow ? {} : { ...doc.window };
    if (options.noHandle) win.Hwnd = 0;
    if (options.rounded) win.Hwnd = Number.MAX_SAFE_INTEGER + 1;
    if (options.wrongOwner) win.Document = { FullName: '/other/fixture.docx' };
    if (options.throws) Object.defineProperty(win, 'Hwnd', { get() { throw new Error('Private handle'); } });
    doc.ActiveWindow = win;
    const parts = ['Heading ' + side + '\r', 'Left ' + side + '\r\x07', 'Right ' + side + '\r\x07'];
    if (options.badFixture === side) parts[2] = 'Edited\r\x07';
    const paragraphs = parts.map((part, index) => ({
      Range: {
        Start: 0, End: part.length, StoryType: 1,
        Information: () => index > 0,
        get Text() { return parts[index].slice(this.Start, this.End); },
        set Text(text) {
          assert.equal(doc.TrackRevisions, false);
          assert.equal(app.ScreenUpdating, false);
          events.push('write ' + side + ' ' + index + ' ' + text);
          parts[index] = parts[index].slice(0, this.Start) + text + parts[index].slice(this.End);
          doc.Saved = false;
        },
        get Duplicate() { return Object.create(this); },
        SetRange(start, end) {
          this.Start = start; this.End = end;
          if (options.protectOnWrite) doc.ReadOnly = true;
        },
        MoveEnd() { this.End -= 2; },
        Select() {
          events.push('select ' + side);
          app.Selection.Text = this.Text;
          if (options.editOnSelect) doc.Saved = false;
        }
      }
    }));
    doc.Paragraphs = collection(paragraphs);
    doc.Tables = collection([{ Range: { Cells: collection(paragraphs.slice(1).map((p, i) => ({
      RowIndex: 1, ColumnIndex: i + 1, Range: { Paragraphs: collection([p]) }
    }))) } }]);
    doc.Content = { get Text() { return parts.join('') + '\r\x07\r'; } };
    docs.push(doc);
    active = doc;
    return doc;
  }

  if (!options.noHost) open('A');
  if (options.extra) open('B');
  return {
    events, rejected, requests,
    async run(mask) {
      const task = mask ? sandbox.TestWithoutDocID() : sandbox.TestNative();
      if (options.doubleClick) sandbox.TestNative();
      await task;
      assert.equal(messages.length, 1);
      assert.ok(docs.every(doc => doc.TrackRevisions));
      assert.ok(app.ScreenUpdating);
      assert.equal(events.filter(e => e === 'start').length, events.filter(e => e === 'end').length);
      assert.ok(!events.includes('request'), 'real fetch must never be used');
      assert.ok(!messages[0].includes(sandbox.fixtureRoot));
      assert.doesNotMatch(messages[0], /private-id|765432[12]|Right A|Private handle/);
      return messages[0];
    }
  };
}

for (const [name, options, mask, expected] of [
  ['native IDs without a document window handle', { noHandle: true, fresh: true }, false, 'Native DocID=present'],
  ['a recycled DocID when the original document has closed', { reuseId: true, fresh: true }, false, 'Native DocID=present'],
  ['the window.Application entry point alone', { applicationOnly: true }, false, 'Native DocID=present'],
  ['stable document without either ID or handle', { noId: true, noHandle: true }, false, 'Native DocID=absent'],
  ['fresh wrappers and a verified window', { noId: true, fresh: true }, false, 'Native DocID=absent'],
  ['masked IDs, reused handle and a second click', { doubleClick: true }, true, 'Masked DocID=absent']
]) {
  test('verifies document identity with ' + name, async () => {
    const fixture = host(options);
    const message = await fixture.run(mask);
    assert.ok(message.startsWith('[PASS] ' + expected), message);
    assert.match(message, /模拟请求 4 次，真实翻译服务请求 0 次/);
    assert.deepEqual(fixture.requests, [
      ['A1', 'https://service.invalid/', 'Heading A'],
      ['A1', 'https://service.invalid/', 'Left A'],
      ['A1', 'https://proxy.invalid/', 'Heading A'],
      ['A3', 'https://service.invalid/', 'Right A']
    ]);
    const stale = ['doc.applyTranslation', 'doc.selectUnit', 'doc.checkWritable', 'doc.beginUndoGroup'];
    assert.deepEqual(fixture.rejected, [
      ...stale.map(method => 'B2/' + method),
      'B2/doc.applyTranslation', 'B2/checkBatchRequest', 'A1/doc.applyTranslation',
      ...stale.map(method => 'A3/' + method),
      'A3/doc.applyTranslation', 'A3/checkBatchRequest', 'A3/checkBatchRequest'
    ]);
    assert.deepEqual(fixture.events, ['open A', 'open B', 'activate A', 'select A', 'close A',
      'open A', 'start', 'write A 2 Fresh', 'end']);
    verifiedModes.add(mask ? 'Masked' : 'Native');
  });
}

test('the kit detects a late write after returning to the original A', async () => {
  const fixture = host({ forgetSwitch: true });
  assert.match(await fixture.run(true), /^\[FAIL\] Masked[\s\S]*未按文档身份拦截/);
  assert.deepEqual(fixture.events.filter(e => e.startsWith('write ')), ['write A 1 Later']);
  assert.ok(!fixture.events.includes('close A'));
});

for (const [name, options, closed] of [
  ['an edit while the proxy retry is pending', { editOnRequest: 3 }, false],
  ['an edit after the last scan', { editOnRequest: 4 }, true],
  ['write protection during the final SetRange', { protectOnWrite: true }, true]
]) {
  test('stops without writing on ' + name, async () => {
    const fixture = host(options);
    assert.match(await fixture.run(false), /^\[FAIL\] Native/);
    assert.equal(fixture.events.includes('close A'), closed);
    assert.ok(!fixture.events.some(event => event.startsWith('write ')));
  });
}

for (const key of ['B2', 'A3']) {
  test('the kit detects an extra request even with no writes on ' + key, async () => {
    const fixture = host({ skipRequestCheck: key });
    assert.match(await fixture.run(false), /^\[FAIL\] Native[\s\S]*仍在发送旧批次的请求/);
    assert.equal(fixture.requests.at(-1)[0], key);
    assert.ok(!fixture.events.some(event => event.startsWith('write ')));
  });
}

for (const [name, options, status] of [
  ['missing document window', { noWindow: true }, 'absent'],
  ['zero handle', { noHandle: true }, 'absent'],
  ['inexact numeric handle', { rounded: true }, 'invalid'],
  ['unreadable handle', { throws: true }, 'unreadable'],
  ['wrong owner', { wrongOwner: true }, 'owner-mismatch']
]) {
  test('reports an incomplete run with ' + name + ' despite an application handle', async () => {
    const fixture = host(options);
    const message = await fixture.run(true);
    assert.match(message, /^\[BLOCKED\] Masked DocID=absent/);
    assert.ok(message.includes('Hwnd(doc/app)=' + status + '/number'), message);
    assert.deepEqual(fixture.events, ['open A']);
    assert.deepEqual(fixture.requests, []);
    assert.deepEqual(fixture.rejected, ['A1/doc.checkWritable']);
  });
}

test('native wrappers without usable identifiers stop before opening B', async () => {
  const fixture = host({ fresh: true, badId: true, noHandle: true });
  assert.match(await fixture.run(false), /^\[BLOCKED\] Native DocID=absent/);
  assert.deepEqual(fixture.events, ['open A']);
  assert.deepEqual(fixture.requests, []);
  assert.deepEqual(fixture.rejected, ['A1/doc.checkWritable']);
});

test('explains a missing WPS interface separately from a wrong document', async () => {
  const fixture = host({ noHost: true });
  assert.match(await fixture.run(false), /^\[FAIL\] Native[\s\S]*未检测到 WPS 文字接口/);
  assert.deepEqual(fixture.events, []);
});

for (const [name, options, events] of [
  ['an extra open document', { extra: true }, ['open A', 'open B']],
  ['a same-name document outside the lab', { foreign: true }, ['open A']],
  ['a read-only document', { readOnly: true }, ['open A']],
  ['an exception containing a private path', { denyOpen: true }, ['open A']],
  ['edited A', { badFixture: 'A' }, ['open A']],
  ['edited B', { badFixture: 'B' }, ['open A', 'open B']],
  ['a new unsaved change before closing A', { editOnSelect: true }, ['open A', 'open B', 'activate A', 'select A']]
]) {
  test('stops without writing or closing on ' + name, async () => {
    const fixture = host(options);
    assert.match(await fixture.run(false), /^\[FAIL\] Native/);
    assert.deepEqual(fixture.events, events);
  });
}

// Exercise the adapter from the generated plugin. Both open documents and
// the disposable export copy live in memory. SaveAs only records arguments.
function documentActions(change, { layout, fresh, masked } = {}) {
  const events = [], saved = [];
  let copy;
  function book(side, blank = false) {
    const orig = 'Source ' + side, tr = 'Target ' + side;
    const above = change === 'above';
    const mixed = side === 'A' && layout;
    const doc = {
      DocID: masked ? undefined : side, FullName: '/' + side + '/fixture.docx', TrackRevisions: true,
      View: { ShowAll: true, ShowHiddenText: true }, ReadOnly: change === 'read-only',
      Close(save) {
        events.push(['close', doc === copy ? 'copy' : side, save]);
        if (active === doc) active = a;
      },
      SaveAs(path, format) {
        if (mixed) {
          assert.equal(doc.Bookmarks.Item(1).Name, 'Keep');
          assert.ok(doc.fonts.every(font => font.Hidden === 0));
          assert.equal(doc.TrackRevisions, false);
        }
        saved.push([path, format, doc.text, doc.Bookmarks.Count]);
      },
      SaveAs2(path, format) {
        if (change === 'save failed') throw Error('save failed');
        if (change === 'switch on save') app.ActiveDocument = b;
        if (change === 'save changed name') doc.FullName = path;
        if (['switch on save', 'save changed name'].includes(change)) throw Error('SaveAs2 unavailable');
        this.SaveAs(path, format);
      }
    };
    doc.ActiveWindow = { Document: doc, Hwnd: blank ? 103 : side === 'A' ? 101 : 102 };
    function populate(text) {
      doc.text = text;
      doc.fonts = [];
      const marks = [];
      doc.Bookmarks = {
        ShowHidden: false,
        get Count() {
          if (change === 'bookmark' && doc === a) app.ActiveDocument = b;
          if (change === 'copy bookmark' && doc === copy) app.ActiveDocument = b;
          return marks.length;
        },
        Item: key => typeof key === 'number' ? marks[key - 1] : marks.find(m => m.Name === key),
        Exists: key => marks.some(m => m.Name === key)
      };
      const add = (name, value, includeBreak) => {
        const start = text.indexOf(value);
        assert.notEqual(start, -1, name);
        const font = { Hidden: name === 'Keep' ? 0 : 1 };
        doc.fonts.push(font);
        const range = {
          Start: start, End: start + value.length + (includeBreak ? 1 : 0), StoryType: 1,
          get StoryLength() {
            if (change === 'without length' || change === 'partial without length') throw Error('StoryLength unavailable');
            return doc.text.length;
          },
          get Font() {
            if (change === 'font') app.ActiveDocument = b;
            if (change === 'protected') doc.ReadOnly = true;
            return font;
          },
          get Duplicate() {
            if (doc === copy && change === 'probe failed') throw Error('probe failed');
            return Object.create(this);
          },
          SetRange(s, e) { this.Start = s; this.End = e; },
          get Text() { return doc.text.slice(this.Start, this.End); },
          set Text(value) {
            if (change === 'delete failed') throw Error('delete failed');
            if (change === 'ignored deletion') return;
            if (change === 'partial deletion' || change === 'partial without length') value = 'S';
            if (change === 'excess deletion') this.End++;
            doc.text = doc.text.slice(0, this.Start) + value + doc.text.slice(this.End);
            this.End = this.Start + value.length;
            if (change === 'after deletion') app.ActiveDocument = b;
          }
        };
        const mark = { Name: name, Range: range, Delete() {
          if (change === 'cleanup failed') throw Error('cleanup failed');
          marks.splice(marks.indexOf(mark), 1);
        } };
        marks.push(mark);
        return font;
      };
      if (!text || (doc === copy && change === 'lost bookmarks')) return;
      if (mixed) {
        for (const part of mixed.parts) add(part.name, part.text, part.break);
        marks.reverse(); // Enumeration order is independent of document position.
        return;
      }
      doc.orig = add('_DT_ORIG_1', orig, !above);
      if (change !== 'orphan') doc.tr = add('_DT_TR_1', tr, above);
      if (change === 'user bookmark') marks.push({ Name: 'Keep', Range: { Start: 0, End: 4 } });
    }
    populate(blank ? '' : mixed ? mixed.text : 'Keep\r' + (above ? tr + '\r' + orig : orig + '\r' + tr) + '\r\x07');
    doc.Content = {
      get FormattedText() { return doc.text; },
      set FormattedText(text) {
        if (change === 'copy failed') throw Error('copy failed');
        populate(text);
      },
      InsertXML(text) {
        if (change === 'legacy') throw Error('InsertXML unavailable');
        populate(text);
      }
    };
    Object.defineProperty(doc, 'WordOpenXML', { get() {
      if (change === 'read source') app.ActiveDocument = b;
      return change === 'copy failed' ? '' : doc.text;
    } });
    return doc;
  }
  const a = book('A'), b = book('B');
  let active = a;
  if (change === 'wrong window') a.ActiveWindow.Document = b;
  if (change === 'unsaved') a.FullName = a.Name = 'Document1';
  const app = {
    get ActiveDocument() { return fresh ? new Proxy(active, {}) : active; },
    set ActiveDocument(value) { active = value; },
    ScreenUpdating: true,
    get ActiveWindow() { return app.ActiveDocument; },
    UndoRecord: {
      StartCustomRecord() { events.push('start'); if (change === 'undo') app.ActiveDocument = b; },
      EndCustomRecord() { events.push('end'); }
    },
    Documents: {
      get Count() { return copy ? 3 : 2; },
      Add(...args) {
        events.push('add');
        if (change === 'legacy' && args.length) throw Error('Hidden Add unavailable');
        if (change === 'add switch') { app.ActiveDocument = b; throw Error('Add interrupted'); }
        if (change === 'returns source') return a;
        if (change === 'returns B') return b;
        copy = book('A', true);
        if (!masked) copy.DocID = 'new';
        copy.FullName = 'Document1';
        copy.ReadOnly = false;
        if (change === 'lost window') a.ActiveWindow.Hwnd = 0;
        if (change === 'legacy') delete copy.SaveAs2;
        if (change === 'tracking') Object.defineProperty(copy, 'TrackRevisions', { get: () => true });
        if (change === 'active copy') app.ActiveDocument = copy;
        if (change === 'switch on add') app.ActiveDocument = b;
        return copy;
      }
    }
  };
  const scope = { Application: app };
  scope.window = scope;
  vm.runInNewContext(plugin, scope, { filename: 'test.js' });
  const host = scope.loadAdapter(scope, scope);
  return { a, b, app, events, saved, host };
}

for (const change of ['source', 'target', 'bilingual', 'undo', 'bookmark', 'font', 'protected']) {
  test('WPS view, ' + change, () => {
    const { a, b, app, events, host } = documentActions(change);
    const ok = ['source', 'target', 'bilingual'].includes(change);
    const view = () => host.invoke('doc.setViewMode', { mode: ok ? change : 'bilingual' });
    if (ok) {
      assert.equal(view().mode, change);
      assert.equal(a.orig.Hidden, change === 'target' ? 1 : 0);
      assert.equal(a.tr.Hidden, change === 'source' ? 1 : 0);
      assert.deepEqual(a.View, { ShowAll: change === 'bilingual', ShowHiddenText: false });
    } else {
      assert.throws(view, change === 'protected' ? /Read-Only/ : /Active document changed/);
      assert.equal(a.orig.Hidden, 1);
      assert.equal(a.tr.Hidden, 1);
      assert.ok(a.View.ShowAll && a.View.ShowHiddenText);
    }
    assert.deepEqual(events, ['start', 'end']);
    assert.ok(a.TrackRevisions && b.TrackRevisions && app.ScreenUpdating && !a.Bookmarks.ShowHidden);
    assert.ok(b.View.ShowAll && b.View.ShowHiddenText && b.orig.Hidden && b.tr.Hidden);
  });
}

for (const [change, error] of [
  ['target'], ['above'], ['bilingual'], ['active copy'], ['read-only'], ['legacy'],
  ['bookmark', /Active document changed/], ['read source', /Active document changed/],
  ['add switch', /Active document changed/], ['switch on add', /Active document changed/],
  ['returns source', /separate copy/], ['returns B', /separate copy/],
  ['copy bookmark', /Active document changed/], ['after deletion', /Active document changed/],
  ['switch on save', /SaveAs2 unavailable/], ['save changed name', /SaveAs2 unavailable/],
  ['copy failed', /copy failed/], ['probe failed', /probe failed/],
  ['delete failed', /delete failed/], ['cleanup failed', /cleanup failed/],
  ['lost bookmarks', /bookmarks/], ['orphan', /bookmarks/], ['tracking', /tracking changes/],
  ['save failed', /save failed/], ['unsaved', /save the document first/],
  ['ignored deletion', /not removed/], ['partial deletion', /not removed/], ['excess deletion', /not removed/],
  ['without length'], ['partial without length', /not removed/], ['user bookmark']
]) {
  test('WPS export, ' + change, () => {
    const { a, b, host, events, saved } = documentActions(change);
    const original = a.text, other = b.text;
    const bilingual = change === 'bilingual';
    const run = () => host.invoke('doc.exportCopy', { mode: bilingual ? 'bilingual' : 'target' });
    if (error) {
      assert.throws(run, error);
      assert.deepEqual(saved, []);
    } else {
      const path = '/A/fixture_' + (bilingual ? '双语对照' : '译文') + '.docx';
      assert.equal(run().path, path);
      assert.deepEqual(saved, [[path, 16, bilingual ? original : 'Keep\rTarget A\r\x07', change === 'user bookmark' ? 1 : 0]]);
    }
    if (['bookmark', 'read source', 'orphan', 'unsaved'].includes(change)) assert.deepEqual(events, []);
    else if (['returns source', 'returns B', 'add switch'].includes(change)) assert.deepEqual(events, ['add']);
    else assert.deepEqual(events, [...(change === 'legacy' ? ['add'] : []), 'add', ['close', 'copy', false]]);
    assert.equal(a.text, original);
    assert.equal(b.text, other);
    assert.ok(a.TrackRevisions && b.TrackRevisions && !a.Bookmarks.ShowHidden && !b.Bookmarks.ShowHidden);
    assert.ok(a.orig.Hidden && b.orig.Hidden);
  });
}

// Four independently ordered pairs, an unrelated user bookmark and either a
// paragraph or cell ending. No Office file or application is touched.
function mixedLayout(mask, cell) {
  const parts = [{ name: 'Keep', text: 'Keep' }];
  const targets = ['Keep'];
  for (let i = 0; i < 4; i++) {
    const orig = { name: '_DT_ORIG_' + i, text: 'S' + i + '中' };
    const tr = { name: '_DT_TR_' + i, text: 'T' + i + '🌸' };
    parts.push(...(mask & (1 << i) ? [tr, orig] : [orig, tr]));
    targets.push(tr.text);
  }
  for (const part of parts) part.break = part.name !== 'Keep' && !(cell && part === parts.at(-1));
  const end = cell ? '\r\x07' : '\r';
  return { parts, text: parts.map(p => p.text).join('\r') + end, target: targets.join('\r') + end };
}

let verifiedLayouts = 0;
for (const cell of [false, true]) {
  for (const active of [false, true]) {
    for (const mode of ['target', 'bilingual']) {
      const identity = active ? 'active copy with DocID' : 'hidden copy without DocID';
      test('WPS mixed ' + mode + ', ' + (cell ? 'cell' : 'body') + ', ' + identity, () => {
        for (let mask = 0; mask < 16; mask++) {
          const layout = mixedLayout(mask, cell);
          const { a, b, app, events, saved, host } = documentActions(active ? 'active copy' : 'target',
            { layout, fresh: true, masked: !active });
          const other = b.text;
          for (const view of ['bilingual', 'target', 'source']) {
            assert.equal(host.invoke('doc.setViewMode', { mode: view }).mode, view);
            for (const part of layout.parts) {
              const hidden = (view === 'source' && part.name.startsWith('_DT_TR_')) ||
                (view === 'target' && part.name.startsWith('_DT_ORIG_'));
              assert.equal(a.Bookmarks.Item(part.name).Range.Font.Hidden, Number(hidden), part.name);
            }
          }
          const before = a.fonts.map(font => font.Hidden);
          const result = host.invoke('doc.exportCopy', { mode });
          assert.equal(result.path, '/A/fixture_' + (mode === 'target' ? '译文' : '双语对照') + '.docx');
          assert.deepEqual(saved, [[result.path, 16, mode === 'target' ? layout.target : layout.text, 1]], 'mask ' + mask);
          assert.deepEqual(events, ['start', 'end', 'start', 'end', 'start', 'end', 'add', ['close', 'copy', false]]);
          assert.equal(app.ActiveDocument.FullName, a.FullName);
          assert.equal(a.text, layout.text);
          assert.equal(a.Bookmarks.Count, 9);
          assert.deepEqual(a.fonts.map(font => font.Hidden), before);
          assert.ok(a.TrackRevisions && b.TrackRevisions && !a.Bookmarks.ShowHidden && app.ScreenUpdating);
          assert.equal(b.text, other);
          verifiedLayouts++;
        }
      });
    }
  }
}

for (const change of ['wrong window', 'lost window', 'active copy']) {
  test('WPS fresh wrappers without DocID refuse an unverifiable ' + change, () => {
    const { a, b, events, saved, host } = documentActions(change, { fresh: true, masked: true });
    const before = [a.text, b.text];
    assert.throws(() => host.invoke('doc.exportCopy', { mode: 'target' }), /Active document changed/);
    assert.deepEqual(saved, []);
    assert.deepEqual(events, change === 'wrong window' ? [] : ['add', ['close', 'copy', false]]);
    assert.deepEqual([a.text, b.text], before);
    assert.ok(a.TrackRevisions && b.TrackRevisions && !a.Bookmarks.ShowHidden);
  });
}

// A truncated mock or a skipped test suite can exit zero without testing WPS.
after(() => {
  assert.deepEqual(verifiedModes, new Set(['Native', 'Masked']));
  assert.equal(verifiedLayouts, 128);
  if (process.argv[3]) writeFileSync(process.argv[3], 'verified', { flag: 'wx' });
});
