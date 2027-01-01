// Optional offline UI smoke test. Requires playwright-core and Microsoft Edge.
// Run node tests/pane-edge.cjs [path/to/built/taskpane.html].
const { chromium } = require('playwright-core');
const assert = require('node:assert/strict');
const path = require('node:path');
const { pathToFileURL } = require('node:url');

async function checkTranslationKeys(page, lang) {
  const ids = [
    'btnLangToggle', 'tab-translate', 'btnGoConfig', 'selActiveProfile',
    'selSrcLang', 'btnSwapLang', 'selTgtLang', 'btnTranslateAll', 'btnTranslateSel',
    'btnViewBilingual', 'btnViewSource', 'btnViewTarget', 'btnExportTarget', 'btnExportBilingual', 'btnRestore'
  ];
  await page.keyboard.press('Shift+Tab'); // active translation tab -> language toggle
  for (const id of ids) {
    if (id !== ids[0]) await page.keyboard.press('Tab');
    const focus = await page.evaluate(() => {
      const el = document.activeElement;
      const rect = el.getBoundingClientRect();
      const viewport = el.closest('.panel-scroll')?.getBoundingClientRect() || { top: 0, bottom: innerHeight };
      return { id: el.id, visible: el.matches(':focus-visible') && rect.top >= viewport.top - 1 && rect.bottom <= viewport.bottom + 1 };
    });
    assert.deepEqual(focus, { id, visible: true }, lang + ' keyboard focus on ' + id);
  }
  const dialog = page.waitForEvent('dialog');
  const enter = page.keyboard.press('Enter');
  const confirm = await dialog;
  await confirm.dismiss();
  await enter;
  assert.equal(confirm.type(), 'confirm');
  assert.match(await page.locator('#statusText').textContent(), /已取消还原|Restoration cancelled/);
  assert.equal(await page.evaluate(() => document.activeElement.id), 'btnRestore');
  await page.keyboard.press('Shift+Tab');
  assert.equal(await page.evaluate(() => document.activeElement.id), 'btnExportBilingual');
}

async function checkAbortFocus(page) {
  await page.evaluate(() => {
    const range = { Text: 'Example text', Start: 0, End: 12, StoryType: 1, get Duplicate() { return this; } };
    window.Application = {
      ActiveDocument: { DocID: 1, Name: 'fixture.docx', Bookmarks: { Count: 0 } },
      Selection: { Paragraphs: { Count: 1, Item: () => ({ Range: range }) } }
    };
    document.getElementById('chkPreserveInline').checked = false;
    window.pendingRequests = [];
    window.fetch = (url, opts) => new Promise(resolve => {
      window.pendingRequests.push({
        signal: opts.signal,
        reply: () => resolve(new Response(JSON.stringify([{ translations: [{ text: 'Late' }] }])))
      });
    });
  });
  for (const move of [false, true]) {
    await page.locator('#btnTranslateSel').press('Enter');
    await page.waitForFunction(() => window.pendingRequests.length > 0);
    assert.equal(await page.evaluate(() => document.activeElement.id), 'btnAbort');
    if (move) await page.keyboard.press('Tab');
    await page.keyboard.press('Escape');
    const cancelled = await page.evaluate(() => {
      const requests = window.pendingRequests.splice(0);
      requests.forEach(r => r.reply());
      return requests.every(r => r.signal.aborted);
    });
    assert.equal(cancelled, true);
    await page.waitForFunction(() => !document.getElementById('btnTranslateSel').disabled);
    assert.equal(await page.evaluate(() => document.activeElement.id), move ? 'btnViewBilingual' : 'btnTranslateSel');
  }
}

async function checkPendingSelection(page, entry) {
  // The source page normally runs in demo mode. The built task pane must
  // load its own adapter, so a packaging omission is a test failure.
  if (path.basename(entry) === 'index.html') {
    await page.addInitScript({ path: path.join(__dirname, '../wps-js/wps-translate-adapter.js') });
    await page.reload();
  }
  await page.waitForFunction(() => document.querySelector('#selActiveProfile')?.options.length > 0);
  assert.equal(await page.locator('#hostBadge').textContent(), 'WPS JSAPI');
  assert.equal(await page.locator('#cfgProxyToken').getAttribute('placeholder'), 'PROXY_TOKEN');
  await page.setViewportSize({ width: 460, height: 760 });
  for (const proxy of [false, true]) {
    await page.evaluate(useProxy => {
      const requests = [], writes = [];
      const paragraphs = ['First paragraph', 'Second paragraph', 'Third paragraph'].map(source => ({
        Range: {
          Start: 0, End: source.length, StoryType: 1,
          get Text() { return source; },
          set Text(value) { writes.push([window.Application.ActiveDocument.DocID, source, value.trim()]); },
          get Duplicate() { return Object.create(this); },
          SetRange(start, end) { this.Start = start; this.End = end; }
        }
      }));
      const original = { DocID: 1, FullName: '/A/fixture.docx', Bookmarks: { Count: 0 } };
      window.Application = {
        ActiveDocument: original,
        Selection: { Paragraphs: { Count: paragraphs.length, Item: index => paragraphs[index - 1] } }
      };
      window.probe = { requests, writes, original };
      document.getElementById('chkPreserveInline').checked = false;
      document.getElementById('inpConcurrency').value = '1';
      document.getElementById('cfgCorsProxy').value = useProxy ? 'https://proxy.invalid/' : '';
      document.getElementById('cfgProxyToken').value = 'fixture-token';
      window.fetch = async (url, opts) => {
        const proxied = url === 'https://proxy.invalid/';
        requests.push({ proxied, token: opts.headers['X-Proxy-Token'] || '' });
        if (requests.length === 1) await new Promise(resolve => { window.probe.reply = resolve; });
        const body = JSON.stringify([{ translations: [{ text: 'Translated' }] }]);
        return new Response(proxied ? JSON.stringify({ status: 200, body }) : body);
      };
    }, proxy);
    await page.locator('#btnTranslateSel').press('Enter');
    await page.waitForFunction(() => window.probe.reply);
    await page.evaluate(reopen => {
      window.Application.ActiveDocument = { DocID: 2, FullName: reopen ? '/A/fixture.docx' : '/B/fixture.docx' };
      window.probe.reply();
    }, proxy);
    await page.waitForFunction(() => !document.getElementById('btnTranslateSel').disabled);
    const failed = page.locator('#failedLogBox .fail-item');
    const expected = { proxied: proxy, token: proxy ? 'fixture-token' : '' };
    assert.equal(await failed.count(), 3);
    assert.deepEqual(await page.evaluate(() => window.probe.requests), [expected]);
    assert.deepEqual(await page.evaluate(() => window.probe.writes), []);
    await page.locator('#btnRetryFailed').press('Enter');
    await page.waitForFunction(() => !document.getElementById('btnTranslateSel').disabled);
    assert.equal(await failed.count(), 3);
    assert.deepEqual(await page.evaluate(() => window.probe.requests), [expected]);
    if (proxy) continue; // The original was closed. Its old selection must remain unavailable.
    await page.evaluate(() => { window.Application.ActiveDocument = window.probe.original; });
    await page.locator('#btnRetryFailed').press('Enter');
    await page.waitForFunction(() => !document.getElementById('btnTranslateSel').disabled);
    assert.equal(await failed.count(), 0);
    assert.deepEqual(await page.evaluate(() => window.probe.requests), Array(4).fill(expected));
    assert.deepEqual(await page.evaluate(() => window.probe.writes),
      ['First paragraph', 'Second paragraph', 'Third paragraph'].map(source => [1, source, 'Translated']));
    assert.equal(await page.evaluate(() => document.activeElement.id), 'btnTranslateAll');
  }
}

async function checkConfirmationTarget(page) {
  for (const action of ['btnTranslateSel', 'btnRestore']) {
    await page.evaluate(() => {
      const original = { DocID: 1, FullName: '/A/fixture.docx', Bookmarks: { Count: 0 } };
      const events = window.guardEvents = [];
      window.Application = {
        ActiveDocument: original,
        get Selection() { events.push('selection'); return { Paragraphs: { Count: 0 } }; },
        UndoRecord: { StartCustomRecord() { events.push('start'); }, EndCustomRecord() { events.push('end'); } }
      };
      document.getElementById('selPlacement').value = 'replace';
      const confirm = window.confirm;
      window.confirm = () => {
        window.confirm = confirm;
        events.push('confirm');
        window.Application.ActiveDocument = { ...original, DocID: 2 };
        return true;
      };
      window.fetch = () => { events.push('request'); throw Error('Unexpected provider request'); };
    });
    await page.locator('#' + action).press('Enter');
    await page.waitForFunction(() => !document.getElementById('btnTranslateSel').disabled);
    assert.deepEqual(await page.evaluate(() => window.guardEvents), ['confirm']);
    assert.match(await page.locator('#statusText').textContent(), /Active document changed/);
  }
}

async function checkDeferredActions(page) {
  for (const button of ['btnViewBilingual', 'btnViewSource', 'btnViewTarget', 'btnExportTarget', 'btnExportBilingual']) {
    const result = await page.evaluate(async id => {
      const view = { ShowAll: true, ShowHiddenText: true };
      let copies = 0;
      const original = { DocID: 1, FullName: '/A/fixture.docx', Bookmarks: { Count: 0 } };
      const app = window.Application = {
        ActiveDocument: original, ActiveWindow: { View: view },
        Documents: { Add() { copies++; throw Error('Unexpected copy'); } }
      };
      const status = document.getElementById('statusText');
      status.textContent = '';
      // The bridge invokes the adapter in a microtask. Activate the reopened
      // file in the same event turn, before that deferred call.
      document.getElementById(id).click();
      app.ActiveDocument = { ...original, DocID: 2 };
      await new Promise(resolve => setTimeout(resolve, 0));
      return { status: status.textContent, copies, view };
    }, button);
    assert.match(result.status, /Active document changed/, button);
    assert.deepEqual(result.view, { ShowAll: true, ShowHiddenText: true }, button);
    assert.equal(result.copies, 0, button);
  }
}

async function check() {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  try {
    const errors = [];
    const page = await browser.newPage({ reducedMotion: 'reduce', offline: true });
    page.on('pageerror', e => errors.push(e.message));
    page.on('requestfailed', r => errors.push(r.url()));
    await page.route(/^https?:/, r => r.abort());
    const entry = process.argv[2] || path.join(__dirname, '../core/ui/index.html');
    await page.goto(pathToFileURL(entry).href);
    page.setDefaultTimeout(10000);
    await page.waitForFunction(() => document.querySelector('#selActiveProfile')?.options.length > 0);
    // The packaged WPS pane now captures the active document before asking
    // for confirmation. Give the cancellation checks a synthetic document.
    await page.evaluate(() => { window.Application = { ActiveDocument: { DocID: 1, Name: 'fixture.docx' } }; });
    const active = page.locator('[role=tab][aria-selected=true]');
    for (const lang of ['zh-CN', 'en-US']) {
      if (lang === 'en-US') await page.click('#btnLangToggle');
      assert.equal(await page.locator('html').getAttribute('lang'), lang);
      for (const width of [540, 460, 390, 320, 270]) {
        await page.setViewportSize({ width, height: width === 270 ? 460 : 760 });
        await page.emulateMedia({ colorScheme: width === 320 ? 'dark' : 'light', forcedColors: width === 270 ? 'active' : 'none' });
        await active.focus();
        await page.keyboard.press('Home');
        await checkTranslationKeys(page, lang);
        await active.focus();
        for (const tab of ['translate', 'helper', 'engines', 'glossary']) {
          assert.equal(await active.getAttribute('data-tab'), tab);
          assert.equal(await active.evaluate(el => el === document.activeElement), true);
          assert.equal(await page.locator('.tab-pane.active').getAttribute('id'), 'pane-' + tab);
          await page.locator('.tab-pane.active details').evaluateAll(els => els.forEach(el => el.open = true));
          const overflow = await page.locator('.app-shell,.panel-scroll,.tabs,.tab-pane.active,.card,.grid-2,.grid-3,button')
            .evaluateAll(els => els.filter(el => el.clientWidth && el.scrollWidth > el.clientWidth + 2)
              .map(el => el.id || el.className));
          assert.deepEqual(overflow, [], `${lang} ${width} ${tab} overflow: ${overflow.join(', ')}`);
          await page.keyboard.press('ArrowRight');
        }
        await page.keyboard.press('ArrowLeft');
        assert.equal(await active.getAttribute('data-tab'), 'glossary');
        await page.keyboard.press('Home');
        await page.keyboard.press('End');
        assert.equal(await active.getAttribute('data-tab'), 'glossary');
        await page.keyboard.press('Home');
      }
    }
    await checkAbortFocus(page);
    await checkPendingSelection(page, entry);
    await checkConfirmationTarget(page);
    await checkDeferredActions(page);
    await page.click('#btnGoConfig');
    assert.equal(await page.evaluate(() => document.activeElement.id), 'selEditProfile');
    assert.deepEqual(errors, []);
    console.log('PASS: 40 pane/locale/width combinations, keyboard, restore cancellation, Esc focus, pending WPS requests, proxy, manual retry, document switch during confirmation and five deferred view/export actions offline');
  } finally {
    await browser.close();
  }
}
check().catch(e => { console.error(e); process.exitCode = 1; });
