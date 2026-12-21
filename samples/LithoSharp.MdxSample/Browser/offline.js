const prefix = 'lithosharp:' + new URL(self.registration.scope).pathname + ':';
const generation = prefix + version;
self.addEventListener('install', event => event.waitUntil((async () => {
  const cache = await caches.open(generation);
  try {
    await cache.addAll(manifest.map(({url, integrity}) =>
      new Request(new URL(url, self.registration.scope), {integrity, cache: 'reload'})));
  } catch (error) { await caches.delete(generation); throw error; }
})()));
self.addEventListener('message', event => {
  if (event.data?.type === 'lithosharp:activate') event.waitUntil(self.skipWaiting());
});
self.addEventListener('activate', event => event.waitUntil((async () => {
  const previous = (await caches.keys()).filter(key => key.startsWith(prefix) && key !== generation);
  for (const key of previous.slice(0, -1)) await caches.delete(key);
  await self.clients.claim();
})()));
self.addEventListener('fetch', event => {
  if (event.request.method !== 'GET' || !event.request.url.startsWith(self.registration.scope)) return;
  event.respondWith((async () => {
    const cache = await caches.open(generation);
    const cached = await cache.match(event.request, {ignoreSearch: event.request.mode === 'navigate'});
    if (cached) return cached;
    try { return await fetch(event.request); }
    catch (error) {
      const previous = (await caches.keys()).find(key => key.startsWith(prefix) && key !== generation);
      const fallback = previous && await caches.match(event.request, {cacheName: previous});
      if (fallback) return fallback;
      throw error;
    }
  })());
});
