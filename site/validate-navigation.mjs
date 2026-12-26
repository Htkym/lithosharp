import { readFileSync, readdirSync } from 'node:fs';
import path from 'node:path';
import assert from 'node:assert/strict';

const output = path.resolve(process.argv[2]);
const base = new URL(process.argv[3].replace(/\/?$/, '/'));
const pages = new Set(readdirSync(output, { recursive: true })
    .filter(name => name.endsWith('.html')).map(name => name.replaceAll('\\', '/')));
const utilities = new Set(['search.html', '404.html']);
const edges = new Map();
const alternates = new Map();

function destination(url) {
    assert.equal(url.origin, base.origin);
    assert(url.pathname.startsWith(base.pathname), `Navigation escaped the publication path: ${url.pathname}`);
    const relative = decodeURIComponent(url.pathname.slice(base.pathname.length));
    return !relative || relative.endsWith('/') ? relative + 'index.html' : relative;
}

for (const name of pages) {
    const html = readFileSync(path.join(output, name), 'utf8');
    const current = new URL(name, base);
    const menu = html.match(/<nav\b[^>]*id="docs-sidebar"[^>]*>[\s\S]*?<\/nav>/)?.[0];
    assert(menu?.includes('aria-label='), `Missing shared navigation: ${name}`);
    const links = new Set();
    const active = [];
    for (const [anchor, href] of menu.matchAll(/<a\b[^>]*\bhref="([^"]+)"[^>]*>/g)) {
        const target = new URL(href.replaceAll('&amp;', '&'), current);
        if (target.origin !== base.origin) continue;
        const next = destination(target);
        assert(pages.has(next), `Missing menu destination: ${name} -> ${next}`);
        links.add(next);
        if (anchor.includes('aria-current="page"')) active.push(next);
        if (anchor.includes('class="website-language"')) {
            const language = html.match(/<html lang="(en|ja)"/)?.[1];
            const other = language === 'ja' ? 'en' : 'ja';
            assert(anchor.includes(`hreflang="${other}"`) && next.split('/').includes(other), `Wrong language target: ${name}`);
            assert(!alternates.has(name), `Duplicate language target: ${name}`);
            alternates.set(name, next);
        }
    }
    edges.set(name, links);
    assert.deepEqual(active, utilities.has(name) ? [] : [name], `Active menu item: ${name}`);
    assert(alternates.has(name), `Missing language control: ${name}`);
    const skip = html.match(/<a\b(?=[^>]*\sclass="skip")(?=[^>]*\shref="#docs-main")[^>]*>[^<]+<\/a>/g);
    const target = html.match(/<article\b[^>]*\sid="docs-main"[^>]*>/g);
    assert.equal(skip?.length, 1, `Expected one labeled skip link: ${name}`);
    assert.equal(target?.length, 1, `Expected one article as the skip destination: ${name}`);
    if (/^(en|ja)\/tooling\//.test(name)) {
        assert(menu.includes('rel="prev"') && menu.includes('rel="next"'), `Missing adjacent pages: ${name}`);
        const anchor = name.startsWith('ja/') ? 'mcp-で記事を検索する' : 'search-articles-over-mcp';
        assert(html.includes(`href="#${anchor}"`), `Missing MCP section link: ${name}`);
    }
}

for (const [name, alternate] of alternates) {
    if (!utilities.has(name) && !['index.html', 'knowledge/index.html'].includes(name))
        assert.equal(alternates.get(alternate), name, `Translation links must form pairs: ${name} -> ${alternate}`);
}

const reachable = new Set(['index.html']);
for (const name of reachable)
    for (const next of edges.get(name)) reachable.add(next);
for (const name of pages)
    assert(utilities.has(name) || reachable.has(name), `Page unreachable from home: ${name}`);
console.log(`Verified the shared menu and language links for ${pages.size} HTML pages under ${base.pathname}.`);
