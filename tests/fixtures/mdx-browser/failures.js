import assert from 'node:assert/strict';

export default async function failures(page, origin) {
  await page.addInitScript(() => {
    for (const name of ['requestIdleCallback', 'IntersectionObserver', 'matchMedia'])
      Object.defineProperty(window, name, {value: undefined, configurable: true});
    globalThis.hydrated = new Set();
    document.addEventListener('lithosharp:hydrated', event => hydrated.add(event.detail.id));
  });
  await page.goto(origin + '/guide/islands/');
  await page.waitForFunction(() => hydrated.size === 4);
  for (const value of [10, 20, 30, 40]) {
    await page.getByRole('button', {name: 'Count ' + value, exact: true}).click();
    await page.getByRole('button', {name: 'Count ' + (value + 1), exact: true}).waitFor();
  }
  const recovery = await page.context().browser().newContext();
  try {
    const tab = await recovery.newPage();
    tab.setDefaultTimeout(15000);
    await tab.addInitScript(() => {
      sessionStorage.fixtureLoads = Number(sessionStorage.fixtureLoads ?? 0) + 1;
      globalThis.hydrated = new Set();
      document.addEventListener('lithosharp:hydrated', event => hydrated.add(event.detail.id));
    });
    const missing = '**/_mdx/chunks/Counter-*.js';
    await tab.route(missing, route => route.abort());
    await tab.goto(origin + '/guide/islands/', {waitUntil: 'commit'});
    const retry = tab.locator('[data-ls-chunk-retry]');
    await tab.waitForFunction(() => sessionStorage.fixtureLoads === '2' && document.querySelector('[data-ls-chunk-retry]'));
    await retry.waitFor();
    assert.ok(await tab.getByRole('button', {name: 'Count 10', exact: true}).isVisible());
    await tab.unroute(missing);
    await retry.click();
    await tab.waitForFunction(() => sessionStorage.fixtureLoads === '3' && hydrated.has(document.querySelector('[data-island=load]')?.id));
    await tab.getByRole('button', {name: 'Count 10', exact: true}).click();
    await tab.getByRole('button', {name: 'Count 11', exact: true}).waitFor();
  } finally { await recovery.close(); }
  return {missingBrowserApis: 'passed', chunkFailureStaticFallback: 'passed', normalReloadRecovery: 'passed'};
}
