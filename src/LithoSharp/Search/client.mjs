(() => {
  const cache = new Map();
  function load(url) {
    if (!cache.has(url)) {
      const pending = fetch(url, {mode: 'same-origin', cache: 'no-cache'}).then(response => {
        if (!response.ok) throw new Error('Search unavailable');
        return url.endsWith('.bin') ?
          new Response(response.body.pipeThrough(new DecompressionStream('gzip'))).json() : response.json();
      }).catch(error => {
        if (cache.get(url) === pending) cache.delete(url);
        throw error;
      });
      if (cache.size >= 128) cache.delete(cache.keys().next().value);
      cache.set(url, pending);
    }
    return cache.get(url);
  }

  function script(code) {
    if (code >= 0x3040 && code <= 0x309f) return 1;
    if (code >= 0x30a0 && code <= 0x30ff || code >= 0x31f0 && code <= 0x31ff) return 2;
    if (code === 0x3005 || code === 0x3007 || code >= 0x3400 && code <= 0x4dbf ||
        code >= 0x4e00 && code <= 0x9fff || code >= 0xf900 && code <= 0xfaff ||
        code >= 0x20000 && code <= 0x323af) return 3;
    if (code >= 0xac00 && code <= 0xd7a3) return 4;
    return 0;
  }

  function tokenize(query) {
    const terms = new Set();
    let kind = 0, run = [];
    function flush() {
      if (!kind) {
        const words = run.join('').match(/(?:--|@|(?<![a-z0-9_])\.)?[\p{L}\p{N}_]+(?:-[\p{L}\p{N}_]+)*(?:#|\+\+)?/gu);
        for (const word of words ?? []) terms.add(word);
      } else if (run.length === 1) {
        terms.add(run[0]);
      } else {
        for (let i = 1; i < run.length; i++) terms.add(run[i - 1] + run[i]);
      }
      run = [];
    }
    for (const character of query.normalize('NFKC').toLowerCase()) {
      const next = script(character.codePointAt(0));
      if (next !== kind) flush();
      kind = next;
      run.push(character);
    }
    flush();
    return [...terms];
  }

  function bucket(token, count) {
    let hash = 2166136261;
    for (let i = 0; i < token.length; i++) hash = Math.imul(hash ^ token.charCodeAt(i), 16777619);
    return hash & (count - 1);
  }

  function* matches(posting) {
    if (Array.isArray(posting)) {
      let packed = 0;
      for (const delta of posting) yield packed += delta;
    } else {
      const bytes = atob(posting);
      for (let i = 0; i < bytes.length; i++) {
        const value = bytes.charCodeAt(i);
        for (let shift = 0; shift < 8; shift += 2) {
          const weight = (value >> shift) & 3;
          if (weight) yield i * 16 + shift * 2 + weight;
        }
      }
    }
  }

  async function search(index, query, limit = 10) {
    const tokens = tokenize(query);
    const empty = {hits: [], total: 0};
    if (!tokens.length || tokens.length > 64) return empty;
    const header = await load(index);
    const occupied = header.buckets && atob(header.buckets);
    const lists = await Promise.all(tokens.map(async token => {
      let terms = header.terms;
      if (occupied) {
        const id = bucket(token, occupied.length * 8);
        if (!(occupied.charCodeAt(id >> 3) & (1 << (id & 7)))) return undefined;
        terms = await load(new URL('search/i' + id + '.bin', index).href);
      }
      return Object.hasOwn(terms, token) ? terms[token] : undefined;
    }));
    if (lists.some(list => !list)) return empty;
    let scores;
    for (const list of lists.sort((a, b) => a.length - b.length)) {
      const next = new Map();
      for (const packed of matches(list)) {
        const id = packed >>> 2;
        if (!scores || scores.has(id)) next.set(id, (scores?.get(id) ?? 0) + (packed & 3));
      }
      if (!next.size) return empty;
      scores = next;
    }
    const ranked = [...scores].sort((a, b) => b[1] - a[1] || a[0] - b[0]);
    const hits = await Promise.all(ranked.slice(0, limit).map(async ([id]) => {
      const row = header.entries ? header.entries[id] :
        (await load(new URL('search/s' + Math.floor(id / header.group) + '.bin', index).href))[id % header.group];
      const [url, title, heading, body] = row;
      return {url, title: heading && heading !== title ? title + ' · ' + heading : title, body};
    }));
    return {hits, total: ranked.length};
  }

  if (typeof document === 'undefined') return search;
  const state = globalThis[Symbol.for('lithosharp.search')] ??= {widgets: new WeakSet(), counter: 0};
  function connect(widget) {
    if (state.widgets.has(widget)) return;
    const input = widget.querySelector('input[type=search]');
    const results = widget.querySelector('[data-results]');
    const status = widget.querySelector('[role=status]');
    if (!input || !results || !status) return;
    state.widgets.add(widget);
    const index = new URL(widget.dataset.index, document.baseURI).href;
    const base = new URL('.', index);
    const autocomplete = widget.hasAttribute('data-site-autocomplete');
    const panel = widget.querySelector('[data-autocomplete-panel]');
    const japanese = (widget.dataset.locale || document.documentElement.lang).startsWith('ja');
    let request = 0, selected = -1, timer, composing = false;
    const select = position => {
      const links = results.querySelectorAll('a');
      if (!links.length) return;
      selected = (position + links.length) % links.length;
      links.forEach((link, i) => {
        link.setAttribute('aria-selected', String(i === selected));
        link.closest('article').classList.toggle('website-search-selected', i === selected);
      });
      input.setAttribute('aria-activedescendant', links[selected].id);
      return links[selected];
    };
    const show = open => {
      if (!autocomplete) return;
      widget.toggleAttribute('data-search-open', open);
      input.setAttribute('aria-expanded', String(open));
      if (panel) panel.hidden = !open;
      if (!open) input.removeAttribute('aria-activedescendant');
    };
    function close() {
      request++;
      clearTimeout(timer);
      show(false);
    }
    async function render(id, value, limit) {
      status.textContent = japanese ? '検索中…' : 'Searching…';
      try {
        const {hits, total} = await search(index, value, limit);
        if (id !== request || !widget.isConnected) return;
        const fragment = document.createDocumentFragment();
        for (const hit of hits) {
          const url = new URL(hit.url, location.href);
          if (url.origin !== location.origin || !url.pathname.startsWith(base.pathname) ||
              !['http:', 'https:'].includes(url.protocol)) continue;
          const article = document.createElement('article');
          const link = document.createElement('a');
          link.href = url.href;
          link.textContent = hit.title;
          const excerpt = document.createElement('p');
          excerpt.textContent = hit.body;
          if (autocomplete) {
            link.id = results.id + '-' + fragment.childElementCount;
            link.setAttribute('role', 'option');
            link.tabIndex = -1;
            link.append(excerpt);
            article.append(link);
          } else {
            article.append(link, excerpt);
          }
          fragment.append(article);
        }
        const visible = fragment.childElementCount;
        if (!autocomplete && total > limit) {
          const more = document.createElement('button');
          more.type = 'button';
          more.textContent = japanese ? 'さらに表示' : 'Show more';
          more.addEventListener('click', () => render(++request, value, limit + 10));
          fragment.append(more);
        }
        results.replaceChildren(fragment);
        if (autocomplete) select(0);
        status.textContent = japanese ? visible + ' 件を表示（全 ' + total + ' 件）' : 'Showing ' + visible + ' of ' + total + ' results';
      } catch {
        if (id === request && widget.isConnected)
          status.textContent = japanese ? '検索できません。再入力してください。' : 'Search is unavailable. Try typing again.';
      }
    }
    function update() {
      close();
      results.replaceChildren();
      status.textContent = '';
      const value = input.value.trim();
      if (!value || composing) return;
      show(true);
      const id = request;
      timer = setTimeout(() => render(id, value, 10), 80);
    }
    input.addEventListener('compositionstart', () => { composing = true; close(); });
    input.addEventListener('compositionend', () => { composing = false; update(); });
    input.addEventListener('input', update);
    if (!autocomplete) {
      input.value = new URL(location.href).searchParams.get('q') ?? '';
      update();
      return;
    }
    results.id ||= 'ls-search-' + ++state.counter;
    results.setAttribute('role', 'listbox');
    results.setAttribute('aria-label', input.getAttribute('aria-label') || (japanese ? '検索結果' : 'Search results'));
    input.setAttribute('role', 'combobox');
    input.setAttribute('aria-autocomplete', 'list');
    input.setAttribute('aria-controls', results.id);
    show(false);
    input.addEventListener('focus', update);
    widget.addEventListener('focusout', event => { if (!widget.contains(event.relatedTarget)) close(); });
    widget.addEventListener('submit', event => {
      if (composing) { event.preventDefault(); return; }
      if (!input.value.trim()) { event.preventDefault(); return; }
      const link = results.querySelector('a[aria-selected=true]');
      if (link && widget.hasAttribute('data-search-open')) {
        event.preventDefault();
        link.click();
      }
    });
    widget.addEventListener('click', event => {
      if (event.target.closest('[data-autocomplete-clear]')) { input.value = ''; update(); input.focus(); }
      if (event.target.closest('[data-autocomplete-close]')) { input.focus(); close(); }
    });
    input.addEventListener('keydown', event => {
      if (event.isComposing || composing) return;
      if (event.key === 'Escape') {
        event.preventDefault();
        close();
      } else if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
        event.preventDefault();
        show(true);
        select(selected + (event.key === 'ArrowDown' ? 1 : -1))?.scrollIntoView({block: 'nearest'});
      }
    });
  }
  function start() {
    for (const widget of document.querySelectorAll('[data-site-autocomplete],[data-site-search]')) connect(widget);
  }
  if (!state.listening) {
    state.listening = true;
    document.addEventListener('lithosharp:reload', () => cache.clear());
    document.addEventListener('lithosharp:page', start);
    document.addEventListener('keydown', event => {
      if ((event.ctrlKey || event.metaKey) && !event.altKey && event.key.toLowerCase() === 'k') {
        const input = document.querySelector('[data-site-autocomplete] input[type=search]');
        if (input) { event.preventDefault(); input.focus(); }
      }
    });
  }
  start();
})();
