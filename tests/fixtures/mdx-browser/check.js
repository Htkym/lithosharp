import assert from 'node:assert/strict';

export async function noJavaScript(page, origin) {
  await page.goto(origin + '/guide/interactive/');
  assert.ok(await page.getByText('日本語の本文', {exact: true}).isVisible(), 'No-JS tab content is hidden');
  assert.equal(await page.locator('.mdx-tabs [role=tablist]:visible').count(), 0);
  assert.ok(await page.getByRole('button', {name: 'Count 3', exact: true}).isVisible());
  await page.getByRole('link', {name: 'Return to static documentation'}).click();
  await page.waitForURL(origin + '/guide/static/');
  await page.getByRole('link', {name: 'Open the island example'}).click();
  await page.waitForURL(origin + '/guide/islands/');
  assert.deepEqual(await page.locator('[data-island] button').allTextContents(),
    ['Count 10','Count 20','Count 30','Count 40','Count 50']);
  await page.goto(origin + '/guide/live/');
  assert.ok(await page.getByText('A counter starts at one. Run to try it.').isVisible());
  assert.match(await page.locator('.mdx-mermaid pre code').innerText(), /Isolated frame/);
  return {panels: 'visible', ordinaryLinks: 'passed', serverRenderedIslands: 5};
}

export async function check(page, origin) {
  const path = new URL(origin).pathname;
  const failures = [];
  page.on('console', message => {
    if (message.type() === 'error' && !message.text().includes('404')) failures.push(message.text());
  });
  page.on('response', response => {
    const url = new URL(response.url());
    if (url.pathname === '/favicon.ico') return;
    if (!response.ok() || !url.pathname.startsWith(path + '/')) failures.push(response.status() + ' ' + url.href);
  });
  await page.addInitScript(() => {
    globalThis.ready = new Set();
    document.addEventListener('lithosharp:hydrated', event => ready.add(event.detail.id));
    document.addEventListener('lithosharp:before-navigate', () => ready.clear());
    for (const name of ['lithosharp:hydration-error', 'lithosharp:chunk-error'])
      document.addEventListener(name, event => console.error(name, JSON.stringify(event.detail)));
    document.addEventListener('securitypolicyviolation', event =>
      console.error(event.violatedDirective, event.blockedURI, event.sourceFile));
  });
  const waitFor = selector => page.waitForFunction(s => ready.has(document.querySelector(s)?.id), selector);
  const count = value => page.getByRole('button', {name: 'Count ' + value, exact: true});
  async function increment(value) {
    await count(value).click();
    await count(value + 1).waitFor();
  }
  const response = await page.goto(origin + '/guide/interactive/');
  assert.match(response.headers()['content-security-policy'], /script-src 'self'; style-src 'self'/);
  await waitFor('.mdx > [id]');
  await increment(3);
  const japanese = page.getByRole('tab', {name: '日本語', exact: true}).first();
  await japanese.click();
  const selected = page.locator('[role=tab][aria-selected=true]');
  assert.deepEqual(await selected.allTextContents(), ['日本語', '日本語']);
  assert.deepEqual(await page.getByRole('tabpanel').allTextContents(), ['日本語の本文', '同期する日本語の本文']);
  await japanese.press('ArrowLeft');
  assert.deepEqual(await selected.allTextContents(), ['English', 'English']);
  assert.equal(await page.evaluate(() => document.activeElement.textContent), 'English');
  assert.ok(await selected.evaluateAll(tabs => tabs.every(tab => {
    const panel = document.getElementById(tab.getAttribute('aria-controls'));
    return panel && !panel.hidden && panel.getAttribute('aria-labelledby') === tab.id;
  })));
  assert.equal(await page.locator('figure.mdx-code pre[aria-labelledby] .mdx-highlight').count(), 1);
  await page.setViewportSize({width: 640, height: 600});
  await page.goto(origin + '/guide/islands/');
  for (const strategy of ['load', 'idle']) await waitFor('[data-island=' + strategy + ']');
  assert.deepEqual(await page.evaluate(() => [...document.querySelectorAll('[data-island]')]
    .filter(element => ready.has(element.id)).map(element => element.dataset.island)), ['load', 'idle']);
  await increment(10);
  await increment(20);
  await page.locator('[data-island=visible]').scrollIntoViewIfNeeded();
  await waitFor('[data-island=visible]');
  await increment(30);
  await page.setViewportSize({width: 1200, height: 800});
  await waitFor('[data-island=media]');
  await increment(40);
  assert.equal(await page.evaluate(() => ready.has(document.querySelector('[data-island=manual]').id)), false);
  await page.evaluate(() => document.dispatchEvent(new CustomEvent('lithosharp:hydrate',
    {detail: {id: document.querySelector('[data-island=manual]').id}})));
  await waitFor('[data-island=manual]');
  await increment(50);
  const resources = await page.evaluate(() => performance.getEntriesByType('resource')
    .filter(entry => entry.name.endsWith('.js')).map(entry => ({name: new URL(entry.name).pathname,
      bytes: entry.decodedBodySize, transfer: entry.transferSize, duration: entry.duration})));
  await page.goto(origin + '/guide/static/');
  assert.equal(await page.locator('script[src*="/_mdx/"]').count(), 0);
  assert.equal(await page.evaluate(() => performance.getEntriesByType('resource')
    .filter(entry => entry.name.includes('/_mdx/') && entry.name.endsWith('.js')).length), 0);
  assert.equal(await page.evaluate(() => navigator.serviceWorker.getRegistrations().then(list => list.length)), 0);
  const link = page.getByRole('link', {name: 'Open the interactive example'});
  assert.equal(await link.getAttribute('href'), path + '/guide/interactive/');
  await page.evaluate(() => { globalThis.navigationCanary = 'preserved'; });
  await link.click();
  await page.waitForURL(origin + '/guide/interactive/');
  await waitFor('.mdx > [id]');
  await increment(3);
  await page.locator('#docs-sidebar').getByRole('link', {name: 'Selective hydration'}).click();
  await page.waitForURL(origin + '/guide/islands/');
  await waitFor('[data-island=load]');
  assert.equal(await page.evaluate(() => globalThis[Symbol.for('lithosharp.react-roots')].size), 0);
  await increment(10);
  await page.goBack();
  await page.waitForURL(origin + '/guide/interactive/');
  await waitFor('.mdx > [id]');
  await increment(3);
  assert.equal(await page.evaluate(() => globalThis[Symbol.for('lithosharp.islands')].size), 0);
  assert.equal(await page.evaluate(() => globalThis.navigationCanary), 'preserved');
  assert.deepEqual(failures, []);
  return {synchronizedTabs: 'passed', keyboard: 'passed', strategies: 5, hydrationErrors: 0,
    staticJsRequests: 0, navigation: 'passed', strictCsp: 'passed', islandResources: resources};
}
