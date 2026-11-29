/* MatGit service worker: the app as a PWA – small on purpose.
   - Static files (toolkit, styles, scripts, icons): from the cache first, refreshed in the background.
   - The pages to read (overview, explore, my repositories and issues, the code, commits, issues and pull requests of a repository) come from the network; a copy of
     the last ones is kept, so without a network what was seen last is still shown (read-only: every change needs the network). Other pages without a network: the
     offline page with a button to try again.
   - Git over HTTP, raw files, archives, the platform API, the search suggestions and every change (POST) are never touched. */
const VERSION = 'matgit-v1';
const PAGES = 'mg-pages';
const SHELL = [
  '/offline.html', '/js/offline.js', '/js/pwa.js', '/js/repo.js', '/matui/matui.css', '/matui/matui.js', '/matui/matui.boot.js', '/css/app.css', '/favicon.svg',
  '/img/icon-192.png', '/img/icon-512.png', '/img/logo/matgit-logo.svg', '/img/logo/matgit-logo-dark.svg', '/img/logo/matgit-mark.svg', '/manifest.webmanifest',
];
const MAX_PAGES = 120;

self.addEventListener('install', event => {
  event.waitUntil(caches.open(VERSION).then(cache => cache.addAll(SHELL)).then(() => self.skipWaiting()));
});

self.addEventListener('activate', event => {
  event.waitUntil(caches.keys()
    .then(keys => Promise.all(keys.filter(k => k !== VERSION && k !== PAGES).map(k => caches.delete(k))))
    .then(() => self.clients.claim()));
});

// signing out clears what was kept for this person (sent by pwa.js)
self.addEventListener('message', event => {
  if (event.data === 'mg-clear') {
    event.waitUntil(caches.delete(PAGES));
  }
});

const isStatic = url => /^\/(matui|css|js|img)\//.test(url.pathname) || ['/favicon.svg', '/manifest.webmanifest', '/offline.html'].includes(url.pathname);

// the addresses git and downloads use: never cached, never answered by the worker
const isGit = url => /\/(info\/refs|git-upload-pack|git-receive-pack)$/.test(url.pathname) || /^\/[^/]+\/[^/]+\/(raw|archive)\//.test(url.pathname);

// pages to read: the app's own lists and the pages of a repository that only show something
const isReadPage = url => /^\/(Overview|Explore|Explore\/Users|Explore\/Organizations|Repositories|Issues|Organizations)$/i.test(url.pathname)
  || /^\/[^/]+\/[^/]+(\/(src|commits|commit|issues|pulls|branches|tags|labels)(\/.*)?)?$/.test(url.pathname) && !/\/(edit|new|settings|fork|compare)(\/|$)/.test(url.pathname);

function trim(cache, max) {
  return cache.keys().then(keys => (keys.length > max ? Promise.all(keys.slice(0, keys.length - max).map(k => cache.delete(k))) : undefined));
}

function networkFirst(request, cacheName, max, fallback) {
  return fetch(request).then(response => {
    if (response.ok) {
      const copy = response.clone();
      caches.open(cacheName).then(cache => cache.put(request, copy).then(() => trim(cache, max)));
    }
    return response;
  }).catch(() => caches.open(cacheName).then(cache => cache.match(request)).then(hit => hit || (fallback ? caches.match(fallback) : Response.error())));
}

self.addEventListener('fetch', event => {
  const request = event.request;
  if (request.method !== 'GET') return;
  const url = new URL(request.url);
  if (url.origin !== self.location.origin || url.pathname === '/sw.js' || url.pathname === '/health') return;
  if (/^\/(api|live|Account|Admin)(\/|$)/i.test(url.pathname) || isGit(url)) return;

  if (request.mode === 'navigate') {
    event.respondWith(isReadPage(url) ? networkFirst(request, PAGES, MAX_PAGES, '/offline.html') : fetch(request).catch(() => caches.match('/offline.html')));
    return;
  }

  // scripts and styles without a version in the address: from the network while there is one, so a new build is used at once
  if (isStatic(url) && !url.search.includes('v=') && /^\/(js|css)\//.test(url.pathname)) { event.respondWith(networkFirst(request, VERSION, 500)); return; }

  if (isStatic(url)) {
    event.respondWith(caches.open(VERSION).then(cache => cache.match(request).then(hit => {
      const fresh = fetch(request).then(response => { if (response.ok) cache.put(request, response.clone()); return response; }).catch(() => hit);
      return hit || fresh;
    })));
  }
});
