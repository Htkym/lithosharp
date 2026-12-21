import assert from 'node:assert/strict';

export default async function update(page, origin) {
  const next = new URL('/_fixture/next', origin).href;
  const prefix = 'lithosharp:' + new URL(origin).pathname + '/:';
  await page.goto(origin + '/guide/static/');
  await page.waitForFunction(() => !!navigator.serviceWorker.controller);
  await page.reload();
  await page.evaluate(() => caches.open('lithosharp:/other/:fixture'));
  assert.ok((await page.request.post(next)).ok());
  await page.evaluate(async () => (await navigator.serviceWorker.ready).update());
  await page.locator('[data-ls-update]').waitFor();
  assert.doesNotMatch(await page.title(), /Next revision/);
  await page.locator('[data-ls-update]').click();
  await page.waitForFunction(() => document.title.includes('Next revision'));
  const revisions = await page.evaluate(async name => (await caches.keys()).filter(key => key.startsWith(name)), prefix);
  assert.equal(revisions.length, 2);
  assert.ok((await page.request.post(next)).ok());
  let retirementNavigations = 0;
  page.on('framenavigated', frame => { if (frame === page.mainFrame()) retirementNavigations++; });
  const retirement = page.waitForNavigation({waitUntil: 'load'});
  await page.evaluate(async () => { const registration = await navigator.serviceWorker.ready; void registration.update(); });
  await retirement;
  await page.waitForFunction(async name => !navigator.serviceWorker.controller &&
    (await navigator.serviceWorker.getRegistrations()).length === 0 &&
    !(await caches.keys()).some(key => key.startsWith(name)), prefix);
  assert.equal(retirementNavigations, 1);
  assert.doesNotMatch(await page.title(), /Next revision/);
  assert.ok(await page.evaluate(async () => (await caches.keys()).includes('lithosharp:/other/:fixture')));
  return {updateNotification: 'passed', atomicRevision: 'passed', generations: revisions.length,
    retirement: 'passed', unrelatedCache: 'preserved'};
}
