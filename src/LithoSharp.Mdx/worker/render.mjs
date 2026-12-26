import {createHash} from 'node:crypto';
import {readFile, realpath} from 'node:fs/promises';
import path from 'node:path';
import {fileURLToPath} from 'node:url';
import {parseFragment} from 'parse5';
import {compileSite} from './compiler.mjs';

const ready = performance.now();
const hash = bytes => createHash('sha256').update(bytes).digest('hex');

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

export async function render({root, workRoot, pages: requested, sources, capturedInputs, basePath, siblings, measure}) {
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
    const {pages, assets, inputs, workMetrics, bundledPages, memory} = await compileSite(request, {}, {render: true});
    for (let i = 0; i < inputs.length; i += 32) {
      await Promise.all(inputs.slice(i, i + 32).map(async input => {
        if (input.hash !== hash(await readFile(input.file))) throw new Error('An MDX input changed during compilation.');
      }));
    }
    return {
      ...(measure ? {metrics: {ready, workMetrics, bundledPages, heapUsed: memory.heapUsed}} : {}),
      inputs,
      pages: pages.map(page => ({id: page.id, nodes: nodes(parseFragment(page.html)), css: page.css, entry: page.entry})),
      assets: assets.map(({path, bytes, hash, imports}) => ({path, bytes, hash, imports}))
    };
  } catch (error) {
    const missing = new Set((error.errors ?? []).map(e => e.detail?.requiredSource).filter(Boolean));
    if (!missing.size) throw error;
    return {requiredSources: [...missing]};
  }
}
