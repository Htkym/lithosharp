const installed = Symbol.for('lithosharp.client');
export function start(config) {
  if (globalThis[installed]) { globalThis[installed].page(); return; }
  const namespace = `lithosharp:${config.basePath}:`;
  const t = (key, fallback) => document.documentElement.lang.startsWith('ja') && key === 'reloadPage'
    ? '対話機能を再試行するにはページを再読み込みしてください' : fallback;
  document.addEventListener('lithosharp:chunk-error', () => {
    const key = namespace + 'chunk-reload:' + location.pathname;
    try { if (!sessionStorage.getItem(key)) { sessionStorage.setItem(key, '1'); location.reload(); return; } } catch { }
    if (!document.querySelector('[data-ls-chunk-retry]')) {
      const link = document.createElement('a'); link.dataset.lsChunkRetry = ''; link.dataset.noNavigation = ''; link.href = location.href;
      link.textContent = t('reloadPage', 'Reload this page to retry interactive content'); document.body.prepend(link);
    }
  });
  const docsCompact = globalThis.matchMedia?.('(max-width:52rem)') ?? {matches:false};
  let docsDesktopOpen = true;
  let docsBody = null, docsHeader = null;
  function clearDocsPage() {
    docsBody = docsHeader = null;
  }
  function setDocsOpen(open) {
    const menu = document.querySelector('[data-docs-menu-toggle]'), sidebar = document.getElementById('docs-sidebar');
    if (!menu || !sidebar) return;
    if (!open && sidebar.contains(document.activeElement)) menu.focus();
    menu.setAttribute('aria-expanded', String(open));
    sidebar.classList.toggle('docs-sidebar-open', open);
    document.body.classList.toggle('docs-sidebar-collapsed', !open);
    sidebar.inert = !open;
    if (!docsCompact.matches) docsDesktopOpen = open;
  }
  function startDocs() {
    const menu = document.querySelector('[data-docs-menu-toggle]'), sidebar = document.getElementById('docs-sidebar');
    document.body.classList.toggle('docs-enhanced', !!(menu && sidebar));
    if (!menu || !sidebar) { clearDocsPage(); return; }
    menu.hidden = false;
    const header = document.querySelector('.docs-header');
    if (docsBody !== document.body || docsHeader !== header) {
      clearDocsPage(); docsBody = document.body; docsHeader = header;
      setDocsOpen(!docsCompact.matches && docsDesktopOpen);
    }
  }
  function page() {
    startDocs();
    const current = location.pathname;
    for (const link of document.querySelectorAll('#docs-sidebar a[href]')) {
      if (link.origin !== location.origin || link.pathname !== current) continue;
      link.setAttribute('aria-current', 'page');
      const folder = link.closest('details');
      if (folder) folder.open = true;
    }
    document.dispatchEvent(new CustomEvent('lithosharp:page', {detail: {url: location.href, title: document.title}}));
  }
  globalThis[installed] = {page};
  document.addEventListener('click', event => {
    const menu = event.target.closest('[data-docs-menu-toggle]');
    if (menu) setDocsOpen(menu.getAttribute('aria-expanded') !== 'true');
    if (docsCompact.matches && event.target.closest('#docs-sidebar a')) setDocsOpen(false);
  });
  document.addEventListener('keydown', event => {
    const menu = document.querySelector('[data-docs-menu-toggle]');
    if (event.key === 'Escape' && menu?.getAttribute('aria-expanded') === 'true') { setDocsOpen(false); menu.focus(); }
  });
  docsCompact.addEventListener?.('change', () => setDocsOpen(!docsCompact.matches && docsDesktopOpen));
  document.addEventListener('lithosharp:before-navigate', clearDocsPage);
  if (config.navigation !== false) {
    let pending;
    let displayed = location.pathname + location.search;
    const revision = doc => doc.querySelector('script[data-ls-assets]')?.dataset.lsAssets;
    history.scrollRestoration = 'manual';
    const eligible = link => {
      if (!link || link.target || link.hasAttribute('download') || link.hasAttribute('data-no-navigation')) return null;
      const url = new URL(link.href, location.href);
      return url.origin === location.origin && url.pathname.startsWith(config.basePath) && (url.pathname.endsWith('/') || url.pathname.endsWith('.html')) ? url : null;
    };
    const rememberScroll = () => history.replaceState({...history.state, lsScroll: [scrollX, scrollY]}, '', location.href);
    async function fetchPage(url, signal) {
      const response = await fetch(url, {signal, headers: {'Accept': 'text/html'}});
      if (!response.ok || !response.headers.get('content-type')?.includes('text/html') || new URL(response.url).origin !== location.origin) throw new Error('Full navigation required.');
      return response.text();
    }
    async function navigate(url, pop = false, scroll = null) {
      pending?.controller.abort();
      const controller = new AbortController();
      pending = {controller, url, pop, scroll};
      if (!pop) rememberScroll();
      try {
        const html = await fetchPage(url, controller.signal);
        const next = new DOMParser().parseFromString(html, 'text/html');
        if (revision(document) !== revision(next)) throw new Error('Site assets changed.');
        if (!next.querySelector('main #docs-main') || !next.querySelector('script[data-ls-navigation]') || next.querySelector('meta[http-equiv=refresh]')) throw new Error('Full navigation required.');
        if (controller.signal.aborted) return;
        const scripts = [...next.querySelectorAll('body script[type=module][src]')].map(script => new URL(script.getAttribute('src'), url).href);
        if (next.querySelector('script[data-ls-navigation]').getAttribute('src') !== document.querySelector('script[data-ls-navigation]').getAttribute('src'))
          throw new Error('A new client is available.');
        const styles = await prepareNavigationStyles(document, next, url, controller.signal);
        if (controller.signal.aborted) { styles.cancel(); return; }
        const selectors = 'title,meta[name=description],meta[name=robots],meta[property],link[rel=canonical],link[rel=alternate],link[rel=describedby]';
        document.dispatchEvent(new CustomEvent('lithosharp:before-navigate'));
        document.querySelectorAll('head ' + selectors.split(',').join(',head ')).forEach(element => element.remove());
        next.head.querySelectorAll(selectors).forEach(element => document.head.append(document.importNode(element, true)));
        document.documentElement.lang = next.documentElement.lang;
        document.documentElement.dir = next.documentElement.dir;
        styles.commit();
        document.body.replaceWith(document.importNode(next.body, true));
        if (!pop) history.pushState({lsScroll: [0,0]}, '', url);
        displayed = location.pathname + location.search;
        pending.pop = true;
        page();
        for (const source of scripts) {
          if (new URL(source).origin !== location.origin) throw new Error('External module requires full navigation.');
          const module = await import(source); if (controller.signal.aborted) return; await module.mount?.();
        }
        if (controller.signal.aborted) return;
        const target = url.hash ? document.getElementById(decodeURIComponent(url.hash.slice(1))) : document.querySelector('main');
        if (target) { target.setAttribute('tabindex', '-1'); target.focus({preventScroll: true}); }
        if (scroll) window.scrollTo(...scroll); else if (url.hash && target) target.scrollIntoView(); else window.scrollTo(0, 0);
        pending = null;
      } catch {
        if (controller.signal.aborted) return;
        if (url.href === location.href) location.reload();
        else location.assign(url);
      }
    }
    document.addEventListener('click', event => {
      if (event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
      const url = eligible(event.target.closest('a'));
      if (!url) return;
      if (url.pathname === location.pathname && url.search === location.search) {
        pending?.controller.abort(); pending = null;
        return;
      }
      event.preventDefault(); navigate(url);
    });
    document.addEventListener('lithosharp:reload', event => {
      event.preventDefault();
      if (pending) navigate(pending.url, pending.pop, pending.scroll);
      else navigate(new URL(location.href), true, [scrollX, scrollY]);
    });
    window.addEventListener('popstate', event => {
      if (displayed === location.pathname + location.search) {
        pending?.controller.abort();
        pending = null;
        return;
      }
      navigate(new URL(location.href), true, event.state?.lsScroll);
    });
    window.addEventListener('scroll', () => { if (!pending) rememberScroll(); }, {passive: true});
  }
  page();
}

export async function prepareNavigationStyles(document, next, url, signal) {
  const selector = 'link[rel=stylesheet]';
  const current = [...document.head.querySelectorAll(selector)];
  const available = [...current], added = [], desired = [];
  const key = (link, base) => JSON.stringify([new URL(link.getAttribute('href'), base).href,
    ...['media', 'integrity', 'crossorigin', 'referrerpolicy', 'title'].map(name => link.getAttribute(name))]);
  const waiting = [];
  const cancel = () => added.forEach(({link}) => link.remove());
  try {
    for (const source of next.head.querySelectorAll(selector)) {
      const sourceKey = key(source, url);
      const index = available.findIndex(link => key(link, document.baseURI) === sourceKey);
      if (index >= 0) {
        const link = available.splice(index, 1)[0];
        if (key(link, url) !== sourceKey)
          link.setAttribute('href', new URL(link.getAttribute('href'), document.baseURI).href);
        desired.push(link); continue;
      }
      const link = document.importNode(source, true);
      link.setAttribute('href', new URL(source.getAttribute('href'), url).href);
      const media = source.getAttribute('media');
      link.setAttribute('media', 'not all');
      added.push({link, media}); desired.push(link);
      waiting.push(new Promise((resolve, reject) => {
        const finish = error => {
          clearTimeout(timer); link.removeEventListener('load', loaded); link.removeEventListener('error', failed);
          signal.removeEventListener('abort', aborted);
          error ? reject(error) : resolve();
        };
        const loaded = () => finish(), failed = () => finish(new Error('Stylesheet unavailable.'));
        const aborted = () => finish(new Error('Navigation cancelled.'));
        const timer = setTimeout(failed, 10000);
        link.addEventListener('load', loaded, {once:true}); link.addEventListener('error', failed, {once:true});
        signal.addEventListener('abort', aborted, {once:true});
        if (signal.aborted) aborted(); else document.head.append(link);
      }));
    }
    await Promise.all(waiting);
    if (signal.aborted) throw new Error('Navigation cancelled.');
    return {cancel, commit() {
      const actual = [...document.head.querySelectorAll(selector)].filter(link => desired.includes(link));
      if (actual.some((link, index) => link !== desired[index])) desired.forEach(link => document.head.append(link));
      for (const {link, media} of added) media === null ? link.removeAttribute('media') : link.setAttribute('media', media);
      available.forEach(link => link.remove());
    }};
  } catch (error) { cancel(); throw error; }
}
