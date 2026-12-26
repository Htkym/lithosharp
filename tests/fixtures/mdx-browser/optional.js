import assert from 'node:assert/strict';

export async function playground(page, origin) {
  await page.addInitScript(() => document.addEventListener('lithosharp:hydrated', () => { globalThis.hydrated = true; }));
  await page.goto(origin + '/guide/live/');
  await page.waitForFunction(() => globalThis.hydrated);
  await page.locator('.mdx-mermaid [role="img"] svg').waitFor();
  const run = page.getByRole('button', {name: 'Run', exact: true});
  await run.click();
  const selector = 'iframe[title="React playground"]';
  const frame = page.frameLocator(selector);
  await frame.getByRole('button', {name: 'Live 1', exact: true}).click();
  await frame.getByRole('button', {name: 'Live 2', exact: true}).waitFor();
  assert.equal(await page.locator(selector).getAttribute('sandbox'), 'allow-scripts');
  const editor = page.getByRole('textbox', {name: /React playground/});
  const alert = page.getByRole('alert');
  let requests = 0;
  await page.route('**/playground-probe', route => {
    requests++;
    return route.fulfill({status: 200, headers: {'Access-Control-Allow-Origin': '*'}, body: 'unexpected access'});
  });
  await editor.fill('fetch("/playground-probe").then(()=>render("allowed"),()=>render("blocked"));');
  await run.click();
  await frame.getByText('blocked', {exact: true}).waitFor();
  assert.equal(requests, 0);
  for (const [source, error] of [
    ['render(React.createElement("p",null,parent.document.title));', /SecurityError|Permission denied/],
    ['localStorage.setItem("probe","1")', /SecurityError|insecure/],
    ['throw new Error("edited-example-error")', /edited-example-error/]
  ]) {
    await editor.fill(source);
    await run.click();
    await alert.filter({hasText: error}).waitFor();
  }
  return {liveEditing: 'passed', sandboxParentAccess: 'blocked', sandboxStorage: 'blocked',
    sandboxNetwork: 'blocked', errors: 'displayed'};
}

export async function offline(page, origin) {
  await page.addInitScript(() => document.addEventListener('lithosharp:hydrated', () => { globalThis.hydrated = true; }));
  await page.goto(origin + '/guide/static/');
  await page.waitForFunction(() => !!navigator.serviceWorker.controller);
  const cacheKeys = await page.evaluate(() => caches.keys());
  assert.ok(cacheKeys.some(key => key.startsWith('lithosharp:' + new URL(origin).pathname + '/:')));
  await page.context().setOffline(true);
  try {
    await page.goto(origin + '/guide/interactive/?offline');
    await page.waitForFunction(() => globalThis.hydrated);
    await page.getByRole('button', {name: 'Count 3', exact: true}).click();
    await page.getByRole('button', {name: 'Count 4', exact: true}).waitFor();
    await page.getByRole('link', {name: 'Return to static documentation'}).click();
    await page.waitForURL(origin + '/guide/static/');
  } finally { await page.context().setOffline(false); }
  return {offlineHydration: 'passed', cacheKeys};
}
