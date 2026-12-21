import {once} from 'node:events';
import {fileURLToPath} from 'node:url';
import {browserType, browserName} from './browser.mjs';
import {createFixtureServer} from './serve.mjs';
import {check, noJavaScript} from './check.js';
import {playground, offline} from './optional.js';
import analytics from './analytics.js';
import failures from './failures.js';
import lifecycle from './lifecycle.js';
import update from './offline-update.mjs';

const sample = new URL('../../../samples/LithoSharp.MdxSample/', import.meta.url);
const output = name => fileURLToPath(new URL(name, sample));
const strict = "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; object-src 'none'; base-uri 'none'";
const browser = await browserType.launch();
async function run(options, tests) {
  const server = createFixtureServer(options);
  try {
    server.listen(0, '127.0.0.1');
    await once(server, 'listening');
    const origin = 'http://127.0.0.1:' + server.address().port + (options.basePath ?? '');
    for (const test of tests) {
      const context = await browser.newContext({javaScriptEnabled: test !== noJavaScript});
      try {
        context.setDefaultTimeout(15000);
        const page = await context.newPage();
        const errors = [];
        page.on('pageerror', error => errors.push(String(error)));
        const result = await test(page, origin);
        if (errors.length) throw new Error(errors.join('\n'));
        console.log(JSON.stringify({browser: browserName, test: test.name, result}));
      } finally { await context.close(); }
    }
  } finally {
    server.closeAllConnections();
    await new Promise(resolve => server.close(resolve));
  }
}
try {
  await run({root: output('dist')}, [noJavaScript, playground]);
  await run({root: output('.artifacts/plain'), basePath: '/sub', csp: strict}, [check, failures, lifecycle]);
  await run({root: output('.artifacts/current'), basePath: '/sub', csp: strict,
    revisions: [output('.artifacts/next'), output('.artifacts/retired')]}, [analytics, offline, update]);
} finally { await browser.close(); }
