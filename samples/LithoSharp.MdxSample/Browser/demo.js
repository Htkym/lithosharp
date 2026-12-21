let consent = false;
function record() {
  const button = document.querySelector('[data-consent]');
  button.hidden = false;
  button.setAttribute('aria-pressed', String(consent));
  if (consent)
    void fetch(new URL('./metrics', import.meta.url), {method: 'POST', headers: {'Content-Type': 'application/json'},
      body: JSON.stringify({path: location.pathname}), credentials: 'omit', referrerPolicy: 'no-referrer'}).catch(() => {});
}
document.addEventListener('lithosharp:consent', event => {
  const granted = event.detail?.granted === true;
  if (consent === granted) return;
  consent = granted;
  record();
});
document.addEventListener('click', event => {
  if (event.target.closest('[data-consent]'))
    document.dispatchEvent(new CustomEvent('lithosharp:consent', {detail: {granted: !consent}}));
});
document.addEventListener('lithosharp:page', record);
record();

if ('serviceWorker' in navigator) {
  const registration = await navigator.serviceWorker.register(new URL('./sw.js', import.meta.url));
  if (registration) {
    const refresh = () => {
      document.querySelector('[data-ls-update]').hidden = !(registration.active && registration.waiting);
    };
    function observe() {
      registration.installing?.addEventListener('statechange', refresh);
      refresh();
    }
    registration.addEventListener('updatefound', observe);
    document.addEventListener('lithosharp:page', refresh);
    document.addEventListener('click', event => {
      if (event.target.closest('[data-ls-update]') && registration.waiting) {
        navigator.serviceWorker.addEventListener('controllerchange', () => location.reload(), {once: true});
        registration.waiting.postMessage({type: 'lithosharp:activate'});
      }
    });
    observe();
  }
}
