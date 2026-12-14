/**
 * FleetLedger Real-Time Updates via SignalR
 * TASK-02: Connects to /hubs/fleet and listens for server push events.
 * Subscribed groups: Dashboard, Remittances, BankRecon, Notifications
 */
(function () {
  'use strict';

  // Only initialize if @microsoft/signalr is loaded
  if (typeof signalR === 'undefined') {
    console.warn('[FleetRT] SignalR library not loaded. Real-time updates disabled.');
    return;
  }

  const connection = new signalR.HubConnectionBuilder()
    .withUrl('/hubs/fleet')
    .withAutomaticReconnect([2000, 5000, 10000, 30000])
    .configureLogging(signalR.LogLevel.None)
    .build();

  // Server→Client event handlers (guarded by activeSection to avoid redundant background fetches)
  connection.on('dashboardUpdated', () => {
    if (window.FleetLedger?.activeSection === 'dashboard' && typeof window.FleetLedger.loadDashboard === 'function') {
      window.FleetLedger.loadDashboard(null, { silent: true, force: true });
    }
  });

  connection.on('remittancesUpdated', () => {
    const sec = window.FleetLedger?.activeSection;
    if ((sec === 'remittances' || sec === 'financial-hub') && typeof window.FleetLedger.loadRemittances === 'function') {
      window.FleetLedger.loadRemittances();
    }
  });

  connection.on('bankReconUpdated', () => {
    const sec = window.FleetLedger?.activeSection;
    if ((sec === 'bank-recon' || sec === 'financial-hub') && typeof window.FleetLedger.loadBankRecon === 'function') {
      window.FleetLedger.loadBankRecon();
    }
  });

  connection.on('maintenanceUpdated', () => {
    if (window.FleetLedger?.activeSection === 'maintenance' && typeof window.FleetLedger.loadMaintenance === 'function') {
      window.FleetLedger.loadMaintenance();
    }
  });

  connection.on('expensesUpdated', () => {
    if (window.FleetLedger?.activeSection === 'expenses' && typeof window.FleetLedger.loadExpenses === 'function') {
      window.FleetLedger.loadExpenses();
    }
  });

  connection.on('notificationBadge', (count) => {
    const numericCount = Number(count) || 0;
    const badge = document.getElementById('holiday-notif-badge');
    if (badge) {
      badge.textContent = String(numericCount);
      badge.style.display = numericCount > 0 ? 'inline-flex' : 'none';
    }
    if (window.FleetLedger && typeof window.FleetLedger.loadHolidayNotifications === 'function') {
      window.FleetLedger.loadHolidayNotifications({ allowToast: false });
    }
  });

  connection.on('notificationItem', (data) => {
    if (data) {
      showToast(data.title || 'Notification', data.message || '', data.severity || 'info');
    }
    if (window.FleetLedger && typeof window.FleetLedger.loadHolidayNotifications === 'function') {
      window.FleetLedger.loadHolidayNotifications({ allowToast: false });
    }
  });

  // Connect and subscribe to groups based on active view
  async function start() {
    // Only connect if user is authenticated (app-layout is visible)
    const appLayout = document.getElementById('app-layout');
    if (!appLayout || appLayout.style.display === 'none') {
      return;
    }

    if (connection.state === signalR.HubConnectionState.Connected ||
      connection.state === signalR.HubConnectionState.Connecting) {
      return;
    }

    try {
      await connection.start();
      console.log('[FleetRT] SignalR connected');

      // Subscribe to all update groups
      await connection.invoke('Subscribe', 'Dashboard');
      await connection.invoke('Subscribe', 'Remittances');
      await connection.invoke('Subscribe', 'BankRecon');
      await connection.invoke('Subscribe', 'Maintenance');
      await connection.invoke('Subscribe', 'Expenses');
      await connection.invoke('Subscribe', 'Notifications');
    } catch (err) {
      if (err.message && err.message.includes('401')) {
        console.info('[FleetRT] Authentication required for real-time updates.');
      } else {
        console.warn('[FleetRT] SignalR connection failed:', err.message);
      }
    }
  }

  async function stop() {
    if (connection.state === signalR.HubConnectionState.Connected ||
      connection.state === signalR.HubConnectionState.Connecting) {
      try {
        await connection.stop();
        console.log('[FleetRT] SignalR disconnected');
      } catch (err) {
        console.warn('[FleetRT] SignalR disconnect error:', err.message);
      }
    }
  }

  connection.onreconnected(() => {
    console.log('[FleetRT] SignalR reconnected');
    connection.invoke('Subscribe', 'Dashboard').catch(() => { });
    connection.invoke('Subscribe', 'Remittances').catch(() => { });
    connection.invoke('Subscribe', 'BankRecon').catch(() => { });
    connection.invoke('Subscribe', 'Maintenance').catch(() => { });
    connection.invoke('Subscribe', 'Expenses').catch(() => { });
    connection.invoke('Subscribe', 'Notifications').catch(() => { });
  });

  // Only auto-connect if already logged in and app-layout is visible
  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', () => {
      const appLayout = document.getElementById('app-layout');
      if (appLayout && appLayout.style.display !== 'none') {
        start();
      }
    });
  } else {
    const appLayout = document.getElementById('app-layout');
    if (appLayout && appLayout.style.display !== 'none') {
      start();
    }
  }

  // Toast helper (creates a safe, XSS-escaped dismissible toast in the corner)
  function showToast(title, message, severity = 'info') {
    if (window.FleetLedger && typeof window.FleetLedger.showToast === 'function') {
      window.FleetLedger.showToast(title, message, severity);
      return;
    }
    const colors = { info: '#6366F1', success: '#10B981', warning: '#F59E0B', danger: '#EF4444' };
    const toast = document.createElement('div');
    toast.style.cssText = `
      position:fixed; bottom:24px; right:24px; z-index:9999;
      background:var(--bg-card,#1e293b); color:var(--text-primary,#f1f5f9);
      padding:14px 18px; border-radius:10px; max-width:380px;
      box-shadow:0 8px 32px rgba(0,0,0,0.4);
      border-left:4px solid ${colors[severity] || colors.info};
      animation:slideIn 0.3s ease;
    `;
    const strong = document.createElement('strong');
    strong.style.cssText = 'display:block;margin-bottom:4px;font-size:0.9rem;';
    strong.textContent = String(title ?? '');
    const span = document.createElement('span');
    span.style.cssText = 'font-size:0.82rem;color:var(--text-muted,#94a3b8);';
    span.textContent = String(message ?? '');
    toast.appendChild(strong);
    toast.appendChild(span);
    document.body.appendChild(toast);
    setTimeout(() => { toast.style.opacity = '0'; toast.style.transition = 'opacity 0.5s'; setTimeout(() => toast.remove(), 500); }, 4000);
  }

  // Expose for lifecycle and manual triggering
  window.FleetRealTime = { connection, showToast, start, stop };
})();
