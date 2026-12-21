import {createHash} from 'node:crypto';
import {Console} from 'node:console';
import {readFile, realpath} from 'node:fs/promises';
import path from 'node:path';
import {fileURLToPath} from 'node:url';
import {stop} from 'esbuild';
import {parseFragment} from 'parse5';
import {compileSite} from './compiler.mjs';

globalThis.console = new Console(process.stderr);
const ready = process.env.LITHOSHARP_MEASURE_MDX === '1' ? performance.now() : null;
const hash = bytes => createHash('sha256').update(bytes).digest('hex');
const maximum = 128 * 1024 * 1024;
const decoder = new TextDecoder('utf-8', {fatal: true});

async function receive() {
  const chunks = [];
  let size = 0;
  for await (const chunk of process.stdin) {
    size += chunk.length;
    if (size > maximum) throw new Error('Worker request exceeds its size limit.');
    chunks.push(chunk);
  }
  return JSON.parse(decoder.decode(Buffer.concat(chunks)));
}

function prepare(body, ids) {
  let fence;
  return body.split('\n').map((line, i) => {
    const marker = /^ {0,3}([\x60]{3,}|~{3,})/u.exec(line)?.[1];
    if (fence) {
      if (marker?.startsWith(fence) && !line.trim().slice(marker.length).trim()) fence = null;
      return line;
    }
    if (marker) fence = marker;
    const heading = /^( {0,3}#{1,6}[ \t]+.*\S)[ \t]+\{#([^\s{}]+)\}[ \t]*\r?$/u.exec(line);
    if (!heading) return line;
    ids[i + 1] = heading[2];
    return heading[1].padEnd(line.length);
  }).join('\n');
}

function nodes(parent) {
  const result = [];
  for (const node of parent.childNodes ?? []) {
    if (node.nodeName === '#text') result.push(node.value);
    else if (node.nodeName === '#comment') {
      if (node.data === ' ') result.push(null);
    } else if (node.tagName) {
      const attrs = Object.fromEntries(node.attrs.map(attr => [attr.prefix ? attr.prefix + ':' + attr.name : attr.name, attr.value]));
      result.push([node.tagName, attrs, nodes(node)]);
    }
  }
  return result;
}

async function render({root, workRoot, pages: requested, sources, capturedInputs, basePath, siblings}) {
  const projectRoot = await realpath(root);
  const routes = new Map(siblings.map(entry => [entry.source, entry]));
  const links = Object.fromEntries(siblings.map(entry => [entry.source, entry.url]));
  const anchors = Object.create(null);
  for (const key of Object.keys(sources)) sources[key] = prepare(sources[key], anchors[key] = {});
  const request = {
    projectRoot, workRoot, assetBaseUrl: basePath + '_mdx', basePath, sources, capturedInputs,
    pages: Object.entries(requested).map(([id, source]) => ({...routes.get(source), id, props: {}})),
    enforceMarkdownPartials: true,
    linkMap: links, siblings, hydration: 'selective', timestamp: '1970-01-01T00:00:00Z',
    plugins: [{stage: 'remark', module: fileURLToPath(new URL('./guide.mjs', import.meta.url)),
      options: {root: projectRoot, links, basePath, anchors}}]
  };
  try {
    const {pages, assets, inputs, workMetrics, bundledPages, memory} = await compileSite(request);
    for (let i = 0; i < inputs.length; i += 32) {
      await Promise.all(inputs.slice(i, i + 32).map(async input => {
        if (input.hash !== hash(await readFile(input.file))) throw new Error('An MDX input changed during compilation.');
      }));
    }
    return {
      ...(ready === null ? {} : {metrics: {ready, workMetrics, bundledPages, heapUsed: memory.heapUsed}}),
      pages: pages.map(page => ({id: page.id, nodes: nodes(parseFragment(page.html)), css: page.css, entry: page.entry})),
      assets: assets.map(({path, bytes, hash, imports}) => ({path, bytes, hash, imports}))
    };
  } catch (error) {
    const missing = new Set((error.errors ?? []).map(e => e.detail?.requiredSource).filter(Boolean));
    if (!missing.size) throw error;
    return {requiredSources: [...missing]};
  }
}

try {
  const request = await receive();
  if (process.versions.node !== '24.13.0') throw new Error('Install Node.js 24.13.0 for MDX rendering.');
  for (const [name, expected] of Object.entries({'@mdx-js/mdx': '3.1.1', react: '19.3.1', esbuild: '0.28.2', parse5: '7.3.0'})) {
    const manifest = JSON.parse(await readFile(new URL('./node_modules/' + name + '/package.json', import.meta.url), 'utf8'));
    if (manifest.version !== expected) throw new Error('Restore the locked worker dependency ' + name + ' ' + expected + '.');
  }
  const output = JSON.stringify(await render(request));
  if (Buffer.byteLength(output) > maximum) throw new Error('Worker response exceeds its size limit.');
  process.stdout.write(output);
} catch (error) {
  const diagnostic = error.errors?.[0];
  const location = diagnostic?.location;
  const where = location ? location.file + '(' + location.line + ',' + (location.column + 1) + '): ' : error.file ? error.file + ': ' : '';
  process.stdout.write(JSON.stringify({error: where + (diagnostic?.text ?? error.message ?? 'MDX worker failure')}));
  process.exitCode = 1;
} finally {
  await stop();
}
