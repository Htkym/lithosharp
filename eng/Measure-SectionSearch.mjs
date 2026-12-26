import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import {runInNewContext} from 'node:vm';
import path from 'node:path';

const [dist, custom, expected] = process.argv.slice(2);
if (!dist) throw new Error('Usage: node eng/Measure-SectionSearch.mjs <dist> [query] [expected-url]');
const source = await readFile(path.join(dist, 'assets/search.js'));
const root = 'https://example.test/guide-site/';
const cases = custom ? [[custom, expected]] : [
  ['レイアウト作成', '/guide/1.html#layout'],
  ['ＣＳＶ登録', '/guide/2.html#csv'],
  ['C# .NET @page --filter-class', '/guide/2.html#csv']
];

for (const [query, target] of cases) {
  const requests = [];
  let header;
  const search = runInNewContext(source.toString('utf8'), {
    atob, URL, Response, DecompressionStream,
    async fetch(url) {
      assert.ok(url.startsWith(root), url);
      const file = url.slice(root.length);
      assert.match(file, /^(?:search-index\.json|search\/[is]\d+\.bin)$/u);
      const bytes = await readFile(path.join(dist, file));
      requests.push({file, size: bytes.length});
      if (file === 'search-index.json') header = JSON.parse(bytes);
      return new Response(bytes);
    }
  });
  const index = root + 'search-index.json';
  const {hits, total} = await search(index, query);
  assert.ok(hits.length > 0, query);
  if (target) assert.equal(hits[0].url, target, query);
  assert.ok(hits.every(hit => /#[^#]+$/u.test(hit.url)), query);
  assert.ok(hits.every(hit => hit.body.length <= 180 && hit.body.isWellFormed()), query);
  const files = requests.length;
  assert.equal(new Set(requests.map(request => request.file)).size, files);
  const transferred = source.length + requests.reduce((n, request) => n + request.size, 0);
  const metadata = requests.find(request => request.file === 'search-index.json').size;
  await search(index, query);
  assert.equal(requests.length, files, 'Cached search fetched the same chunks twice');
  console.log(JSON.stringify({
    query, pages: header.pages, first: hits[0].url, total, files: files + 1,
    script: source.length, metadata, transferred
  }));
  if (header.pages <= 100) assert.equal(files, 1);
  if (header.pages >= 5000) assert.ok(transferred < 50000, 'First search must transfer fewer than 50,000 bytes');
}
