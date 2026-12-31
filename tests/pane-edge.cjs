// Optional offline UI smoke test. Requires playwright-core and Microsoft Edge.
// Run node tests/pane-edge.cjs [path/to/built/core/ui/index.html].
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

async function check() {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  try {
    const errors = [];
    const page = await browser.newPage({ reducedMotion: 'reduce' });
    page.on('pageerror', e => errors.push(e.message));
    page.on('requestfailed', r => errors.push(r.url()));
    await page.route(/^https?:/, r => r.abort());
    const entry = process.argv[2] || path.join(__dirname, '../core/ui/index.html');
    await page.goto(pathToFileURL(entry).href);
    page.setDefaultTimeout(10000);
    await page.waitForFunction(() => document.querySelector('#selActiveProfile')?.options.length > 0);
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
    await page.click('#btnGoConfig');
    assert.equal(await page.evaluate(() => document.activeElement.id), 'selEditProfile');
    assert.deepEqual(errors, []);
    console.log('PASS: 40 pane/locale/width combinations, keyboard order, restore cancellation, Esc focus, offline resources');
  } finally {
    await browser.close();
  }
}
check().catch(e => { console.error(e); process.exitCode = 1; });
