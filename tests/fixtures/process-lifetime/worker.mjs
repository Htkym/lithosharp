import {createInterface} from 'node:readline';
import {spawn} from 'node:child_process';
import {createHash} from 'node:crypto';
import {existsSync, readFileSync, renameSync, writeFileSync} from 'node:fs';
import {fileURLToPath} from 'node:url';
import {setTimeout as delay} from 'node:timers/promises';

function signal(name) {
  writeFileSync(name + '.tmp', String(process.pid));
  renameSync(name + '.tmp', name + '.pid');
}

const scenario = readFileSync('scenario.txt', 'utf8');
if (process.argv[2] === 'hold') {
  signal('holder');
  await delay(120_000);
} else {
  const send = data => process.stdout.write(JSON.stringify({protocol: 1, ...data}) + '\n');
  send({type: 'ready', node: process.versions.node, mdx: '3.1.1', react: '19.3.1', esbuild: '0.28.2'});
  for await (const line of createInterface({input: process.stdin})) {
    const request = JSON.parse(line);
    if (request.type !== 'render') throw new Error('Expected render');
    const first = !existsSync('initial.pid');
    if (first) signal('initial');
    if (scenario === 'owner' || scenario === 'cancel' || (scenario === 'rebuild' && !first)) {
      signal('worker');
      if (scenario !== 'owner') {
        spawn(process.execPath, [fileURLToPath(import.meta.url), 'hold'], {stdio: 'inherit', windowsHide: true});
      }
      await delay(120_000);
    } else {
      if (first && scenario === 'pipes') {
        const child = spawn(process.execPath, [fileURLToPath(import.meta.url), 'hold'], {stdio: 'inherit', windowsHide: true});
        child.unref();
        while (!existsSync('release')) await delay(25);
      }
      if (scenario === 'capture') process.stderr.write('x'.repeat(1024 * 1024) + 'beyond the limit');
      const data = Buffer.from('Fixture license');
      const assets = [{path: 'third-party-notices.txt', bytes: data.toString('base64'),
        hash: createHash('sha256').update(data).digest('hex'), imports: []}];
      const pages = Object.keys(request.pages).map(id => ({id, css: [], entry: null, nodes: ['Rendered fixture']}));
      send({requestId: request.requestId, success: true, result: {inputs: [], pages, assets}});
    }
  }
}
