// Optional offline UI smoke test. Requires playwright-core and Microsoft Edge.
// Run node tests/pane-edge.cjs [path/to/built/core/ui/index.html].
const { chromium } = require('playwright-core');
const assert = require('node:assert/strict');
const path = require('node:path');
const { pathToFileURL } = require('node:url');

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
      for (const width of [390, 320, 270]) {
        await page.setViewportSize({ width, height: 760 });
        await page.emulateMedia({ colorScheme: width === 320 ? 'dark' : 'light' });
        await active.focus();
        await page.keyboard.press('Home');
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
    await page.click('#btnGoConfig');
    assert.equal(await page.evaluate(() => document.activeElement.id), 'selEditProfile');
    assert.deepEqual(errors, []);
    console.log('PASS: 24 pane/locale/width combinations, keyboard focus, offline resources');
  } finally {
    await browser.close();
  }
}
check().catch(e => { console.error(e); process.exitCode = 1; });
