// FleetLedger PWA Client Controller
(function () {
  'use strict';

  let deferredPrompt = null;
  let newWorker = null;
  let userRequestedUpdate = false;

  // 1. Service Worker Registration
  if ('serviceWorker' in navigator) {
    window.addEventListener('load', () => {
      navigator.serviceWorker.register('/service-worker.js')
        .then((reg) => {
          console.log('[FleetLedger PWA] Service Worker registered with scope:', reg.scope);

          // Listen for update found
          reg.addEventListener('updatefound', () => {
            newWorker = reg.installing;
            if (!newWorker) return;

            newWorker.addEventListener('statechange', () => {
              if (newWorker.state === 'installed' && navigator.serviceWorker.controller) {
                // Apply update silently in background without annoying popups
                newWorker.postMessage({ type: 'SKIP_WAITING' });
              }
            });
          });
        })
        .catch((err) => {
          console.warn('[FleetLedger PWA] Service Worker registration failed:', err);
        });

      // Refresh page ONLY when user explicitly clicked Update Now
      let refreshing = false;
      navigator.serviceWorker.addEventListener('controllerchange', () => {
        if (!refreshing && userRequestedUpdate) {
          refreshing = true;
          window.location.reload();
        }
      });
    });
  }

  // 2. In-App Install Prompt Handling
  window.addEventListener('beforeinstallprompt', (e) => {
    const installBtn = document.getElementById('pwa-install-btn');
    const installBanner = document.getElementById('pwa-install-banner');
    if (installBtn || installBanner) {
      e.preventDefault();
      deferredPrompt = e;
      if (installBtn) installBtn.style.display = 'inline-flex';
      if (installBanner) installBanner.style.display = 'flex';
    }
  });

  window.addEventListener('appinstalled', () => {
    deferredPrompt = null;
    const installBtn = document.getElementById('pwa-install-btn');
    const installBanner = document.getElementById('pwa-install-banner');
    if (installBtn) installBtn.style.display = 'none';
    if (installBanner) installBanner.style.display = 'none';
    console.log('[FleetLedger PWA] App installed successfully.');
  });

  window.installFleetLedgerPWA = function () {
    if (!deferredPrompt) {
      alert('To install FleetLedger: open browser menu (⋮) and tap "Add to Home screen" or "Install App".');
      return;
    }
    deferredPrompt.prompt();
    deferredPrompt.userChoice.then((choiceResult) => {
      if (choiceResult.outcome === 'accepted') {
        console.log('[FleetLedger PWA] User accepted the install prompt');
      }
      deferredPrompt = null;
    });
  };

  // 3. Online / Offline Connectivity Notifications
  function updateOnlineStatus() {
    const isOnline = navigator.onLine;
    let banner = document.getElementById('network-status-banner');
    if (!banner) {
      banner = document.createElement('div');
      banner.id = 'network-status-banner';
      banner.className = 'network-status-banner';
      document.body.appendChild(banner);
    }

    if (!isOnline) {
      banner.innerHTML = `
        <div class="network-status-content offline">
          <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2">
            <line x1="1" y1="1" x2="23" y2="23"></line>
            <path d="M16.72 11.06A10.94 10.94 0 0 1 19 12.55"></path>
            <path d="M5 12.55a10.94 10.94 0 0 1 5.17-2.39"></path>
          </svg>
          <span>You are offline. Some FleetLedger features require an internet connection.</span>
        </div>
      `;
      banner.classList.add('visible', 'offline');
      banner.classList.remove('online');
    } else {
      if (banner.classList.contains('offline')) {
        banner.innerHTML = `
          <div class="network-status-content online">
            <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2">
              <path d="M5 12.55a11 11 0 0 1 14.08 0"></path>
              <path d="M1.42 9a16 16 0 0 1 21.16 0"></path>
              <circle cx="12" cy="20" r="1"></circle>
            </svg>
            <span>Connected. Live synchronization restored.</span>
          </div>
        `;
        banner.classList.add('visible', 'online');
        banner.classList.remove('offline');
        setTimeout(() => {
          banner.classList.remove('visible');
        }, 3500);
      }
    }
  }

  window.addEventListener('online', updateOnlineStatus);
  window.addEventListener('offline', updateOnlineStatus);

  // 4. Update Handler (Silent update without intrusive popups)
  window.dismissPwaUpdate = function () {
    const updateBanner = document.getElementById('pwa-update-banner');
    if (updateBanner) updateBanner.remove();
  };

  window.applyPwaUpdate = function () {
    const updateBanner = document.getElementById('pwa-update-banner');
    if (updateBanner) updateBanner.remove();
    if (newWorker) {
      newWorker.postMessage({ type: 'SKIP_WAITING' });
    } else if (navigator.serviceWorker && navigator.serviceWorker.controller) {
      navigator.serviceWorker.controller.postMessage({ type: 'SKIP_WAITING' });
    }
  };

  // Immediate purge of any lingering banner elements
  const lingeringBanner = document.getElementById('pwa-update-banner');
  if (lingeringBanner) lingeringBanner.remove();

  // Run on initial load
  window.addEventListener('DOMContentLoaded', () => {
    updateOnlineStatus();
  });
})();
