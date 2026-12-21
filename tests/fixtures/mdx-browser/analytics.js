import assert from 'node:assert/strict';

export default async function analytics(page, origin) {
  const views = [];
  const endpoint = origin + '/metrics';
  await page.route(endpoint, async route => {
    const request = route.request();
    views.push({method: request.method(), referral: request.headers().referer, body: request.postDataJSON()});
    await route.fulfill({status: 204, body: ''});
  });
  await page.goto(origin + '/guide/static/?private=omitted#private');
  const allow = page.getByRole('button', {name: 'Allow page views'});
  await allow.waitFor();
  assert.deepEqual(views, []);
  await Promise.all([page.waitForResponse(endpoint), allow.click()]);
  await Promise.all([page.waitForResponse(endpoint), page.getByRole('link', {name: 'Open the interactive example'}).click()]);
  await page.waitForURL(origin + '/guide/interactive/');
  assert.equal(await allow.getAttribute('aria-pressed'), 'true');
  await page.evaluate(() => document.dispatchEvent(new CustomEvent('lithosharp:consent', {detail: {granted: true}})));
  await allow.click();
  assert.equal(await allow.getAttribute('aria-pressed'), 'false');
  await page.getByRole('link', {name: 'Return to static documentation'}).click();
  await page.waitForURL(origin + '/guide/static/');
  assert.deepEqual(views, ['static','interactive'].map(name =>
    ({method: 'POST', referral: undefined, body: {path: new URL(origin).pathname + '/guide/' + name + '/'}})));
  return {beforeConsent: 0, pageViews: views.length, duplicateViews: 0, afterWithdrawal: 0};
}
