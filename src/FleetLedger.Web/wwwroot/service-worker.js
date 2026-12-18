/* FleetLedger Production PWA Service Worker */
const CACHE_VERSION = 'fleetledger-v1.0.182';
const STATIC_CACHE = `${CACHE_VERSION}-static`;
const SHELL_CACHE = `${CACHE_VERSION}-shell`;
const READ_API_CACHE = `${CACHE_VERSION}-api-read`;

const OFFLINE_READ_API_PREFIXES = [
  '/api/dashboard',
  '/api/remittances',
  '/api/shifts',
  '/api/vehicles'
];

// Pre-cached static assets
const STATIC_ASSETS = [
  '/',
  '/offline.html',
  '/css/site.css',
  '/js/app.js',
  '/js/modules/statement-workspace.js',
  '/js/modules/admin.js',
  '/js/modules/accounting.js',
  '/js/users-admin.js',
  '/js/pwa.js',
  '/js/realtime.js',
  '/manifest.webmanifest',
  '/icons/icon.svg',
  '/icons/icon-192.png',
  '/icons/icon-512.png',
  '/icons/icon-maskable-512.png'
];

// Install: pre-cache static assets and app shell
self.addEventListener('install', (event) => {
  event.waitUntil(
    caches.open(STATIC_CACHE).then((cache) => {
      return cache.addAll(STATIC_ASSETS);
    })
  );
  self.skipWaiting();
});

// Activate: clean up obsolete caches
self.addEventListener('activate', (event) => {
  event.waitUntil(
    caches.keys().then((cacheNames) => {
      return Promise.all(
        cacheNames
          .filter((name) => name.startsWith('fleetledger-') && name !== STATIC_CACHE && name !== SHELL_CACHE && name !== READ_API_CACHE)
          .map((name) => {
            console.log('[ServiceWorker] Removing obsolete cache:', name);
            return caches.delete(name);
          })
      );
    }).then(() => self.clients.claim())
  );
});

// Fetch routing
self.addEventListener('fetch', (event) => {
  const url = new URL(event.request.url);

  // 1. Never handle non-GET requests in Service Worker
  if (event.request.method !== 'GET') {
    return;
  }

  // 1b. Bypass Service Worker for external/third-party origins (Google Fonts, CDNs)
  // Let browser native HTTP pipeline handle external resources directly
  if (url.origin !== self.location.origin) {
    return;
  }

  // 2. Bypass Service Worker for SignalR real-time hubs & WebSockets
  if (url.pathname.startsWith('/hubs/') || url.protocol === 'ws:' || url.protocol === 'wss:') {
    return;
  }

  // 3. Offline-resilient network-first cache for safe read-only operational endpoints
  if (OFFLINE_READ_API_PREFIXES.some((prefix) => url.pathname.startsWith(prefix))) {
    event.respondWith(
      fetch(event.request)
        .then((networkRes) => {
          if (networkRes && networkRes.ok) {
            const copy = networkRes.clone();
            caches.open(READ_API_CACHE).then((cache) => cache.put(event.request, copy));
          }
          return networkRes;
        })
        .catch(async () => {
          const cached = await caches.match(event.request, { ignoreSearch: true });
          if (cached) return cached;
          return new Response(
            JSON.stringify({
              success: false,
              message: 'You are offline and no cached snapshot is available yet.',
              isOffline: true
            }),
            { status: 503, headers: { 'Content-Type': 'application/json' } }
          );
        })
    );
    return;
  }

  // 4. Strict Network-Only for Authenticated and Financial APIs
  // NEVER cache sensitive financial, transaction, report, or auth endpoints
  if (url.pathname.startsWith('/api/') ||
    url.pathname.startsWith('/auth/') ||
    url.pathname.startsWith('/logout')) {
    event.respondWith(
      fetch(event.request).catch(() => {
        return new Response(
          JSON.stringify({
            success: false,
            message: 'You are offline. Live connection required for financial operations.',
            isOffline: true
          }),
          {
            status: 503,
            headers: { 'Content-Type': 'application/json' }
          }
        );
      })
    );
    return;
  }

  // 4a. App Logic and Stylesheets (/js/, /css/) -> Network-First with Cache Fallback
  if (url.pathname.startsWith('/css/') || url.pathname.startsWith('/js/')) {
    event.respondWith(
      fetch(event.request)
        .then((networkResponse) => {
          if (networkResponse && networkResponse.status === 200) {
            const responseClone = networkResponse.clone();
            caches.open(STATIC_CACHE).then((cache) => cache.put(event.request, responseClone));
          }
          return networkResponse;
        })
        .catch(async () => {
          const cached = await caches.match(event.request, { ignoreSearch: true });
          if (cached) return cached;
          return new Response('/* Asset offline */', {
            status: 503,
            headers: { 'Content-Type': url.pathname.endsWith('.css') ? 'text/css' : 'application/javascript' }
          });
        })
    );
    return;
  }

  // 4b. Static Media Assets (icons, fonts, images) -> Cache-First, fallback to network
  if (url.pathname.startsWith('/icons/') ||
    url.pathname.endsWith('.svg') ||
    url.pathname.endsWith('.png') ||
    url.pathname.endsWith('.woff2') ||
    url.pathname === '/manifest.webmanifest') {
    event.respondWith(
      caches.match(event.request).then((cachedResponse) => {
        if (cachedResponse) {
          return cachedResponse;
        }
        return fetch(event.request)
          .then((networkResponse) => {
            if (networkResponse && networkResponse.status === 200) {
              const responseClone = networkResponse.clone();
              caches.open(STATIC_CACHE).then((cache) => cache.put(event.request, responseClone));
            }
            return networkResponse;
          })
          .catch(() => new Response('', { status: 404, statusText: 'Not Found' }));
      })
    );
    return;
  }

  // 5. HTML Navigation Pages & SPA Routes -> Network-First, fallback to cached shell / offline page
  const isSpaRoute = !url.pathname.includes('.')
    && !url.pathname.startsWith('/api/')
    && !url.pathname.startsWith('/hubs/');
  const isNav = event.request.mode === 'navigate'
    || event.request.headers.get('accept')?.includes('text/html')
    || isSpaRoute;

  if (isNav) {
    event.respondWith(
      fetch(event.request)
        .then((networkResponse) => {
          if (networkResponse && networkResponse.status === 200) {
            const responseClone = networkResponse.clone();
            caches.open(SHELL_CACHE).then((cache) => cache.put(event.request, responseClone));
          }
          return networkResponse;
        })
        .catch(async () => {
          // 1. Fallback to cached route page if available
          const cachedPage = await caches.match(event.request);
          if (cachedPage) return cachedPage;

          // 2. Fallback to App Shell root ('/')
          const appShell = await caches.match('/');
          if (appShell) return appShell;

          // 3. Fallback to offline page
          const offlinePage = await caches.match('/offline.html');
          if (offlinePage) return offlinePage;

          return new Response('<!DOCTYPE html><html><body><h1>Offline</h1><p>Connection unavailable.</p></body></html>', {
            status: 503,
            headers: { 'Content-Type': 'text/html' }
          });
        })
    );
    return;
  }

  // 6. Default Fallback Handler (Guaranteed non-null Response)
  event.respondWith(
    fetch(event.request)
      .then((networkResponse) => networkResponse)
      .catch(async () => {
        const cached = await caches.match(event.request);
        if (cached) return cached;
        return new Response('Resource unavailable offline', {
          status: 503,
          statusText: 'Service Unavailable',
          headers: { 'Content-Type': 'text/plain' }
        });
      })
  );
});

// Support update notifications from client
self.addEventListener('message', (event) => {
  if (event.data && event.data.type === 'SKIP_WAITING') {
    self.skipWaiting();
  }
});
