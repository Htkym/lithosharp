import assert from 'node:assert/strict';
import {spawn} from 'node:child_process';
import {once} from 'node:events';
import {cp, mkdir, mkdtemp, readFile, rm, writeFile} from 'node:fs/promises';
import {dirname, join, resolve} from 'node:path';
import {createInterface} from 'node:readline';
import {browserName, browserType} from './browser.mjs';

const [tool, fixture, count = '11'] = process.argv.slice(2);
assert.ok(tool && fixture && Number.isSafeInteger(+count) && +count > 0, 'Specify the tool path, guide fixture and optional sample count');
const source = resolve(fixture);
const root = await mkdtemp(join(dirname(source), 'browser-'));
try {
  await cp(join(source, 'content'), join(root, 'content'), {recursive:true});
  await cp(join(source, 'lithosharp.json'), join(root, 'lithosharp.json'));
  await mkdir(join(root, 'public'));
  const doc = join(root, 'content', 'guide', '1.md');
  const original = await readFile(doc, 'utf8');
  const command = tool.endsWith('.dll') ? ['dotnet', resolve(tool)] : [resolve(tool)];
  const server = spawn(command[0], [...command.slice(1), 'serve', root, '--port', '0', '--format', 'json', '--control-stdin'],
    {stdio:['pipe','pipe','inherit'], windowsHide:true});
  const stopped = once(server, 'close');
  const lines = createInterface({input:server.stdout});
  const events = [];
  lines.on('line', line => events.push(JSON.parse(line)));
  try {
    const signal = AbortSignal.timeout(30000);
    await Promise.race([once(lines,'line',{signal}), stopped]);
    const startup = events[0];
    assert.equal(startup?.event, 'startup', JSON.stringify(startup));
    const browser = await browserType.launch();
    try {
      const page = await browser.newPage();
      const errors = [];
      page.on('pageerror', error => errors.push(error.message));
      await page.addInitScript(() => {
        globalThis.EventSource = class extends EventSource {
          constructor(...args) {
            super(...args);
            this.addEventListener('open', () => globalThis.previewConnected = true);
          }
        };
      });
      await page.goto(startup.url + startup.basePath + 'guide/1.html');
      await page.waitForFunction(() => globalThis.previewConnected && globalThis[Symbol.for('lithosharp.client')]);
      await page.locator('.docs-header input[type=search]').fill('編集中');
      await page.evaluate(() => {
        scrollTo(0, 160);
        globalThis.previewState = {
          header: document.querySelector('.docs-header'),
          sidebar: document.getElementById('docs-sidebar'),
          scroll: scrollY
        };
      });
      const stylesheets = [];
      page.on('request', request => {
        if (request.resourceType() === 'stylesheet') stylesheets.push(request.url());
      });
      const times = [];
      const origin = await page.evaluate(() => performance.timeOrigin);
      for (let i = 0; i < +count; i++) {
        const marker = 'preview-change-' + i + '-end';
        await page.evaluate(text => {
          globalThis.visible = new Promise((accept,reject) => {
            const observer = new MutationObserver(() => {
              const article = document.getElementById('docs-main');
              if (!article?.innerText.includes(text)) return;
              clearTimeout(timer);
              observer.disconnect();
              accept();
            });
            const timer = setTimeout(() => { observer.disconnect(); reject(Error('Missing ' + text)); }, 5000);
            observer.observe(document.documentElement, {subtree:true,childList:true,characterData:true});
          });
        }, marker);
        const start = performance.now();
        await writeFile(doc, original + '\n\n' + marker + '\n');
        await page.evaluate(() => globalThis.visible);
        times.push(+(performance.now() - start).toFixed(3));
        assert.equal(await page.evaluate(() => performance.timeOrigin), origin);
      }
      const median = times.toSorted((a,b) => a - b)[Math.floor(times.length / 2)];
      console.log(JSON.stringify({browser:browserName,median,ms:times}));
      assert.ok(await page.evaluate(() => previewState.header === document.querySelector('.docs-header') &&
        previewState.sidebar !== document.getElementById('docs-sidebar') && previewState.scroll > 0 &&
        scrollY === previewState.scroll && document.activeElement === previewState.header.querySelector('input[type=search]')));
      assert.equal(await page.locator('.docs-header input[type=search]').inputValue(), '編集中');
      assert.deepEqual(stylesheets, [], 'Saving Markdown fetched unchanged stylesheets again');
      const barrier = async () => {
        const response = await fetch(startup.url + '/_lithosharp/watch-barrier', {method:'POST',signal:AbortSignal.timeout(10000)});
        assert.equal(response.status, 200);
        await response.json();
      };
      await barrier();
      const diagnostics = await (await fetch(startup.url + '/_lithosharp/diagnostics')).json();
      assert.ok(diagnostics.buildReport.cacheHitCount >= 44);
      await writeFile(doc, original + '\n\n[broken](#absent)\n');
      await page.locator('#__lithosharp_error').filter({hasText:'LMD005'}).waitFor();
      await writeFile(doc, original + '\n\n## Recovered preview {#recovered}\n');
      await page.locator('#docs-main').filter({hasText:'Recovered preview'}).waitFor();
      assert.equal(await page.locator('.docs-toc a[href="#recovered"]').count(), 1);
      assert.equal(await page.locator('#docs-sidebar [aria-current=page]').count(), 1);
      assert.equal(await page.locator('#__lithosharp_error').count(), 0);
      await barrier();
      const reloaded = page.waitForEvent('load');
      await writeFile(join(root, 'public', 'asset.css'), 'body{color:tomato}');
      await reloaded;
      assert.notEqual(await page.evaluate(() => performance.timeOrigin), origin);
      assert.deepEqual(errors, []);
      assert.ok(median <= 30, 'Median time from save to visible DOM exceeds 30 ms');
    } finally { await browser.close(); }
  } finally {
    server.stdin.end();
    const timer = setTimeout(() => server.kill(), 10000);
    const [code] = await stopped;
    clearTimeout(timer);
    assert.equal(code, 0);
  }
} finally { await rm(root, {recursive:true, force:true}); }
