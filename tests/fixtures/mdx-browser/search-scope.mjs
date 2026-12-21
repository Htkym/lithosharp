import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import {browserType} from './browser.mjs';
const client = await readFile(new URL('../../../src/LithoSharp/Search/client.mjs', import.meta.url), 'utf8');
const index = {
  terms: {'csv':[3,4,4,4,4], '登録':[3,4,4,4,4]},
  entries: [
    ['/book/guide.html#csv','Guide','CSV登録','<script>alert(1)</script>'],
    ['/book/api.html#load','API','Load','Import CSV'],
    ['/other-site/secret','Outside','','Outside the active site'],
    ['javascript:alert(1)','Invalid','','Bad protocol'],
    ['https://elsewhere.test/book/external','Offsite','','Another origin']
  ]
};
const browser = await browserType.launch();
try {
  const page = await browser.newPage();
  const errors = [];
  let requests = 0;
  page.on('pageerror', error => errors.push(error.message));
  await page.route('https://fixture.test/book/**', route => {
    if (route.request().url().endsWith('/search-index.json')) {
      requests++;
      return route.fulfill({json:index});
    }
    return route.fulfill({contentType:'text/html',body:`<!doctype html><html lang="ja"><meta charset="utf-8"><body>
      <form data-site-autocomplete data-index="/book/search-index.json" action="/book/search.html">
      <input type="search" name="q"><div data-autocomplete-panel hidden><p role="status"></p><div data-results></div></div>
      </form><h2 id="load">Load</h2><h2 id="csv">CSV登録</h2><script>${client}</script></body></html>`});
  });
  await page.goto('https://fixture.test/book/');
  assert.equal(requests, 0);
  const field = page.getByRole('combobox');
  await page.keyboard.press('Control+k');
  assert.ok(await field.evaluate(el => document.activeElement === el));
  await field.press('Enter');
  assert.equal(page.url(), 'https://fixture.test/book/');
  await field.evaluate(input => {
    input.dispatchEvent(new CompositionEvent('compositionstart', {bubbles:true}));
    input.value = 'ＣＳＶ登録';
    input.dispatchEvent(new InputEvent('input', {isComposing:true, bubbles:true}));
  });
  await field.press('Enter');
  assert.equal(page.url(), 'https://fixture.test/book/');
  await field.evaluate(input => {
    input.dispatchEvent(new CompositionEvent('compositionend', {bubbles:true}));
    input.form.requestSubmit();
  });
  assert.equal(page.url(), 'https://fixture.test/book/');
  const links = page.getByRole('option');
  await links.first().waitFor();
  assert.deepEqual(await links.evaluateAll(items => items.map(a => a.getAttribute('href'))),
    ['https://fixture.test/book/guide.html#csv','https://fixture.test/book/api.html#load']);
  assert.equal(await page.locator('[data-results] script').count(), 0);
  assert.ok((await links.first().innerText()).includes('<script>alert(1)</script>'));
  await field.press('Escape');
  assert.equal(await field.getAttribute('aria-expanded'), 'false');
  await field.fill('CSV登録');
  await links.first().waitFor();
  assert.equal(requests, 1);
  await field.press('ArrowDown');
  assert.equal(await links.last().getAttribute('aria-selected'), 'true');
  await field.press('Enter');
  await page.waitForURL('https://fixture.test/book/api.html#load');
  assert.deepEqual(errors, []);
  console.log('Search passed for Japanese composition, keyboard, base path, safe excerpts and cache reuse');
} finally { await browser.close(); }
