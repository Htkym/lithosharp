self.addEventListener('install', event => event.waitUntil(self.skipWaiting()));
self.addEventListener('activate', event => event.waitUntil((async () => {
  const scope = self.registration.scope;
  const prefix = 'lithosharp:' + new URL(scope).pathname + ':';
  for (const key of await caches.keys()) if (key.startsWith(prefix)) await caches.delete(key);
  await self.clients.claim();
  const clients = await self.clients.matchAll({type: 'window'});
  await self.registration.unregister();
  await Promise.all(clients.filter(client => client.url.startsWith(scope)).map(client => client.navigate(client.url)));
})()));
