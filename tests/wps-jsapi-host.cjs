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

// A truncated mock or a skipped test suite can exit zero without testing WPS.
after(() => {
  assert.deepEqual(verifiedModes, new Set(['Native', 'Masked']));
  if (process.argv[3]) writeFileSync(process.argv[3], 'verified', { flag: 'wx' });
});
