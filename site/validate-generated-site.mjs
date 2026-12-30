import { readFileSync, readdirSync } from 'node:fs';
import { createHash } from 'node:crypto';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import assert from 'node:assert/strict';

const site = path.dirname(fileURLToPath(import.meta.url));
function argument(name) {
    const position = process.argv.indexOf(name);
    assert(position >= 0 && process.argv[position + 1], `Pass ${name}.`);
    return process.argv[position + 1];
}
const inputs = path.resolve(argument('--inputs'));
const output = path.resolve(argument('--output'));
const base = new URL(argument('--base-url').replace(/\/?$/, '/'));
const version = readFileSync(path.join(site, 'WebsiteVersion.cs'), 'utf8').match(/Display = "([^"]+)"/)[1];
const json = file => JSON.parse(readFileSync(file, 'utf8'));
const files = readdirSync(output, { recursive: true, withFileTypes: true }).filter(entry => entry.isFile())
    .map(entry => path.relative(output, path.join(entry.parentPath, entry.name)).replaceAll('\\', '/'));
const html = new Map(files.filter(file => file.endsWith('.html')).map(file => [file, readFileSync(path.join(output, file), 'utf8')]));
const manifest = json(path.join(inputs, 'deploy.json'));
assert.deepEqual(manifest.map(item => item.path).sort(), [...files].sort(), 'Deployment manifest coverage');
for (const item of manifest) {
    assert(!item.path.split('/').some(part => part.startsWith('.lithosharp')), `Internal state was published: ${item.path}`);
    const bytes = readFileSync(path.join(output, item.path));
    assert.equal(item.size, bytes.length, item.path);
    assert.equal(item.sha256, createHash('sha256').update(bytes).digest('hex'), item.path);
    assert(item.contentType?.length, `Missing content type for ${item.path}`);
}

function page(route, language) {
    const name = route.endsWith('/') ? route + 'index.html' : route;
    const body = html.get(name);
    assert(body?.includes(`<html lang="${language}"`), `Missing ${language} page: ${name}`);
    return body;
}

const titles = new Set();
for (const [file, body] of html) {
    const title = body.match(/<title>([^<]+)<\/title>/)?.[1].trim().toLowerCase();
    assert(title && !titles.has(title), `Missing or duplicate page title: ${file}`);
    titles.add(title);
    const ids = [...body.matchAll(/\sid="([^"]+)"/g)].map(match => match[1]);
    assert.equal(ids.length, new Set(ids).size, `Duplicate HTML id: ${file}`);
    assert.equal((body.match(/<h1\b/g) ?? []).length, 1, `Single title: ${file}`);
    assert(body.includes(`class="website-version">v${version}<`), `Wrong version badge: ${file}`);
    assert(body.includes(`href="${base.pathname}website.css"`), `Missing stylesheet: ${file}`);
    assert.equal((body.match(/type="search"/g) ?? []).length, 1, `One search input: ${file}`);
    assert.equal((body.match(/src="[^"]*\/assets\/search\.js"/g) ?? []).length, 1, `One search script: ${file}`);
    const ja = body.includes('<html lang="ja"');
    assert(body.includes(ja ? '本文へ移動' : 'Skip to content'), `Skip label: ${file}`);
    assert(body.includes(ja ? 'aria-label="検索"' : 'aria-label="Search"'), `Search label: ${file}`);
    const toc = body.match(/<nav class="docs-toc"[\s\S]*?<\/nav>/)?.[0];
    const headings = [...body.matchAll(/<h[23]\s+id="([^"]+)"/g)].map(match => match[1]);
    if (headings.length === 0) assert(!toc, `Empty table of contents: ${file}`);
    else {
        assert(toc?.includes(ja ? 'aria-label="目次"' : 'aria-label="On this page"'), `Table of contents label: ${file}`);
        assert.deepEqual([...toc.matchAll(/href="#([^"]+)"/g)].map(match => match[1]), headings, `Table of contents: ${file}`);
    }
}
assert(page('404.html', 'en').includes('noindex,follow'));

const inventory = json(path.join(site, 'documentation-inventory.json'));
for (const entry of inventory.entries) {
    for (const locale of ['en', 'ja']) {
        const route = [entry.collection, locale, entry.id, ''].join('/');
        const body = page(route, locale);
        if (!entry.historical) continue;
        const article = body.match(/<article\b[^>]*id="docs-main"[^>]*>[\s\S]*?<\/article>/)?.[0];
        const current = `${base.pathname}reference/${locale}/migration-${inventory.sourceVersion}/`;
        assert(article?.includes(`href="${current}"`), `Archive missing a link to current instructions: ${route}`);
        const label = locale === 'ja' ? '過去の資料' : 'Archive';
        const archive = body.split(`<summary>${label}</summary>`)[1]?.split('</details>')[0];
        assert(archive?.includes(`href="${base.pathname}${route}"`), `Missing archive entry: ${route}`);
    }
}

const metadata = json(path.join(inputs, 'api/public-symbols.json'));
assert.equal(metadata.source, 'selected-package-metadata-and-xml');
const assemblies = [...json(path.join(site, 'feature-coverage.json')).publicApiPackages, 'LithoSharp.Website'];
assert.deepEqual(metadata.coverage.map(item => item.assembly).sort(), [...assemblies, ...assemblies].sort());
const apiRoutes = new Set();
for (const assembly of assemblies) {
    const variants = metadata.coverage.filter(item => item.assembly === assembly);
    assert.deepEqual(variants.map(v => v.locale).sort(), ['en', 'ja']);
    const ids = variant => variant.symbols.map(symbol => symbol.id).sort();
    assert.deepEqual(ids(variants[0]), ids(variants[1]), `API translation coverage: ${assembly}`);
    for (const variant of variants) {
        const families = new Map();
        assert(variant.symbols.length > 0, `Empty package catalog: ${assembly}`);
        for (const { id, route, anchor } of variant.symbols) {
            const body = page(route, variant.locale);
            apiRoutes.add(route);
            assert(body.includes(`<h2 id="${anchor}"`), `Missing API signature: ${id}`);
            if (!id.startsWith('M:')) continue;
            const family = id.split('(')[0];
            if (families.has(family)) assert.equal(families.get(family), route, `Split overloads: ${family}`);
            families.set(family, route);
        }
    }
}

const aliases = json(path.join(site, 'anchor-aliases.json'));
const checkedAliases = new Set();
for (const [route, entries] of Object.entries(aliases)) {
    const body = page(route, route.includes('/ja/') ? 'ja' : 'en');
    const ids = new Set([...body.matchAll(/\sid="([^"]+)"/g)].map(match => match[1]));
    for (const [alias, target] of Object.entries(entries)) {
        assert(ids.has(alias), `Missing compatibility ID: ${route}#${alias}`);
        assert(ids.has(target), `Missing compatibility target: ${route}#${target}`);
        const marker = body.indexOf(`<span id="${alias}"`);
        assert(marker >= 0, `Missing alias marker: ${route}#${alias}`);
        const title = body.slice(0, marker).match(/<h1 id="([^"]+)">[^<]*<\/h1>(?:<span\b[^>]*><\/span>)*$/)?.[1];
        const heading = body.slice(marker).match(/^(?:<span\b[^>]*><\/span>)+<h[2-6] id="([^"]+)"/)?.[1];
        assert(target === title || target === heading, `Misplaced alias: ${route}#${alias} -> ${target}`);
        checkedAliases.add(route + '#' + alias);
    }
}

const bindings = [
    ['packages/en/src-lithosharp-tool', 'preflight', 'existing-sites'],
    ['packages/ja/src-lithosharp-tool', '既存出力の検査', '既存サイトを扱う'],
    ['overview/en/introduction', 'quick-start-build-and-serve-a-docs-site', 'publish-a-guide'],
    ['overview/ja/introduction', 'quick-start-docs', 'ガイドを公開する'],
    ['samples/ja/samples-lithosharp-docssample', 'c', 'cの型定義から生成物の検査まで'],
    ['reference/ja/Testing-v2-api', 'section-2', '移行'],
    ['history/ja/migration-2.0', 'docs', '既存docsを型付きコンテンツへ移す'],
    ['reference/ja/typed-markdown-collections', 'section-4', 'コードの取り込みと本文解析'],
    ['reference/en/layout-css-contract', 'theme-switching--テーマ切り替え', 'theme-switching'],
    ['reference/ja/layout-css-contract', 'テーマ切り替え', 'テーマの切り替え'],
    ['reference/ja/quickstart', 'docsci', 'このdocsプロジェクトのci'],
    ['reference/ja/quickstart', 'section-3', '使用例と次の手順'],
    ['reference/ja/known-limitations', 'markdown', 'markdown-の互換性'],
    ['en/features', 'check-the-output-not-just-the-source', 'verify-the-published-files']
];
for (const [route, alias, heading] of bindings) {
    const body = page(route + '/', route.includes('/ja/') ? 'ja' : 'en');
    const target = body.match(new RegExp(`<span id="${alias}"[^>]*></span>(?:<span[^>]*></span>)*<h[2-6] id="([^"]+)"`));
    assert.equal(target?.[1], heading, `Alias must precede its heading: ${route}#${alias}`);
    assert(!body.includes(`&lt;a id=&quot;${alias}&quot;`), `Escaped marker: ${route}`);
    checkedAliases.add(route + '/#' + alias);
}
for (const locale of ['en', 'ja']) {
    const snippet = page(`examples/${locale}/typed-content/`, locale);
    const code = snippet.match(/<pre><code class="language-csharp">([\s\S]*?)<\/code>/)?.[1];
    assert(code?.includes('class="ls-tok-kw"'));
    assert(code.replace(/<\/?span\b[^>]*>/g, '').includes('public static bool HasPublishedVersion('));
    assert(snippet.includes(`class="website-version">v${inventory.sourceVersion}<`));
    page(`knowledge/${locale}/typed-sites.html`, locale);
    page(`api/${locale}/lithosharp.images/`, locale);
}
const index = json(path.join(output, 'search-index.json'));
assert.equal(index.pages, html.size - 2, 'Every article must appear in local search.');
assert(!Object.hasOwn(index, 'generated'));
const llms = json(path.join(output, 'llms-index.json'));
assert.equal(llms.length, index.pages, 'Markdown mirror coverage');
const sitemap = readFileSync(path.join(output, 'sitemap.xml'), 'utf8');
for (const entry of llms) {
    const url = new URL(entry.url);
    assert(url.origin === base.origin && url.pathname.startsWith(base.pathname));
    const file = decodeURIComponent(url.pathname.slice(base.pathname.length));
    const bytes = readFileSync(path.join(output, file));
    assert.equal(entry.bytes, bytes.length);
    assert(entry.estimatedTokens > 0);
    const name = file.replace(/\.md$/, '.html');
    const body = html.get(name);
    assert(body, `No corresponding article: ${name}`);
    for (const heading of entry.headings) assert(body.includes(`id="${heading.id}"`), file);
}
for (const language of ['en', 'ja']) assert(sitemap.includes(`/${language}/knowledge/`));
console.log(`Verified ${html.size} HTML pages, ${apiRoutes.size} API pages, ${checkedAliases.size} aliases and ${manifest.length} published files.`);
