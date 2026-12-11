// FleetLedger Web Client Application Logic
(function () {
  'use strict';

  const UI_ICONS = {
    view: '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2"><path d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8-11-8z"></path><circle cx="12" cy="12" r="3"></circle></svg>',
    edit: '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2"><path d="M11 4H4a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2v-7"></path><path d="M18.5 2.5a2.121 2.121 0 0 1 3 3L12 15l-4 1 1-4 9.5-9.5z"></path></svg>',
    status: '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2"><circle cx="12" cy="12" r="3"></circle><path d="M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 0 1 0 2.83 2 2 0 0 1-2.83 0l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 0 1-2 2 2 2 0 0 1-2-2v-.09A1.65 1.65 0 0 0 9 19.4a1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 0 1-2.83 0 2 2 0 0 1 0-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 0 1-2-2 2 2 0 0 1 2-2h.09A1.65 1.65 0 0 0 4.6 9a1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 0 1 0-2.83 2 2 0 0 1 2.83 0l.06.06a1.65 1.65 0 0 0 1.82.33H9a1.65 1.65 0 0 0 1-1.51V3a2 2 0 0 1 2-2 2 2 0 0 1 2 2v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 0 1 2.83 0 2 2 0 0 1 0 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82V9a1.65 1.65 0 0 0 1.51 1H21a2 2 0 0 1 2 2 2 2 0 0 1-2 2h-.09a1.65 1.65 0 0 0-1.51 1z"></path></svg>',
    delete: '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2"><polyline points="3 6 5 6 21 6"></polyline><path d="M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6m3 0V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2"></path></svg>',
    cancel: '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2"><line x1="18" y1="6" x2="6" y2="18"></line><line x1="6" y1="6" x2="18" y2="18"></line></svg>',
    warning: '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2"><path d="M10.29 3.86L1.82 18a2 2 0 0 0 1.71 3h16.94a2 2 0 0 0 1.71-3L13.71 3.86a2 2 0 0 0-3.42 0z"></path><line x1="12" y1="9" x2="12" y2="13"></line><line x1="12" y1="17" x2="12.01" y2="17"></line></svg>',
    check: '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2"><polyline points="20 6 9 17 4 12"></polyline></svg>',
    refresh: '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2"><polyline points="23 4 23 10 17 10"></polyline><polyline points="1 20 1 14 7 14"></polyline><path d="M3.51 9a9 9 0 0 1 14.85-3.36L23 10M1 14l4.64 4.36A9 9 0 0 0 20.49 15"></path></svg>'
  };
  // Global App State
  window.FleetLedger = {
    activeSection: 'dashboard',
    currency: 'KES',
    currentUser: null,

    init: async function () {
      this.bindNavigation();
      this.bindTheme();
      window.addEventListener('popstate', (e) => {
        if (this.currentUser) {
          const path = window.location.pathname.replace(/^\//, '');
          const sec = (path && path !== 'login') ? path : 'dashboard';
          this.navigateTo(sec, false);
        }
      });
      window.addEventListener('click', (e) => {
        if (!e.target.closest('.dropdown-menu') && !e.target.closest('button')) {
          document.querySelectorAll('.dropdown-menu').forEach(m => m.style.display = 'none');
        }
      });
      window.addEventListener('keydown', (e) => {
        if (e.key === 'Escape') {
          this.closeModals();
        }
      });
      await this.checkAuthStatus();
      this._initDailyOpsPagination();
      this._initConnectivityAndIdempotency();
      const nav = document.querySelector('.sidebar-nav');
      if (nav) nav.scrollTop = 0;
    },

    generateIdempotencyKey: function () {
      if (window.crypto && typeof window.crypto.randomUUID === 'function') {
        return window.crypto.randomUUID();
      }
      return 'idem-' + Date.now() + '-' + Math.random().toString(36).slice(2, 10);
    },

    withIdempotentSubmit: async function (btnOrForm, asyncFn) {
      if (!navigator.onLine) {
        this.showToast('You are offline. Financial submissions are paused until connection returns.', 'warning');
        return;
      }
      const form = btnOrForm?.tagName === 'FORM' ? btnOrForm : btnOrForm?.closest?.('form');
      const btn = btnOrForm?.tagName === 'BUTTON' ? btnOrForm : form?.querySelector?.('button[type="submit"]');
      if (btn && btn.dataset.inFlight === 'true') return;

      const key = form?.dataset.idempotencyKey || this.generateIdempotencyKey();
      if (form) form.dataset.idempotencyKey = key;
      this._activeIdempotencyKey = key;

      const origHtml = btn ? btn.innerHTML : null;
      if (btn) {
        btn.dataset.inFlight = 'true';
        btn.disabled = true;
        btn.innerHTML = '<span style="display:inline-block; width:12px; height:12px; border:2px solid currentColor; border-top-color:transparent; border-radius:50%; animation:spin 0.7s linear infinite; margin-right:6px;"></span>Processing...';
      }
      try {
        return await asyncFn(key);
      } finally {
        this._activeIdempotencyKey = null;
        if (form) delete form.dataset.idempotencyKey;
        if (btn) {
          btn.dataset.inFlight = 'false';
          btn.disabled = !navigator.onLine;
          if (origHtml !== null) btn.innerHTML = origHtml;
        }
      }
    },

    _initConnectivityAndIdempotency: function () {
      if (this._connectivityInitDone) return;
      this._connectivityInitDone = true;

      // Wrap fetch once to inject X-Idempotency-Key on /api/ mutations
      const origFetch = window.fetch.bind(window);
      const self = this;
      window.fetch = function (input, init) {
        const url = typeof input === 'string' ? input : (input && input.url) || '';
        const method = ((init && init.method) || (input && input.method) || 'GET').toUpperCase();
        if (url.includes('/api/')) {
          init = init ? { ...init } : {};
          const headers = new Headers(init.headers || (input instanceof Request ? input.headers : undefined) || {});
          if (!headers.has('Accept')) {
            headers.set('Accept', 'application/json');
          }
          if ((method === 'POST' || method === 'PUT' || method === 'DELETE') && !headers.has('X-Idempotency-Key')) {
            headers.set('X-Idempotency-Key', self._activeIdempotencyKey || self.generateIdempotencyKey());
          }
          init.headers = headers;
        }
        return origFetch(input, init).then(res => {
          if (url.includes('/api/') && !url.includes('/api/auth/') && (res.status === 401 || (res.redirected && res.url && res.url.includes('/login')))) {
            if (!self._authRedirectPending) {
              self._authRedirectPending = true;
              self.showToast('Your session has expired. Redirecting to login...', 'warning');
              setTimeout(() => { window.location.href = '/login'; }, 900);
            }
          }
          return res;
        });
      };

      // Global form double-submit guard
      document.addEventListener('submit', (e) => {
        const form = e.target;
        if (!form || form.tagName !== 'FORM') return;
        const btn = form.querySelector('button[type="submit"]');
        if (!btn) return;
        if (btn.dataset.inFlight === 'true') {
          e.preventDefault();
          e.stopImmediatePropagation();
          return;
        }
        if (!navigator.onLine) {
          e.preventDefault();
          e.stopImmediatePropagation();
          this.showToast('You are offline. Financial submissions are paused until connection returns.', 'warning');
          return;
        }
        form.dataset.idempotencyKey = form.dataset.idempotencyKey || this.generateIdempotencyKey();
        this._activeIdempotencyKey = form.dataset.idempotencyKey;
        const origHtml = btn.innerHTML;
        btn.dataset.inFlight = 'true';
        btn.disabled = true;
        btn.innerHTML = '<span style="display:inline-block; width:12px; height:12px; border:2px solid currentColor; border-top-color:transparent; border-radius:50%; margin-right:6px;"></span>Saving...';
        setTimeout(() => {
          this._activeIdempotencyKey = null;
          delete form.dataset.idempotencyKey;
          btn.dataset.inFlight = 'false';
          btn.disabled = !navigator.onLine;
          btn.innerHTML = origHtml;
        }, 1800);
      }, true);

      // Connectivity banner
      let banner = document.getElementById('offline-status-banner');
      if (!banner) {
        banner = document.createElement('div');
        banner.id = 'offline-status-banner';
        banner.style.cssText = 'display:none; position:sticky; top:0; z-index:9999; background:#FEF3C7; color:#92400E; border-bottom:1px solid #F59E0B; padding:8px 16px; font-size:0.84rem; font-weight:600; text-align:center;';
        banner.textContent = '⚠️ You are offline — read-only cached views available; financial submissions paused until connection returns.';
        const main = document.querySelector('.main-content') || document.body;
        main.prepend(banner);
      }

      const syncOnlineState = () => {
        const online = navigator.onLine;
        banner.style.display = online ? 'none' : 'block';
        document.querySelectorAll('form button[type="submit"], .mutation-btn').forEach(b => {
          if (!online) {
            b.dataset.offlineDisabled = 'true';
            b.disabled = true;
          } else if (b.dataset.offlineDisabled === 'true') {
            delete b.dataset.offlineDisabled;
            if (b.dataset.inFlight !== 'true') b.disabled = false;
          }
        });
      };

      window.addEventListener('online', () => {
        syncOnlineState();
        this.showToast('Connection restored. Submissions re-enabled.', 'success');
      });
      window.addEventListener('offline', syncOnlineState);
      syncOnlineState();
    },

    // Navigation and drawer
    bindNavigation: function () {
      const toggleBtn = document.getElementById('mobile-menu-toggle');
      const sidebar = document.getElementById('sidebar');
      const backdrop = document.getElementById('sidebar-backdrop');

      if (toggleBtn && sidebar && backdrop) {
        toggleBtn.addEventListener('click', () => {
          sidebar.classList.toggle('open');
          backdrop.classList.toggle('active');
        });

        backdrop.addEventListener('click', () => {
          sidebar.classList.remove('open');
          backdrop.classList.remove('active');
        });
      }

      // Parent accordion menu toggle handlers with smooth single-group flow
      document.querySelectorAll('.nav-parent').forEach(btn => {
        btn.addEventListener('click', (e) => {
          e.preventDefault();
          const group = btn.closest('.nav-group');
          if (group) {
            const willOpen = !group.classList.contains('open');

            // Flow: smoothly collapse other open groups and adjust height to 0
            document.querySelectorAll('.sidebar .nav-group').forEach(otherGroup => {
              if (otherGroup !== group) {
                otherGroup.classList.remove('open');
                const otherBtn = otherGroup.querySelector('.nav-parent');
                if (otherBtn) otherBtn.setAttribute('aria-expanded', 'false');
                const otherCh = otherGroup.querySelector('.nav-children');
                if (otherCh) otherCh.style.maxHeight = '0px';
              }
            });

            group.classList.toggle('open', willOpen);
            btn.setAttribute('aria-expanded', willOpen ? 'true' : 'false');
            const ch = group.querySelector('.nav-children');
            if (ch) {
              if (willOpen) {
                ch.style.maxHeight = Math.max(ch.scrollHeight + 48, 1600) + 'px';
              } else {
                ch.style.maxHeight = '0px';
              }
            }

            if (willOpen) {
              const nav = document.querySelector('.sidebar-nav');
              if (nav) {
                const gRect = group.getBoundingClientRect();
                const nRect = nav.getBoundingClientRect();
                if (gRect.top < nRect.top) {
                  nav.scrollTop += (gRect.top - nRect.top) - 8;
                }
              }
            }
          }
        });
      });

      // Sidebar and Bottom Nav item click handlers
      document.querySelectorAll('[data-section]').forEach(el => {
        el.addEventListener('click', (e) => {
          e.preventDefault();
          const target = el.getAttribute('data-section');
          this.navigateTo(target);
          if (sidebar) sidebar.classList.remove('open');
          if (backdrop) backdrop.classList.remove('active');
        });
      });
    },

    bindTheme: function () {
      const themeBtn = document.getElementById('theme-toggle-btn');
      if (themeBtn) {
        themeBtn.addEventListener('click', () => {
          const current = document.documentElement.getAttribute('data-theme') || 'dark';
          const next = current === 'dark' ? 'light' : 'dark';
          document.documentElement.setAttribute('data-theme', next);
          localStorage.setItem('fl_theme', next);
        });
      }

      const savedTheme = localStorage.getItem('fl_theme') || 'dark';
      document.documentElement.setAttribute('data-theme', savedTheme);
    },

    _activeHubTab: 'vehicle-targets',
    _initialHubTab: 'vehicle-targets',

    navigateTo: function (sectionId, pushHistory = true) {
      // Vehicle Assignments page was merged into Driver Assignments & Shift History
      if (sectionId === 'vehicle-assignments') sectionId = 'driver-assignments';
      let displayPanelId = sectionId;

      if (sectionId === 'documents') {
        displayPanelId = 'vehicles';
      } else if (sectionId === 'vehicle-downtime') {
        this._unifiedFilterCategory = 'downtime';
        displayPanelId = 'maintenance';
        sectionId = 'maintenance';
      } else if (sectionId === 'driver-assignments') {
        displayPanelId = 'shifts';
      } else if (sectionId === 'remittances' || sectionId === 'financial-hub' || sectionId === 'allocations') {
        this._initialHubTab = 'vehicle-targets';
        displayPanelId = 'financial-hub';
        sectionId = 'remittances';
      } else if (sectionId === 'bank-recon') {
        this._initialHubTab = 'bank-transactions';
        displayPanelId = 'financial-hub';
      } else if (sectionId === 'vehicle-details') {
        displayPanelId = 'vehicle-details';
        sectionId = 'vehicles';
      } else if (sectionId === 'driver-details') {
        displayPanelId = 'driver-details';
        sectionId = 'drivers';
      } else if (sectionId === 'config-vehicle-occurrences') {
        displayPanelId = 'config-maintenance';
        sectionId = 'config-maintenance';
      } else if (sectionId === 'backups') {
        displayPanelId = 'settings';
        sectionId = 'settings';
      }

      this.activeSection = sectionId;
      // Persist active section so page reloads restore last position
      try { localStorage.setItem('fl_active_section', sectionId); } catch (_) { }

      if (pushHistory && window.history && window.history.pushState) {
        const targetPath = sectionId === 'dashboard'
          ? '/dashboard'
          : `/${sectionId}`;
        if (window.location.pathname !== targetPath) {
          window.history.pushState({ section: sectionId }, '', targetPath);
        }
      }

      // Update sidebar active links (both top-level items and sub-items)
      let activeEl = null;
      document.querySelectorAll('.sidebar .nav-item, .sidebar .nav-sub-item').forEach(el => {
        if (el.getAttribute('data-section') === sectionId) {
          el.classList.add('active');
          activeEl = el;
          const parentGroup = el.closest('.nav-group');
          if (parentGroup) {
            // Auto-open parent and collapse sibling groups with dynamic space allocation
            document.querySelectorAll('.sidebar .nav-group').forEach(otherGroup => {
              if (otherGroup !== parentGroup) {
                otherGroup.classList.remove('open');
                const otherBtn = otherGroup.querySelector('.nav-parent');
                if (otherBtn) otherBtn.setAttribute('aria-expanded', 'false');
                const otherCh = otherGroup.querySelector('.nav-children');
                if (otherCh) otherCh.style.maxHeight = '0px';
              }
            });

            parentGroup.classList.add('open');
            const parentBtn = parentGroup.querySelector('.nav-parent');
            if (parentBtn) {
              parentBtn.setAttribute('aria-expanded', 'true');
              parentBtn.classList.add('active-parent');
            }
            const parentCh = parentGroup.querySelector('.nav-children');
            if (parentCh) {
              parentCh.style.maxHeight = Math.max(parentCh.scrollHeight + 48, 1600) + 'px';
            }
          } else {
            // Root-level item clicked (e.g. Dashboard or Reports)
            document.querySelectorAll('.sidebar .nav-group').forEach(otherGroup => {
              otherGroup.classList.remove('open');
              const otherBtn = otherGroup.querySelector('.nav-parent');
              if (otherBtn) otherBtn.setAttribute('aria-expanded', 'false');
              const otherCh = otherGroup.querySelector('.nav-children');
              if (otherCh) otherCh.style.maxHeight = '0px';
            });
          }
        } else {
          el.classList.remove('active');
        }
      });

      // Update parent menu highlight state for inactive groups
      document.querySelectorAll('.sidebar .nav-group').forEach(group => {
        const hasActiveChild = !!group.querySelector('.nav-sub-item.active');
        const parentBtn = group.querySelector('.nav-parent');
        if (parentBtn) {
          if (hasActiveChild) {
            parentBtn.classList.add('active-parent');
          } else {
            parentBtn.classList.remove('active-parent');
          }
        }
      });

      // Ensure parent group header and top items remain visible without clipping
      if (activeEl) {
        const nav = document.querySelector('.sidebar-nav');
        const parentGroup = activeEl.closest('.nav-group');
        if (nav && parentGroup) {
          const pRect = parentGroup.getBoundingClientRect();
          const nRect = nav.getBoundingClientRect();
          if (pRect.top < nRect.top) {
            nav.scrollTop += (pRect.top - nRect.top) - 8;
          }
        }
      }

      // Update bottom nav active links
      document.querySelectorAll('.mobile-bottom-nav .bottom-nav-item').forEach(el => {
        if (el.getAttribute('data-section') === sectionId) {
          el.classList.add('active');
        } else {
          el.classList.remove('active');
        }
      });

      // Show target view container
      document.querySelectorAll('.view-panel').forEach(panel => {
        panel.style.display = panel.id === `view-${displayPanelId}` ? 'block' : 'none';
      });

      if (displayPanelId === 'dashboard' && window.FleetCharts && typeof window.FleetCharts.renderPendingCharts === 'function') {
        window.FleetCharts.renderPendingCharts();
      }

      // Update header title
      const titleEl = document.getElementById('page-title');
      if (titleEl) {
        const titleMap = {
          'dashboard': 'Dashboard',
          'vehicles': 'Vehicles',
          'vehicle-details': 'Vehicle Details',
          'vehicle-downtime': 'Vehicle Downtime & Occurrences',
          'drivers': 'Driver Directory',
          'driver-details': 'Driver Details',
          'driver-assignments': 'Driver Assignments & Shift History',
          'driver-aliases': 'Recognized Depositor Aliases',
          'shifts': 'Shifts & Schedule',
          'assignments': 'Driver Assignments',
          'routes': 'Routes & Schedules',
          'financial-hub': 'Financial Overview',
          'remittances': 'Daily Remittances',
          'bank-recon': 'Bank Transactions & Reconciliation',
          'allocations': 'Payment Allocations & Corrections',
          'expenses': 'Expenses',
          'refunds': 'Financial Reversals',
          'maintenance': 'Maintenance & Vehicle Downtime',
          'documents': 'Vehicle Documents & Compliance',
          'reports': 'Financial Reports',
          'notifications': 'System Alerts',
          'config-driver-docs': 'Driver Document Types',
          'config-shifts': 'Shift Types & Rostering Rules',
          'config-vehicle-docs': 'Vehicle Document Types',
          'config-vehicle-occurrences': 'Maintenance & Downtime Types',
          'config-expenses': 'Expense Categories',
          'config-maintenance': 'Maintenance & Downtime Types',
          'users': 'User Management',
          'roles': 'Roles & Permissions',
          'settings': 'System Settings',
          'backups': 'Backup & Recovery',
          'audit': 'Audit Management'
        };
        titleEl.textContent = titleMap[sectionId] || 'FleetLedger';
      }

      // Load section specific data
      this.loadSectionData(sectionId);
    },

    checkAuthStatus: async function (targetSection) {
      try {
        const res = await fetch('/api/auth/me');
        if (res.ok) {
          const data = await res.json();
          if (data.isAuthenticated) {
            const authLayout = document.getElementById('auth-layout');
            const appLayout = document.getElementById('app-layout');
            if (authLayout) authLayout.remove();
            if (appLayout) appLayout.style.display = 'flex';

            const gSearch = document.getElementById('global-search-input');
            if (gSearch && document.activeElement !== gSearch) {
              gSearch.value = '';
              const gDrop = document.getElementById('global-search-results');
              if (gDrop) gDrop.style.display = 'none';
            }

            this.currentUser = data.user;
            this.updateUserUI(data.user);

            // Determine target section; defaults to dashboard upon login or root
            let section = targetSection;
            if (!section) {
              const path = window.location.pathname.replace(/^\//, '');
              if (path && path !== 'login' && path !== '') {
                section = path;
              } else {
                try { section = localStorage.getItem('fl_active_section') || 'dashboard'; } catch (_) { section = 'dashboard'; }
              }
            }
            if (section === 'login') section = 'dashboard';
            if (section === 'documents') section = 'vehicles';

            try { localStorage.setItem('fl_active_section', section); } catch (_) { }

            if (window.history && window.history.replaceState) {
              const targetUrl = section === 'dashboard' ? '/dashboard' : `/${section}`;
              if (window.location.pathname === '/login' || window.location.pathname === '/' || targetSection === 'dashboard') {
                window.history.replaceState(null, '', targetUrl);
              }
            }

            this.navigateTo(section, false);
            this.loadNotificationsCount();
            this._initHolidayNotifGlobals();
            this.loadHolidayNotifications({ allowToast: true });
            this.preloadDashboard();
            if (window.FleetRealTime && typeof window.FleetRealTime.start === 'function') {
              window.FleetRealTime.start();
            }
            return;
          }
        }
        // Check if first run
        const firstRunRes = await fetch('/api/auth/is-first-run');
        const firstRunData = await firstRunRes.json();
        if (firstRunData.isFirstRun) {
          this.showAuthModal('setup');
        } else {
          this.showAuthModal('login');
        }
      } catch (err) {
        console.warn('Error checking auth:', err);
      }
    },

    updateUserUI: function (user) {
      const nameEl = document.getElementById('user-display-name');
      const roleEl = document.getElementById('user-display-role');
      const avatarEl = document.getElementById('user-avatar');
      if (nameEl) nameEl.textContent = user.fullName || user.username;
      const roleMap = {
        'Owner': '👑 Fleet Owner',
        'FinanceOfficer': '💼 Finance Officer',
        'FleetManager': '🚗 Fleet Manager',
        'OperationsOfficer': '📋 Operations Officer',
        'Auditor': '🔍 Auditor',
        'Admin': '⚙️ Administrator',
        'Viewer': '👁️ Viewer'
      };
      if (roleEl) roleEl.textContent = roleMap[user.role] || user.role || 'Fleet Owner';
      if (avatarEl) {
        const initial = (user.fullName || user.username || 'O')[0].toUpperCase();
        avatarEl.textContent = initial;
      }
      this._syncUserProfilePopoverUi(user);
      this.applyRoleNavigation(user.role);
    },

    _computeUserInitials: function (fullName, username) {
      const src = String(fullName || username || 'U').trim();
      const parts = src.split(/\s+/).filter(Boolean);
      if (parts.length >= 2) {
        return (parts[0][0] + parts[parts.length - 1][0]).toUpperCase();
      }
      return src.slice(0, 2).toUpperCase();
    },

    _syncUserProfilePopoverUi: function (user) {
      if (!user) return;
      const initials = user.initials || this._computeUserInitials(user.fullName, user.username);
      const initEl = document.getElementById('user-profile-initials');
      const fullEl = document.getElementById('user-popover-fullname');
      const roleEl = document.getElementById('user-popover-role');
      const subEl = document.getElementById('user-popover-sub');
      if (initEl) initEl.textContent = initials;
      if (fullEl) fullEl.textContent = user.fullName || user.username || 'User';
      if (roleEl) roleEl.textContent = user.roleName || user.role || 'Owner';
      if (subEl) subEl.textContent = user.email || (user.username ? `@${user.username}` : '-');
    },

    _bindUserProfileOutsideClick: function () {
      if (this._userProfileGlobalsBound) return;
      this._userProfileGlobalsBound = true;
      document.addEventListener('click', (e) => {
        if (!this._userProfileOpen) return;
        const wrap = document.getElementById('user-profile-wrapper');
        if (wrap && !wrap.contains(e.target)) {
          this.closeUserProfilePopover();
        }
      });
      document.addEventListener('keydown', (e) => {
        if (e.key === 'Escape' && this._userProfileOpen) {
          this.closeUserProfilePopover();
        }
      });
    },

    toggleUserProfilePopover: function (evt) {
      if (evt) evt.stopPropagation();
      this._bindUserProfileOutsideClick();
      if (this._userProfileOpen) {
        this.closeUserProfilePopover();
        return;
      }
      if (typeof this.closeHolidayNotifPopover === 'function') {
        this.closeHolidayNotifPopover();
      }
      const pop = document.getElementById('popover-user-profile');
      const btn = document.getElementById('btn-user-profile');
      if (!pop) return;
      if (this.currentUser) this._syncUserProfilePopoverUi(this.currentUser);
      pop.style.display = 'block';
      this._userProfileOpen = true;
      if (btn) btn.setAttribute('aria-expanded', 'true');
    },

    closeUserProfilePopover: function () {
      const pop = document.getElementById('popover-user-profile');
      const btn = document.getElementById('btn-user-profile');
      if (pop) pop.style.display = 'none';
      this._userProfileOpen = false;
      if (btn) btn.setAttribute('aria-expanded', 'false');
    },

    openSelfProfileModal: async function () {
      this.closeUserProfilePopover();
      const errEl = document.getElementById('self-profile-error');
      if (errEl) { errEl.style.display = 'none'; errEl.textContent = ''; }
      try {
        const res = await fetch('/api/account/me');
        if (!res.ok) throw new Error('Could not load your profile details.');
        const p = await res.json();
        document.getElementById('self-profile-fullname').value = p.fullName || '';
        document.getElementById('self-profile-email').value = p.email || '';
        document.getElementById('self-profile-phone').value = p.phoneNumber || '';
        document.getElementById('self-profile-role').value = p.roleName || 'Owner';
        const lastLoginEl = document.getElementById('self-profile-lastlogin');
        if (lastLoginEl) {
          if (p.lastLoginAtUtc) {
            const dt = new Date(p.lastLoginAtUtc);
            const eatMs = dt.getTime() + (3 * 60 * 60 * 1000);
            const eat = new Date(eatMs);
            lastLoginEl.value = `${eat.toISOString().slice(0, 16).replace('T', ' ')} EAT`;
          } else {
            lastLoginEl.value = 'Current session';
          }
        }
        this._syncUserProfilePopoverUi(p);
        this.openModal('modal-self-profile');
      } catch (err) {
        this.showToast(err.message || 'Failed to load profile.', 'error');
      }
    },

    saveSelfProfile: async function (e) {
      e.preventDefault();
      const errEl = document.getElementById('self-profile-error');
      const btn = document.getElementById('btn-save-self-profile');
      if (errEl) { errEl.style.display = 'none'; errEl.textContent = ''; }

      const payload = {
        fullName: (document.getElementById('self-profile-fullname')?.value || '').trim(),
        email: (document.getElementById('self-profile-email')?.value || '').trim() || null,
        phoneNumber: (document.getElementById('self-profile-phone')?.value || '').trim() || null
      };

      if (btn) btn.disabled = true;
      try {
        const res = await fetch('/api/account/profile', {
          method: 'PUT',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload)
        });
        const data = await res.json().catch(() => ({}));
        if (!res.ok || data.success === false) {
          throw new Error(data.message || 'Failed to update profile.');
        }
        if (data.profile) {
          this.currentUser = Object.assign({}, this.currentUser || {}, {
            fullName: data.profile.fullName,
            email: data.profile.email,
            phoneNumber: data.profile.phoneNumber,
            role: data.profile.roleName || this.currentUser?.role,
            initials: data.profile.initials
          });
          this.updateUserUI(this.currentUser);
        }
        this.closeModals();
        this.showToast('Profile updated successfully.', 'success');
      } catch (err) {
        if (errEl) {
          errEl.textContent = err.message || 'Failed to update profile.';
          errEl.style.display = 'block';
        }
      } finally {
        if (btn) btn.disabled = false;
      }
    },

    openChangePasswordModal: function () {
      this.closeUserProfilePopover();
      const form = document.getElementById('form-change-password');
      if (form) form.reset();
      ['cp-current-password', 'cp-new-password', 'cp-confirm-password'].forEach(id => {
        const el = document.getElementById(id);
        if (el) el.type = 'password';
      });
      const errEl = document.getElementById('change-pwd-error');
      const matchEl = document.getElementById('cp-match-hint');
      const policyEl = document.getElementById('cp-policy-hint');
      if (errEl) { errEl.style.display = 'none'; errEl.textContent = ''; }
      if (matchEl) { matchEl.style.display = 'none'; matchEl.textContent = ''; }
      if (policyEl) {
        policyEl.style.color = 'var(--text-muted)';
        policyEl.textContent = 'Minimum 8 characters with uppercase, lowercase, and a number.';
      }
      this.openModal('modal-change-password');
    },

    togglePasswordVisibility: function (inputId, btn) {
      const input = document.getElementById(inputId);
      if (!input) return;
      const showing = input.type === 'text';
      input.type = showing ? 'password' : 'text';
      if (btn) btn.textContent = showing ? '👁' : '🙈';
    },

    validateChangePasswordInline: function () {
      const newPwd = document.getElementById('cp-new-password')?.value || '';
      const confirmPwd = document.getElementById('cp-confirm-password')?.value || '';
      const policyEl = document.getElementById('cp-policy-hint');
      const matchEl = document.getElementById('cp-match-hint');

      const hasLen = newPwd.length >= 8;
      const hasUpper = /[A-Z]/.test(newPwd);
      const hasLower = /[a-z]/.test(newPwd);
      const hasDigit = /\d/.test(newPwd);
      const policyOk = hasLen && hasUpper && hasLower && hasDigit;

      if (policyEl && newPwd.length > 0) {
        if (policyOk) {
          policyEl.style.color = '#10B981';
          policyEl.textContent = '✓ Password meets complexity requirements.';
        } else {
          const missing = [];
          if (!hasLen) missing.push('8+ characters');
          if (!hasUpper) missing.push('uppercase letter');
          if (!hasLower) missing.push('lowercase letter');
          if (!hasDigit) missing.push('number');
          policyEl.style.color = '#F59E0B';
          policyEl.textContent = `Needs: ${missing.join(', ')}.`;
        }
      }

      let matchOk = true;
      if (matchEl) {
        if (confirmPwd.length === 0) {
          matchEl.style.display = 'none';
        } else if (newPwd === confirmPwd) {
          matchEl.style.display = 'block';
          matchEl.style.color = '#10B981';
          matchEl.textContent = '✓ Passwords match.';
        } else {
          matchOk = false;
          matchEl.style.display = 'block';
          matchEl.style.color = '#EF4444';
          matchEl.textContent = 'Passwords do not match.';
        }
      }
      return policyOk && matchOk && newPwd === confirmPwd;
    },

    submitChangePassword: async function (e) {
      e.preventDefault();
      const errEl = document.getElementById('change-pwd-error');
      const btn = document.getElementById('btn-submit-change-password');
      if (errEl) { errEl.style.display = 'none'; errEl.textContent = ''; }

      const currentPassword = document.getElementById('cp-current-password')?.value || '';
      const newPassword = document.getElementById('cp-new-password')?.value || '';
      const confirmNewPassword = document.getElementById('cp-confirm-password')?.value || '';

      if (newPassword !== confirmNewPassword) {
        this.validateChangePasswordInline();
        if (errEl) { errEl.textContent = 'New password and confirmation password do not match.'; errEl.style.display = 'block'; }
        return;
      }

      if (btn) btn.disabled = true;
      try {
        const res = await fetch('/api/account/change-password', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ currentPassword, newPassword, confirmNewPassword })
        });
        const data = await res.json().catch(() => ({}));
        if (!res.ok || data.success === false) {
          throw new Error(data.message || 'Failed to update password.');
        }
        this.closeModals();
        this.showToast('Password updated successfully.', 'success');
      } catch (err) {
        if (errEl) {
          errEl.textContent = err.message || 'Failed to update password.';
          errEl.style.display = 'block';
        }
      } finally {
        if (btn) btn.disabled = false;
      }
    },

    signOutSelfAccount: async function () {
      this.closeUserProfilePopover();
      try {
        await fetch('/api/account/logout', { method: 'POST' });
      } catch (_) { }
      this.currentUser = null;
      try { localStorage.removeItem('fl_active_section'); } catch (_) { }
      window.location.href = '/login';
    },

    hasPermission: function (permissionKey) {
      const role = this.currentUser?.role || '';
      if (role === 'Owner') return true;
      const perms = this.currentUser?.permissions;
      if (perms && Object.prototype.hasOwnProperty.call(perms, permissionKey)) {
        return !!perms[permissionKey];
      }
      return role === 'Admin';
    },

    hasAnyPermission: function (keys) {
      const list = Array.isArray(keys) ? keys : String(keys || '').split(',').map(k => k.trim()).filter(Boolean);
      if (list.length === 0) return true;
      return list.some(k => this.hasPermission(k));
    },

    applyElementPermissions: function (roleOverride) {
      const role = roleOverride || this.currentUser?.role || '';
      const isOwner = role === 'Owner';
      document.querySelectorAll('[data-owner-only="true"]').forEach(el => {
        el.style.display = isOwner ? '' : 'none';
      });
      document.querySelectorAll('[data-perm-any]').forEach(el => {
        const allowed = this.hasAnyPermission(el.dataset.permAny);
        const ownerGate = el.dataset.ownerOnly === 'true' ? isOwner : true;
        el.style.display = (allowed && ownerGate) ? '' : 'none';
      });
      document.querySelectorAll('[data-admin-only="true"]').forEach(el => {
        el.style.display = (role === 'Owner' || role === 'Admin') ? '' : 'none';
      });
    },

    applyRoleNavigation: function (role) {
      const isAccounting = this.hasAnyPermission(['accounting.view', 'accounting.manage']);
      this.applyElementPermissions(role);

      this.applyAccountingPermissions(role);
      const toggleWrap = document.getElementById('sidebar-full-accounting-toggle-wrap');
      const toggleEl = document.getElementById('sidebar-full-accounting-toggle');
      if (toggleWrap) toggleWrap.style.display = isAccounting ? 'block' : 'none';
      const showDeep = isAccounting && (!toggleEl || toggleEl.checked);
      this.toggleFullAccountingMenu(showDeep, isAccounting);

      // Hide parent nav-groups if all sub-items inside them are hidden
      document.querySelectorAll('.sidebar-nav .nav-group').forEach(group => {
        const subItems = Array.from(group.querySelectorAll('.nav-sub-item'));
        const anyVisible = subItems.some(btn => btn.style.display !== 'none');
        group.style.display = anyVisible ? '' : 'none';
      });
    },

    toggleFullAccountingMenu: function (showDeep, isAccountingOverride) {
      const isAccounting = isAccountingOverride !== undefined
        ? isAccountingOverride
        : this.hasAnyPermission(['accounting.view', 'accounting.manage']);
      const allow = isAccounting && !!showDeep;
      document.querySelectorAll('[data-accounting-deep="true"]').forEach(el => {
        el.style.display = allow ? '' : 'none';
      });
      const finGroup = document.getElementById('nav-group-financial');
      if (finGroup && finGroup.classList.contains('open')) {
        const finCh = finGroup.querySelector('.nav-children');
        if (finCh) finCh.style.maxHeight = Math.max(finCh.scrollHeight + 48, 1600) + 'px';
      }
    },

    showAuthModal: function (type) {
      const authLayout = document.getElementById('auth-layout');
      const appLayout = document.getElementById('app-layout');
      const loginView = document.getElementById('view-login');
      const setupView = document.getElementById('view-setup');

      if (authLayout) authLayout.style.display = 'flex';
      if (appLayout) appLayout.style.display = 'none';

      if (type === 'setup') {
        if (loginView) loginView.style.display = 'none';
        if (setupView) setupView.style.display = 'block';
      } else {
        if (setupView) setupView.style.display = 'none';
        if (loginView) loginView.style.display = 'block';

        // Auto-fill remembered username and focus password
        const saved = localStorage.getItem('fl_remembered_username');
        const uInput = document.getElementById('login-username');
        const rInput = document.getElementById('login-remember');
        const pInput = document.getElementById('login-password');
        if (saved && uInput) {
          uInput.value = saved;
          if (rInput) rInput.checked = true;
          if (pInput) setTimeout(() => pInput.focus(), 60);
        }
      }
    },

    loadNotificationsCount: async function () {
      try {
        const res = await fetch('/api/notifications/count');
        if (res.ok) {
          const data = await res.json();
          const badge = document.getElementById('notification-badge');
          if (badge) {
            badge.textContent = data.unreadCount;
            badge.style.display = data.unreadCount > 0 ? 'inline-block' : 'none';
          }
        }
      } catch { }
    },

    fmtNum: function (val) {
      if (val === null || val === undefined || isNaN(val)) return '0';
      return Number(val).toLocaleString();
    },

    fmtMoney: function (val) {
      return `KES ${this.fmtNum(val)}`;
    },

    loadSectionData: function (sectionId) {
      switch (sectionId) {
        case 'dashboard': this.loadDashboard(); break;
        case 'vehicles': this.loadVehicles(); break;
        case 'vehicle-downtime':
          this._unifiedFilterCategory = 'downtime';
          this.loadMaintenance();
          break;
        case 'drivers':
          this.loadDrivers();
          break;
        case 'driver-aliases': this.loadDriverAliases(); break;
        case 'driver-assignments':
          this.loadShifts();
          setTimeout(() => {
            const dSearch = document.getElementById('shifts-driver-search');
            if (dSearch) dSearch.focus();
          }, 150);
          break;
        case 'shifts': this.loadShifts(); break;
        case 'assignments':
          const driversNav = document.querySelector('[data-section="drivers"]');
          if (driversNav) driversNav.click();
          this.loadDrivers();
          break;
        case 'routes': this.loadRoutes(); break;
        case 'financial-hub':
        case 'remittances':
        case 'bank-recon':
          this.loadFinancialHub(this._initialHubTab);
          break;
        case 'prepayments': this.loadPrepaymentsLedger(); break;
        case 'accounting-savings':
        case 'accounting-dloans':
        case 'accounting-bloans':
        case 'accounting-assets':
        case 'accounting-coa':
        case 'accounting-journals':
        case 'accounting-gl':
        case 'accounting-tb':
        case 'accounting-pl':
        case 'accounting-bs':
        case 'accounting-cf':
        case 'accounting-recon':
        case 'accounting-periods':
          this.loadAccountingPage(sectionId);
          break;
        case 'allocations': this.navigateTo('remittances'); break;
        case 'expenses': this.loadExpenses(); break;
        case 'refunds': this.loadRefunds(); break;
        case 'maintenance': this.loadMaintenance(); break;
        case 'documents': this.navigateTo('vehicles'); break;
        case 'reports': this.loadReports(); break;
        case 'notifications': this.loadNotifications(); break;
        case 'config-driver-docs': this.loadLookupsTable('DriverDocumentType', 'lookup-table-driver-docs'); break;
        case 'config-shifts': this.loadLookupsTable('ShiftType', 'lookup-table-shifts'); break;
        case 'config-public-holidays': this.loadPublicHolidaysTable(); break;
        case 'config-vehicle-docs': this.loadLookupsTable('VehicleDocumentType', 'lookup-table-vehicle-docs'); break;
        case 'config-vehicle-occurrences':
        case 'config-maintenance':
          this.loadMergedMaintenanceOccurrenceLookups();
          break;
        case 'config-expenses': this.loadLookupsTable('ExpenseCategory', 'lookup-table-expenses'); break;
        case 'settings':
          this.loadSettings();
          window.scrollTo({ top: 0, behavior: 'smooth' });
          break;
        case 'users': if (typeof window.loadUsers === 'function') window.loadUsers(); break;
        case 'roles': this.loadRolesMatrix(); break;
        case 'audit': this.loadAudit(); break;
      }
    },

    currentDashboardPeriod: '7d',
    _dashboardShiftFilter: 'all',
    _dashboardBottomTab: 'trend',
    _dashboardInterval: null,
    _dashboardVisibilityBound: false,
    _dashboardCache: {},
    _dashboardInFlight: {},

    _normalizeDashboardRange: function (range) {
      const r = String(range || this.currentDashboardPeriod || '7d').toLowerCase();
      if (r === '30d' || r === 'all') return '30d';
      if (r === 'mtd' || r === 'month') return 'mtd';
      return '7d';
    },

    preloadDashboard: async function () {
      try {
        const range = this._normalizeDashboardRange(this.currentDashboardPeriod);
        this._dashboardCache = this._dashboardCache || {};
        if (this._dashboardCache[range]) return;

        const res = await fetch(`/api/dashboard/owner-overview?range=${encodeURIComponent(range)}&_t=${Date.now()}`);
        if (!res.ok) return;
        const d = await res.json();
        this._dashboardCache[range] = { data: d, timestamp: Date.now() };

        if (this.activeSection === 'dashboard') {
          this.renderDashboardData(d, range);
        }
      } catch (_) { }
    },

    startDashboardAutoRefresh: function () {
      if (!this._dashboardVisibilityBound) {
        this._dashboardVisibilityBound = true;
        document.addEventListener('visibilitychange', () => {
          if (document.visibilityState === 'visible') {
            const dash = document.getElementById('view-dashboard');
            if (dash && dash.style.display !== 'none') {
              const cached = this._dashboardCache && this._dashboardCache[this.currentDashboardPeriod || 'all'];
              if (!cached || (Date.now() - cached.timestamp >= 60000)) {
                this.loadDashboard(this.currentDashboardPeriod || 'all', { silent: true });
              }
            }
          }
        });
      }

      if (this._dashboardInterval) return;
      // Auto-refresh every 60 seconds when viewing dashboard
      this._dashboardInterval = setInterval(() => {
        const dash = document.getElementById('view-dashboard');
        if (dash && dash.style.display !== 'none' && document.visibilityState === 'visible') {
          this.loadDashboard(this.currentDashboardPeriod || 'all', { silent: true });
        }
      }, 60000);
    },

    setDashboardPeriod: function (period) {
      this.currentDashboardPeriod = this._normalizeDashboardRange(period);
      this.loadDashboard(this.currentDashboardPeriod, { force: true, silent: true });
    },

    reloadCurrentDashboard: function () {
      this.loadDashboard(this._normalizeDashboardRange(this.currentDashboardPeriod), { force: true, silent: true });
    },

    // 1. Dashboard Module
    runMonthlyDepreciation: async function () {
      const periodMonth = document.getElementById('acct-depr-period')?.value || new Date().toISOString().slice(0, 7);
      try {
        const res = await fetch('/api/accounting/run-depreciation', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ periodMonth })
        });
        const d = await res.json().catch(() => ({}));
        if (!res.ok) throw new Error(d.error || 'Depreciation run failed');
        this.showToast(`Depreciation ${d.periodMonth}: ${d.assetsDepreciated} posted (${this.fmtMoney(d.totalDepreciationPosted)}), ${d.assetsSkipped} skipped.`, 'success');
        await this.loadAccountingPage('accounting-assets');
      } catch (err) {
        this.showToast(err.message, 'error');
      }
    },

    loadVehicleRoiScorecard: async function () {
      const tbody = document.getElementById('acct-roi-body');
      if (!tbody) return;
      try {
        const res = await fetch('/api/accounting/vehicle-roi');
        if (!res.ok) return;
        const rows = await res.json();
        tbody.innerHTML = rows.length === 0
          ? '<tr><td colspan="11" style="text-align:center;">No vehicles found.</td></tr>'
          : rows.map(r => `<tr>
              <td><strong>${this.escapeHtml(r.registrationNumber)}</strong></td>
              <td class="num">${this.fmtKes(r.purchaseCost)}</td>
              <td class="num">${this.fmtKes(r.accumulatedDepreciation)}</td>
              <td class="num">${this.fmtKes(r.netBookValue)}</td>
              <td class="num">${this.fmtKes(r.outstandingVehicleLoan)}</td>
              <td class="num">${this.fmtKes(r.cumulativeRevenue)}</td>
              <td class="num">${this.fmtKes(r.directOperatingExpenses)}</td>
              <td class="num">${this.fmtKes(r.loanInterestPaid)}</td>
              <td class="num"><strong style="color:${r.netCashContribution >= 0 ? '#10B981' : '#EF4444'};">${this.fmtKes(r.netCashContribution)}</strong></td>
              <td class="num">${Number(r.paybackProgressPct || 0).toFixed(1)}%</td>
              <td class="num">${r.estimatedMonthsToBreakEven != null ? r.estimatedMonthsToBreakEven + ' mo' : '-'}</td>
            </tr>`).join('');
      } catch (_) { }
    },

    _auditPresetGroup: '',

    _buildAuditFilterParams: function () {
      const p = new URLSearchParams();
      const f = document.getElementById('audit-filter-from')?.value;
      const t = document.getElementById('audit-filter-to')?.value;
      const u = document.getElementById('audit-filter-user')?.value?.trim();
      const c = document.getElementById('audit-filter-category')?.value;
      const s = document.getElementById('audit-filter-severity')?.value;
      const e = document.getElementById('audit-filter-entity')?.value;
      if (f) p.set('fromDate', f);
      if (t) p.set('toDate', t);
      if (u) p.set('user', u);
      if (c) p.set('category', c);
      if (s) p.set('severity', s);
      if (e) p.set('entity', e);
      if (this._auditPresetGroup) p.set('presetGroup', this._auditPresetGroup);
      return p;
    },

    _loadAuditSummaryChips: async function () {
      try {
        const p = new URLSearchParams();
        const f = document.getElementById('audit-filter-from')?.value;
        const t = document.getElementById('audit-filter-to')?.value;
        const u = document.getElementById('audit-filter-user')?.value?.trim();
        const e = document.getElementById('audit-filter-entity')?.value;
        if (f) p.set('fromDate', f);
        if (t) p.set('toDate', t);
        if (u) p.set('user', u);
        if (e) p.set('entity', e);
        const qs = p.toString();
        const res = await fetch(qs ? `/api/audit/summary?${qs}` : '/api/audit/summary');
        if (!res.ok) return;
        const s = await res.json();
        const allEl = document.getElementById('audit-chip-count-all');
        const critEl = document.getElementById('audit-chip-count-critical');
        const finEl = document.getElementById('audit-chip-count-financial');
        const opsEl = document.getElementById('audit-chip-count-ops');
        if (allEl) allEl.textContent = String(s.totalEvents ?? 0);
        if (critEl) critEl.textContent = String(s.criticalAndWarnings ?? 0);
        if (finEl) finEl.textContent = String(s.financialAndLoans ?? 0);
        if (opsEl) opsEl.textContent = String(s.shiftsHolidaysAndFleet ?? 0);
      } catch (err) {
        console.error('Failed to load audit summary chips:', err);
      }
    },

    setAuditPresetGroup: function (group) {
      this._auditPresetGroup = group || '';
      document.querySelectorAll('#audit-summary-chips .audit-chip').forEach(btn => {
        btn.classList.toggle('active', (btn.dataset.auditChip || '') === this._auditPresetGroup);
      });
      this.filterAccountingAuditLogs();
    },

    applyAuditQuickPreset: function (preset) {
      const toLocalDateStr = (d) => {
        const yr = d.getFullYear();
        const mo = String(d.getMonth() + 1).padStart(2, '0');
        const dy = String(d.getDate()).padStart(2, '0');
        return `${yr}-${mo}-${dy}`;
      };
      const now = new Date();
      const fromEl = document.getElementById('audit-filter-from');
      const toEl = document.getElementById('audit-filter-to');
      const sevEl = document.getElementById('audit-filter-severity');

      document.querySelectorAll('.audit-preset-btn').forEach(b => {
        b.classList.toggle('active', b.dataset.auditPreset === preset);
      });

      if (preset === 'today') {
        const today = toLocalDateStr(now);
        if (fromEl) fromEl.value = today;
        if (toEl) toEl.value = today;
      } else if (preset === 'last7') {
        const start = new Date(now);
        start.setDate(start.getDate() - 6);
        if (fromEl) fromEl.value = toLocalDateStr(start);
        if (toEl) toEl.value = toLocalDateStr(now);
      } else if (preset === 'critical') {
        if (sevEl) sevEl.value = 'Critical';
        this._auditPresetGroup = '';
        document.querySelectorAll('#audit-summary-chips .audit-chip').forEach(btn => {
          btn.classList.toggle('active', (btn.dataset.auditChip || '') === '');
        });
      }

      this.filterAccountingAuditLogs();
    },

    toggleAuditRowDetails: function (id, event) {
      if (event) {
        if (event.target && event.target.closest('a,button') && !event.target.closest('.audit-expand-btn')) {
          return;
        }
        if (typeof event.stopPropagation === 'function') event.stopPropagation();
      }
      const detailRow = document.getElementById(`audit-detail-row-${id}`);
      const btn = document.getElementById(`audit-expand-btn-${id}`);
      if (!detailRow) return;
      const isHidden = detailRow.style.display === 'none' || window.getComputedStyle(detailRow).display === 'none';
      detailRow.style.display = isHidden ? 'table-row' : 'none';
      if (btn) btn.textContent = isHidden ? 'Hide ▴' : 'Details ▾';
    },

    _renderAuditRows: function (list, emptyMessage = 'No audit logs recorded yet.') {
      const tbody = document.getElementById('audit-table-body');
      if (!tbody) return;
      if (!Array.isArray(list) || list.length === 0) {
        tbody.innerHTML = `<tr><td colspan="5" style="text-align:center; color:var(--text-muted); padding:24px;">${this.escapeHtml(emptyMessage)}</td></tr>`;
        return;
      }

      const subjectStyleMap = {
        Vehicle: 'audit-subject-vehicle',
        Driver: 'audit-subject-driver',
        Account: 'audit-subject-account',
        Period: 'audit-subject-period',
        System: 'audit-subject-system'
      };

      tbody.innerHTML = list.map((a, idx) => {
        const rowId = a.id || `row-${idx}`;
        const ts = a.formattedTimestamp
          || (a.timestamp ? a.timestamp.substring(0, 19).replace('T', ' ') : (a.timestampUtc ? a.timestampUtc.substring(0, 19).replace('T', ' ') : '-'));

        let outcomeBadge = '';
        if (a.outcome === 'Failed') outcomeBadge = '<span class="badge badge-danger" style="margin-left:4px;">Failed</span>';
        else if (a.outcome === 'Denied') outcomeBadge = '<span class="badge badge-warning" style="margin-left:4px;">Denied</span>';
        else if (a.outcome === 'Pending') outcomeBadge = '<span class="badge badge-primary" style="margin-left:4px;">Pending</span>';

        const sev = a.severity || 'Info';
        const sevClass = sev === 'Critical' ? 'badge-danger'
          : (sev === 'Warning' ? 'badge-warning'
            : (sev === 'Notice' ? 'badge-info' : 'badge-secondary'));
        const cat = a.category || 'System & Backups';
        const subject = a.subjectTag || 'System';
        const subjectCls = subjectStyleMap[subject] || 'audit-subject-system';
        const summary = a.summary || a.description || `${a.action || 'Event'} on ${a.entity || 'System'}`;
        const corrId = a.correlationId || (a.entityId ? `REF-${a.entityId}` : `EVT-${rowId}`);

        const hasDiff = !!(a.previousValue || a.newValue);
        const diffHtml = hasDiff
          ? `<code>${this.escapeHtml(a.previousValue || '—')}</code> &rarr; <code>${this.escapeHtml(a.newValue || '—')}</code>`
          : '<span style="color:var(--text-muted);">No field diff recorded</span>';
        const catBadge = cat === 'Holiday & Target Policy'
          ? `<span class="badge" style="font-size:0.72rem; background:rgba(245,158,11,0.16); color:#D97706; border:1px solid rgba(245,158,11,0.35);">${this.escapeHtml(cat)}</span>`
          : `<span style="font-size:0.73rem; color:var(--text-muted);">${this.escapeHtml(cat)}</span>`;

        let metaHtml = '';
        if (a.metadataJson) {
          let prettyMeta = a.metadataJson;
          try { prettyMeta = JSON.stringify(JSON.parse(a.metadataJson), null, 2); } catch (_) { }
          metaHtml = `
            <div style="grid-column:1 / -1; margin-top:4px;">
              <details onclick="event.stopPropagation()">
                <summary style="cursor:pointer; font-size:0.76rem; font-weight:700; color:var(--color-primary);">Inspect Structured Holiday / Policy JSON Metadata</summary>
                <pre style="margin:6px 0 0; padding:10px; border-radius:6px; background:var(--bg-card); border:1px solid var(--border-color); font-size:0.74rem; overflow-x:auto; max-height:220px;">${this.escapeHtml(prettyMeta)}</pre>
              </details>
            </div>
          `;
        }

        return `
          <tr class="audit-main-row" onclick="FleetLedger.toggleAuditRowDetails('${this.escapeHtml(String(rowId))}', event)">
            <td style="white-space:nowrap; font-size:0.82rem;"><code>${this.escapeHtml(ts)}</code></td>
            <td>
              <div style="display:flex; flex-direction:column; gap:3px; align-items:flex-start;">
                <span class="badge ${sevClass}">${this.escapeHtml(sev)}</span>
                ${catBadge}
              </div>
            </td>
            <td>
              <div style="display:flex; align-items:center; gap:6px; flex-wrap:wrap;">
                <span class="audit-subject-badge ${subjectCls}">${this.escapeHtml(subject)}</span>
                <span class="badge badge-info">${this.escapeHtml(a.action || '')}</span>${outcomeBadge}
              </div>
            </td>
            <td>
              <div style="font-size:0.84rem; color:var(--text-primary); line-height:1.35;" title="${this.escapeHtml(summary)}">${this.escapeHtml(summary)}</div>
            </td>
            <td style="text-align:right; white-space:nowrap;">
              <div style="display:inline-flex; align-items:center; gap:8px;">
                <span style="font-weight:600; font-size:0.82rem;">${this.escapeHtml(a.performedBy || 'System')}</span>
                <button type="button" id="audit-expand-btn-${this.escapeHtml(String(rowId))}" class="btn btn-secondary btn-sm audit-expand-btn" style="padding:3px 8px; font-size:0.74rem;" onclick="FleetLedger.toggleAuditRowDetails('${this.escapeHtml(String(rowId))}', event)">Details ▾</button>
              </div>
            </td>
          </tr>
          <tr id="audit-detail-row-${this.escapeHtml(String(rowId))}" class="audit-detail-row" style="display:none;">
            <td colspan="5">
              <div class="audit-detail-drawer">
                <div>
                  <div class="audit-detail-label">Full Description</div>
                  <div style="color:var(--text-primary);">${this.escapeHtml(a.description || summary)}</div>
                </div>
                <div>
                  <div class="audit-detail-label">Before &rarr; After Diff</div>
                  <div>${diffHtml}</div>
                </div>
                <div>
                  <div class="audit-detail-label">Actor Role &amp; Source</div>
                  <div><strong>${this.escapeHtml(a.actorRole || '-')}</strong> &bull; ${this.escapeHtml(a.source || 'Web UI / API')}</div>
                </div>
                <div>
                  <div class="audit-detail-label">Entity &amp; Reference ID</div>
                  <div><code>${this.escapeHtml(a.entity || a.entityType || '-')} (${this.escapeHtml(a.entityId || '-')})</code> &bull; <code>${this.escapeHtml(corrId)}</code></div>
                </div>
                ${metaHtml}
              </div>
            </td>
          </tr>
        `;
      }).join('');
    },

    filterAccountingAuditLogs: async function () {
      this._loadAuditSummaryChips();
      const p = this._buildAuditFilterParams();
      const qs = p.toString();
      const res = await fetch(qs ? `/api/audit?${qs}` : '/api/audit');
      if (!res.ok) {
        this.showToast('Unable to load filtered audit logs.', 'error');
        return;
      }
      const data = await res.json();
      const rows = Array.isArray(data) ? data : (data.items || []);
      this._renderAuditRows(rows, 'No audit logs match the filter.');
    },

    exportAuditCsv: function (e) {
      if (e) e.preventDefault();
      if (!this.hasPermission('admin.audit_export')) {
        this.showToast('You do not have permission to export the audit trail.', 'error');
        return false;
      }
      const qs = this._buildAuditFilterParams().toString();
      const url = qs ? `/api/audit/export?${qs}` : '/api/audit/export';
      window.location.href = url;
      return false;
    },

    resetAuditFilters: function () {
      this._auditPresetGroup = '';
      document.querySelectorAll('#audit-summary-chips .audit-chip').forEach(btn => {
        btn.classList.toggle('active', (btn.dataset.auditChip || '') === '');
      });
      document.querySelectorAll('.audit-preset-btn').forEach(b => b.classList.remove('active'));
      ['audit-filter-from', 'audit-filter-to', 'audit-filter-user', 'audit-filter-category', 'audit-filter-severity', 'audit-filter-entity'].forEach(id => {
        const el = document.getElementById(id);
        if (el) el.value = '';
      });
      this.loadAudit();
    },

    loadComplianceAlerts: async function (containerId) {
      const el = document.getElementById(containerId);
      if (!el) return;
      try {
        const res = await fetch('/api/vehicles/compliance-alerts?withinDays=30');
        if (!res.ok) return;
        const alerts = await res.json();
        if (!alerts || alerts.length === 0) {
          el.style.display = 'none';
          el.innerHTML = '';
          return;
        }
        el.style.display = 'block';
        el.innerHTML = `
          <div style="padding:12px 16px; border-radius:8px; border:1px solid rgba(245,158,11,0.45); background:rgba(245,158,11,0.08); display:flex; flex-wrap:wrap; gap:8px; align-items:center;">
            <strong style="font-size:0.86rem; color:#D97706;">⚠️ Compliance &amp; Renewal Alerts (${alerts.length}):</strong>
            ${alerts.map(a => {
          const bg = (a.severity === 'Expired' || a.severity === 'Critical7') ? 'rgba(239,68,68,0.16); color:#EF4444; border:1px solid rgba(239,68,68,0.4)'
            : (a.severity === 'Warning14' ? 'rgba(249,115,22,0.16); color:#EA580C; border:1px solid rgba(249,115,22,0.4)'
              : 'rgba(245,158,11,0.16); color:#D97706; border:1px solid rgba(245,158,11,0.4)');
          const lbl = a.daysRemaining < 0 ? `EXPIRED (${Math.abs(a.daysRemaining)}d ago)` : `${a.daysRemaining}d left`;
          return `<span class="badge" style="${bg}; font-size:0.76rem; padding:3px 8px;">${this.escapeHtml(a.registrationNumber)} • ${this.escapeHtml(a.documentType)}: ${lbl} (${a.expiryDate})</span>`;
        }).join('')}
          </div>
        `;
      } catch (_) { }
    },

    loadDashboard: async function (period, options = {}) {
      const range = this._normalizeDashboardRange(period);
      this.currentDashboardPeriod = range;
      this.startDashboardAutoRefresh();
      this.loadHolidayNotifications({ allowToast: false });

      // Update active toggle in UI
      document.querySelectorAll('#dash-period-selector .btn-period').forEach(btn => {
        btn.classList.toggle('active', btn.getAttribute('data-period') === range);
      });

      this._dashboardCache = this._dashboardCache || {};
      const cached = this._dashboardCache[range];
      const isVisible = (this.activeSection === 'dashboard');

      if (cached && cached.data) {
        if (isVisible) {
          this.renderDashboardData(cached.data, range);
        }
        if (!options.force && (Date.now() - cached.timestamp < 60000)) {
          return;
        }
      }

      this._dashboardInFlight = this._dashboardInFlight || {};
      if (this._dashboardInFlight[range]) return;
      this._dashboardInFlight[range] = true;

      try {
        const res = await fetch(`/api/dashboard/owner-overview?range=${encodeURIComponent(range)}&_t=${Date.now()}`);
        if (!res.ok) return;
        const d = await res.json();
        this._dashboardCache[range] = { data: d, timestamp: Date.now() };

        if (this.activeSection === 'dashboard') {
          this.renderDashboardData(d, range);
        }
      } catch (err) {
        console.warn('Dashboard silent load warning:', err);
      } finally {
        this._dashboardInFlight[range] = false;
      }
    },

    setDashboardShiftFilter: function (filter) {
      this._dashboardShiftFilter = filter || 'all';
      document.querySelectorAll('#dash-shift-filter-pills button[data-shift-filter]').forEach(btn => {
        const active = btn.getAttribute('data-shift-filter') === this._dashboardShiftFilter;
        btn.className = active ? 'btn btn-sm btn-primary' : 'btn btn-sm btn-secondary';
      });
      this._renderDashboardShiftBoard();
    },

    filterDashboardArrearsClick: function () {
      this.setDashboardShiftFilter('attention');
      const board = document.getElementById('dash-fleet-board-block');
      if (board) board.scrollIntoView({ behavior: 'smooth', block: 'start' });
    },

    setDashboardBottomTab: function (tab) {
      this._dashboardBottomTab = tab || 'trend';
      document.querySelectorAll('#dash-bottom-tabs button[data-bottom-tab]').forEach(btn => {
        const active = btn.getAttribute('data-bottom-tab') === this._dashboardBottomTab;
        btn.className = active ? 'btn btn-sm btn-primary' : 'btn btn-sm btn-secondary';
      });
      ['trend', 'profit', 'balances'].forEach(t => {
        const panel = document.getElementById(`dash-tab-panel-${t}`);
        if (panel) panel.style.display = (t === this._dashboardBottomTab) ? '' : 'none';
      });
      const rangeToggle = document.getElementById('dash-period-selector');
      if (rangeToggle) rangeToggle.style.display = (this._dashboardBottomTab === 'trend') ? 'flex' : 'none';

      if (this._dashboardBottomTab === 'trend' && window.FleetCharts && typeof window.FleetCharts.renderPendingCharts === 'function') {
        window.FleetCharts.renderPendingCharts();
      }
    },

    _renderDashboardShiftBoard: function () {
      const tbody = document.getElementById('dash-shift-board-body');
      if (!tbody) return;
      const rows = this._lastDashboardShiftBoard || [];
      const canFin = this._lastDashboardCanFin !== false;
      const f = this._dashboardShiftFilter || 'all';
      const q = (document.getElementById('dash-board-search')?.value || '').trim().toLowerCase();

      const filtered = rows.filter(r => {
        if (q) {
          const hay = `${r.registrationNumber || ''} ${r.assignedDriverName || ''} ${r.statusNote || ''}`.toLowerCase();
          if (!hay.includes(q)) return false;
        }
        if (f === 'attention') return r.remittanceStatus === 'Shortfall' || r.remittanceStatus === 'Pending';
        if (f === 'settled') return r.remittanceStatus === 'Settled' || r.remittanceStatus === 'Prepaid';
        if (f === 'exempted') return r.remittanceStatus === 'Exempted' || r.remittanceStatus === 'PendingHoliday' || r.shiftStatus === 'VehicleOffRoad' || r.shiftStatus === 'HolidayOff';
        return true;
      });

      const colCount = canFin ? 6 : 5;
      if (filtered.length === 0) {
        tbody.innerHTML = `<tr><td colspan="${colCount}" style="text-align:center; padding:20px; color:var(--text-muted);">No vehicles match this filter for today (EAT).</td></tr>`;
        return;
      }

      const canRecordRemit = this.hasAnyPermission(['financial.remittance', 'financial.reconcile']);
      const statusBadgeHtml = (st, shift) => {
        if (st === 'Settled') return '<span class="badge badge-success">Settled</span>';
        if (st === 'Prepaid') return '<span class="badge badge-info">Prepaid (2120)</span>';
        if (st === 'Shortfall') return '<span class="badge badge-danger">Shortfall</span>';
        if (st === 'Exempted') return shift === 'VehicleOffRoad' ? '<span class="badge badge-danger">Off-Road · Exempted</span>' : '<span class="badge badge-secondary">Exempted</span>';
        if (st === 'PendingHoliday') return '<span class="badge badge-warning">Pending Holiday</span>';
        return '<span class="badge badge-warning">Pending</span>';
      };

      tbody.innerHTML = filtered.map(r => {
        const noteParts = [];
        if (r.statusNote) noteParts.push(r.statusNote);
        if (r.shiftStatus === 'PartialShift') noteParts.push('Partial Shift');
        const noteHtml = noteParts.length > 0
          ? `<div style="font-size:0.74rem; color:var(--text-muted); margin-top:3px;">${this.escapeHtml(noteParts.join(' · '))}</div>`
          : '';

        const prepaySub = r.prepaymentApplied2120Kes > 0
          ? `<div style="font-size:0.73rem; color:#06B6D4;">incl. ${this.fmtMoney(r.prepaymentApplied2120Kes)} prepaid (2120)</div>`
          : '';

        const mtdSubParts = [];
        if (r.mtdDirectExpensesKes > 0) mtdSubParts.push(`Direct: ${this.fmtMoney(r.mtdDirectExpensesKes)}`);
        if (r.groundedDays > 0) mtdSubParts.push(`${r.groundedDays}d off-road`);
        const mtdSubHtml = mtdSubParts.length > 0
          ? `<div style="font-size:0.73rem; color:var(--text-muted);">${mtdSubParts.join(' · ')}</div>`
          : '';

        const netColor = r.mtdNetContributionKes > 0 ? '#10B981' : (r.mtdNetContributionKes < 0 ? '#EF4444' : 'var(--text-main)');
        const loanSubHtml = (canFin && r.driverLoan1130Kes > 0)
          ? `<div style="font-size:0.74rem; color:#F59E0B; font-weight:600; margin-top:2px;">Loan (1130): ${this.fmtMoney(r.driverLoan1130Kes)}</div>`
          : '';

        const isUnassigned = !r.assignedDriverName || r.assignedDriverName === 'Unassigned';
        const isActiveVehicleRow = r.shiftStatus !== 'VehicleOffRoad' && r.remittanceStatus !== 'Exempted';
        const driverSubHtml = isUnassigned
          ? `<div style="margin-top:3px;">${isActiveVehicleRow ? '<span class="badge badge-warning" style="font-size:0.68rem; padding:1px 6px;">Unassigned</span>' : '<span style="font-size:0.76rem; color:var(--text-muted);">Unassigned</span>'}</div>`
          : `<div style="font-size:0.78rem; color:var(--text-muted); margin-top:2px; display:flex; align-items:center; gap:5px; flex-wrap:wrap;">
              <span>${this.escapeHtml(r.assignedDriverName)}</span>
              ${r.driverType ? `<span class="badge badge-secondary" style="font-size:0.66rem; padding:1px 5px;">${this.escapeHtml(r.driverType)}</span>` : ''}
            </div>`;

        return `
          <tr>
            <td>
              <div style="font-weight:700; color:var(--text-main);">${this.escapeHtml(r.registrationNumber)}</div>
              ${driverSubHtml}
            </td>
            <td>
              ${statusBadgeHtml(r.remittanceStatus, r.shiftStatus)}
              ${noteHtml}
            </td>
            <td class="num" style="text-align:right; font-variant-numeric:tabular-nums;">
              <div><strong style="color:${r.todayCollectedKes > 0 ? '#10B981' : 'var(--text-main)'};">${this.fmtMoney(r.todayCollectedKes)}</strong> <span style="color:var(--text-muted);">/ ${this.fmtMoney(r.todayTargetKes)}</span></div>
              ${prepaySub}
            </td>
            ${canFin ? `<td class="num" style="text-align:right; font-variant-numeric:tabular-nums;" title="MTD Collected: ${this.fmtMoney(r.mtdCollectedKes)} | Direct Costs (GL 5020 + Direct): ${this.fmtMoney(r.mtdDirectExpensesKes)}">
              <strong style="color:${netColor};">${this.fmtMoney(r.mtdNetContributionKes)}</strong>
              ${mtdSubHtml}
            </td>` : ''}
            <td class="num" style="text-align:right; font-variant-numeric:tabular-nums;">
              <div style="color:${r.openArrearsKes > 0 ? '#EF4444' : 'var(--text-muted)'}; font-weight:${r.openArrearsKes > 0 ? '700' : '500'};">${this.fmtMoney(r.openArrearsKes)}</div>
              ${loanSubHtml}
            </td>
            <td style="text-align:right; white-space:nowrap;">
              <div style="display:inline-flex; align-items:center; gap:6px; flex-wrap:nowrap;">
                ${canRecordRemit ? `<button type="button" class="btn btn-primary btn-sm" style="font-size:0.76rem; padding:4px 10px; white-space:nowrap;" onclick="FleetLedger.openManualReceiptModal()">Record Payment</button>` : ''}
                <button type="button" class="btn btn-secondary btn-sm" style="font-size:0.76rem; padding:4px 10px; white-space:nowrap;" onclick="FleetLedger.viewVehicleDetails(${r.vehicleId})">View</button>
              </div>
            </td>
          </tr>`;
      }).join('');
    },

    _lastRenderedDashboardSig: null,

    renderDashboardData: function (d) {
      if (!d || !d.summaryStrip) return;
      const sig = JSON.stringify(d);
      if (this._lastRenderedDashboardSig === sig) {
        return;
      }
      this._lastRenderedDashboardSig = sig;

      const s = d.summaryStrip;
      const t = d.mtdTotals || {};
      const canFin = d.canViewFinancials !== false;
      this._lastDashboardCanFin = canFin;

      // Header EAT Date
      const eatDateEl = document.getElementById('dash-eat-date');
      if (eatDateEl && d.businessDateEat) {
        eatDateEl.textContent = `EAT ${String(d.businessDateEat).slice(0, 10)}`;
      }

      // 4-Slot Summary Strip
      const elToday = document.getElementById('dash-strip-today');
      const elTodaySub = document.getElementById('dash-strip-today-sub');
      if (elToday) elToday.textContent = `${this.fmtMoney(s.todayCollectedKes)} / ${this.fmtMoney(s.todayExpectedKes)}`;
      if (elTodaySub) {
        const unallocTxt = (canFin && s.unallocatedInflowsCount > 0)
          ? ` · <a href="javascript:void(0)" onclick="event.stopPropagation(); FleetLedger.navigateTo('bank-recon')" style="color:#F59E0B; font-weight:600; text-decoration:none;">${s.unallocatedInflowsCount} unallocated (${this.fmtMoney(s.unallocatedInflowsKes)})</a>`
          : '';
        elTodaySub.innerHTML = `${Number(s.todayCollectionRatePct || 0).toFixed(1)}% collected${unallocTxt}`;
      }

      // Slot 2: Active Fleet & Drivers Readiness
      const elVehLink = document.getElementById('dash-strip-vehicles-link');
      const elDrvLink = document.getElementById('dash-strip-drivers-link');
      const elReadySub = document.getElementById('dash-strip-readiness-sub');
      if (elVehLink) elVehLink.textContent = `${s.activeVehiclesCount ?? 0} / ${s.totalVehiclesCount ?? 0} Vehicles`;
      if (elDrvLink) elDrvLink.textContent = `${s.activeDriversCount ?? 0} / ${s.totalDriversCount ?? 0} Drivers`;
      if (elReadySub) {
        const parts = [];
        if ((s.groundedVehiclesCount ?? 0) > 0) parts.push(`<span>${s.groundedVehiclesCount} grounded</span>`);
        if ((s.inactiveVehiclesCount ?? 0) > 0) parts.push(`<span>${s.inactiveVehiclesCount} inactive</span>`);
        if ((s.unassignedActiveVehiclesCount ?? 0) > 0) {
          parts.push(`<span style="color:#d97706; font-weight:600;">${s.unassignedActiveVehiclesCount} unassigned vehicle${s.unassignedActiveVehiclesCount === 1 ? '' : 's'}</span>`);
        }
        if ((s.unassignedActiveDriversCount ?? 0) > 0) {
          parts.push(`<span style="color:#d97706; font-weight:600;">${s.unassignedActiveDriversCount} unassigned driver${s.unassignedActiveDriversCount === 1 ? '' : 's'}</span>`);
        }
        elReadySub.innerHTML = parts.length > 0 ? parts.join(' · ') : 'All active vehicles & drivers staffed';
      }

      // Slot 3: Open Remittance Arrears
      const elArrears = document.getElementById('dash-strip-arrears');
      const elArrearsSub = document.getElementById('dash-strip-arrears-sub');
      const arrearsCol = document.getElementById('dash-strip-arrears-col');
      if (elArrears) elArrears.textContent = this.fmtMoney(s.totalOpenRemittanceArrearsKes);
      if (elArrearsSub) {
        elArrearsSub.textContent = canFin
          ? `Excludes 1130 loans (${this.fmtMoney(s.activeDriverLoans1130Kes)})`
          : 'Remittance shortfalls only';
      }
      if (arrearsCol && canFin) {
        arrearsCol.title = `Click to filter shortfalls · Separate balances — Driver Loans (1130): ${this.fmtMoney(s.activeDriverLoans1130Kes)} · Prepayments (2120): ${this.fmtMoney(s.tomorrowPrepayments2120Kes)} · Business Loans (2310): ${this.fmtMoney(s.businessLoansOutstandingKes)}`;
      }

      // Slot 4: This Month Net Profit
      const profitCol = document.getElementById('dash-strip-profit-col');
      const mtdColHeader = document.getElementById('dash-col-mtd-net');
      const footerEl = document.getElementById('dash-unified-footer');
      if (profitCol) profitCol.style.display = canFin ? '' : 'none';
      if (mtdColHeader) mtdColHeader.style.display = canFin ? '' : 'none';
      if (footerEl) footerEl.style.display = canFin ? 'flex' : 'none';

      if (canFin) {
        const elProfit = document.getElementById('dash-strip-profit');
        const elProfitSub = document.getElementById('dash-strip-profit-sub');
        if (elProfit) {
          elProfit.textContent = this.fmtMoney(s.mtdNetProfitKes);
          elProfit.style.color = (s.mtdNetProfitKes ?? 0) >= 0 ? '#10B981' : '#EF4444';
        }
        if (elProfitSub) {
          const totalExp = (t.mtdDirectExpensesKes || 0) + (t.generalOverheadMtdKes || 0);
          elProfitSub.textContent = `Collected ${this.fmtMoney(t.mtdCollectedKes)} − Expenses ${this.fmtMoney(totalExp)}`;
        }
        if (profitCol) {
          profitCol.title = `Prepayments (2120): ${this.fmtMoney(s.tomorrowPrepayments2120Kes)} · Business Loans (2310): ${this.fmtMoney(s.businessLoansOutstandingKes)} · SACCO Monthly Fees: ${this.fmtMoney(s.saccoMonthlyFeesKes)}`;
        }

        // Single Clean Bottom Summary Strip
        const ovhEl = document.getElementById('dash-footer-overhead');
        const chEl = document.getElementById('dash-footer-channels');
        const netEl = document.getElementById('dash-footer-net-profit');
        const ch = t.channelSplitMtd || { mpesaKes: 0, bankKes: 0, cashKes: 0 };

        if (ovhEl) {
          ovhEl.innerHTML = `<strong>General Overhead (MTD):</strong> ${this.fmtMoney(t.generalOverheadMtdKes)} <span style="margin-left:8px;">· 2120 Prepaid: ${this.fmtMoney(s.tomorrowPrepayments2120Kes)} · SACCO: ${this.fmtMoney(s.saccoMonthlyFeesKes)}</span>`;
        }
        if (chEl) {
          chEl.innerHTML = `<strong>Channels:</strong> M-Pesa <span style="color:#10B981; font-weight:600;">${this.fmtMoney(ch.mpesaKes)}</span> · Bank <span style="color:#3B82F6; font-weight:600;">${this.fmtMoney(ch.bankKes)}</span> · Cash <span style="color:#F59E0B; font-weight:600;">${this.fmtMoney(ch.cashKes)}</span>`;
        }
        if (netEl) {
          const netColor = (t.fleetNetProfitMtdKes ?? 0) >= 0 ? '#10B981' : '#EF4444';
          netEl.innerHTML = `Fleet Net Profit (This Month): <span style="color:${netColor};">${this.fmtMoney(t.fleetNetProfitMtdKes)}</span>`;
        }
      }

      // Unified Fleet Table (one row per vehicle)
      this._lastDashboardShiftBoard = d.fleetRows || [];
      this._renderDashboardShiftBoard();
    },

    // 2. Vehicles Module
    // 2. Vehicles Module
    filterVehicles: function () {
      this.loadVehicles();
    },

    loadVehicles: async function () {
      this.loadComplianceAlerts('vehicles-compliance-alerts-banner');
      try {
        const search = document.getElementById('vehicle-search-filter')?.value?.trim() || '';
        const status = document.getElementById('vehicle-status-filter')?.value || '';
        let url = '/api/vehicles?';
        if (search) url += `searchTerm=${encodeURIComponent(search)}&`;
        if (status) url += `status=${encodeURIComponent(status)}&`;

        const res = await fetch(url);
        if (!res.ok) return;
        const list = await res.json();
        const tbody = document.getElementById('vehicles-table-body');
        if (!tbody) return;

        if (list.length === 0) {
          tbody.innerHTML = '<tr><td colspan="9" style="text-align:center; padding:20px; color:var(--text-muted);">No vehicles match your search/filter criteria.</td></tr>';
          return;
        }

        tbody.innerHTML = list.map(v => {
          let badgeClass = 'badge-success';
          if (v.status === 'Decommissioned') badgeClass = 'badge-secondary';
          else if (v.status === 'UnderMaintenance') badgeClass = 'badge-warning';
          else if (v.status === 'Impounded') badgeClass = 'badge-danger';
          else if (v.status === 'Sold') badgeClass = 'badge-danger';

          // Document Compliance Badge
          let compBadge = '';
          const comp = v.documentCompliance;
          if (comp) {
            if (comp.expiredCount > 0) {
              compBadge = `<button type="button" class="badge badge-danger compliance-btn" onclick="FleetLedger.viewVehicleDetails(${v.id}, 'documents')" title="${comp.expiredCount} document(s) EXPIRED! Click to inspect/renew">
                <svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.5"><circle cx="12" cy="12" r="10"></circle><line x1="12" y1="8" x2="12" y2="12"></line><line x1="12" y1="16" x2="12.01" y2="16"></line></svg>
                ${comp.expiredCount} Expired
              </button>`;
            } else if (comp.expiringSoonCount > 0) {
              compBadge = `<button type="button" class="badge badge-warning compliance-btn" onclick="FleetLedger.viewVehicleDetails(${v.id}, 'documents')" title="${comp.expiringSoonCount} document(s) expiring within 30 days. Click to inspect">
                <svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.5"><circle cx="12" cy="12" r="10"></circle><polyline points="12 6 12 12 16 14"></polyline></svg>
                ${comp.expiringSoonCount} Due Soon
              </button>`;
            } else if (comp.totalDocuments > 0) {
              compBadge = `<button type="button" class="badge badge-success compliance-btn" onclick="FleetLedger.viewVehicleDetails(${v.id}, 'documents')" title="${comp.validCount}/${comp.totalDocuments} documents valid. Click to inspect">
                <svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.5"><polyline points="20 6 9 17 4 12"></polyline></svg>
                ${comp.validCount} Valid
              </button>`;
            } else {
              compBadge = `<button type="button" class="badge badge-secondary compliance-btn" onclick="FleetLedger.viewVehicleDetails(${v.id}, 'documents')" title="No statutory documents registered. Click to upload">
                <svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><circle cx="12" cy="12" r="10"></circle><line x1="12" y1="8" x2="12" y2="12"></line></svg>
                Missing
              </button>`;
            }
          } else {
            compBadge = `<button type="button" class="badge badge-secondary compliance-btn" onclick="FleetLedger.viewVehicleDetails(${v.id}, 'documents')" title="Click to view documents">View</button>`;
          }

          return `
          <tr data-vehicle-id="${v.id}">
            <td>
              <a href="javascript:void(0)" class="link-action" onclick="FleetLedger.viewVehicleDetails(${v.id})" title="View Complete 7-Tab Vehicle Details">
                <strong>${v.registrationNumber}</strong>
              </a>
            </td>
            <td>${v.make} ${v.model} (${v.year})</td>
            <td>${v.currentDriverName ? (v.currentDriverName.includes(',') ? v.currentDriverName.split(',').map((d, idx) => `
              <div style="line-height:1.35; ${idx === 0 ? 'font-weight:600; color:var(--text-primary);' : 'color:var(--text-muted); font-size:0.85rem; margin-top:2px;'}">
                ${d.trim()} ${idx === 0 ? '<span style="font-size:0.7rem; font-weight:700; color:var(--color-primary); margin-left:4px;">(Main)</span>' : '<span style="font-size:0.7rem; color:var(--text-muted); margin-left:4px;">(Co-Driver)</span>'}
              </div>
            `).join('') : `<div style="line-height:1.35; font-weight:500;">${v.currentDriverName}</div>`) : '<span style="color:var(--text-muted);">Unassigned</span>'}</td>
            <td>${v.routeName || 'Unassigned'}</td>
            <td>${v.sacco || '-'}</td>
            <td class="num">${v.expectedDailyRemittance > 0 ? this.fmtMoney(v.expectedDailyRemittance) : '<span class="badge badge-secondary" title="Personal or Non-Revenue Vehicle — No daily remittance expected">KES 0 (Non-Revenue)</span>'}</td>
            <td class="num">
              <strong style="color:${(v.todayRecognizedPayments || 0) >= (v.effectiveDailyTarget || v.expectedDailyRemittance) && (v.effectiveDailyTarget || v.expectedDailyRemittance) > 0 ? '#10B981' : ((v.todayRecognizedPayments || 0) > 0 ? '#3B82F6' : 'var(--text-muted)')};">
                ${this.fmtMoney(v.todayRecognizedPayments || 0)}
              </strong>
            </td>
            <td><span class="badge ${badgeClass}">${v.status}</span></td>
            <td>${compBadge}</td>
            <td>
              <div class="table-actions" style="display:inline-flex; gap:6px; flex-wrap:nowrap; align-items:center; white-space:nowrap;">
                <button class="btn btn-secondary" style="padding:4px 8px; font-size:1.1rem; min-height:32px; line-height:1; display:inline-flex; align-items:center; justify-content:center; flex-shrink:0;" onclick="FleetLedger.viewVehicleDetails(${v.id})" title="View Details">${UI_ICONS.view}</button>
                <button class="btn btn-secondary" style="padding:4px 8px; font-size:0.8rem; min-height:32px; display:inline-flex; align-items:center; justify-content:center; flex-shrink:0;" onclick="FleetLedger.openVehicleOverviewModal(${v.id})" title="Vehicle 360° Overview">360°</button>
                <button class="btn btn-secondary" style="padding:4px 8px; font-size:0.8rem; min-height:32px; display:inline-flex; align-items:center; justify-content:center; flex-shrink:0;" onclick="FleetLedger.openVehicleMileageModal(${v.id}, '${this.escapeHtml(v.registrationNumber)}', ${v.currentOdometerKm || v.currentMileage || 0})" title="Log Weekly Mileage">🛣️ km</button>
                ${this.hasPermission('fleet.manage') ? `<button class="btn btn-secondary" style="padding:4px 8px; font-size:1.1rem; min-height:32px; line-height:1; display:inline-flex; align-items:center; justify-content:center; flex-shrink:0;" onclick="FleetLedger.editVehicle(${v.id})" title="Edit Vehicle">${UI_ICONS.edit}</button>
                <button class="btn btn-secondary" style="padding:4px 8px; font-size:1.1rem; min-height:32px; line-height:1; display:inline-flex; align-items:center; justify-content:center; flex-shrink:0;" onclick="FleetLedger.openVehicleStatusModal(${v.id}, '${v.status}')" title="Change Status / Decommission">
                  ${v.status === 'Decommissioned' ? UI_ICONS.refresh : UI_ICONS.status}
                </button>` : ''}
              </div>
            </td>
          </tr>
        `}).join('');
      } catch (err) {
        console.error('Failed to load vehicles:', err);
      }
    },

    // 3. Drivers Module
    clearDriverSearch: function () {
      const input = document.getElementById('driver-search-filter');
      if (input) input.value = '';
      const clearBtn = document.getElementById('driver-search-clear-btn');
      if (clearBtn) clearBtn.style.display = 'none';
      this.loadDrivers();
    },

    filterDrivers: function () {
      this.loadDrivers();
    },

    loadDrivers: async function () {
      try {
        const searchInput = document.getElementById('driver-search-filter');
        const search = searchInput?.value?.trim() || '';
        const clearBtn = document.getElementById('driver-search-clear-btn');
        if (clearBtn) clearBtn.style.display = search.length > 0 ? 'inline-block' : 'none';

        const status = document.getElementById('driver-status-filter')?.value || '';
        let url = '/api/drivers?';
        if (search) url += `searchTerm=${encodeURIComponent(search)}&`;
        if (status) url += `status=${encodeURIComponent(status)}&`;

        const res = await fetch(url);
        if (!res.ok) return;
        const list = await res.json();
        const tbody = document.getElementById('drivers-table-body');
        if (!tbody) return;

        const badge = document.getElementById('drivers-badge-count');
        if (badge) badge.textContent = list.length;

        if (list.length === 0) {
          tbody.innerHTML = '<tr><td colspan="8" style="text-align:center; padding:20px; color:var(--text-muted);">No drivers match your search/filter criteria.</td></tr>';
          return;
        }

        tbody.innerHTML = list.map(d => {
          let badgeClass = 'badge-success';
          if (d.status === 'Inactive') badgeClass = 'badge-secondary';
          else if (d.status === 'Suspended') badgeClass = 'badge-warning';
          else if (d.status === 'Terminated') badgeClass = 'badge-danger';

          const avatar = d.photoUrl
            ? `<div style="position:relative; width:46px; height:46px; border-radius:50%; overflow:hidden; border:2px solid var(--color-primary, #10B981); box-shadow:0 2px 8px rgba(16, 185, 129, 0.25); flex-shrink:0; cursor:pointer;" onclick="event.stopPropagation(); FleetLedger.previewDriverPhoto('${d.photoUrl}', '${d.fullName}')" title="Click to view full photo">
                 <img src="${d.photoUrl}" alt="${d.fullName}" style="width:100%; height:100%; object-fit:cover; display:block; transition:transform 0.2s ease;" onmouseover="this.style.transform='scale(1.15)'" onmouseout="this.style.transform='scale(1)'" onerror="this.onerror=null; this.parentElement.innerHTML='<div style=\\'width:100%; height:100%; display:flex; align-items:center; justify-content:center; background:var(--color-primary-soft); color:var(--color-primary); font-size:0.95rem; font-weight:700;\\'>${d.fullName.substring(0, 2).toUpperCase()}</div>';">
               </div>`
            : `<div style="width:46px; height:46px; border-radius:50%; background:var(--color-primary-soft, rgba(16, 185, 129, 0.15)); color:var(--color-primary, #10B981); display:flex; align-items:center; justify-content:center; font-size:0.95rem; font-weight:700; border:2px solid rgba(16, 185, 129, 0.4); box-shadow:0 2px 6px rgba(0, 0, 0, 0.08); flex-shrink:0;">${d.fullName.substring(0, 2).toUpperCase()}</div>`;

          const vehReg = d.currentVehicleReg || d.assignedVehicleRegistration;
          const assignedVehHtml = vehReg
            ? `<span class="badge badge-primary" style="font-weight:600; cursor:pointer;" onclick="if (${d.currentVehicleId || 0}) FleetLedger.viewVehicleDetails(${d.currentVehicleId})" title="Click to view vehicle details">${vehReg}</span>`
            : `<span class="badge badge-secondary" style="opacity:0.75;">Unassigned</span>`;

          const assignedSinceHtml = vehReg && d.assignmentStartDate
            ? `<span style="font-size:0.88rem;">${d.assignmentStartDate.substring(0, 10)}</span>`
            : (vehReg ? `<span style="color:var(--text-muted); font-size:0.85rem;">Active</span>` : `<span style="color:var(--text-muted);">-</span>`);

          const drvType = d.driverType || 'PSV';
          const expYrs = d.totalExperienceYears ?? 0;
          const isUnrated = d.performanceScore === null || d.performanceScore === undefined || d.performanceTier === 'Not Rated';
          const scoreVal = isUnrated ? null : Number(d.performanceScore);
          const scoreBadge = isUnrated ? 'badge-secondary' : (scoreVal >= 85 ? 'badge-success' : (scoreVal >= 70 ? 'badge-info' : (scoreVal >= 55 ? 'badge-warning' : 'badge-danger')));
          const scoreHtml = isUnrated
            ? `<span class="badge badge-secondary" title="No shifts, remittances, or incidents logged yet">Unrated</span>`
            : `<span class="badge ${scoreBadge}" title="${this.escapeHtml(d.performanceTier || '')}">${scoreVal.toFixed(0)}</span>`;

          return `
          <tr data-driver-id="${d.id}">
            <td data-label="Driver">
              <div style="display:flex; align-items:center; gap:10px;">
                ${avatar}
                <a href="javascript:void(0)" class="link-action" onclick="FleetLedger.viewDriverDetails(${d.id})" title="View Complete Driver Details">
                  <strong>${d.fullName}</strong>
                </a>
              </div>
            </td>
            <td data-label="Type / Exp">
              <span class="badge badge-info">${this.escapeHtml(drvType)}</span>
              <div style="font-size:0.75rem; color:var(--text-muted); margin-top:2px;">${expYrs} yr${expYrs === 1 ? '' : 's'} exp${d.licenseClasses ? ' • ' + this.escapeHtml(d.licenseClasses) : ''}</div>
            </td>
            <td data-label="Route">
              ${d.primaryRouteName ? `<span class="badge badge-secondary">🛣️ ${this.escapeHtml(d.primaryRouteName)}</span>` : '<span style="color:var(--text-muted);">-</span>'}
            </td>
            <td data-label="Assigned Vehicle">${assignedVehHtml}</td>
            <td data-label="Assigned Since">${assignedSinceHtml}</td>
            <td data-label="Score">${scoreHtml}</td>
            <td data-label="Status"><span class="badge ${badgeClass}">${d.status}</span></td>
            <td data-label="Actions">
              <div class="table-actions" style="display:inline-flex; gap:6px; flex-wrap:nowrap; align-items:center; white-space:nowrap;">
                <button class="btn btn-secondary" style="padding:4px 8px; font-size:1.1rem; min-height:32px; line-height:1; display:inline-flex; align-items:center; justify-content:center; flex-shrink:0;" onclick="FleetLedger.viewDriverDetails(${d.id})" title="View Details">${UI_ICONS.view}</button>
                ${this.hasPermission('drivers.manage') ? `<button class="btn btn-secondary" style="padding:4px 8px; font-size:1.1rem; min-height:32px; line-height:1; display:inline-flex; align-items:center; justify-content:center; flex-shrink:0;" onclick="FleetLedger.editDriver(${d.id})" title="Edit Driver">${UI_ICONS.edit}</button>
                <button class="btn btn-secondary" style="padding:4px 8px; font-size:1.1rem; min-height:32px; line-height:1; display:inline-flex; align-items:center; justify-content:center; flex-shrink:0;" onclick="FleetLedger.openDriverStatusModal(${d.id}, '${d.status}')" title="Change Driver Status">${UI_ICONS.status}</button>
                <button class="btn btn-secondary" style="padding:4px 8px; font-size:1.1rem; min-height:32px; line-height:1; display:inline-flex; align-items:center; justify-content:center; flex-shrink:0; color:var(--color-danger, #EF4444);" onclick="FleetLedger.deleteDriver(${d.id}, '${d.fullName.replace(/'/g, "\\'")}')" title="Delete Driver">${UI_ICONS.delete}</button>` : ''}
              </div>
            </td>
          </tr>
        `}).join('');
      } catch (err) {
        console.error('Failed to load drivers:', err);
      }
    },

    // 4. Driver Payment Names / Aliases
    loadDriverAliases: async function () {
      try {
        const res = await fetch('/api/drivers/aliases');
        if (!res.ok) return;
        const list = await res.json();
        const tbody = document.getElementById('aliases-table-body');
        if (!tbody) return;

        if (list.length === 0) {
          tbody.innerHTML = '<tr><td colspan="4" style="text-align:center; padding:24px; color:var(--text-muted);">No recognized aliases found. Click "+ Add Alias" to register a payment variation name.</td></tr>';
          return;
        }

        tbody.innerHTML = list.map(a => `
          <tr>
            <td><strong>${a.driverName}</strong></td>
            <td><code>${a.recognizedName}</code></td>
            <td><span class="badge ${a.isPrimary ? 'badge-success' : 'badge-secondary'}">${a.isPrimary ? 'Primary' : 'Alternative'}</span></td>
            <td>
              <div class="table-actions" style="display:inline-flex; gap:6px; flex-wrap:nowrap; align-items:center; white-space:nowrap;">
                <button class="btn btn-secondary" style="padding:4px 8px; font-size:1.1rem; min-height:32px; line-height:1; display:inline-flex; align-items:center; justify-content:center; flex-shrink:0;" onclick="FleetLedger.openEditAliasModal(${a.id})" title="Edit Alias">${UI_ICONS.edit}</button>
                <button class="btn btn-secondary" style="padding:4px 8px; font-size:1.1rem; min-height:32px; line-height:1; display:inline-flex; align-items:center; justify-content:center; flex-shrink:0; color:var(--color-danger, #EF4444);" onclick="FleetLedger.deleteAlias(${a.id}, '${(a.recognizedName || '').replace(/'/g, "\\'")}')" title="Delete Alias">${UI_ICONS.delete}</button>
              </div>
            </td>
          </tr>
        `).join('');
      } catch (err) {
        console.error('Failed to load aliases:', err);
      }
    },

    // 5. Driver Vehicle Assignments (History & Active)
    loadAssignments: async function () {
      try {
        const res = await fetch('/api/assignments');
        if (!res.ok) return;
        const list = await res.json();
        const tbody = document.getElementById('assignments-table-body');
        if (!tbody) return;

        const badge = document.getElementById('assignments-badge-count');
        if (badge) badge.textContent = list.length;

        if (list.length === 0) {
          tbody.innerHTML = '<tr><td colspan="6" style="text-align:center; padding:20px; color:var(--text-muted);">No assignments found.</td></tr>';
          return;
        }

        tbody.innerHTML = list.map(a => {
          const statusStr = a.status || (a.isActive ? 'Active' : 'Ended');
          let badgeClass = 'badge-secondary';
          if (statusStr === 'Active') badgeClass = 'badge-success';
          else if (statusStr === 'Cancelled') badgeClass = 'badge-danger';

          return `
          <tr>
            <td><strong>${a.vehicleRegistration || 'N/A'}</strong></td>
            <td>${a.driverName || 'Unassigned'}</td>
            <td>${a.startDate ? a.startDate.substring(0, 10) : '-'}</td>
            <td>${a.endDate ? a.endDate.substring(0, 10) : '<span class="badge badge-success" style="font-size:0.75rem;">Current Active</span>'}</td>
            <td><span class="badge ${badgeClass}">${statusStr}</span></td>
            <td>
              <div class="table-actions" style="display:inline-flex; gap:6px; flex-wrap:nowrap; align-items:center; white-space:nowrap;">
                <button class="btn btn-secondary" style="padding:4px 8px; font-size:1.1rem; min-height:32px; line-height:1; display:inline-flex; align-items:center; justify-content:center; flex-shrink:0;" onclick="FleetLedger.openEditAssignmentModal(${a.id})" title="Edit Assignment">${UI_ICONS.edit}</button>
                ${(statusStr === 'Active' || a.isActive) ? `
                  <button class="btn btn-secondary" style="padding:4px 8px; font-size:1.1rem; min-height:32px; line-height:1; display:inline-flex; align-items:center; justify-content:center; flex-shrink:0;" onclick="FleetLedger.cancelAssignment(${a.id})" title="Cancel Assignment">${UI_ICONS.cancel}</button>
                ` : ''}
              </div>
            </td>
          </tr>
        `}).join('');
      } catch (err) {
        console.error('Failed to load assignments:', err);
      }
    },

    // 6. Routes
    loadRoutes: async function () {
      try {
        const res = await fetch('/api/routes');
        if (!res.ok) return;
        const list = await res.json();
        const tbody = document.getElementById('routes-table-body');
        if (!tbody) return;

        tbody.innerHTML = list.map(r => `
          <tr>
            <td><strong>${r.routeName}</strong></td>
            <td>${r.startingPoint} → ${r.destination}</td>
            <td class="num">${this.fmtMoney(r.standardDailyTarget)}</td>
            <td><span class="badge badge-success">${r.status}</span></td>
            <td>
              <div class="table-actions" style="display:inline-flex; gap:6px; flex-wrap:nowrap; align-items:center; white-space:nowrap;">
                ${this.hasPermission('fleet.manage') ? `<button class="btn btn-secondary" style="padding:4px 8px; font-size:1.1rem; min-height:32px; line-height:1; display:inline-flex; align-items:center; justify-content:center; flex-shrink:0;" onclick="FleetLedger.openEditRouteModal(${r.id})" title="Edit Route">${UI_ICONS.edit}</button>
                <button class="btn btn-secondary" style="padding:4px 8px; font-size:1.1rem; min-height:32px; line-height:1; display:inline-flex; align-items:center; justify-content:center; flex-shrink:0;" onclick="FleetLedger.deleteRoute(${r.id})" title="Delete Route">${UI_ICONS.delete}</button>` : '<span style="color:var(--text-muted); font-size:0.8rem;">View Only</span>'}
              </div>
            </td>
          </tr>
        `).join('');
      } catch (err) {
        console.error('Failed to load routes:', err);
      }
    },

    // 6B. Unified Financial Hub (Remittances & Banking)
    switchFinancialHubTab: function (tab, subFilter) {
      this._activeHubTab = tab;
      const paneVehicles = document.getElementById('fin-pane-vehicle-targets');
      const paneBank = document.getElementById('fin-pane-bank-transactions');
      const btnVehicles = document.getElementById('fin-tab-btn-vehicles');
      const btnBank = document.getElementById('fin-tab-btn-bank');

      if (tab === 'bank-transactions') {
        if (paneVehicles) paneVehicles.style.display = 'none';
        if (paneBank) paneBank.style.display = 'block';
        if (btnVehicles) btnVehicles.className = 'btn btn-secondary';
        if (btnBank) btnBank.className = 'btn btn-primary';

        if (window.history && window.history.replaceState && window.location.pathname !== '/bank-recon') {
          window.history.replaceState({ section: 'financial-hub' }, '', '/bank-recon');
        }

        if (subFilter === 'unmatched') {
          this.filterBankRecon('NeedsReview');
        } else {
          this.loadBankRecon();
        }
      } else {
        if (paneVehicles) paneVehicles.style.display = 'block';
        if (paneBank) paneBank.style.display = 'none';
        if (btnVehicles) btnVehicles.className = 'btn btn-primary';
        if (btnBank) btnBank.className = 'btn btn-secondary';

        if (window.history && window.history.replaceState && window.location.pathname !== '/remittances') {
          window.history.replaceState({ section: 'financial-hub' }, '', '/remittances');
        }

        this.loadRemittances();
      }
    },

    loadFinancialHub: async function (targetTab) {
      const tabToUse = targetTab || this._initialHubTab || this._activeHubTab || 'vehicle-targets';
      this.switchFinancialHubTab(tabToUse);
      await this.loadFinancialHubSummary();
    },

    loadFinancialHubSummary: async function () {
      try {
        const res = await fetch('/api/dashboard/stats');
        if (!res.ok) return;
        const d = await res.json();

        // 1. Expected Today (Sum of daily route targets for active vehicles)
        const expectedEl = document.getElementById('fin-kpi-expected');
        if (expectedEl) expectedEl.textContent = this.fmtMoney(d.todayExpectedAmount ?? 0);

        // 2. Bank Inflow Today (Actual incoming bank deposits today, strictly from transactions)
        const bankInflowEl = document.getElementById('fin-kpi-bank-inflow');
        if (bankInflowEl) bankInflowEl.textContent = this.fmtMoney(d.todayBankInflow ?? 0);

        // 3. Unmatched Deposits (Count and Amount)
        const unmatchedEl = document.getElementById('fin-kpi-unmatched');
        const unmatchedCount = d.pendingReconciliationsCount ?? 0;
        const unmatchedAmount = d.unmatchedDepositsAmount ?? 0;
        if (unmatchedEl) {
          unmatchedEl.textContent = `${unmatchedCount} · ${this.fmtMoney(unmatchedAmount)}`;
        }
        const unmatchedBadge = document.getElementById('fin-tab-badge-unmatched');
        if (unmatchedBadge) {
          unmatchedBadge.textContent = unmatchedCount;
          unmatchedBadge.style.display = unmatchedCount > 0 ? 'inline-block' : 'none';
        }

        // 4. Outstanding Targets (Today's unpaid deficit)
        const outstandingEl = document.getElementById('fin-kpi-outstanding');
        if (outstandingEl) {
          const deficit = d.totalActiveArrears ?? 0;
          outstandingEl.textContent = deficit > 0 ? `${this.fmtMoney(deficit)} due` : 'KES 0 (Settled)';
          outstandingEl.style.color = deficit > 0 ? '#EF4444' : '#10B981';
        }

        // Vehicle Targets Count Badge
        const vehBadge = document.getElementById('fin-tab-badge-vehicles');
        if (vehBadge) {
          vehBadge.textContent = d.activeVehiclesCount ?? '-';
        }
      } catch (err) {
        console.warn('Failed to load financial hub summary:', err);
      }
    },

    quickReconcileVehicle: function (vehReg) {
      this.switchFinancialHubTab('bank-transactions');
      const searchInput = document.getElementById('recon-search-filter');
      if (searchInput) {
        searchInput.value = vehReg || '';
        this.debounceBankSearch();
        searchInput.focus();
      }
    },

    // 7. Daily Remittances & Audit
    _remitSearchTimeout: null,
    _allocSearchTimeout: null,
    _reconSearchTerm: '',

    _remitSummaryMode: false,

    toggleRemittanceViewMode: function () {
      this._remitSummaryMode = !this._remitSummaryMode;
      const btn = document.getElementById('remit-view-toggle');
      if (btn) {
        btn.textContent = this._remitSummaryMode ? 'View: Vehicle Summary' : 'View: Daily Rows';
      }
      this.loadRemittances();
    },

    focusVehicleRemittances: function (vehicleId) {
      const vehFilter = document.getElementById('remittance-vehicle-filter');
      if (vehFilter && vehicleId) {
        vehFilter.value = String(vehicleId);
      }
      this._remitSummaryMode = false;
      const btn = document.getElementById('remit-view-toggle');
      if (btn) btn.textContent = 'View: Daily Rows';
      this.loadRemittances();
    },

    toggleRemittanceFilters: function (forceOpen) {
      const panel = document.getElementById('remit-extra-filters');
      if (!panel) return;
      const shouldShow = typeof forceOpen === 'boolean' ? forceOpen : panel.style.display === 'none';
      panel.style.display = shouldShow ? 'flex' : 'none';
    },

    onRemittanceCustomDateChange: function () {
      const preset = document.getElementById('remittance-period-preset');
      if (preset) preset.value = 'custom';
      this.loadRemittances();
    },

    clearRemittanceFilters: function () {
      const status = document.getElementById('remittance-status-filter');
      const vehicle = document.getElementById('remittance-vehicle-filter');
      const search = document.getElementById('remittance-search-filter');
      const preset = document.getElementById('remittance-period-preset');
      if (status) status.value = '';
      if (vehicle) vehicle.value = '';
      if (search) search.value = '';
      if (preset) preset.value = 'week';
      this.setRemittancePreset('week');
    },

    setRemittancePreset: function (preset) {
      const start = document.getElementById('remittance-start-filter');
      const end = document.getElementById('remittance-end-filter');
      const presetSelect = document.getElementById('remittance-period-preset');
      if (presetSelect && presetSelect.value !== preset) presetSelect.value = preset;
      if (preset === 'custom') {
        this.toggleRemittanceFilters(true);
        return;
      }
      if (!start || !end) return;
      const today = new Date().toISOString().substring(0, 10);
      if (preset === 'today') {
        start.value = today;
        end.value = today;
      } else if (preset === 'week') {
        const d = new Date();
        d.setDate(d.getDate() - 6);
        start.value = d.toISOString().substring(0, 10);
        end.value = today;
      } else if (preset === 'month') {
        const d = new Date();
        d.setDate(1);
        start.value = d.toISOString().substring(0, 10);
        end.value = today;
      } else if (preset === 'all') {
        start.value = '';
        end.value = '';
      }
      this.loadRemittances();
    },

    debounceRemittanceSearch: function () {
      clearTimeout(this._remitSearchTimeout);
      this._remitSearchTimeout = setTimeout(() => this.loadRemittances(), 300);
    },

    populateRemittanceVehicleFilter: async function () {
      try {
        const remitSelect = document.getElementById('remittance-vehicle-filter');
        const allocSelect = document.getElementById('allocations-vehicle-filter');
        if (!remitSelect && !allocSelect) return;
        if (remitSelect && remitSelect.options.length > 1) return;

        const res = await fetch('/api/vehicles');
        if (!res.ok) return;
        const list = await res.json();
        const optionsHtml = '<option value="">All Vehicles</option>' + list.map(v => `<option value="${v.id}">${v.registrationNumber}</option>`).join('');
        if (remitSelect) remitSelect.innerHTML = optionsHtml;
        if (allocSelect) allocSelect.innerHTML = optionsHtml;
      } catch (_) { }
    },

    buildRemittanceQueryString: function () {
      const vehicleId = document.getElementById('remittance-vehicle-filter')?.value || '';
      const status = document.getElementById('remittance-status-filter')?.value || '';
      const search = document.getElementById('remittance-search-filter')?.value?.trim() || '';

      let params = new URLSearchParams();
      const start = document.getElementById('remittance-start-filter')?.value || '';
      const end = document.getElementById('remittance-end-filter')?.value || '';
      if (start) params.append('startDate', start);
      if (end) params.append('endDate', end);
      if (start && end && start === end) params.append('date', start);
      if (vehicleId) params.append('vehicleId', vehicleId);
      if (status) params.append('status', status);
      if (search) params.append('searchTerm', search);
      return params.toString();
    },

    exportRemittancesCsv: function () {
      const q = this.buildRemittanceQueryString();
      window.location.href = `/api/remittances/export?${q}`;
    },

    rebuildAllocationsCache: async function () {
      if (!confirm('This will authoritatively recalculate all remittance balances, paid amounts, deficits, and surpluses directly from active database payment allocations. Proceed?')) {
        return;
      }
      try {
        const res = await fetch('/api/remittances/rebuild-cache', { method: 'POST' });
        const data = await res.json();
        if (!res.ok) throw new Error(data.message || 'Failed to rebuild cache');
        if (typeof this.showToast === 'function') {
          this.showToast(data.message || 'Balances successfully recalculated!', 'success');
        } else {
          alert(data.message || 'Balances successfully recalculated!');
        }
        await this.loadRemittances();
      } catch (err) {
        alert(err.message);
      }
    },

    loadFinancialHub: async function (preferredTab) {
      const tab = preferredTab || this._initialHubTab || this._activeHubTab || 'vehicle-targets';
      this.switchFinancialHubTab(tab, false);
      try {
        const statsRes = await fetch('/api/bank-recon/stats');
        if (statsRes.ok) {
          const stats = await statsRes.json();
          const badge = document.getElementById('fin-tab-badge-unmatched');
          const needsReviewCount = (stats.unmatchedCount || 0) + (stats.needsReviewCount || 0);
          if (badge) {
            if (needsReviewCount > 0) {
              badge.textContent = `${needsReviewCount} Action Needed`;
              badge.style.display = 'inline-block';
            } else {
              badge.style.display = 'none';
            }
          }
        }
      } catch (_) { }
    },

    switchFinancialHubTab: function (tabName, updateUrl = true) {
      this._activeHubTab = tabName;
      const isVehicles = tabName === 'vehicle-targets';

      const btnVehicles = document.getElementById('fin-tab-btn-vehicles');
      const btnBank = document.getElementById('fin-tab-btn-bank');
      const paneVehicles = document.getElementById('fin-pane-vehicle-targets');
      const paneBank = document.getElementById('fin-pane-bank-transactions');

      if (btnVehicles) {
        btnVehicles.className = isVehicles ? 'btn btn-primary' : 'btn btn-secondary';
      }
      if (btnBank) {
        btnBank.className = !isVehicles ? 'btn btn-primary' : 'btn btn-secondary';
      }
      if (paneVehicles) {
        paneVehicles.style.display = isVehicles ? 'block' : 'none';
      }
      if (paneBank) {
        paneBank.style.display = !isVehicles ? 'block' : 'none';
      }

      if (updateUrl && window.history && window.history.replaceState) {
        const newPath = isVehicles ? '/remittances' : '/bank-recon';
        if (window.location.pathname !== newPath) {
          window.history.replaceState({ section: 'financial-hub', tab: tabName }, '', newPath);
        }
      }

      if (isVehicles) {
        this.loadRemittances();
      } else {
        this.loadBankRecon();
      }
    },

    toggleActionsMenu: function (menuId, ev) {
      if (ev) {
        ev.stopPropagation();
        ev.preventDefault();
      }
      const menu = document.getElementById(menuId);
      if (!menu) return;
      const isShown = menu.style.display === 'block';
      document.querySelectorAll('.dropdown-menu').forEach(m => m.style.display = 'none');
      menu.style.display = isShown ? 'none' : 'block';
    },

    loadRemittances: async function () {
      try {
        const startInput = document.getElementById('remittance-start-filter');
        const endInput = document.getElementById('remittance-end-filter');
        if (startInput && !startInput.value && endInput && !endInput.value) {
          const today = new Date().toISOString().substring(0, 10);
          const d = new Date();
          d.setDate(d.getDate() - 6);
          startInput.value = d.toISOString().substring(0, 10);
          endInput.value = today;
        }

        this.populateRemittanceVehicleFilter();
        const filtersBtn = document.getElementById('remit-filters-toggle');
        if (filtersBtn) {
          const stVal = document.getElementById('remittance-status-filter')?.value || '';
          const vehVal = document.getElementById('remittance-vehicle-filter')?.value || '';
          const activeCount = (stVal ? 1 : 0) + (vehVal ? 1 : 0);
          filtersBtn.textContent = activeCount > 0 ? `Filters (${activeCount})` : 'Filters';
        }
        const q = this.buildRemittanceQueryString();
        const res = await fetch(`/api/remittances?${q}`);
        if (!res.ok) return;
        const list = await res.json();
        const tbody = document.getElementById('remittances-table-body');
        if (!tbody) return;

        // Compute 3 Clean Summary Cards (Respects selected date range)
        let totalTarget = 0;
        let totalCollected = 0;
        let totalShortfall = 0;

        list.forEach(r => {
          totalTarget += (r.effectiveTarget ?? r.originalTarget ?? r.expectedAmount ?? 0);
          totalCollected += (r.authoritativeReceivedAmount ?? r.allocatedAmount ?? 0);
          totalShortfall += (r.outstandingDeficit ?? r.shortfall ?? 0);
        });

        const kpiTarget = document.getElementById('remit-kpi-target');
        const kpiCollected = document.getElementById('remit-kpi-collected');
        const kpiShortfall = document.getElementById('remit-kpi-shortfall');
        const vehBadge = document.getElementById('fin-tab-badge-vehicles');

        if (kpiTarget) kpiTarget.textContent = this.fmtMoney(totalTarget);
        if (kpiCollected) kpiCollected.textContent = this.fmtMoney(totalCollected);
        if (kpiShortfall) kpiShortfall.textContent = this.fmtMoney(totalShortfall);
        const uniqueVehCount = new Set(list.map(r => r.vehicleId || r.vehicleRegistration)).size;
        if (vehBadge) vehBadge.textContent = list.length === 0 ? '0 vehicles' : `${uniqueVehCount} vehicle${uniqueVehCount === 1 ? '' : 's'} (${list.length} rows)`;

        if (list.length === 0) {
          tbody.innerHTML = '<tr><td colspan="7" style="text-align:center; padding:24px; color:var(--text-muted);">No remittances found matching the selected filter criteria.</td></tr>';
          return;
        }

        if (this._remitSummaryMode) {
          const byVehicle = new Map();
          list.forEach(r => {
            const key = r.vehicleId || r.vehicleRegistration || 'unknown';
            if (!byVehicle.has(key)) {
              byVehicle.set(key, {
                vehicleId: r.vehicleId,
                vehicleRegistration: r.vehicleRegistration || 'N/A',
                daysCount: 0,
                expectedTotal: 0,
                allocatedTotal: 0,
                shortfallTotal: 0,
                drivers: new Set()
              });
            }
            const g = byVehicle.get(key);
            g.daysCount += 1;
            const isExempt = r.status === 'Exempted';
            const expected = isExempt ? 0 : (r.effectiveTarget ?? r.originalTarget ?? r.expectedAmount ?? 0);
            const allocated = r.authoritativeReceivedAmount ?? r.allocatedAmount ?? 0;
            const shortfall = isExempt ? 0 : (r.outstandingDeficit ?? r.shortfall ?? 0);
            g.expectedTotal += expected;
            g.allocatedTotal += allocated;
            g.shortfallTotal += shortfall;
            if (r.driverShifts && r.driverShifts.length > 0) {
              r.driverShifts.forEach(s => { if (s.driverName) g.drivers.add(s.driverName); });
            } else if (r.driverName) {
              g.drivers.add(r.driverName);
            }
          });

          const groups = Array.from(byVehicle.values());
          if (vehBadge) vehBadge.textContent = `${groups.length} vehicle${groups.length === 1 ? '' : 's'} (${list.length} days)`;

          tbody.innerHTML = groups.map(g => {
            const driverList = Array.from(g.drivers);
            const driverHtml = driverList.length === 0
              ? 'Unassigned'
              : (driverList.length > 1
                ? `<span>${this.escapeHtml(driverList[0])}</span> <span class="badge badge-secondary" style="font-size:0.75rem; margin-left:4px; padding:2px 6px;" title="${this.escapeHtml(driverList.join(', '))}">+${driverList.length - 1}</span>`
                : `<span>${this.escapeHtml(driverList[0])}</span>`);
            const pct = g.expectedTotal > 0 ? Math.round((g.allocatedTotal / g.expectedTotal) * 100) : 100;
            const badgeClass = pct >= 100 ? 'badge-success' : (pct > 0 ? 'badge-warning' : 'badge-danger');
            const shortfallHtml = g.shortfallTotal > 0
              ? `<span style="color:#EF4444; font-weight:700;">&minus; ${this.fmtMoney(g.shortfallTotal)}</span>`
              : (g.shortfallTotal < 0
                ? `<span style="color:#10B981; font-weight:600;">+ ${this.fmtMoney(Math.abs(g.shortfallTotal))}</span>`
                : `<span style="color:#10B981; font-weight:600;">&check; Settled</span>`);
            return `
              <tr style="cursor:pointer;" onclick="FleetLedger.focusVehicleRemittances(${g.vehicleId || 0})" title="Click to inspect daily rows for ${this.escapeHtml(g.vehicleRegistration)}">
                <td><code>${g.daysCount} day${g.daysCount === 1 ? '' : 's'}</code></td>
                <td><strong style="color:var(--color-primary);">${this.escapeHtml(g.vehicleRegistration)}</strong></td>
                <td>${driverHtml}</td>
                <td class="num"><strong>${this.fmtMoney(g.allocatedTotal)}</strong> <span style="font-size:0.8rem; color:var(--text-muted); font-weight:normal;">/ ${this.fmtMoney(g.expectedTotal)}</span></td>
                <td class="num">${shortfallHtml}</td>
                <td><span class="badge ${badgeClass}">${pct}% Paid</span></td>
                <td>
                  <div style="display:inline-flex; gap:6px; align-items:center;" onclick="event.stopPropagation()">
                    <button class="btn btn-secondary" style="padding:4px 8px; font-size:0.78rem; min-height:32px;" onclick="FleetLedger.focusVehicleRemittances(${g.vehicleId || 0})">View Days</button>
                  </div>
                </td>
              </tr>
            `;
          }).join('');
          return;
        }

        tbody.innerHTML = list.map(r => {
          const expected = r.effectiveTarget ?? r.originalTarget ?? r.expectedAmount ?? 0;
          const allocated = r.authoritativeReceivedAmount ?? r.allocatedAmount ?? 0;
          const shortfall = r.outstandingDeficit ?? r.shortfall ?? 0;
          const dateStr = r.remittanceDate ? r.remittanceDate.substring(0, 10) : '-';

          // Multi-driver handling: never imply one driver alone is responsible for vehicle target
          let driverHtml = 'Unassigned';
          if (r.driverShifts && r.driverShifts.length > 0) {
            const primaryShift = r.driverShifts[0];
            const primaryName = primaryShift.driverName || 'Driver';
            if (r.driverShifts.length > 1) {
              const extra = r.driverShifts.length - 1;
              const shiftDetails = r.driverShifts.map(s => `${s.driverName || 'Driver'} (${s.shiftType || 'Shift'}, ${this.fmtMoney(s.indicativeTarget)})${s.isDayOff ? ' [Day Off]' : ''}`).join('\n');
              driverHtml = `<span>${this.escapeHtml(primaryName)}</span> <span class="badge badge-secondary" style="font-size:0.75rem; margin-left:4px; padding:2px 6px; cursor:help;" title="${this.escapeHtml(shiftDetails)}">+ ${extra}</span>`;
            } else {
              driverHtml = `<span>${this.escapeHtml(primaryName)}</span>`;
            }
          } else if (r.driverName) {
            driverHtml = `<span>${this.escapeHtml(r.driverName)}</span>`;
          }

          const isPendingHol = r.status === 'PendingHolidayDecision' || !!r.isHolidayDecisionPending;
          const isExempt = r.status === 'Exempted';
          const holTag = r.publicHolidayName ? ` (${this.escapeHtml(r.publicHolidayName)})` : '';
          const receivedTargetHtml = isPendingHol
            ? `<strong>${this.fmtMoney(allocated)}</strong> <span style="font-size:0.8rem; color:#D97706; font-weight:600;">/ Target Held${holTag}</span>`
            : (isExempt
              ? `<strong>${this.fmtMoney(allocated)}</strong> <span style="font-size:0.8rem; color:var(--text-muted); font-weight:normal;">/ KES 0 <em style="font-size:0.75rem;">(Exempted${holTag})</em></span>`
              : `<strong>${this.fmtMoney(allocated)}</strong> <span style="font-size:0.8rem; color:var(--text-muted); font-weight:normal;">/ ${this.fmtMoney(expected)}</span>`);
          const shortfallHtml = isPendingHol
            ? `<span style="color:#D97706; font-weight:600;">Pending Decision</span>`
            : (isExempt
              ? `<span style="color:var(--text-muted); font-weight:500;">${allocated > 0 ? `Voluntary: ${this.fmtMoney(allocated)}` : 'KES 0 (Off Duty)'}</span>`
              : (shortfall > 0
                ? `<span style="color:#EF4444; font-weight:700;">&minus; ${this.fmtMoney(shortfall)}</span>`
                : (shortfall < 0
                  ? `<span style="color:#10B981; font-weight:600;">+ ${this.fmtMoney(Math.abs(shortfall))}</span>`
                  : `<span style="color:#10B981; font-weight:600;">&check; Settled</span>`)));
          const statusLabel = isPendingHol ? 'Pending Decision' : (r.holidayDecisionStatus && r.publicHolidayId ? `${r.status} • Holiday (${r.holidayDecisionStatus})` : r.status);
          const canDecideHol = !!r.publicHolidayId && this.hasAnyPermission(['fleet.shifts', 'fleet.manage', 'admin.settings']);
          const holBtn = canDecideHol
            ? `<button class="btn btn-secondary" style="padding:4px 8px; font-size:0.74rem; min-height:32px;" onclick="FleetLedger.openHolidayDecisionModal(${r.publicHolidayId}, '${dateStr}')">${isPendingHol ? 'Decide Targets' : 'Change Decision'}</button>`
            : '';

          return `
          <tr data-remittance-id="${r.id}" style="cursor:pointer;" onclick="FleetLedger.viewAllocationsModal(${r.id})" title="Click to view drivers, shifts, and allocated payments">
            <td><code>${dateStr}</code></td>
            <td><strong style="color:var(--color-primary);">${this.escapeHtml(r.vehicleRegistration || 'N/A')}</strong></td>
            <td>${driverHtml}</td>
            <td class="num">${receivedTargetHtml}</td>
            <td class="num">${shortfallHtml}</td>
            <td><span class="badge ${this.getRemittanceBadgeClass(r.status)}">${this.escapeHtml(statusLabel)}</span></td>
            <td>
              <div style="display:inline-flex; gap:6px; align-items:center;" onclick="event.stopPropagation()">
                ${holBtn}
                <button class="btn btn-secondary" style="padding:4px 8px; font-size:1.1rem; min-height:36px; line-height:1; display:inline-flex; align-items:center; justify-content:center;" onclick="FleetLedger.viewAllocationsModal(${r.id})" title="View Details">${UI_ICONS.view}</button>
              </div>
            </td>
          </tr>
        `;
        }).join('');
      } catch (err) {
        console.error('Failed to load remittances:', err);
      }
    },

    // 8. Bank Reconciliation & Ingestion (Exception-Based)
    reconFilter: null,

    setReconDatePreset: function (preset) {
      const start = document.getElementById('recon-start-filter');
      const end = document.getElementById('recon-end-filter');
      if (!start || !end) return;
      const today = new Date().toISOString().substring(0, 10);
      if (preset === 'today') {
        start.value = today;
        end.value = today;
      } else if (preset === 'month') {
        const d = new Date();
        d.setDate(1);
        start.value = d.toISOString().substring(0, 10);
        end.value = today;
      } else if (preset === 'all') {
        start.value = '';
        end.value = '';
      }
      this.loadBankRecon();
    },

    debounceBankSearch: function () {
      clearTimeout(this._bankSearchTimeout);
      this._bankSearchTimeout = setTimeout(() => {
        const searchInput = document.getElementById('recon-search-filter');
        this._reconSearchTerm = searchInput ? searchInput.value.trim() : '';
        this.loadBankRecon();
      }, 300);
    },

    searchBankRecon: function (term) {
      this._reconSearchTerm = (term || '').trim();
      this.loadBankRecon();
    },

    openSimulateBankPaymentModal: function () {
      const modal = document.getElementById('modal-simulate-bank-payment');
      if (!modal) return;
      const depInput = document.getElementById('sim-depositor-name');
      const amtInput = document.getElementById('sim-amount');
      const refInput = document.getElementById('sim-reference');
      if (depInput) depInput.value = '';
      if (amtInput) amtInput.value = '3000';
      if (refInput) refInput.value = '';
      modal.classList.add('active');
    },

    openBankApiSetupModal: function () {
      const modal = document.getElementById('modal-bank-api-setup');
      if (!modal) return;
      const urlInput = document.getElementById('bank-webhook-url');
      if (urlInput) {
        urlInput.value = `${window.location.origin}/api/bank-recon/webhook`;
      }
      modal.classList.add('active');
    },

    copyWebhookUrl: function () {
      const urlInput = document.getElementById('bank-webhook-url');
      if (!urlInput) return;
      navigator.clipboard.writeText(urlInput.value).then(() => {
        alert('📋 Webhook URL copied to clipboard!\n\nProvide this URL to your bank or payment gateway: ' + urlInput.value);
      }).catch(() => {
        urlInput.select();
        document.execCommand('copy');
        alert('📋 Webhook URL copied to clipboard!');
      });
    },

    saveBankApiConfig: function () {
      const provider = document.getElementById('config-bank-provider')?.value || 'Equity';
      const account = document.getElementById('config-bank-account')?.value || '';
      localStorage.setItem('fl_bank_provider', provider);
      localStorage.setItem('fl_bank_account', account);
      alert(`✅ Bank API Configuration Saved!\n\nProvider: ${provider}\nAccount: ${account || 'Configured'}\n\nIncoming payment notifications sent to your Webhook URL will now be received and processed automatically.`);
      this.closeModals();
    },

    submitSimulatedBankPayment: async function (e) {
      if (e) e.preventDefault();
      const depositor = document.getElementById('sim-depositor-name')?.value?.trim();
      const amount = parseFloat(document.getElementById('sim-amount')?.value) || 0;
      const bankName = document.getElementById('sim-bank-name')?.value || 'Equity Bank';
      const reference = document.getElementById('sim-reference')?.value?.trim() || '';

      if (!depositor || amount <= 0) {
        alert('Please specify a valid depositor name and amount.');
        return;
      }

      const btn = document.getElementById('sim-submit-btn');
      if (btn) { btn.disabled = true; btn.textContent = 'Processing via Bank API...'; }

      try {
        const res = await fetch('/api/bank-recon/api-payment', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            depositorName: depositor,
            amount: amount,
            bankName: bankName,
            reference: reference
          })
        });

        const data = await res.json();
        this.closeModals();

        if (res.ok) {
          if (data.autoMatched) {
            alert(`✅ Payment Auto-Matched!\n\nDepositor: ${data.depositorName}\nAmount: KES ${this.fmtMoney(data.amount)}\nMatched Driver: ${data.driverName}\nAssigned Vehicle: ${data.vehicleRegistration}\n\nThe payment has been automatically credited to the driver and assigned vehicle's daily ledger.`);
          } else if (data.status === 'MatchedPendingConfirmation' && data.driverName) {
            alert(`✅ Driver Alias Matched (Awaiting Purpose Confirmation)!\n\nDepositor: ${data.depositorName}\nAmount: KES ${this.fmtMoney(data.amount)}\nMatched Driver: ${data.driverName}\nAssigned Vehicle: ${data.vehicleRegistration || '-'}\n\n${data.message || 'Click "Review & Confirm" in the bank table to route this deposit.'}`);
          } else {
            alert(`⚠️ Action Required!\n\n${data.message || `Payment of KES ${this.fmtMoney(data.amount)} received from '${data.depositorName}', but no registered driver matches this name.`}`);
          }
          await this.loadBankRecon();
          if (this.loadRemittances) this.loadRemittances();
          if (this.loadDashboard) this.loadDashboard(null, { silent: true, force: true });
        } else {
          alert('Error processing bank payment: ' + (data.message || 'Unknown error'));
        }
      } catch (err) {
        alert('Failed to connect to bank API endpoint: ' + err.message);
      } finally {
        if (btn) { btn.disabled = false; btn.textContent = 'Send Payment via API'; }
      }
    },

    exportReconCsv: function () {
      let url = '/api/bank-recon/export?';
      if (this.reconFilter) url += `status=${encodeURIComponent(this.reconFilter)}&`;
      const search = document.getElementById('recon-search-filter')?.value?.trim() || this._reconSearchTerm;
      if (search) url += `searchTerm=${encodeURIComponent(search)}&`;
      const start = document.getElementById('recon-start-filter')?.value || '';
      const end = document.getElementById('recon-end-filter')?.value || '';
      if (start) url += `startDate=${encodeURIComponent(start)}&`;
      if (end) url += `endDate=${encodeURIComponent(end)}&`;
      window.location.href = url;
    },

    filterBankRecon: function (status) {
      this.reconFilter = status;
      const filterBadge = document.getElementById('recon-current-filter-badge');
      const clearBtn = document.getElementById('recon-clear-filter-btn');
      if (filterBadge) {
        filterBadge.textContent = status ? (status === 'NeedsReview' ? '⚠️ Action Required' : (status === 'AutoReconciled' ? '✅ Auto-Matched' : status)) : 'All Payments';
      }
      if (clearBtn) {
        clearBtn.style.display = status ? 'inline-block' : 'none';
      }
      this.loadBankRecon();
    },

    getReconBadgeClass: function (status) {
      switch (status) {
        case 'AutoReconciled':
        case 'Allocated':
        case 'FullyAllocated':
        case 'Confirmed':
          return 'badge-success';
        case 'NeedsReview':
        case 'Unmatched':
        case 'PossibleDuplicate':
          return 'badge-warning';
        case 'ManuallyReconciled':
          return 'badge-info';
        case 'Failed':
          return 'badge-danger';
        default:
          return 'badge-secondary';
      }
    },

    formatReconStatus: function (status) {
      switch (status) {
        case 'AutoReconciled':
        case 'Confirmed':
        case 'Allocated':
          return 'Auto-Matched & Credited';
        case 'NeedsReview':
        case 'Unmatched':
          return 'Action Required';
        case 'ManuallyReconciled':
          return 'Manually Assigned';
        case 'Failed':
          return 'Failed';
        default:
          return status || '-';
      }
    },

    loadBankRecon: async function () {
      try {
        let txUrl = '/api/bank-recon/transactions?';
        if (this.reconFilter) {
          txUrl += `status=${encodeURIComponent(this.reconFilter)}&`;
        }
        const searchInput = document.getElementById('recon-search-filter');
        const searchVal = searchInput ? searchInput.value.trim() : this._reconSearchTerm;
        if (searchVal) {
          txUrl += `searchTerm=${encodeURIComponent(searchVal)}&`;
        }
        const start = document.getElementById('recon-start-filter')?.value || '';
        const end = document.getElementById('recon-end-filter')?.value || '';
        if (start) txUrl += `startDate=${encodeURIComponent(start)}&`;
        if (end) txUrl += `endDate=${encodeURIComponent(end)}&`;

        const res = await fetch(txUrl);
        if (!res.ok) return;
        const list = await res.json();
        const tbody = document.getElementById('recon-table-body');
        if (!tbody) return;

        // Compute 3 Clean Summary KPIs (Consistent with financial overview and date range)
        let totalReceived = 0;
        let autoMatchedCount = 0;
        let autoMatchedAmount = 0;
        let pendingActionCount = 0;
        let pendingActionAmount = 0;

        list.forEach(t => {
          if (t.status === 'Ignored' || t.status === 'Reversed') return;
          const amt = t.amount || 0;
          totalReceived += amt;

          if (t.status === 'AutoReconciled' || t.status === 'ManuallyReconciled' || t.status === 'Confirmed' || t.status === 'Allocated') {
            autoMatchedCount++;
            autoMatchedAmount += amt;
          } else if (t.status === 'MatchedPendingConfirmation' || t.status === 'PendingReview' || t.status === 'NeedsReview' || t.status === 'Unmatched' || t.status === 'PossibleDuplicate' || t.status === 'Failed') {
            pendingActionCount++;
            pendingActionAmount += amt;
          }
        });

        const totalEl = document.getElementById('bank-kpi-total-amount');
        const countEl = document.getElementById('bank-kpi-total-count');
        const autoEl = document.getElementById('bank-kpi-auto');
        const autoSubEl = document.getElementById('bank-kpi-auto-sub');
        const pendingEl = document.getElementById('bank-kpi-pending');
        const pendingSubEl = document.getElementById('bank-kpi-pending-sub');

        if (totalEl) totalEl.textContent = this.fmtMoney(totalReceived);
        if (countEl) countEl.textContent = `${list.length} payment${list.length === 1 ? '' : 's'} received in period`;
        if (autoEl) autoEl.textContent = this.fmtMoney(autoMatchedAmount);
        if (autoSubEl) autoSubEl.textContent = `${autoMatchedCount} matched & credited to vehicles`;
        if (pendingEl) pendingEl.textContent = this.fmtMoney(pendingActionAmount);
        if (pendingSubEl) pendingSubEl.textContent = `${pendingActionCount} deposit${pendingActionCount === 1 ? '' : 's'} pending review & match`;

        const varBadge = document.getElementById('bank-ext-variance-badge');
        if (varBadge) {
          try {
            const sumRes = await fetch('/api/bank-recon/summary');
            if (sumRes.ok) {
              const s = await sumRes.json();
              const parts = [];
              if (s.latestExternalMpesaBalance != null) {
                const mv = Number(s.mpesaBalanceVariance || 0);
                parts.push(`M-Pesa Ext vs GL 1030: ${mv === 0 ? 'Matched' : 'Var ' + this.fmtMoney(mv)}`);
              }
              if (s.latestExternalBankBalance != null) {
                const bv = Number(s.bankBalanceVariance || 0);
                parts.push(`Bank Ext vs GL 1020: ${bv === 0 ? 'Matched' : 'Var ' + this.fmtMoney(bv)}`);
              }
              if (parts.length > 0) {
                const hasVar = (s.latestExternalMpesaBalance != null && Math.abs(s.mpesaBalanceVariance) > 0.01)
                  || (s.latestExternalBankBalance != null && Math.abs(s.bankBalanceVariance) > 0.01);
                varBadge.textContent = parts.join(' | ');
                varBadge.className = `badge ${hasVar ? 'badge-warning' : 'badge-success'}`;
                varBadge.style.display = 'inline-block';
              } else {
                varBadge.style.display = 'none';
              }
            }
          } catch (_) { }
        }

        if (!list || list.length === 0) {
          tbody.innerHTML = '<tr><td colspan="8" style="text-align:center; padding:28px; color:var(--text-muted); font-size:0.9rem;">No bank payments found. Use <strong>⚡ Test Bank API Payment</strong> to simulate an incoming bank transaction.</td></tr>';
          return;
        }

        tbody.innerHTML = list.map(t => {
          const dateStr = t.transactionDate ? t.transactionDate.substring(0, 10) : '-';
          const timeStr = t.transactionTime ? (typeof t.transactionTime === 'string' ? t.transactionTime.substring(0, 5) : t.transactionTime) : '';
          const depositor = t.originalDepositorName || t.normalizedDepositorName || 'Unknown';
          const driver = t.matchedDriverName || t.suggestedDriverName;
          const vehicle = t.matchedVehicleRegistration || t.suggestedVehicleRegistration;
          const isMatched = t.status === 'AutoReconciled' || t.status === 'ManuallyReconciled' || t.status === 'Confirmed' || t.status === 'Allocated';
          const isMatchedPending = t.status === 'MatchedPendingConfirmation';
          const isActionNeeded = isMatchedPending || t.status === 'PendingReview' || t.status === 'NeedsReview' || t.status === 'Unmatched' || t.status === 'PossibleDuplicate' || t.status === 'Failed';

          const driverHtml = driver
            ? `<strong>${this.escapeHtml(driver)}</strong>`
            : `<span style="color:#EF4444; font-size:0.8rem; font-weight:600;">⚠️ Unmatched</span>`;

          const vehicleHtml = vehicle
            ? `<code>${this.escapeHtml(vehicle)}</code>`
            : `<span style="color:var(--text-muted); font-size:0.8rem;">-</span>`;

          const statusBadge = isMatched
            ? `<span class="badge badge-success">✅ Auto-Matched &amp; Credited</span>`
            : (isMatchedPending
              ? `<span class="badge badge-info">✓ Matched — Confirm Purpose</span>`
              : (isActionNeeded ? `<span class="badge badge-warning">⚠️ Action Required</span>` : `<span class="badge ${this.getReconBadgeClass(t.status)}">${this.formatReconStatus(t.status)}</span>`));

          let actions = isActionNeeded ? '<span class="badge badge-warning">Needs Review</span>' : '-';
          if (isActionNeeded && this.hasPermission('financial.reconcile')) {
            const btnLabel = isMatchedPending ? '✅ Review &amp; Confirm' : '🔍 Review &amp; Match';
            actions = `<button type="button" class="btn btn-primary" style="padding:4px 10px; font-size:0.8rem; white-space:nowrap; display:inline-flex; align-items:center; gap:4px; font-weight:600;" onclick="FleetLedger.openCandidateReview(${t.id})" title="Inspect deposit, identify driver, verify vehicle, and confirm allocation">${btnLabel}</button>`;
          } else if (isMatched) {
            const targetId = t.paymentId || t.id;
            const targetType = t.paymentId ? 'Payment' : 'BankTransaction';
            actions = `
              <div style="display:flex; align-items:center; gap:6px;">
                <span style="color:#10B981; font-size:0.82rem; font-weight:600;">✓ In Ledger</span>
                <button type="button" class="btn btn-secondary" data-perm-any="financial.reverse_allocation,financial.initiate_high_risk" style="padding:3px 8px; font-size:0.75rem; color:#EF4444; border-color:rgba(239, 68, 68, 0.3); background:rgba(239, 68, 68, 0.08);" onclick="FleetLedger.openReversalModal('${targetType}', ${targetId}, { ref: '${this.escapeHtml(t.externalTransactionReference || 'TX-' + t.id)}', entity: '${this.escapeHtml(depositor)} (${this.escapeHtml(vehicle || 'Unassigned')})', amount: ${t.amount || 0}, eligibleAmount: ${t.amount || 0} })" title="Reverse payment receipt &amp; cascade to allocations">
                  🚫 Reverse
                </button>
              </div>
            `;
          } else if (t.status === 'Reversed') {
            actions = `<span class="badge badge-secondary" style="font-size:0.75rem;">Reversed</span>`;
          }

          return `
            <tr>
              <td><code>${dateStr}</code> ${timeStr ? `<small style="color:var(--text-muted); margin-left:4px;">${timeStr}</small>` : ''}</td>
              <td><strong>${this.escapeHtml(depositor)}</strong></td>
              <td class="num"><strong>${this.fmtMoney(t.amount)}</strong></td>
              <td>${driverHtml}</td>
              <td>${vehicleHtml}</td>
              <td><small>${this.escapeHtml(t.bankName || 'Bank')} &bull; <code>${this.escapeHtml(t.externalTransactionReference || '-')}</code></small></td>
              <td>${statusBadge}</td>
              <td>${actions}</td>
            </tr>
          `;
        }).join('');
        this.applyElementPermissions();
      } catch (err) {
        console.error('Failed to load bank payments:', err);
      }
    },

    escapeHtml: function (str) {
      if (!str) return '';
      return String(str)
        .replace(/&/g, '&amp;')
        .replace(/</g, '&lt;')
        .replace(/>/g, '&gt;')
        .replace(/"/g, '&quot;')
        .replace(/'/g, '&#039;');
    },

    // 9. Payment Allocations & Audit
    setAllocationsDatePreset: function (preset) {
      const start = document.getElementById('allocations-start-filter');
      const end = document.getElementById('allocations-end-filter');
      if (!start || !end) return;
      const today = new Date().toISOString().substring(0, 10);
      if (preset === 'today') {
        start.value = today;
        end.value = today;
      } else if (preset === 'month') {
        const d = new Date();
        d.setDate(1);
        start.value = d.toISOString().substring(0, 10);
        end.value = today;
      } else if (preset === 'all') {
        start.value = '';
        end.value = '';
      }
      this.loadAllocations();
    },

    debounceAllocationsSearch: function () {
      clearTimeout(this._allocSearchTimeout);
      this._allocSearchTimeout = setTimeout(() => this.loadAllocations(), 300);
    },

    exportAllocationsCsv: function () {
      const vehicleId = document.getElementById('allocations-vehicle-filter')?.value || '';
      const search = document.getElementById('allocations-search-filter')?.value?.trim() || '';
      const start = document.getElementById('allocations-start-filter')?.value || '';
      const end = document.getElementById('allocations-end-filter')?.value || '';
      let url = '/api/allocations/export?';
      if (vehicleId) url += `vehicleId=${encodeURIComponent(vehicleId)}&`;
      if (search) url += `searchTerm=${encodeURIComponent(search)}&`;
      if (start) url += `startDate=${encodeURIComponent(start)}&`;
      if (end) url += `endDate=${encodeURIComponent(end)}&`;
      window.location.href = url;
    },

    loadAllocations: async function () {
      try {
        this.populateRemittanceVehicleFilter();
        const vehicleId = document.getElementById('allocations-vehicle-filter')?.value || '';
        const search = document.getElementById('allocations-search-filter')?.value?.trim() || '';
        const start = document.getElementById('allocations-start-filter')?.value || '';
        const end = document.getElementById('allocations-end-filter')?.value || '';
        let url = '/api/allocations?';
        if (vehicleId) url += `vehicleId=${encodeURIComponent(vehicleId)}&`;
        if (search) url += `searchTerm=${encodeURIComponent(search)}&`;
        if (start) url += `startDate=${encodeURIComponent(start)}&`;
        if (end) url += `endDate=${encodeURIComponent(end)}&`;

        const res = await fetch(url);
        if (!res.ok) return;
        const list = await res.json();
        const tbody = document.getElementById('allocations-table-body');
        if (!tbody) return;

        if (list.length === 0) {
          tbody.innerHTML = '<tr><td colspan="7" style="text-align:center; padding:24px; color:var(--text-muted);">No payment allocations found matching filter criteria.</td></tr>';
          return;
        }

        tbody.innerHTML = list.map(a => {
          const isAct = a.status === 'Active';
          const actionBtn = isAct
            ? `<div style="display:flex; gap:6px; align-items:center;">
                 <button type="button" class="btn btn-secondary" style="padding:4px 8px; font-size:0.78rem; display:inline-flex; align-items:center; gap:4px;" onclick="FleetLedger.openReallocateModal(${a.id}, '${a.vehicleRegistration || ''}', ${a.allocatedAmount}, '${a.remittanceDate ? a.remittanceDate.substring(0, 10) : ''}', '${a.sourceReference || ''}')" title="Reassign to another date (e.g. yesterday)">
                   🔄 Move Date
                 </button>
                 <button type="button" class="btn btn-secondary" style="padding:4px 8px; font-size:0.78rem; display:inline-flex; align-items:center; gap:4px; color:#EF4444; border-color:rgba(239, 68, 68, 0.3); background:rgba(239, 68, 68, 0.08);" onclick="FleetLedger.openReversalModal('PaymentAllocation', ${a.id}, { ref: '${a.sourceReference || 'ALLOC-' + a.id}', entity: '${a.vehicleRegistration || 'Vehicle'} (${a.remittanceDate ? a.remittanceDate.substring(0, 10) : ''})', amount: ${a.allocatedAmount}, eligibleAmount: ${a.allocatedAmount} })" title="Financially reverse this allocation (restores unallocated balance)">
                   🚫 Reverse
                 </button>
               </div>`
            : `<span style="color:var(--text-muted); font-size:0.75rem;">${a.status || 'Reversed'}</span>`;
          return `
          <tr>
            <td>#${a.id}</td>
            <td><strong>${a.vehicleRegistration || 'N/A'}</strong></td>
            <td>${a.driverName || 'Unassigned'}</td>
            <td>${a.remittanceDate ? a.remittanceDate.substring(0, 10) : ''}</td>
            <td class="num"><strong>${this.fmtMoney(a.allocatedAmount)}</strong></td>
            <td><code>${a.sourceReference || 'Cash/Manual'}</code></td>
            <td><span class="badge ${isAct ? 'badge-success' : 'badge-secondary'}">${a.status || 'Active'}</span></td>
            <td>${actionBtn}</td>
          </tr>
        `;
        }).join('');
      } catch (err) {
        console.error('Failed to load allocations:', err);
      }
    },

    openReallocateModal: function (id, vehicleReg, amount, curDate, ref) {
      document.getElementById('realloc-id').value = id;
      document.getElementById('realloc-display-veh').textContent = vehicleReg || '-';
      document.getElementById('realloc-display-amount').textContent = this.fmtMoney(amount);
      document.getElementById('realloc-display-curdate').textContent = curDate || '-';
      document.getElementById('realloc-display-ref').textContent = ref || '-';

      // Default to yesterday
      const yDate = new Date();
      yDate.setDate(yDate.getDate() - 1);
      document.getElementById('realloc-target-date').value = yDate.toISOString().substring(0, 10);
      document.getElementById('realloc-reason').value = '';

      this.openModal('modal-reallocate-payment');
    },

    setReallocYesterday: function () {
      const yDate = new Date();
      yDate.setDate(yDate.getDate() - 1);
      document.getElementById('realloc-target-date').value = yDate.toISOString().substring(0, 10);
    },

    submitReallocatePayment: async function (e) {
      e.preventDefault();
      const id = document.getElementById('realloc-id').value;
      const targetDate = document.getElementById('realloc-target-date').value;
      const reason = document.getElementById('realloc-reason').value.trim();

      if (!targetDate) {
        alert('Please choose a valid target date');
        return;
      }

      const btn = document.getElementById('btn-submit-realloc');
      if (btn) {
        btn.disabled = true;
        btn.textContent = 'Moving Payment...';
      }

      try {
        const res = await fetch(`/api/allocations/${id}/reallocate-date`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ targetDate: targetDate, reason: reason || 'Driver shift adjustment' })
        });

        if (!res.ok) {
          const err = await res.json();
          alert(err.message || 'Failed to reallocate payment date.');
          return;
        }

        this.closeModals();
        alert(`Success! Payment has been moved to ${targetDate}. The daily remittance balances have been updated.`);
        if (typeof this.loadRemittances === 'function') this.loadRemittances();
        if (typeof this.loadVehicles === 'function') this.loadVehicles();
      } catch (err) {
        console.error('Error reallocating payment:', err);
        alert('An unexpected error occurred while moving the payment.');
      } finally {
        if (btn) {
          btn.disabled = false;
          btn.textContent = 'Move Payment to Selected Date';
        }
      }
    },

    // 10. Expenses
    loadExpenses: async function () {
      try {
        const res = await fetch('/api/expenses');
        if (!res.ok) return;
        const list = await res.json();
        this._cachedExpensesList = Array.isArray(list) ? list : [];

        // Populate vehicle & category filter dropdowns in Financial Management -> Expenses
        const vehFilter = document.getElementById('expenses-vehicle-filter');
        if (vehFilter) {
          const prevVal = vehFilter.value || '';
          const seenRegs = new Map();
          this._cachedExpensesList.forEach(e => {
            if (e.vehicleId && e.vehicleRegistration) {
              seenRegs.set(String(e.vehicleId), e.vehicleRegistration);
            }
          });
          const options = ['<option value="">All Vehicles &amp; General</option>', '<option value="GENERAL">General Overhead Only</option>'];
          Array.from(seenRegs.entries())
            .sort((a, b) => a[1].localeCompare(b[1]))
            .forEach(([vid, reg]) => options.push(`<option value="${vid}">${this.escapeHtml(reg)}</option>`));
          vehFilter.innerHTML = options.join('');
          if (Array.from(vehFilter.options).some(o => o.value === prevVal)) {
            vehFilter.value = prevVal;
          }
        }

        const catFilter = document.getElementById('expenses-category-filter');
        if (catFilter) {
          const prevCat = catFilter.value || '';
          const seenCats = new Set();
          this._cachedExpensesList.forEach(e => { if (e.category) seenCats.add(String(e.category)); });
          const catOpts = ['<option value="">All Categories</option>'];
          Array.from(seenCats).sort().forEach(c => catOpts.push(`<option value="${this.escapeHtml(c)}">${this.escapeHtml(c)}</option>`));
          catFilter.innerHTML = catOpts.join('');
          if (Array.from(catFilter.options).some(o => o.value === prevCat)) {
            catFilter.value = prevCat;
          }
        }

        this.filterExpensesTable();
      } catch (err) {
        console.error('Failed to load expenses:', err);
      }
    },

    setExpenseScopeFilter: function (scope) {
      this._expenseScopeFilter = scope || 'All';
      document.querySelectorAll('#expenses-scope-pills [data-exp-filter]').forEach(btn => {
        const isActive = btn.getAttribute('data-exp-filter') === this._expenseScopeFilter;
        btn.className = `btn btn-sm ${isActive ? 'btn-primary' : 'btn-secondary'}`;
      });
      this.filterExpensesTable();
    },

    filterExpensesTable: function () {
      const tbody = document.getElementById('expenses-table-body');
      if (!tbody) return;
      const all = Array.isArray(this._cachedExpensesList) ? this._cachedExpensesList : [];
      const scopePill = this._expenseScopeFilter || 'All';
      const filterVal = document.getElementById('expenses-vehicle-filter')?.value || '';
      const catVal = document.getElementById('expenses-category-filter')?.value || '';
      const list = all.filter(e => {
        const isGeneral = e.scope === 'FleetGeneral' || e.scope === 2 || !e.vehicleId;
        if (scopePill === 'Vehicle' && isGeneral) return false;
        if (scopePill === 'FleetGeneral' && !isGeneral) return false;
        if (filterVal === 'GENERAL' && !isGeneral) return false;
        if (filterVal && filterVal !== 'GENERAL' && String(e.vehicleId || '') !== filterVal) return false;
        if (catVal && String(e.category || '') !== catVal) return false;
        return true;
      });

      if (list.length === 0) {
        tbody.innerHTML = '<tr><td colspan="8" style="text-align:center; padding:24px; color:var(--text-muted);">No expenses match the current filter.</td></tr>';
        return;
      }

      tbody.innerHTML = list.map(e => {
        const isActive = e.status === 'Active' || e.status === 1 || !e.status;
        const statusBadge = isActive
          ? `<span class="badge badge-success">Active</span>`
          : `<span class="badge badge-secondary" title="${this.escapeHtml(e.voidReason || 'Reversed')}">Reversed</span>`;

        const isGeneral = e.scope === 'FleetGeneral' || e.scope === 2 || !e.vehicleId;
        const scopeCell = isGeneral
          ? `<span class="badge badge-secondary" title="Fleet-wide / business overhead (excluded from per-vehicle P&amp;L)">🏢 General Overhead</span>`
          : `<strong>${this.escapeHtml(e.vehicleRegistration || 'Vehicle')}</strong>${e.allocationGroupId ? ` <span class="badge badge-info" style="font-size:0.66rem;" title="Shared split batch ${this.escapeHtml(e.allocationGroupId)}">🔀 Split</span>` : ''}`;

        const isMaintGl = (e.category === 'Repairs' || e.category === 'Maintenance' || e.category === 'Tyres' || e.category === 'SpareParts' || e.maintenanceRecordId);
        const isBankFeeGl = e.category === 'BankAndMobileMoneyFees';
        const glTag = isMaintGl
          ? ' <span class="badge badge-secondary" style="font-size:0.68rem;">GL 5020</span>'
          : (isBankFeeGl ? ' <span class="badge badge-secondary" style="font-size:0.68rem;">GL 5120</span>' : '');

        let actions = '-';
        const isCreditUnpaid = (e.paymentMethod || '').toLowerCase().includes('credit') && !e.isCreditSettled;
        const canPayExpense = this.hasPermission('financial.expense');
        const canReverseExpense = this.hasPermission('financial.void_expense');
        if (isActive && (canPayExpense || canReverseExpense)) {
          actions = `
            <div style="display:flex; gap:6px; align-items:center; flex-wrap:wrap;">
              ${isCreditUnpaid ? `<button type="button" class="btn btn-primary" style="padding:3px 10px; font-size:0.75rem;" onclick="FleetLedger.openSettleExpenseModal(${e.id}, ${e.amount}, '${this.escapeHtml(e.description || '')}')" title="Pay this unpaid Credit bill">💳 Pay Bill</button>` : ''}
              <button type="button" class="btn btn-secondary" style="padding:3px 10px; font-size:0.75rem; color:#EF4444; border-color:rgba(239, 68, 68, 0.3); background:rgba(239, 68, 68, 0.08);" onclick="FleetLedger.openExpenseReversalModeModal(${e.id}, ${e.amount}, '${this.escapeHtml(e.category || '')}', '${this.escapeHtml(e.vehicleRegistration || 'General Overhead')}')" title="Guided cancel, reverse, or supplier refund">
                🚫 Reverse / Refund
              </button>
            </div>
          `;
        } else if (!isActive) {
          actions = `<small style="color:var(--text-muted);">${this.escapeHtml(e.voidReason || 'Reversed')}</small>`;
        }

        return `
          <tr>
            <td>${e.expenseDate ? e.expenseDate.substring(0, 10) : ''}</td>
            <td>${scopeCell}</td>
            <td><span class="badge badge-info">${this.escapeHtml(e.category || 'General')}</span>${glTag}</td>
            <td>${this.escapeHtml(e.description || '-')}</td>
            <td class="num"><strong>${this.fmtMoney(e.amount)}</strong></td>
            <td>${this.escapeHtml(e.reference || e.receiptNumber || '-')}</td>
            <td>${statusBadge}</td>
            <td>${actions}</td>
          </tr>
        `;
      }).join('');
    },

    // 11. Maintenance
    _cachedMaintenanceRecords: [],

    _formatMaintenanceImpactBadge: function (m) {
      const mode = m?.shiftImpactMode || 'NoShiftImpact';
      if (mode === 'FullShiftExempt') {
        return `<span class="badge badge-warning">${this.escapeHtml(m?.shiftImpactSummary || 'Full Shift Exempt (KES 0)')}</span>`;
      }
      if (mode === 'PartialShiftReducedTarget') {
        const amt = m?.adjustedExpectedAmount != null ? ` (${this.fmtMoney(m.adjustedExpectedAmount)})` : '';
        return `<span class="badge badge-info">Partial Shift${amt}</span>`;
      }
      return '<span class="badge badge-secondary">No Shift Impact</span>';
    },

    _formatMaintenanceStatusBadge: function (status) {
      const st = status || 'Completed';
      const cls = (st === 'Completed' || st === 'Resolved') ? 'badge-success'
        : ((st === 'InProgress' || st === 'Active') ? 'badge-warning'
          : (st === 'Cancelled' ? 'badge-danger' : 'badge-info'));
      return `<span class="badge ${cls}">${this.escapeHtml(st)}</span>`;
    },

    _unifiedFilterCategory: 'all',
    _cachedUnifiedItems: [],

    setUnifiedCategoryFilter: function (category, btnEl) {
      this._unifiedFilterCategory = category || 'all';
      document.querySelectorAll('#unified-filter-pills .btn-filter-chip').forEach(b => {
        b.classList.toggle('active', b.dataset.unifiedCat === this._unifiedFilterCategory);
      });
      if (btnEl) btnEl.classList.add('active');
      this.renderUnifiedServiceDowntimeTable();
    },

    loadMaintenance: async function () {
      const tbody = document.getElementById('maintenance-table-body');
      const vehFilter = document.getElementById('unified-vehicle-filter');
      if (vehFilter && vehFilter.options.length <= 1) {
        try {
          const vRes = await fetch('/api/vehicles');
          if (vRes.ok) {
            const vehicles = await vRes.json();
            const prev = vehFilter.value;
            vehFilter.innerHTML = '<option value="">All Vehicles</option>' +
              (vehicles || []).map(v => `<option value="${v.id}">${this.escapeHtml(v.registrationNumber)} (${this.escapeHtml(v.make || '')} ${this.escapeHtml(v.model || '')})</option>`).join('');
            vehFilter.value = prev;
          }
        } catch (_) { }
      }

      document.querySelectorAll('#unified-filter-pills .btn-filter-chip').forEach(b => {
        b.classList.toggle('active', b.dataset.unifiedCat === (this._unifiedFilterCategory || 'all'));
      });

      const params = new URLSearchParams();
      if (vehFilter && vehFilter.value) params.set('vehicleId', vehFilter.value);

      try {
        const res = await fetch(`/api/maintenance/unified${params.toString() ? '?' + params.toString() : ''}`);
        if (!res.ok) return;
        const list = await res.json();
        this._cachedUnifiedItems = Array.isArray(list) ? list : [];
        this._cachedMaintenanceRecords = this._cachedUnifiedItems.filter(x => x.recordType === 'Maintenance');

        const activeGroundings = this._cachedUnifiedItems.filter(x => x.isActiveGrounding).length;
        const maintItems = this._cachedUnifiedItems.filter(x => x.recordType === 'Maintenance');
        const dtItems = this._cachedUnifiedItems.filter(x => x.recordType === 'Downtime');
        const totalCost = maintItems
          .filter(x => x.status !== 'Cancelled')
          .reduce((acc, x) => acc + Number(x.costAmount || 0), 0);

        const elG = document.getElementById('unified-kpi-groundings');
        const elM = document.getElementById('unified-kpi-maint-count');
        const elC = document.getElementById('unified-kpi-total-cost');
        const elD = document.getElementById('unified-kpi-downtime-count');
        if (elG) elG.textContent = activeGroundings.toLocaleString();
        if (elM) elM.textContent = maintItems.length.toLocaleString();
        if (elC) elC.textContent = this.fmtMoney(totalCost);
        if (elD) elD.textContent = dtItems.length.toLocaleString();

        this.renderUnifiedServiceDowntimeTable();
      } catch (err) {
        console.error('Failed to load unified maintenance & downtime feed:', err);
        if (tbody) {
          tbody.innerHTML = '<tr><td colspan="7" style="text-align:center; padding:24px; color:var(--color-danger);">Failed to load service &amp; downtime logs.</td></tr>';
        }
      }
    },

    renderUnifiedServiceDowntimeTable: function () {
      const tbody = document.getElementById('maintenance-table-body');
      if (!tbody) return;

      const cat = this._unifiedFilterCategory || 'all';
      const search = (document.getElementById('unified-search-filter')?.value || '').trim().toLowerCase();

      let rows = this._cachedUnifiedItems || [];
      if (cat === 'maintenance') {
        rows = rows.filter(x => x.recordType === 'Maintenance');
      } else if (cat === 'downtime') {
        rows = rows.filter(x => x.recordType === 'Downtime' || x.linkedDowntimeId != null);
      } else if (cat === 'active-groundings') {
        rows = rows.filter(x => !!x.isActiveGrounding);
      }

      if (search) {
        rows = rows.filter(x =>
          (x.vehicleRegistration || '').toLowerCase().includes(search) ||
          (x.categoryLabel || '').toLowerCase().includes(search) ||
          (x.description || '').toLowerCase().includes(search) ||
          (x.garage || '').toLowerCase().includes(search) ||
          (x.shiftImpactSummary || '').toLowerCase().includes(search) ||
          (x.status || '').toLowerCase().includes(search)
        );
      }

      if (rows.length === 0) {
        tbody.innerHTML = '<tr><td colspan="7" style="text-align:center; padding:28px; color:var(--text-muted);">No matching service or vehicle downtime records found. Click <strong>+ Log Service / Downtime</strong> to add one.</td></tr>';
        return;
      }

      const canEditMaint = this.hasPermission('financial.maintenance');
      const canEditDowntime = canEditMaint || this.hasAnyPermission(['fleet.shifts', 'fleet.manage']);

      tbody.innerHTML = rows.map(item => {
        const isMaint = item.recordType === 'Maintenance';
        const st = item.status || 'Completed';
        const startStr = item.date ? item.date.substring(0, 10) : '';
        const endStr = item.endDate ? item.endDate.substring(0, 10) : '';
        const dateHtml = (endStr && endStr !== startStr)
          ? `<div><strong>${startStr}</strong></div><div style="font-size:0.74rem; color:var(--text-muted);">&rarr; ${endStr}</div>`
          : `<div><strong>${startStr}</strong></div>`;

        const typePill = isMaint
          ? '<span class="badge badge-info" style="font-size:0.68rem;">Maintenance</span>'
          : '<span class="badge badge-warning" style="font-size:0.68rem;">Downtime</span>';
        const crossLink = (isMaint && item.linkedDowntimeId)
          ? ' <span class="badge badge-secondary" style="font-size:0.66rem;" title="Linked to Vehicle Downtime #' + item.linkedDowntimeId + '">Linked Downtime</span>'
          : ((!isMaint && item.linkedMaintenanceId)
            ? ' <span class="badge badge-secondary" style="font-size:0.66rem;">Linked Service</span>'
            : '');

        const subParts = [];
        if (item.description) subParts.push(this.escapeHtml(item.description));
        if (item.garage) subParts.push(`Garage: ${this.escapeHtml(item.garage)}`);
        if (item.mileage != null && item.mileage > 0) subParts.push(`${this.fmtNum(item.mileage)} km`);
        const subtitleHtml = subParts.length
          ? `<div style="font-size:0.78rem; color:var(--text-muted); margin-top:2px;">${subParts.join(' &bull; ')}</div>`
          : '';

        const costHtml = item.costAmount != null
          ? `<strong>${this.fmtMoney(item.costAmount)}</strong>${item.expensePosted ? '<div style="font-size:0.7rem; color:#10B981;">GL 5020</div>' : ''}`
          : '<span style="color:var(--text-muted);">-</span>';

        const canEditRow = isMaint ? canEditMaint : canEditDowntime;
        const isEditable = st !== 'Cancelled';
        const canStart = isMaint && st === 'Scheduled';
        const canComplete = isMaint && (st === 'Scheduled' || st === 'InProgress');
        const canResolve = !isMaint && st === 'Active';
        const canCancel = isMaint ? (st === 'Scheduled' || st === 'InProgress') : (st === 'Active');

        const actionBtns = canEditRow
          ? `<div style="display:inline-flex; gap:4px; flex-wrap:wrap; justify-content:flex-end;">
              ${isEditable ? `<button type="button" class="btn btn-secondary btn-sm" style="padding:3px 8px; font-size:0.74rem;" onclick="FleetLedger.openUnifiedServiceModal(${item.vehicleId}, ${item.id}, '${item.recordType}')">Edit</button>` : ''}
              ${canStart ? `<button type="button" class="btn btn-secondary btn-sm" style="padding:3px 8px; font-size:0.74rem;" onclick="FleetLedger.transitionUnifiedStatus(${item.id}, 'Maintenance', 'InProgress')">Start</button>` : ''}
              ${canComplete ? `<button type="button" class="btn btn-primary btn-sm" style="padding:3px 8px; font-size:0.74rem;" onclick="FleetLedger.transitionUnifiedStatus(${item.id}, 'Maintenance', 'Completed')">Complete</button>` : ''}
              ${canResolve ? `<button type="button" class="btn btn-primary btn-sm" style="padding:3px 8px; font-size:0.74rem;" onclick="FleetLedger.transitionUnifiedStatus(${item.id}, 'Downtime', 'Resolved')">Resolve</button>` : ''}
              ${canCancel ? `<button type="button" class="btn btn-secondary btn-sm" style="padding:3px 8px; font-size:0.74rem; color:#EF4444;" onclick="FleetLedger.transitionUnifiedStatus(${item.id}, '${item.recordType}', 'Cancelled')">Cancel</button>` : ''}
            </div>`
          : '<span style="color:var(--text-muted); font-size:0.78rem;">View Only</span>';

        return `
          <tr>
            <td data-label="Date">${dateHtml}</td>
            <td data-label="Vehicle">
              <button type="button" class="btn-link" onclick="FleetLedger.viewVehicleDetails(${item.vehicleId})" style="padding:0; background:none; border:none; color:var(--text-primary); font-weight:700; cursor:pointer; text-decoration:underline;">
                ${this.escapeHtml(item.vehicleRegistration || 'N/A')}
              </button>
            </td>
            <td data-label="Type / Reason" style="max-width:300px;">
              <div style="display:flex; align-items:center; gap:6px; flex-wrap:wrap;">
                <strong>${this.escapeHtml(item.categoryLabel || 'Service')}</strong>
                ${typePill}${crossLink}
              </div>
              ${subtitleHtml}
            </td>
            <td data-label="Shift / Target Impact">${this._formatMaintenanceImpactBadge(item)}</td>
            <td data-label="Cost (KES)" class="num">${costHtml}</td>
            <td data-label="Status">${this._formatMaintenanceStatusBadge(st)}</td>
            <td data-label="Actions" style="text-align:right;">${actionBtns}</td>
          </tr>
        `;
      }).join('');
    },

    // 12. Documents
    _cachedDocuments: [],
    loadDocuments: async function () {
      try {
        const [res, lookupRes] = await Promise.all([
          fetch('/api/documents'),
          fetch('/api/lookups/VehicleDocumentType?activeOnly=true').catch(() => null)
        ]);
        if (lookupRes && lookupRes.ok) {
          const docTypes = await lookupRes.json();
          const catFilter = document.getElementById('doc-filter-category');
          if (catFilter && Array.isArray(docTypes) && docTypes.length > 0) {
            const currentCat = catFilter.value;
            catFilter.innerHTML = '<option value="">All Categories</option>' +
              docTypes.map(d => `<option value="${this.escapeHtml(d.code)}">${this.escapeHtml(d.displayName)}</option>`).join('');
            catFilter.value = currentCat;
          }
        }
        if (!res.ok) return;
        const list = await res.json();
        this._cachedDocuments = Array.isArray(list) ? list : [];

        // Update KPI metrics
        let total = this._cachedDocuments.length;
        let expired = 0;
        let expiringSoon = 0;
        let valid = 0;

        const today = new Date();
        today.setHours(0, 0, 0, 0);

        this._cachedDocuments.forEach(d => {
          const days = d.daysRemaining !== undefined ? d.daysRemaining :
            (d.expiryDate ? Math.floor((new Date(d.expiryDate) - today) / (1000 * 60 * 60 * 24)) : 0);
          if (days < 0) expired++;
          else if (days <= 30) expiringSoon++;
          else valid++;
        });

        const elTotal = document.getElementById('doc-kpi-total');
        if (elTotal) elTotal.textContent = total;
        const elExpired = document.getElementById('doc-kpi-expired');
        if (elExpired) elExpired.textContent = expired;
        const elExpiring = document.getElementById('doc-kpi-expiring');
        if (elExpiring) elExpiring.textContent = expiringSoon;
        const elValid = document.getElementById('doc-kpi-valid');
        if (elValid) elValid.textContent = valid;

        this.filterDocuments();
      } catch (err) {
        console.error('Failed to load documents:', err);
      }
    },

    filterDocuments: function () {
      const q = (document.getElementById('doc-filter-search')?.value || '').toLowerCase().trim();
      const cat = document.getElementById('doc-filter-category')?.value || '';

      const filtered = (this._cachedDocuments || []).filter(d => {
        const reg = (d.registrationNumber || d.vehicleRegistration || '').toLowerCase();
        const num = (d.documentNumber || '').toLowerCase();
        const type = (d.documentType || d.documentName || '').toLowerCase();
        const matchQ = !q || reg.includes(q) || num.includes(q) || type.includes(q);
        const matchCat = !cat || (d.documentType || '') === cat;
        return matchQ && matchCat;
      });

      this.renderDocumentsTable(filtered);
    },

    renderDocumentsTable: function (list) {
      const tbody = document.getElementById('documents-table-body');
      if (!tbody) return;

      if (!list || list.length === 0) {
        tbody.innerHTML = '<tr><td colspan="8" style="text-align:center; padding:24px; color:var(--text-muted);">No compliance documents found matching criteria.</td></tr>';
        return;
      }

      tbody.innerHTML = list.map(d => {
        const reg = d.registrationNumber || d.vehicleRegistration || 'N/A';
        const docType = d.documentType || d.documentName || 'General';
        const docNum = d.documentNumber || '-';
        const issue = d.issueDate ? d.issueDate.substring(0, 10) : '-';
        const expiry = d.expiryDate ? d.expiryDate.substring(0, 10) : '-';
        const days = d.daysRemaining !== undefined ? d.daysRemaining : (d.daysToExpiry !== undefined ? d.daysToExpiry : 0);

        let badgeClass = 'badge-success';
        let badgeText = `${days} days left`;
        if (days < 0) {
          badgeClass = 'badge-danger';
          badgeText = `Expired (${Math.abs(days)}d ago)`;
        } else if (days <= 7) {
          badgeClass = 'badge-danger';
          badgeText = `Critical: ${days}d left`;
        } else if (days <= 30) {
          badgeClass = 'badge-warning';
          badgeText = `Expiring: ${days}d left`;
        }

        const attachmentHtml = d.filePath ? `
          <button type="button" class="btn btn-secondary" style="padding:4px 8px; font-size:0.8rem; line-height:1; display:inline-flex; align-items:center; gap:4px;" onclick="FleetLedger.previewDocument('${d.filePath}', '${docType}', '${reg}')" title="Preview / View scan">
            <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"></path><polyline points="14 2 14 8 20 8"></polyline><line x1="16" y1="13" x2="8" y2="13"></line><line x1="16" y1="17" x2="8" y2="17"></line><polyline points="10 9 9 9 8 9"></polyline></svg>
            View File
          </button>
        ` : `<span style="color:var(--text-muted); font-size:0.8rem;">No file</span>`;

        return `
          <tr>
            <td>
              <a href="javascript:void(0)" class="link-action" onclick="FleetLedger.viewDocumentDetails(${d.id})" title="View Complete Document Details">
                <strong>${reg}</strong>
              </a>
            </td>
            <td><span class="badge badge-info" style="font-size:0.8rem;">${docType}</span></td>
            <td>
              <a href="javascript:void(0)" onclick="FleetLedger.viewDocumentDetails(${d.id})" title="View Complete Document Details" style="text-decoration:none;">
                <code>${docNum}</code>
              </a>
            </td>
            <td>${issue}</td>
            <td><strong>${expiry}</strong></td>
            <td><span class="badge ${badgeClass}">${badgeText}</span></td>
            <td>${attachmentHtml}</td>
            <td>
              <div class="table-actions" style="display:inline-flex; gap:6px; flex-wrap:nowrap; align-items:center; white-space:nowrap;">
                <button class="btn btn-secondary" style="padding:4px 8px; font-size:1.1rem; min-height:32px; line-height:1; display:inline-flex; align-items:center; justify-content:center; flex-shrink:0;" onclick="FleetLedger.viewDocumentDetails(${d.id})" title="View Details">${UI_ICONS.view}</button>
                <button class="btn btn-secondary" style="padding:4px 8px; font-size:1.1rem; min-height:32px; line-height:1; display:inline-flex; align-items:center; justify-content:center; flex-shrink:0;" onclick="FleetLedger.openEditDocumentModal(${d.id})" title="Edit Document">${UI_ICONS.edit}</button>
                <button class="btn btn-secondary" style="padding:4px 8px; font-size:1.1rem; min-height:32px; line-height:1; display:inline-flex; align-items:center; justify-content:center; flex-shrink:0;" onclick="FleetLedger.openDeleteDocumentModal(${d.id})" title="Delete Document">${UI_ICONS.delete}</button>
              </div>
            </td>
          </tr>
        `;
      }).join('');
    },

    // 13. Reports
    setReportPreset: function (preset) {
      const startInput = document.getElementById('report-start-date');
      const endInput = document.getElementById('report-end-date');
      if (!startInput || !endInput) return;

      const now = new Date();
      const pad = n => String(n).padStart(2, '0');
      const todayStr = `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`;

      if (preset === 'today') {
        startInput.value = todayStr;
        endInput.value = todayStr;
      } else if (preset === 'month') {
        startInput.value = `${now.getFullYear()}-${pad(now.getMonth() + 1)}-01`;
        endInput.value = todayStr;
      } else {
        startInput.value = '';
        endInput.value = '';
      }
      this.loadReports();
    },

    loadReports: async function () {
      try {
        const start = document.getElementById('report-start-date')?.value || '';
        const end = document.getElementById('report-end-date')?.value || '';
        const qs = new URLSearchParams();
        if (start) qs.set('startDate', start);
        if (end) qs.set('endDate', end);
        const url = `/api/reports/fleet-pnl${qs.toString() ? '?' + qs.toString() : ''}`;

        const res = await fetch(url);
        if (!res.ok) return;
        const data = await res.json();

        const totalRev = data.totalAllocatedRemittances ?? 0;
        const totalExp = data.totalOperatingExpenses ?? 0;
        const netRes = data.fleetNetOperatingResult ?? 0;
        const marginPct = data.operatingMarginPercentage ?? 0;
        const totalExpected = data.totalExpectedRemittances ?? 0;
        const totalArrears = data.totalOutstandingArrears ?? 0;
        const vehDirectExp = data.vehicleDirectExpenses ?? 0;
        const fleetGenExp = data.fleetGeneralExpenses ?? 0;

        document.getElementById('report-total-revenue').textContent = this.fmtMoney(totalRev);
        document.getElementById('report-total-expenses').textContent = this.fmtMoney(totalExp);

        const netEl = document.getElementById('report-net-income');
        if (netEl) {
          netEl.textContent = this.fmtMoney(netRes);
          netEl.style.color = netRes >= 0 ? '#10B981' : '#EF4444';
        }
        document.getElementById('report-margin').textContent = `${marginPct.toFixed(1)}%`;

        const revSub = document.getElementById('report-revenue-sub');
        if (revSub) {
          revSub.textContent = `Expected: ${this.fmtMoney(totalExpected)} • Arrears: ${this.fmtMoney(totalArrears)}`;
        }
        const expSub = document.getElementById('report-expenses-sub');
        if (expSub) {
          expSub.textContent = `Vehicle Direct: ${this.fmtMoney(vehDirectExp)} • Fleet General: ${this.fmtMoney(fleetGenExp)}`;
        }
        const marginSub = document.getElementById('report-margin-sub');
        if (marginSub) {
          const collRate = totalExpected > 0 ? ((totalRev / totalExpected) * 100).toFixed(1) : '0.0';
          marginSub.textContent = `Collection Rate: ${collRate}% of expected target`;
        }
        const periodLbl = document.getElementById('report-period-label');
        if (periodLbl) {
          const pStart = data.periodStart ? data.periodStart.substring(0, 10) : (start || 'Earliest');
          const pEnd = data.periodEnd ? data.periodEnd.substring(0, 10) : (end || 'Today');
          periodLbl.textContent = (!start && !end)
            ? `All-Time Statement (${pStart} to ${pEnd})`
            : `Filtered Period: ${pStart} to ${pEnd}`;
        }

        const tbody = document.getElementById('pnl-breakdown-body');
        if (tbody && data.vehicleBreakdowns) {
          const rows = data.vehicleBreakdowns.map(v => {
            const vExpected = v.expectedRemittances ?? 0;
            const vArrears = v.outstandingArrears ?? 0;
            const vOther = v.otherCost ?? 0;
            const vNet = v.netOperatingResult ?? 0;
            return `
            <tr>
              <td><strong>${this.escapeHtml(v.registrationNumber || 'N/A')}</strong></td>
              <td>${this.escapeHtml(v.routeName || 'Unassigned')}</td>
              <td>${this.escapeHtml(v.currentDriverName || 'Unassigned')}</td>
              <td class="num">${this.fmtMoney(vExpected)}</td>
              <td class="num"><strong>${this.fmtMoney(v.totalAllocatedRemittances)}</strong></td>
              <td class="num" style="color:${vArrears > 0 ? '#EF4444' : 'var(--text-muted)'}; font-weight:${vArrears > 0 ? '600' : '400'};">${this.fmtMoney(vArrears)}</td>
              <td class="num">${this.fmtMoney(v.fuelCost)}</td>
              <td class="num">${this.fmtMoney(v.maintenanceCost)}</td>
              <td class="num">${this.fmtMoney(vOther)}</td>
              <td class="num">${this.fmtMoney(v.directExpenses)}</td>
              <td class="num" style="color:${vNet >= 0 ? '#10B981' : '#EF4444'}; font-weight:bold;">${this.fmtMoney(vNet)}</td>
              <td class="num">${(v.operatingMarginPercentage ?? 0).toFixed(1)}%</td>
            </tr>
          `;
          }).join('');

          const fgFuel = data.fleetGeneralFuelCost ?? 0;
          const fgMaint = data.fleetGeneralMaintenanceCost ?? 0;
          const fgOther = data.fleetGeneralOtherCost ?? 0;
          const fgRow = fleetGenExp > 0 ? `
            <tr style="background: rgba(148, 163, 184, 0.06);">
              <td><strong>Fleet General</strong></td>
              <td>Shared Overhead</td>
              <td>All Fleet</td>
              <td class="num">-</td>
              <td class="num">${this.fmtMoney(0)}</td>
              <td class="num">-</td>
              <td class="num">${this.fmtMoney(fgFuel)}</td>
              <td class="num">${this.fmtMoney(fgMaint)}</td>
              <td class="num">${this.fmtMoney(fgOther)}</td>
              <td class="num">${this.fmtMoney(fleetGenExp)}</td>
              <td class="num" style="color:#EF4444; font-weight:bold;">${this.fmtMoney(-fleetGenExp)}</td>
              <td class="num">-</td>
            </tr>
          ` : '';

          const totalFuel = data.vehicleBreakdowns.reduce((s, v) => s + (v.fuelCost ?? 0), 0) + fgFuel;
          const totalMaint = data.vehicleBreakdowns.reduce((s, v) => s + (v.maintenanceCost ?? 0), 0) + fgMaint;
          const totalOther = data.vehicleBreakdowns.reduce((s, v) => s + (v.otherCost ?? 0), 0) + fgOther;

          const totalRow = `
            <tr style="border-top: 2px solid var(--border-color); background: rgba(var(--primary-rgb), 0.06); font-weight: 700;">
              <td><strong>TOTAL FLEET</strong></td>
              <td colspan="2">Consolidated Summary</td>
              <td class="num">${this.fmtMoney(totalExpected)}</td>
              <td class="num" style="color:var(--color-primary);">${this.fmtMoney(totalRev)}</td>
              <td class="num" style="color:${totalArrears > 0 ? '#EF4444' : 'var(--text-muted)'};">${this.fmtMoney(totalArrears)}</td>
              <td class="num">${this.fmtMoney(totalFuel)}</td>
              <td class="num">${this.fmtMoney(totalMaint)}</td>
              <td class="num">${this.fmtMoney(totalOther)}</td>
              <td class="num" style="color:var(--color-danger);">${this.fmtMoney(totalExp)}</td>
              <td class="num" style="color:${netRes >= 0 ? '#10B981' : '#EF4444'};">${this.fmtMoney(netRes)}</td>
              <td class="num">${marginPct.toFixed(1)}%</td>
            </tr>
          `;

          tbody.innerHTML = rows + fgRow + totalRow;
        }
      } catch (err) {
        console.error('Failed to load reports:', err);
      }
    },

    // 14. Notifications
    loadNotifications: async function () {
      try {
        const res = await fetch('/api/notifications');
        if (!res.ok) return;
        const list = await res.json();
        const container = document.getElementById('notifications-list');
        if (!container) return;

        if (list.length === 0) {
          container.innerHTML = `<div style="text-align:center; padding:32px; color:var(--text-muted);">No system alerts at this time. All fleet indicators normal.</div>`;
          return;
        }

        container.innerHTML = list.map(n => `
          <div class="kpi-card" style="margin-bottom:12px; border-left: 4px solid ${n.severity === 'Critical' ? '#EF4444' : '#F59E0B'};">
            <div class="kpi-header">
              <strong>${n.title}</strong>
              <small style="color:var(--text-muted);">${n.timeAgoDisplay || (n.createdAt ? n.createdAt.substring(0, 16).replace('T', ' ') : '')}</small>
            </div>
            <p style="color:var(--text-secondary); font-size:0.9rem;">${n.message}</p>
          </div>
        `).join('');
      } catch (err) {
        console.error('Failed to load notifications:', err);
      }
    },

    // 15. Settings & Backups
    _syncSettingsField: function (targetId, value) {
      const target = document.getElementById(targetId);
      if (target && target.value !== String(value ?? '')) {
        target.value = value ?? '';
      }
    },

    loadSettings: async function () {
      try {
        this.applyAccountingPermissions();
        const res = await fetch('/api/settings');
        if (!res.ok) return;
        const s = await res.json();
        this._lastLoadedSettings = s;

        const curEl = document.getElementById('set-default-currency');
        const targetEl = document.getElementById('set-daily-target');
        const saccoEl = document.getElementById('set-sacco-fee');
        const bankEl = document.getElementById('set-default-bank');
        const confEl = document.getElementById('set-matching-threshold');
        const connEl = document.getElementById('set-masked-conn');
        const backupStorageEl = document.getElementById('set-backup-storage-status');
        const schedEl = document.getElementById('set-auto-backup-schedule');
        const encCheckEl = document.getElementById('set-enable-backup-encryption');
        const credStatusEl = document.getElementById('set-backup-cred-status');

        if (curEl) curEl.value = s.defaultCurrency;
        if (targetEl) targetEl.value = s.standardDailyTarget;
        if (saccoEl) saccoEl.value = s.saccoMonthlyFee ?? 2500;
        if (bankEl) bankEl.value = s.defaultBankName || 'Equity Bank';
        if (confEl) confEl.value = s.matchingConfidenceThreshold;
        if (connEl) connEl.textContent = s.maskedConnectionString;
        if (backupStorageEl) backupStorageEl.value = s.backupDirectory || 'Server Default (Protected)';
        if (schedEl) {
          const schedMap = { Disabled: '0', DailyOnStartup: '1', DailyOnExit: '2', Every12Hours: '3' };
          schedEl.value = schedMap[s.autoBackupSchedule] ?? String(s.autoBackupSchedule ?? '1');
        }
        if (encCheckEl) encCheckEl.checked = !!s.enableBackupEncryption;
        const wfCooldownEl = document.getElementById('wf-startup-backup-cooldown');
        if (wfCooldownEl) wfCooldownEl.value = s.startupBackupCooldownMinutes ?? 240;
        this.updateBackupEncryptionStatusUi();
        this.renderBackupRestoreBanner();

        const wfAutoTargets = document.getElementById('wf-auto-targets');
        const wfBackfill = document.getElementById('wf-backfill-days');
        const wfManualRoute = document.getElementById('wf-manual-routing');
        const wfAutoPrepay = document.getElementById('wf-auto-prepayments');
        if (wfAutoTargets) wfAutoTargets.checked = s.autoGenerateDailyTargets !== false;
        if (wfBackfill) wfBackfill.value = s.dailyTargetBackfillDays ?? 90;
        if (wfManualRoute) wfManualRoute.checked = s.requireManualDepositRouting !== false;
        if (wfAutoPrepay) wfAutoPrepay.checked = s.autoApplyVehiclePrepayments !== false;
        const wfDocExp = document.getElementById('wf-doc-expiry-days');
        const wfMaintBuf = document.getElementById('wf-maint-buffer-km');
        const wfSacco = document.getElementById('wf-sacco-fee');
        const wfAutoConf = document.getElementById('wf-auto-confirm-conf');
        const wfLockMin = document.getElementById('wf-session-lock-min');
        const wfAutoLockDays = document.getElementById('wf-auto-lock-days');
        const wfRet = document.getElementById('wf-backup-retention');
        const wfHolLead = document.getElementById('wf-holiday-lead-days');
        const wfHolCut = document.getElementById('wf-holiday-cutoff-hour');
        const wfHolMode = document.getElementById('wf-holiday-fallback-mode');
        if (wfDocExp) wfDocExp.value = s.documentExpiryWarningDays ?? 30;
        if (wfMaintBuf) wfMaintBuf.value = s.maintenanceOverdueMileageBuffer ?? 500;
        if (wfSacco) wfSacco.value = s.saccoMonthlyFee ?? 2500;
        if (wfAutoConf) wfAutoConf.value = s.autoConfirmConfidenceThreshold ?? 90;
        if (wfLockMin) wfLockMin.value = s.sessionAutoLockMinutes ?? 15;
        if (wfAutoLockDays) wfAutoLockDays.value = s.autoLockAfterDays ?? 0;
        if (wfRet) wfRet.value = s.backupRetentionCount ?? 30;
        if (wfHolLead) wfHolLead.value = s.holidayLeadNotificationDays ?? 1;
        if (wfHolCut) wfHolCut.value = s.holidayFallbackCutoffHour ?? 20;
        if (wfHolMode) wfHolMode.value = s.holidayUnansweredFallbackMode || 'AutoExempt';
        this.updateWorkflowBadges();

        const canEditSettings = this.hasPermission('admin.settings');
        const canEditHolidayPolicy = this.hasAnyPermission(['Settings.HolidayPolicy.Edit', 'admin.settings']);
        document.querySelectorAll('#view-settings input:not([readonly]), #view-settings select').forEach(el => {
          if (el.id === 'wf-holiday-lead-days' || el.id === 'wf-holiday-cutoff-hour' || el.id === 'wf-holiday-fallback-mode') {
            el.disabled = !canEditHolidayPolicy;
          } else {
            el.disabled = !canEditSettings;
          }
          if (!el.dataset.dirtyBound) {
            el.dataset.dirtyBound = '1';
            const markDirty = () => this.setSettingsDirtyState(true);
            el.addEventListener('input', markDirty);
            el.addEventListener('change', markDirty);
          }
        });
        this.setSettingsDirtyState(false);
      } catch (err) {
        console.error('Failed to load settings:', err);
      }
    },

    setSettingsDirtyState: function (isDirty) {
      const statusEl = document.getElementById('settings-dirty-status');
      if (!statusEl) return;
      if (isDirty) {
        statusEl.innerHTML = '<strong style="color:#d97706;">● Unsaved changes</strong> — click <strong>Save All Settings</strong> to apply.';
      } else {
        statusEl.textContent = 'All changes saved.';
      }
    },

    updateWorkflowBadges: function () {
      const t = document.getElementById('wf-auto-targets')?.checked;
      const r = document.getElementById('wf-manual-routing')?.checked;
      const p = document.getElementById('wf-auto-prepayments')?.checked;
      const bT = document.getElementById('wf-badge-targets');
      const bR = document.getElementById('wf-badge-routing');
      const bP = document.getElementById('wf-badge-prepay');
      if (bT) { bT.textContent = t ? 'Automatic' : 'Manual / On Open'; bT.className = `badge ${t ? 'badge-success' : 'badge-warning'}`; }
      if (bR) { bR.textContent = r ? 'Manual Review' : 'Auto-Match'; bR.className = `badge ${r ? 'badge-warning' : 'badge-success'}`; }
      if (bP) { bP.textContent = p ? 'Automatic' : 'Manual'; bP.className = `badge ${p ? 'badge-success' : 'badge-warning'}`; }
    },

    saveSettings: async function (triggerEl = null) {
      return this.saveWorkflowSettings(triggerEl);
    },

    saveWorkflowSettings: async function (triggerEl = null) {
      const saccoRaw = document.getElementById('set-sacco-fee')?.value ?? document.getElementById('wf-sacco-fee')?.value;
      const base = this._lastLoadedSettings || {};
      const schedRaw = document.getElementById('set-auto-backup-schedule')?.value;
      const payload = Object.assign({}, base, {
        standardDailyTarget: parseFloat(document.getElementById('set-daily-target')?.value || base.standardDailyTarget || 10000),
        defaultBankName: document.getElementById('set-default-bank')?.value?.trim() || base.defaultBankName || 'Equity Bank',
        backupDirectory: base.backupDirectory || '',
        autoBackupSchedule: schedRaw !== undefined && schedRaw !== '' ? parseInt(schedRaw, 10) : (base.autoBackupSchedule ?? 1),
        enableBackupEncryption: document.getElementById('set-enable-backup-encryption')
          ? !!document.getElementById('set-enable-backup-encryption').checked
          : !!base.enableBackupEncryption,
        matchingConfidenceThreshold: parseInt(document.getElementById('set-matching-threshold')?.value || base.matchingConfidenceThreshold || 75, 10),
        autoConfirmConfidenceThreshold: parseInt(document.getElementById('wf-auto-confirm-conf')?.value || base.autoConfirmConfidenceThreshold || 90, 10),
        saccoMonthlyFee: parseFloat(saccoRaw ?? base.saccoMonthlyFee ?? 2500),
        documentExpiryWarningDays: parseInt(document.getElementById('wf-doc-expiry-days')?.value || base.documentExpiryWarningDays || 30, 10),
        maintenanceOverdueMileageBuffer: parseInt(document.getElementById('wf-maint-buffer-km')?.value || base.maintenanceOverdueMileageBuffer || 500, 10),
        sessionAutoLockMinutes: parseInt(document.getElementById('wf-session-lock-min')?.value ?? base.sessionAutoLockMinutes ?? 15, 10),
        autoLockAfterDays: parseInt(document.getElementById('wf-auto-lock-days')?.value ?? base.autoLockAfterDays ?? 0, 10),
        startupBackupCooldownMinutes: parseInt(document.getElementById('wf-startup-backup-cooldown')?.value ?? base.startupBackupCooldownMinutes ?? 240, 10),
        backupRetentionCount: parseInt(document.getElementById('wf-backup-retention')?.value || base.backupRetentionCount || 30, 10),
        autoGenerateDailyTargets: !!document.getElementById('wf-auto-targets')?.checked,
        dailyTargetBackfillDays: parseInt(document.getElementById('wf-backfill-days')?.value || '90', 10) || 90,
        requireManualDepositRouting: !!document.getElementById('wf-manual-routing')?.checked,
        autoApplyVehiclePrepayments: !!document.getElementById('wf-auto-prepayments')?.checked,
        holidayLeadNotificationDays: parseInt(document.getElementById('wf-holiday-lead-days')?.value ?? base.holidayLeadNotificationDays ?? 1, 10),
        holidayFallbackCutoffHour: parseInt(document.getElementById('wf-holiday-cutoff-hour')?.value ?? base.holidayFallbackCutoffHour ?? 20, 10),
        holidayUnansweredFallbackMode: document.getElementById('wf-holiday-fallback-mode')?.value || base.holidayUnansweredFallbackMode || 'AutoExempt'
      });

      const runSave = async (idempKey = null) => {
        const headers = { 'Content-Type': 'application/json' };
        if (idempKey) headers['X-Idempotency-Key'] = idempKey;
        const res = await fetch('/api/settings', {
          method: 'POST',
          headers,
          body: JSON.stringify(payload)
        });
        const data = await res.json().catch(() => ({}));
        if (!res.ok) throw new Error(data.error || data.message || `Failed to save settings (HTTP ${res.status})`);
        this._lastLoadedSettings = payload;
        this._syncSettingsField('set-sacco-fee', payload.saccoMonthlyFee);
        this._syncSettingsField('wf-sacco-fee', payload.saccoMonthlyFee);
        this.updateWorkflowBadges();
        this.setSettingsDirtyState(false);
        this.showToast('System settings and workflow rules saved and audited.', 'success');
      };

      try {
        if (triggerEl) {
          await this.withIdempotentSubmit(triggerEl, runSave);
        } else {
          await runSave();
        }
      } catch (err) {
        this.showToast(err.message, 'error');
      }
    },

    saveBackupPassword: async function (triggerEl = null) {
      const pwdEl = document.getElementById('set-backup-password');
      const password = pwdEl?.value || '';
      if (password.length < 6) {
        this.showToast('Backup passphrase must be at least 6 characters.', 'warning');
        pwdEl?.focus();
        return;
      }
      await this.withIdempotentSubmit(triggerEl, async (idempKey) => {
        const res = await fetch('/api/settings/backup-password', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json', 'X-Idempotency-Key': idempKey },
          body: JSON.stringify({ password, confirmPassword: password })
        });
        const data = await res.json().catch(() => ({}));
        if (!res.ok || !data.success) {
          this.showToast(data.message || 'Unable to save backup passphrase.', 'error');
          return;
        }
        if (pwdEl) pwdEl.value = '';
        this.showToast(data.message || 'Backup passphrase saved.', 'success');
        await this.loadSettings();
      });
    },

    clearBackupPassword: async function (triggerEl = null) {
      if (!confirm('Clear the stored backup encryption passphrase?')) return;
      await this.withIdempotentSubmit(triggerEl, async (idempKey) => {
        const res = await fetch('/api/settings/backup-password', {
          method: 'DELETE',
          headers: { 'X-Idempotency-Key': idempKey }
        });
        const data = await res.json().catch(() => ({}));
        if (!res.ok || !data.success) {
          this.showToast(data.message || 'Unable to clear backup passphrase.', 'error');
          return;
        }
        this.showToast(data.message || 'Backup passphrase cleared.', 'success');
        await this.loadSettings();
      });
    },

    updateBackupEncryptionStatusUi: function () {
      const encEnabled = !!document.getElementById('set-enable-backup-encryption')?.checked;
      const hasCred = !!this._lastLoadedSettings?.hasStoredBackupCredential;
      const badgeEl = document.getElementById('set-backup-cred-status');
      const hintEl = document.getElementById('set-backup-cred-hint');

      if (badgeEl) {
        if (encEnabled && hasCred) {
          badgeEl.textContent = 'Encrypted (DPAPI Passphrase Active)';
          badgeEl.className = 'badge badge-success';
        } else if (encEnabled && !hasCred) {
          badgeEl.textContent = 'Encryption Enabled (Passphrase Missing)';
          badgeEl.className = 'badge badge-warning';
        } else if (!encEnabled && hasCred) {
          badgeEl.textContent = 'Unencrypted (Passphrase Stored)';
          badgeEl.className = 'badge badge-secondary';
        } else {
          badgeEl.textContent = 'Unencrypted (Passphrase Not Set)';
          badgeEl.className = 'badge badge-secondary';
        }
      }

      if (hintEl) {
        if (encEnabled && hasCred) {
          hintEl.textContent = 'AES-256-GCM encryption is active. Restores use the stored DPAPI passphrase automatically unless overridden.';
        } else if (encEnabled && !hasCred) {
          hintEl.textContent = 'Encryption is toggled on, but no DPAPI passphrase is stored yet. Set and save a passphrase below to encrypt new archives.';
        } else if (!encEnabled && hasCred) {
          hintEl.textContent = 'A DPAPI passphrase is stored for older encrypted restores, while new backups remain unencrypted until "Encrypt Server Backups (.flb)" is enabled.';
        } else {
          hintEl.textContent = 'Backups use compressed .flb containers without AES-256-GCM encryption. Set a DPAPI passphrase and check encryption above to protect future archives.';
        }
      }
    },

    renderBackupRestoreBanner: function () {
      const bannerEl = document.getElementById('backup-restore-success-banner');
      const textEl = document.getElementById('backup-restore-success-text');
      if (!bannerEl || !textEl) return;
      const savedMsg = sessionStorage.getItem('fl_last_restore_notice');
      if (savedMsg) {
        textEl.textContent = savedMsg;
        bannerEl.style.display = 'flex';
      } else {
        bannerEl.style.display = 'none';
      }
    },

    dismissBackupRestoreBanner: function () {
      sessionStorage.removeItem('fl_last_restore_notice');
      const bannerEl = document.getElementById('backup-restore-success-banner');
      if (bannerEl) bannerEl.style.display = 'none';
    },

    formatBackupBytes: function (bytes) {
      if (typeof bytes !== 'number' || Number.isNaN(bytes) || bytes < 0) return 'File missing';
      if (bytes < 1024) return `${bytes} B`;
      if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
      return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
    },

    formatBackupTimestamps: function (createdAtUtc, createdAtEat) {
      const utcDate = createdAtUtc ? new Date(createdAtUtc.endsWith('Z') || createdAtUtc.includes('+') ? createdAtUtc : `${createdAtUtc}Z`) : null;
      if (!utcDate || Number.isNaN(utcDate.getTime())) {
        return { eatText: 'Unknown', utcText: '' };
      }
      const eatDate = createdAtEat
        ? new Date(createdAtEat.endsWith('Z') || createdAtEat.includes('+') ? createdAtEat : `${createdAtEat}Z`)
        : new Date(utcDate.getTime() + 3 * 3600 * 1000);
      const fmt = (d) => `${d.getUTCFullYear()}-${String(d.getUTCMonth() + 1).padStart(2, '0')}-${String(d.getUTCDate()).padStart(2, '0')} ${String(d.getUTCHours()).padStart(2, '0')}:${String(d.getUTCMinutes()).padStart(2, '0')}`;
      return {
        eatText: `${fmt(eatDate)} EAT`,
        utcText: `${fmt(utcDate)} UTC`
      };
    },

    getBackupCategoryDisplay: function (b) {
      const cat = b.snapshotCategory || (b.isSafetySnapshot ? 'PreRestoreSafety' : String(b.backupType || 'Manual'));
      if (b.isSafetySnapshot || cat === 'PreRestoreSafety' || cat === 'PreRestoreSnapshot') {
        return { key: 'PreRestoreSafety', label: 'Safety Snapshot', badgeClass: 'badge-warning' };
      }
      if (cat === 'Startup' || cat === 'FullAutomatedStartup') {
        return { key: 'Startup', label: 'Startup', badgeClass: 'badge-info' };
      }
      if (cat === 'Shutdown' || cat === 'FullAutomatedShutdown') {
        return { key: 'Shutdown', label: 'Shutdown', badgeClass: 'badge-secondary' };
      }
      if (cat === 'Scheduled') {
        return { key: 'Scheduled', label: 'Scheduled', badgeClass: 'badge-info' };
      }
      return { key: 'Manual', label: 'Manual', badgeClass: 'badge-primary' };
    },

    setBackupFilter: function (filter) {
      this._backupFilter = filter || 'All';
      document.querySelectorAll('#backup-filter-pills [data-backup-filter]').forEach(btn => {
        const isActive = btn.getAttribute('data-backup-filter') === this._backupFilter;
        btn.className = `btn btn-sm ${isActive ? 'btn-primary' : 'btn-secondary'}`;
      });
      this.applyBackupHistoryFilters();
    },

    applyBackupHistoryFilters: function () {
      const tbody = document.getElementById('backup-history-body');
      const countEl = document.getElementById('backup-history-count');
      if (!tbody) return;

      const all = Array.isArray(this._backupHistoryCache) ? this._backupHistoryCache : [];
      const activeFilter = this._backupFilter || 'All';
      const search = (document.getElementById('backup-history-search')?.value || '').trim().toLowerCase();
      const limitVal = parseInt(document.getElementById('backup-history-limit')?.value ?? '10', 10);

      const filtered = all.filter(b => {
        const cat = this.getBackupCategoryDisplay(b);
        const matchesCat = activeFilter === 'All' || cat.key === activeFilter;
        const matchesSearch = !search || String(b.fileName || '').toLowerCase().includes(search);
        return matchesCat && matchesSearch;
      });

      const visible = limitVal > 0 ? filtered.slice(0, limitVal) : filtered;
      if (countEl) {
        countEl.textContent = filtered.length === all.length
          ? `Showing ${visible.length} of ${all.length}`
          : `Showing ${visible.length} of ${filtered.length} (${all.length} total)`;
      }

      if (visible.length === 0) {
        tbody.innerHTML = '<tr><td colspan="5" style="text-align:center; color:var(--text-muted); padding:16px;">No backup archives match the current filter.</td></tr>';
        return;
      }

      tbody.innerHTML = visible.map(b => {
        const ts = this.formatBackupTimestamps(b.createdAtUtc, b.createdAtEat);
        const cat = this.getBackupCategoryDisplay(b);
        const fileExists = b.fileExists !== false;
        const sizeText = !fileExists
          ? '<span class="badge badge-danger">File missing</span>'
          : this.escapeHtml(b.formattedSize || this.formatBackupBytes(b.fileSizeBytes));
        const encBadge = b.isEncrypted
          ? '<span class="badge badge-success" style="margin-left:4px;">🔒 Encrypted</span>'
          : '<span class="badge badge-secondary" style="margin-left:4px;">Unencrypted</span>';
        const safeName = this.escapeHtml(b.fileName || '');

        return `
          <tr>
            <td data-label="Archive Name"><strong>${safeName}</strong></td>
            <td data-label="Created At (EAT / UTC)">
              <div>${this.escapeHtml(ts.eatText)}</div>
              ${ts.utcText ? `<div style="font-size:0.75rem; color:var(--text-muted);">${this.escapeHtml(ts.utcText)}</div>` : ''}
            </td>
            <td data-label="Size">${sizeText}</td>
            <td data-label="Type & Security">
              <span class="badge ${cat.badgeClass}">${this.escapeHtml(cat.label)}</span>
              ${encBadge}
              ${b.isProtected ? `<span class="badge badge-success" style="margin-left:4px;" title="Excluded from automatic retention pruning">\uD83D\uDCCC ${b.isSafetySnapshot ? 'Protected' : 'Pinned'}</span>` : ''}
            </td>
            <td data-label="Actions">
              <div style="display:inline-flex; gap:6px; flex-wrap:wrap;">
                ${fileExists
            ? `<a class="btn btn-secondary" style="padding:4px 10px; font-size:0.85rem; min-height:32px; line-height:1; display:inline-flex; align-items:center; justify-content:center; gap:5px; text-decoration:none;" href="/api/backup/download?fileName=${encodeURIComponent(b.fileName || '')}" download>⬇ Download</a>
                     <button type="button" class="btn btn-secondary" style="padding:4px 10px; font-size:0.85rem; min-height:32px; line-height:1; display:inline-flex; align-items:center; justify-content:center; gap:6px; border-color:rgba(239,68,68,0.45); color:#EF4444;" data-backup-name="${safeName}" onclick="FleetLedger.restoreBackup(this.dataset.backupName)">${UI_ICONS.refresh} Restore</button>`
            : `<span style="color:var(--text-muted); font-size:0.82rem;">Unavailable on disk</span>`}
                ${b.isSafetySnapshot ? '' : `<button type="button" class="btn btn-secondary" style="padding:4px 10px; font-size:0.85rem; min-height:32px; line-height:1;" title="${b.isPinned ? 'Unpin (allow auto-prune)' : 'Protect from auto-prune'}" data-backup-name="${safeName}" onclick="FleetLedger.toggleBackupProtection(this.dataset.backupName)">${b.isPinned ? 'Unpin' : 'Pin'}</button>`}
                <button type="button" class="btn btn-secondary" style="padding:4px 10px; font-size:0.85rem; min-height:32px; line-height:1; color:#EF4444;" data-backup-name="${safeName}" data-backup-protected="${b.isProtected ? '1' : '0'}" onclick="FleetLedger.deleteBackup(this.dataset.backupName, this.dataset.backupProtected === '1')">Delete</button>
              </div>
            </td>
          </tr>
        `;
      }).join('');
    },

    toggleBackupProtection: async function (fileName) {
      if (!fileName) return;
      try {
        const res = await fetch(`/api/backups/${encodeURIComponent(fileName)}/toggle-protect`, { method: 'POST' });
        const data = await res.json().catch(() => ({}));
        if (res.ok && data.success) {
          this.showToast(data.message || 'Backup protection updated.', 'success');
          await this.loadBackupHistory();
        } else {
          this.showToast(data.message || `Unable to update protection (HTTP ${res.status}).`, 'error');
        }
      } catch (err) {
        this.showToast('Error updating backup protection: ' + err.message, 'error');
      }
    },

    deleteBackup: async function (fileName, isProtected) {
      if (!fileName) return;
      let confirmationPhrase = null;
      if (isProtected) {
        const typed = prompt(`'${fileName}' is protected. Type DELETE to permanently delete it:`);
        if (typed === null) return;
        confirmationPhrase = typed.trim();
      } else if (!confirm(`Permanently delete backup '${fileName}'? This cannot be undone.`)) {
        return;
      }
      try {
        const res = await fetch(`/api/backups/${encodeURIComponent(fileName)}`, {
          method: 'DELETE',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ confirmationPhrase })
        });
        const data = await res.json().catch(() => ({}));
        if (res.ok && data.success) {
          this.showToast(data.message || 'Backup deleted.', 'success');
          await this.loadBackupHistory();
        } else {
          this.showToast(data.message || `Delete failed (HTTP ${res.status}).`, 'error');
        }
      } catch (err) {
        this.showToast('Error deleting backup: ' + err.message, 'error');
      }
    },

    loadBackupHistory: async function () {
      try {
        const tbody = document.getElementById('backup-history-body');
        if (!tbody) return;
        if (!this.hasPermission('admin.backups')) {
          tbody.innerHTML = '<tr><td colspan="5" style="text-align:center; color:var(--text-muted);">Server backups are restricted to the Owner account.</td></tr>';
          return;
        }
        const res = await fetch('/api/backup/history');
        if (!res.ok) {
          tbody.innerHTML = '<tr><td colspan="5" style="text-align:center; color:var(--text-muted);">Server backup history is restricted to the Owner account.</td></tr>';
          return;
        }
        const list = await res.json();
        this._backupHistoryCache = Array.isArray(list) ? list : [];
        if (this._backupHistoryCache.length === 0) {
          const countEl = document.getElementById('backup-history-count');
          if (countEl) countEl.textContent = '0 archives';
          tbody.innerHTML = '<tr><td colspan="5" style="text-align:center; color:var(--text-muted);">No server backup archives found.</td></tr>';
          return;
        }
        this.applyBackupHistoryFilters();
      } catch (err) {
        console.error('Failed to load backup history:', err);
      }
    },

    // 16. Audit Logs
    loadWebhookAuditLogs: async function () {
      const tbody = document.getElementById('webhook-audit-table-body');
      if (!tbody) return;
      try {
        const outcome = document.getElementById('webhook-log-outcome-filter')?.value || '';
        const url = outcome ? `/api/audit/webhooks?outcome=${encodeURIComponent(outcome)}` : '/api/audit/webhooks';
        const res = await fetch(url);
        if (!res.ok) return;
        const rows = await res.json();
        if (!rows || rows.length === 0) {
          tbody.innerHTML = '<tr><td colspan="7" style="text-align:center; color:var(--text-muted); padding:16px;">No webhook callbacks logged yet.</td></tr>';
          return;
        }
        tbody.innerHTML = rows.map(w => {
          const badgeClass = w.outcome === 'Created' || w.outcome === 'Reversed' ? 'badge-success'
            : (w.outcome === 'DuplicateIgnored' ? 'badge-info'
              : (w.outcome === 'ReversalRequired' ? 'badge-warning' : 'badge-danger'));
          const canReplay = w.outcome === 'Failed' || w.outcome === 'ReversalRequired';
          return `
            <tr>
              <td style="font-size:0.8rem;">${(w.createdAt || '').replace('T', ' ').substring(0, 19)}</td>
              <td>${this.escapeHtml(w.sourceChannel || '')}</td>
              <td>${this.escapeHtml(w.eventType || '')}</td>
              <td><code>${this.escapeHtml(w.externalTransactionId || '-')}</code></td>
              <td><span class="badge ${badgeClass}">${this.escapeHtml(w.outcome || '')}</span>${w.errorMessage ? `<div style="font-size:0.72rem; color:#EF4444;">${this.escapeHtml(w.errorMessage)}</div>` : ''}</td>
              <td class="num">${w.elapsedMs ?? 0} ms</td>
              <td>${canReplay ? `<button type="button" class="btn btn-sm btn-secondary" onclick="FleetLedger.replayWebhookLog(${w.id})">Replay</button>` : '<span style="color:var(--text-muted);">-</span>'}</td>
            </tr>`;
        }).join('');
      } catch (err) {
        console.error('loadWebhookAuditLogs error:', err);
      }
    },

    replayWebhookLog: async function (id) {
      try {
        const res = await fetch(`/api/audit/webhooks/${id}/replay`, { method: 'POST' });
        const data = await res.json().catch(() => ({}));
        if (!res.ok || data.success === false) throw new Error(data.message || 'Replay failed');
        this.showToast(`Webhook #${id} replayed: ${data.outcome || 'OK'}`, 'success');
        await this.loadWebhookAuditLogs();
      } catch (err) {
        this.showToast(err.message, 'error');
      }
    },

    loadAudit: async function () {
      try {
        this._loadAuditSummaryChips();
        this.loadWebhookAuditLogs();
        const qs = this._buildAuditFilterParams().toString();
        const res = await fetch(qs ? `/api/audit?${qs}` : '/api/audit');
        if (!res.ok) return;
        const data = await res.json();
        const list = Array.isArray(data) ? data : (data.items || []);
        this._renderAuditRows(list, 'No audit logs recorded yet.');
      } catch (err) {
        console.error('Failed to load audit logs:', err);
      }
    },

    // Roles & Permissions Matrix (GET/PUT/POST /api/users/permissions-matrix)
    _roleMeta: {
      Owner: { label: 'Owner', icon: '👑', desc: 'Superuser. Full access across every module, sole delegator, final financial approver.' },
      FinanceOfficer: { label: 'Finance Officer', icon: '💼', desc: 'Full financial management (Remittances, Bank, Allocations, Expenses, Refunds). Requires Owner approval for ≥ 50k reversals.' },
      FleetManager: { label: 'Fleet Manager', icon: '🚗', desc: 'Full control of Drivers and Fleet (Vehicles, Assignments, Routes). Read-only for remittances.' },
      OperationsOfficer: { label: 'Operations Officer', icon: '📋', desc: 'Day-to-day operations (Log shifts, driver handover, record daily receipts). Zero reversal authority.' },
      Auditor: { label: 'Auditor', icon: '🔍', desc: 'Strictly read-only inspection and CSV export across all modules. Mutation endpoints return 403 Forbidden.' },
      Admin: { label: 'Admin (Legacy)', icon: '🛡️', desc: 'Legacy administrative role. Has operational/settings rights, excluding Owner-locked backups & role delegation.' },
      Viewer: { label: 'Viewer (Legacy)', icon: '👁️', desc: 'Legacy read-only observer role across operational dashboards and records.' }
    },

    _permViewDependencies: {
      'drivers.manage': 'drivers.view',
      'fleet.manage': 'fleet.view',
      'fleet.shifts': 'fleet.view',
      'financial.maintenance': 'financial.maintenance_view',
      'financial.remittance': 'financial.view',
      'financial.reconcile': 'financial.view',
      'financial.expense': 'financial.expense_view',
      'accounting.manage': 'accounting.view',
      'admin.users': 'admin.users_view',
      'admin.roles': 'admin.roles_view',
      'admin.audit_export': 'admin.audit',
      'admin.settings': 'admin.settings_view'
    },

    _isPermissionLockedForRole: function (permKey, role) {
      if (String(role).toLowerCase() === 'owner') return true;
      const k = String(permKey || '').toLowerCase();
      return k === 'admin.backups' || k === 'admin.roles';
    },

    _getPermNoteBadgeHtml: function (note) {
      if (!note) return '';
      const n = String(note);
      let cls = 'badge-secondary';
      let icon = '';
      if (n === 'View') { cls = 'badge-info'; }
      else if (n === 'Edit') { cls = 'badge-warning'; }
      else if (n === 'Queued' || n === 'Two-Person Control') { cls = 'badge-primary'; icon = '🛡️ '; }
      else if (n === 'Owner Lock' || n === 'Owner Only') { cls = 'badge-danger'; icon = '🔒 '; }
      return `<span class="badge ${cls}" style="font-size:0.68rem; white-space:nowrap;">${icon}${this.escapeHtml(n)}</span>`;
    },

    _updateRoleCountsAndDirtyState: function () {
      const state = this._rolesMatrixState;
      const draft = this._rolesMatrixDraft;
      if (!state || !draft) return;
      const rows = Array.isArray(state.matrix) ? state.matrix : [];
      const totalCount = rows.length;
      const roles = Array.isArray(state.roles) && state.roles.length > 0
        ? state.roles
        : ['Owner', 'FinanceOfficer', 'FleetManager', 'OperationsOfficer', 'Auditor', 'Admin', 'Viewer'];

      roles.forEach(role => {
        const isOwner = String(role).toLowerCase() === 'owner';
        const granted = rows.filter(r => isOwner ? true : !!((draft[r.key] || {})[role])).length;
        document.querySelectorAll(`[data-role-count="${role}"]`).forEach(el => {
          el.textContent = `${granted} / ${totalCount}`;
        });
      });

      const unsavedBadge = document.getElementById('roles-unsaved-badge');
      if (unsavedBadge) {
        const dirty = this._rolesOriginalSnapshot && JSON.stringify(draft) !== this._rolesOriginalSnapshot;
        unsavedBadge.style.display = dirty ? 'inline-block' : 'none';
      }
    },

    setRolesViewMode: function (mode) {
      this._rolesViewMode = mode === 'matrix' ? 'matrix' : 'single';
      const singlePanel = document.getElementById('roles-by-role-panel');
      const matrixPanel = document.getElementById('roles-all-matrix-panel');
      const btnSingle = document.getElementById('btn-role-mode-single');
      const btnMatrix = document.getElementById('btn-role-mode-matrix');

      if (singlePanel) singlePanel.style.display = this._rolesViewMode === 'single' ? '' : 'none';
      if (matrixPanel) matrixPanel.style.display = this._rolesViewMode === 'matrix' ? '' : 'none';
      if (btnSingle) btnSingle.className = `btn ${this._rolesViewMode === 'single' ? 'btn-primary' : 'btn-secondary'}`;
      if (btnMatrix) btnMatrix.className = `btn ${this._rolesViewMode === 'matrix' ? 'btn-primary' : 'btn-secondary'}`;

      if (this._rolesViewMode === 'single') {
        this.renderSelectedRoleChecklist();
      } else {
        this.renderRolesComparisonMatrix();
      }
    },

    selectRolePermissionCard: function (role) {
      this._selectedPermissionRole = role || 'FinanceOfficer';
      document.querySelectorAll('[data-role-card]').forEach(card => {
        const isActive = card.dataset.roleCard === this._selectedPermissionRole;
        if (card.tagName === 'BUTTON') {
          card.className = `btn ${isActive ? 'btn-primary' : 'btn-secondary'} role-selector-card`;
        } else {
          card.style.outline = isActive ? '2px solid #3B82F6' : 'none';
          card.style.boxShadow = isActive ? '0 0 0 3px rgba(59, 130, 246, 0.18)' : '';
          card.style.background = isActive ? 'rgba(59, 130, 246, 0.06)' : '';
        }
      });
      this.setRolesViewMode('single');
    },

    toggleRolePermission: function (permKey, role, checked) {
      const state = this._rolesMatrixState;
      const draft = this._rolesMatrixDraft;
      if (!state || !state.canEdit || !draft || !draft[permKey]) return;
      if (this._isPermissionLockedForRole(permKey, role)) return;

      draft[permKey][role] = !!checked;

      // Keep View/Edit permissions consistent: Edit implies View; removing View removes dependent Edit
      if (checked) {
        const reqView = this._permViewDependencies[permKey];
        if (reqView && draft[reqView] && !this._isPermissionLockedForRole(reqView, role)) {
          draft[reqView][role] = true;
        }
      } else {
        Object.entries(this._permViewDependencies).forEach(([editKey, viewKey]) => {
          if (viewKey === permKey && draft[editKey] && !this._isPermissionLockedForRole(editKey, role)) {
            draft[editKey][role] = false;
          }
        });
      }

      this._updateRoleCountsAndDirtyState();
      this.renderSelectedRoleChecklist();
      this.renderRolesComparisonMatrix();
    },

    renderSelectedRoleChecklist: function () {
      const container = document.getElementById('role-checklist-modules-container');
      const titleEl = document.getElementById('selected-role-perm-title');
      const summaryEl = document.getElementById('selected-role-perm-summary');
      const subtitleEl = document.getElementById('selected-role-perm-subtitle');
      if (!container || !this._rolesMatrixState || !this._rolesMatrixDraft) return;

      const role = this._selectedPermissionRole || 'FinanceOfficer';
      const meta = this._roleMeta[role] || { label: role, icon: '👤', desc: '' };
      const rows = Array.isArray(this._rolesMatrixState.matrix) ? this._rolesMatrixState.matrix : [];
      const canEdit = !!this._rolesMatrixState.canEdit;
      const isOwnerRole = String(role).toLowerCase() === 'owner';

      const totalGranted = rows.filter(r => isOwnerRole ? true : !!((this._rolesMatrixDraft[r.key] || {})[role])).length;
      if (titleEl) titleEl.textContent = `${meta.icon} ${meta.label} Permissions`;
      if (summaryEl) {
        summaryEl.textContent = `${totalGranted} of ${rows.length} ticked`;
        summaryEl.className = `badge ${totalGranted === rows.length ? 'badge-success' : totalGranted > 0 ? 'badge-info' : 'badge-secondary'}`;
      }
      if (subtitleEl) {
        subtitleEl.textContent = isOwnerRole
          ? `${meta.desc} All Owner permissions are permanently ticked and cannot be restricted.`
          : `${meta.desc} ${canEdit ? 'Tick or untick checkboxes below, then click Save Permission Changes.' : 'Read-only preview (only the Owner can modify permissions).'}`;
      }

      const searchTerm = (document.getElementById('role-perm-search')?.value || '').trim().toLowerCase();
      const filterMode = document.getElementById('role-perm-filter')?.value || 'all';

      // Group rows by module preserving catalog order
      const groups = [];
      const groupMap = {};
      rows.forEach(row => {
        const granted = isOwnerRole ? true : !!((this._rolesMatrixDraft[row.key] || {})[role]);
        if (filterMode === 'granted' && !granted) return;
        if (filterMode === 'denied' && granted) return;
        if (searchTerm) {
          const hay = `${row.module} ${row.action} ${row.note || ''} ${row.key}`.toLowerCase();
          if (!hay.includes(searchTerm)) return;
        }
        if (!groupMap[row.module]) {
          groupMap[row.module] = { module: row.module, items: [] };
          groups.push(groupMap[row.module]);
        }
        groupMap[row.module].items.push({ row, granted });
      });

      if (groups.length === 0) {
        container.innerHTML = `<div style="grid-column:1/-1; text-align:center; padding:24px; color:var(--text-muted); border:1px dashed var(--border-color); border-radius:8px;">No permissions match the current search/filter for <strong>${this.escapeHtml(meta.label)}</strong>.</div>`;
        return;
      }

      container.innerHTML = groups.map(grp => {
        const modAllRows = rows.filter(r => r.module === grp.module);
        const modGrantedCount = modAllRows.filter(r => isOwnerRole ? true : !!((this._rolesMatrixDraft[r.key] || {})[role])).length;

        const itemsHtml = grp.items.map(({ row, granted }) => {
          const sysLocked = this._isPermissionLockedForRole(row.key, role);
          const disabled = sysLocked || !canEdit;
          const lockTitle = isOwnerRole
            ? 'Owner retains all permissions'
            : (sysLocked ? 'Security invariant: Owner Only (cannot be delegated)' : (!canEdit ? 'Only Owner can edit role permissions' : ''));
          const rowBg = granted ? 'rgba(16, 185, 129, 0.08)' : 'rgba(148, 163, 184, 0.04)';
          const rowBorder = granted ? 'rgba(16, 185, 129, 0.35)' : 'var(--border-color)';

          return `<label title="${this.escapeHtml(lockTitle)}" style="display:flex; align-items:flex-start; justify-content:space-between; gap:10px; padding:9px 10px; border-radius:6px; background:${rowBg}; border:1px solid ${rowBorder}; cursor:${disabled ? 'not-allowed' : 'pointer'}; margin:0;">
            <span style="display:flex; align-items:flex-start; gap:9px; flex:1;">
              <input type="checkbox" ${granted ? 'checked' : ''} ${disabled ? 'disabled' : ''} onchange="FleetLedger.toggleRolePermission('${this.escapeHtml(row.key)}', '${this.escapeHtml(role)}', this.checked)" style="width:17px; height:17px; margin-top:2px; flex-shrink:0; accent-color:#10B981; cursor:${disabled ? 'not-allowed' : 'pointer'};" />
              <span style="font-size:0.83rem; font-weight:${granted ? '600' : '400'}; color:${granted ? 'var(--text-primary)' : 'var(--text-muted)'}; line-height:1.3;">${this.escapeHtml(row.action)}</span>
            </span>
            ${this._getPermNoteBadgeHtml(row.note)}
          </label>`;
        }).join('');

        return `<div style="border:1px solid var(--border-color); border-radius:8px; padding:12px; background:var(--card-bg, rgba(255,255,255,0.02)); display:flex; flex-direction:column; gap:8px;">
          <div style="display:flex; justify-content:space-between; align-items:center; border-bottom:1px solid var(--border-color); padding-bottom:6px;">
            <strong style="font-size:0.88rem; color:var(--text-primary);">${this.escapeHtml(grp.module)}</strong>
            <span class="badge ${modGrantedCount === modAllRows.length ? 'badge-success' : modGrantedCount > 0 ? 'badge-info' : 'badge-secondary'}" style="font-size:0.68rem;">${modGrantedCount}/${modAllRows.length}</span>
          </div>
          ${itemsHtml}
        </div>`;
      }).join('');
    },

    renderRolesComparisonMatrix: function () {
      const tbody = document.getElementById('roles-permissions-matrix-tbody');
      if (!tbody || !this._rolesMatrixState || !this._rolesMatrixDraft) return;

      const canEdit = !!this._rolesMatrixState.canEdit;
      const showLegacy = !!document.getElementById('roles-show-legacy-toggle')?.checked;
      document.querySelectorAll('#roles-all-matrix-panel .legacy-role-col').forEach(th => {
        th.style.display = showLegacy ? '' : 'none';
      });

      const roles = Array.isArray(this._rolesMatrixState.roles) && this._rolesMatrixState.roles.length > 0
        ? this._rolesMatrixState.roles
        : ['Owner', 'FinanceOfficer', 'FleetManager', 'OperationsOfficer', 'Auditor', 'Admin', 'Viewer'];
      const rows = Array.isArray(this._rolesMatrixState.matrix) ? this._rolesMatrixState.matrix : [];

      let lastModule = null;
      const colSpan = showLegacy ? 9 : 7;
      const htmlParts = [];
      rows.forEach(row => {
        if (row.module !== lastModule) {
          lastModule = row.module;
          htmlParts.push(`<tr style="background:rgba(148,163,184,0.1);"><td colspan="${colSpan}" style="font-weight:700; font-size:0.78rem; text-transform:uppercase; letter-spacing:0.04em; color:var(--text-secondary); padding:7px 12px;">${this.escapeHtml(row.module)}</td></tr>`);
        }

        const cells = roles.map(role => {
          const isLegacy = role === 'Admin' || role === 'Viewer';
          const isOwnerRole = String(role).toLowerCase() === 'owner';
          const sysLocked = this._isPermissionLockedForRole(row.key, role);
          const checked = isOwnerRole ? true : !!((this._rolesMatrixDraft[row.key] || {})[role]);
          const disabled = sysLocked || !canEdit;
          const hiddenStyle = isLegacy && !showLegacy ? 'display:none;' : '';
          const title = isOwnerRole ? 'Owner always has full access' : (sysLocked ? 'Owner-only security lock' : '');

          return `<td align="center" class="${isLegacy ? 'legacy-role-col' : ''}" style="${hiddenStyle}" title="${this.escapeHtml(title)}"><input type="checkbox" data-perm-key="${this.escapeHtml(row.key)}" data-role="${this.escapeHtml(role)}" ${checked ? 'checked' : ''} ${disabled ? 'disabled' : ''} onchange="FleetLedger.toggleRolePermission('${this.escapeHtml(row.key)}', '${this.escapeHtml(role)}', this.checked)" style="width:16px; height:16px; accent-color:#10B981; cursor:${disabled ? 'not-allowed' : 'pointer'};"></td>`;
        }).join('');

        htmlParts.push(`<tr><td style="color:var(--text-muted); font-size:0.8rem;">${this.escapeHtml(row.module)}</td><td><div style="display:flex; align-items:center; justify-content:space-between; gap:8px;"><span>${this.escapeHtml(row.action)}</span>${this._getPermNoteBadgeHtml(row.note)}</div></td>${cells}</tr>`);
      });

      tbody.innerHTML = htmlParts.join('');
    },

    loadRolesMatrix: async function () {
      const tbody = document.getElementById('roles-permissions-matrix-tbody');
      const badge = document.getElementById('roles-matrix-status-badge');
      const saveBtn = document.getElementById('btn-save-roles-matrix');
      const resetBtn = document.getElementById('btn-reset-roles-matrix');
      if (!tbody) return;

      try {
        const res = await fetch('/api/users/permissions-matrix');
        const data = await res.json().catch(() => ({}));
        if (!res.ok || !data.success) {
          this.showToast(data.message || 'Unable to load roles & permissions matrix.', 'error');
          return;
        }

        this._rolesMatrixState = data;
        const canEdit = !!data.canEdit;
        const roles = Array.isArray(data.roles) && data.roles.length > 0
          ? data.roles
          : ['Owner', 'FinanceOfficer', 'FleetManager', 'OperationsOfficer', 'Auditor', 'Admin', 'Viewer'];
        const rows = Array.isArray(data.matrix) ? data.matrix : [];

        // Build mutable draft dictionary synchronized across By Role and Matrix views
        const draft = {};
        rows.forEach(row => {
          draft[row.key] = {};
          const grants = row.grants || {};
          roles.forEach(role => {
            const isOwner = String(role).toLowerCase() === 'owner';
            draft[row.key][role] = isOwner ? true : !!grants[role];
          });
        });
        this._rolesMatrixDraft = draft;
        this._rolesOriginalSnapshot = JSON.stringify(draft);

        if (badge) {
          badge.textContent = data.isCustomized ? 'Custom Overrides Active' : 'Default Matrix';
          badge.className = `badge ${data.isCustomized ? 'badge-warning' : 'badge-info'}`;
        }
        if (saveBtn) saveBtn.disabled = !canEdit;
        if (resetBtn) resetBtn.disabled = !canEdit;

        this._updateRoleCountsAndDirtyState();
        this.renderRolesComparisonMatrix();
        this.selectRolePermissionCard(this._selectedPermissionRole || 'FinanceOfficer');
      } catch (err) {
        console.error('Failed to load roles matrix:', err);
        this.showToast('Failed to load roles & permissions matrix.', 'error');
      }
    },

    saveRolesMatrix: async function () {
      const state = this._rolesMatrixState;
      if (state && !state.canEdit) {
        this.showToast('Only the Owner can modify role permissions.', 'warning');
        return;
      }

      const draft = this._rolesMatrixDraft;
      if (!draft) return;
      const grantsPayload = {};
      Object.entries(draft).forEach(([key, roleMap]) => {
        grantsPayload[key] = {};
        Object.entries(roleMap || {}).forEach(([role, val]) => {
          grantsPayload[key][role] = String(role).toLowerCase() === 'owner' ? true : !!val;
        });
      });

      const saveBtn = document.getElementById('btn-save-roles-matrix');
      await this.withIdempotentSubmit(saveBtn, async (idempKey) => {
        try {
          const res = await fetch('/api/users/permissions-matrix', {
            method: 'PUT',
            headers: {
              'Content-Type': 'application/json',
              'X-Idempotency-Key': idempKey
            },
            body: JSON.stringify(grantsPayload)
          });
          const data = await res.json().catch(() => ({}));
          if (!res.ok || !data.success) {
            this.showToast(data.message || 'Failed to save role permissions.', 'error');
            return;
          }
          this.showToast(data.message || 'Role permissions matrix saved.', 'success');
          await this.loadRolesMatrix();
        } catch (err) {
          this.showToast('Error saving role permissions: ' + err.message, 'error');
        }
      });
    },

    resetRolesMatrix: async function () {
      const state = this._rolesMatrixState;
      if (state && !state.canEdit) {
        this.showToast('Only the Owner can reset role permissions.', 'warning');
        return;
      }
      if (!confirm('Reset all role permissions back to default system boundaries?')) return;

      const resetBtn = document.getElementById('btn-reset-roles-matrix');
      await this.withIdempotentSubmit(resetBtn, async (idempKey) => {
        try {
          const res = await fetch('/api/users/permissions-matrix/reset', {
            method: 'POST',
            headers: {
              'Content-Type': 'application/json',
              'X-Idempotency-Key': idempKey
            },
            body: JSON.stringify({})
          });
          const data = await res.json().catch(() => ({}));
          if (!res.ok || !data.success) {
            this.showToast(data.message || 'Failed to reset role permissions.', 'error');
            return;
          }
          this.showToast(data.message || 'Role permissions reset to defaults.', 'success');
          await this.loadRolesMatrix();
        } catch (err) {
          this.showToast('Error resetting role permissions: ' + err.message, 'error');
        }
      });
    },

    // Helper functions
    getRemittanceBadgeClass: function (status) {
      switch (status) {
        case 'FullyPaid': return 'badge-success';
        case 'Underpaid': return 'badge-danger';
        case 'Pending':
        case 'PendingHolidayDecision': return 'badge-warning';
        case 'Overpaid': return 'badge-info';
        default: return 'badge-secondary';
      }
    },

    getReconBadgeClass: function (status) {
      switch (status) {
        case 'Reconciled':
        case 'MatchedConfirmed': return 'badge-success';
        case 'MatchedPendingConfirmation': return 'badge-info';
        case 'NeedsReview': return 'badge-warning';
        case 'Unmatched': return 'badge-danger';
        default: return 'badge-secondary';
      }
    },

    // Action Methods
    triggerManualBackup: async function (triggerEl = null) {
      if (!confirm('Create a live database backup archive now?')) return;
      await this.withIdempotentSubmit(triggerEl, async (idempKey) => {
        try {
          const res = await fetch('/api/backup/create', {
            method: 'POST',
            headers: {
              'Content-Type': 'application/json',
              'X-Idempotency-Key': idempKey
            },
            body: JSON.stringify({})
          });
          const data = await res.json().catch(() => ({}));
          if (res.ok && data.success) {
            const prunedNote = data.prunedCount > 0 ? ` Retention pruned ${data.prunedCount} old backup(s).` : '';
            this.showToast(`Backup created: ${data.backup.fileName} (${data.backup.formattedSize}).${prunedNote}`, 'success');
            await this.loadBackupHistory();
          } else {
            this.showToast(data.message || `Backup failed (HTTP ${res.status}).`, 'error');
          }
        } catch (err) {
          this.showToast('Error creating backup: ' + err.message, 'error');
        }
      });
    },

    restoreBackup: function (fileName) {
      if (!fileName) return;
      const modal = document.getElementById('restore-backup-modal');
      if (!modal) return;

      const meta = (this._backupHistoryCache || []).find(x => x.fileName === fileName) || null;
      const ts = meta ? this.formatBackupTimestamps(meta.createdAtUtc, meta.createdAtEat) : { eatText: 'Unknown', utcText: '' };
      const cat = meta ? this.getBackupCategoryDisplay(meta) : { label: 'Backup', badgeClass: 'badge-info' };
      const sizeLabel = meta
        ? (meta.fileExists === false ? 'File missing' : (meta.formattedSize || this.formatBackupBytes(meta.fileSizeBytes)))
        : 'Unknown';

      document.getElementById('restore-backup-filename').value = fileName;
      document.getElementById('restore-backup-filename-label').textContent = fileName;
      const createdEl = document.getElementById('restore-backup-created-label');
      if (createdEl) createdEl.textContent = ts.utcText ? `${ts.eatText} (${ts.utcText})` : ts.eatText;
      const sizeEl = document.getElementById('restore-backup-size-label');
      if (sizeEl) sizeEl.textContent = sizeLabel;
      const typeEl = document.getElementById('restore-backup-type-label');
      if (typeEl) typeEl.innerHTML = `<span class="badge ${cat.badgeClass}">${this.escapeHtml(cat.label)}</span>`;
      const encEl = document.getElementById('restore-backup-enc-label');
      if (encEl) {
        const isEnc = !!meta?.isEncrypted;
        encEl.innerHTML = `<span class="badge ${isEnc ? 'badge-success' : 'badge-secondary'}">${isEnc ? 'Encrypted (AES-256-GCM)' : 'Unencrypted (.flb)'}</span>`;
      }

      const pwdGroup = document.getElementById('restore-backup-password-group');
      const pwdInput = document.getElementById('restore-backup-password');
      const pwdHint = document.getElementById('restore-backup-password-hint');
      if (pwdInput) pwdInput.value = '';
      if (pwdGroup) {
        const isEnc = !!meta?.isEncrypted;
        const hasStoredCred = !!this._lastLoadedSettings?.hasStoredBackupCredential;
        pwdGroup.style.display = isEnc ? 'block' : 'none';
        if (pwdHint) {
          pwdHint.textContent = hasStoredCred
            ? 'A DPAPI passphrase is stored on the server and will be used automatically if left blank.'
            : 'No DPAPI passphrase is stored on the server. Enter the archive decryption passphrase to restore.';
        }
      }

      const confirmInput = document.getElementById('restore-backup-confirm-input');
      if (confirmInput) confirmInput.value = '';
      this.validateRestoreConfirmInput();
      modal.style.display = 'flex';
      setTimeout(() => confirmInput?.focus(), 50);
    },

    validateRestoreConfirmInput: function () {
      const fileName = document.getElementById('restore-backup-filename')?.value || '';
      const rawInput = document.getElementById('restore-backup-confirm-input')?.value?.trim() || '';
      const submitBtn = document.getElementById('restore-backup-submit-btn');
      const hintEl = document.getElementById('restore-backup-confirm-hint');
      const isMatch = rawInput.toUpperCase() === 'RESTORE' || (fileName && rawInput === fileName);
      if (submitBtn) submitBtn.disabled = !isMatch;
      if (hintEl) {
        if (!rawInput) {
          hintEl.textContent = 'Button unlocks when input matches RESTORE or exact archive filename.';
          hintEl.style.color = 'var(--text-muted)';
        } else if (isMatch) {
          hintEl.textContent = 'Confirmation verified. Pre-restore safety snapshot will be created automatically.';
          hintEl.style.color = '#10B981';
        } else {
          hintEl.textContent = `Enter RESTORE or '${fileName}' exactly to enable restore.`;
          hintEl.style.color = '#EF4444';
        }
      }
      return isMatch;
    },

    confirmRestoreBackup: async function (e) {
      if (e) e.preventDefault();
      const fileName = document.getElementById('restore-backup-filename')?.value || '';
      const confirmationPhrase = document.getElementById('restore-backup-confirm-input')?.value?.trim() || '';
      const decryptionPassword = document.getElementById('restore-backup-password')?.value || null;
      const isConfirmed = confirmationPhrase.toUpperCase() === 'RESTORE' || (fileName && confirmationPhrase === fileName);
      if (!isConfirmed) {
        this.showToast("Please type 'RESTORE' or the exact archive filename to confirm.", 'warning');
        return;
      }

      const submitBtn = e?.target?.querySelector('button[type="submit"]');
      await this.withIdempotentSubmit(submitBtn, async (idempKey) => {
        try {
          const res = await fetch('/api/backup/restore', {
            method: 'POST',
            headers: {
              'Content-Type': 'application/json',
              'X-Idempotency-Key': idempKey
            },
            body: JSON.stringify({ fileName, createSafetySnapshot: true, confirmationPhrase, decryptionPassword })
          });
          const data = await res.json().catch(() => ({}));
          if (res.ok && data.success) {
            document.getElementById('restore-backup-modal').style.display = 'none';
            const snapName = data.safetySnapshotFileName || '';
            const msg = snapName
              ? `Database restored from '${fileName}'. Pre-restore safety snapshot created: ${snapName}`
              : `Database restored cleanly from '${fileName}' with pre-restore safety snapshot.`;
            sessionStorage.setItem('fl_last_restore_notice', msg);
            this.showToast(msg, 'success');
            await this.loadBackupHistory();
            this.renderBackupRestoreBanner();
            setTimeout(() => window.location.reload(), 1400);
          } else {
            this.showToast(data.message || `Restore failed (HTTP ${res.status}).`, 'error');
          }
        } catch (err) {
          this.showToast('Error during restore: ' + err.message, 'error');
        }
      });
    },

    confirmMatch: async function (txId) {
      try {
        const res = await fetch(`/api/bank-recon/confirm/${txId}`, { method: 'POST' });
        if (res.ok) {
          this.loadBankRecon();
        } else {
          const err = await res.json();
          alert(err.message || 'Failed to confirm transaction');
        }
      } catch (err) {
        alert(err.message);
      }
    },

    logout: async function () {
      try {
        if (window.FleetRealTime && typeof window.FleetRealTime.stop === 'function') {
          await window.FleetRealTime.stop();
        }
        await fetch('/api/auth/logout', { method: 'POST' });
        window.location.reload();
      } catch {
        window.location.reload();
      }
    },

    // --- Modal Management & Operation Actions ---

    highlightTableRow: function (rowOrSelector) {
      document.querySelectorAll('tr.selected-view-row').forEach(r => r.classList.remove('selected-view-row'));
      if (!rowOrSelector) return;
      const el = typeof rowOrSelector === 'string' ? document.querySelector(rowOrSelector) : rowOrSelector;
      if (el) {
        el.classList.add('selected-view-row');
        try {
          el.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
        } catch (_) { }
      }
    },

    closeModals: function () {
      document.querySelectorAll('.modal-backdrop').forEach(m => m.classList.remove('active'));
    },

    closeModal: function (modalId) {
      const m = document.getElementById(modalId);
      if (m) m.classList.remove('active');
    },

    closeEditAssignmentModal: function () {
      this.closeModal('modal-edit-assignment');
    },

    openModal: function (modalId) {
      this.closeModals();
      const m = document.getElementById(modalId);
      if (m) {
        m.classList.add('active');
        if (!m._backdropClickBound) {
          m._backdropClickBound = true;
          m.addEventListener('click', (e) => {
            if (e.target === m) {
              FleetLedger.closeModal(modalId);
            }
          });
        }
        if (modalId === 'modal-subledger-dloan-disburse') {
          this.refreshLoanFundingBalances(document.getElementById('dloan-date')?.value);
        } else if (modalId === 'modal-subledger-bloan-create') {
          this.refreshLoanFundingBalances(document.getElementById('bloan-date')?.value);
        } else if (modalId === 'modal-subledger-bloan-repay') {
          this.refreshLoanFundingBalances(document.getElementById('bloan-repay-date')?.value);
        } else if (modalId === 'modal-manual-journal') {
          const dEl = document.getElementById('mj-date');
          if (dEl && !dEl.value) dEl.value = new Date().toISOString().slice(0, 10);
          this._ensureAccountingDropdowns().then(() => this.renderManualJournalLines());
        }
      }
    },

    showToast: function (title, message, severity = 'info', duration = 6000) {
      const severities = new Set(['info', 'success', 'warning', 'danger', 'error']);
      if (typeof message === 'string' && severities.has(message.toLowerCase()) && arguments.length === 2) {
        severity = message.toLowerCase() === 'error' ? 'danger' : message.toLowerCase();
        message = title;
        title = severity === 'danger' ? 'Error' : (severity === 'warning' ? 'Warning' : (severity === 'success' ? 'Success' : 'Notice'));
      } else if (severity === 'error') {
        severity = 'danger';
      }
      let container = document.getElementById('fleet-toast-container');
      if (!container) {
        container = document.createElement('div');
        container.id = 'fleet-toast-container';
        document.body.appendChild(container);
      }

      const toast = document.createElement('div');
      toast.className = `fleet-toast ${severity}`;

      let iconSvg = '';
      if (severity === 'success') {
        iconSvg = `<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="var(--color-success, #10B981)" stroke-width="2.5"><polyline points="20 6 9 17 4 12"></polyline></svg>`;
      } else if (severity === 'warning') {
        iconSvg = `<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="var(--color-warning, #F59E0B)" stroke-width="2.5"><path d="m21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3Z"></path><line x1="12" y1="9" x2="12" y2="13"></line><line x1="12" y1="17" x2="12.01" y2="17"></line></svg>`;
      } else if (severity === 'danger') {
        iconSvg = `<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="var(--color-danger, #EF4444)" stroke-width="2.5"><circle cx="12" cy="12" r="10"></circle><line x1="15" y1="9" x2="9" y2="15"></line><line x1="9" y1="9" x2="15" y2="15"></line></svg>`;
      } else {
        iconSvg = `<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="var(--color-primary, #6366F1)" stroke-width="2.5"><circle cx="12" cy="12" r="10"></circle><line x1="12" y1="16" x2="12" y2="12"></line><line x1="12" y1="8" x2="12.01" y2="8"></line></svg>`;
      }

      toast.innerHTML = `
        <div class="fleet-toast-icon">${iconSvg}</div>
        <div class="fleet-toast-content">
          <strong class="fleet-toast-title">${title}</strong>
          <span class="fleet-toast-message">${message}</span>
        </div>
        <button type="button" class="fleet-toast-close" title="Dismiss" aria-label="Dismiss">&times;</button>
      `;

      const removeToast = () => {
        toast.style.opacity = '0';
        toast.style.transform = 'translateX(50px)';
        setTimeout(() => toast.remove(), 300);
      };

      const closeBtn = toast.querySelector('.fleet-toast-close');
      if (closeBtn) closeBtn.addEventListener('click', removeToast);
      container.appendChild(toast);

      if (duration > 0) {
        setTimeout(removeToast, duration);
      }
    },

    // 1. Vehicle Modal Handlers
    openNewVehicleModal: async function () {
      const form = document.getElementById('form-vehicle');
      if (form) form.reset();
      document.getElementById('vehicle-id').value = '';
      document.getElementById('modal-vehicle-title').textContent = 'Add Vehicle';
      document.getElementById('veh-year').value = new Date().getFullYear();
      const targetInput = document.getElementById('veh-target');
      if (targetInput) {
        targetInput.value = 8000;
        targetInput.readOnly = false;
        targetInput.style.opacity = '1';
      }
      const nonRevChk = document.getElementById('veh-non-revenue');
      if (nonRevChk) nonRevChk.checked = false;
      document.getElementById('veh-capacity').value = 14;
      document.getElementById('veh-mileage').value = 0;

      const assignGroup = document.getElementById('veh-assignment-group');
      if (assignGroup) assignGroup.style.display = 'block';

      try {
        const res = await fetch('/api/drivers');
        if (res.ok) {
          const drivers = await res.json();
          const driverSelect = document.getElementById('veh-initial-driver');
          const unassignedDrivers = drivers.filter(d => !d.currentVehicleReg && d.status === 'Active');
          let html = '<option value="">-- None (Assign Later) --</option>';
          if (unassignedDrivers.length > 0) {
            html += unassignedDrivers.map(d => `<option value="${d.id}">${d.fullName} (${d.phoneNumber})</option>`).join('');
          } else {
            html += '<option value="" disabled>No unassigned drivers available</option>';
          }
          driverSelect.innerHTML = html;
        }
      } catch (err) {
        console.error("Failed to load drivers for assignment", err);
      }

      try {
        const rRes = await fetch('/api/routes');
        if (rRes.ok) {
          const routes = await rRes.json();
          const routeSel = document.getElementById('veh-route');
          if (routeSel) {
            routeSel.innerHTML = '<option value="">-- None (Unassigned) --</option>' +
              routes.map(r => `<option value="${r.id}">${r.routeName} (${r.startingPoint} → ${r.destination})</option>`).join('');
          }
        }
      } catch (err) {
        console.error("Failed to load routes", err);
      }

      this.openModal('modal-vehicle');
    },

    editVehicle: async function (id) {
      try {
        const res = await fetch(`/api/vehicles/${id}`);
        if (!res.ok) throw new Error('Could not load vehicle details');
        const v = await res.json();
        document.getElementById('vehicle-id').value = v.id;
        document.getElementById('modal-vehicle-title').textContent = `Edit Vehicle (${v.registrationNumber})`;
        document.getElementById('veh-reg').value = v.registrationNumber;
        document.getElementById('veh-make').value = v.make;
        document.getElementById('veh-model').value = v.model;
        document.getElementById('veh-year').value = v.year;
        document.getElementById('veh-sacco').value = v.sacco || '';
        document.getElementById('veh-capacity').value = v.capacity;
        document.getElementById('veh-mileage').value = v.currentMileage;
        const targetInput = document.getElementById('veh-target');
        const isNonRev = (v.expectedDailyRemittance === 0 || v.vehicleType === 'Personal / Non-Revenue');
        if (targetInput) {
          targetInput.value = v.expectedDailyRemittance;
          targetInput.readOnly = isNonRev;
          targetInput.style.opacity = isNonRev ? '0.65' : '1';
        }
        const nonRevChk = document.getElementById('veh-non-revenue');
        if (nonRevChk) nonRevChk.checked = isNonRev;
        document.getElementById('veh-status').value = v.status;
        const vehTypeEl = document.getElementById('veh-type');
        if (vehTypeEl) vehTypeEl.value = v.vehicleType || '14-Seater';

        const routeSel = document.getElementById('veh-route');
        if (routeSel) {
          try {
            const rRes = await fetch('/api/routes');
            if (rRes.ok) {
              const routes = await rRes.json();
              routeSel.innerHTML = '<option value="">-- None (Unassigned) --</option>' +
                routes.map(r => `<option value="${r.id}">${r.routeName} (${r.startingPoint} → ${r.destination})</option>`).join('');
            }
          } catch (e) {
            console.error("Failed to load routes", e);
          }
          routeSel.value = v.routeId || '';
        }

        const assignGroup = document.getElementById('veh-assignment-group');
        if (assignGroup) assignGroup.style.display = 'none';

        this.openModal('modal-vehicle');
      } catch (err) {
        alert(err.message);
      }
    },

    saveVehicle: async function (e) {
      e.preventDefault();
      const id = document.getElementById('vehicle-id').value;
      const reg = document.getElementById('veh-reg').value.trim().toUpperCase();
      const make = document.getElementById('veh-make').value.trim();
      const model = document.getElementById('veh-model').value.trim();
      const year = parseInt(document.getElementById('veh-year').value) || 2020;
      const sacco = document.getElementById('veh-sacco').value.trim();
      const routeVal = document.getElementById('veh-route')?.value;
      const routeId = routeVal ? parseInt(routeVal) : null;
      const capacity = parseInt(document.getElementById('veh-capacity').value) || 14;
      const mileage = parseInt(document.getElementById('veh-mileage').value) || 0;
      const rawTarget = parseFloat(document.getElementById('veh-target').value);
      const isNonRevenue = document.getElementById('veh-non-revenue')?.checked || rawTarget === 0;
      const target = isNonRevenue ? 0 : (isNaN(rawTarget) ? 8000 : Math.max(0, rawTarget));
      const status = document.getElementById('veh-status').value;

      try {
        if (!id) {
          const initDrvId = document.getElementById('veh-initial-driver')?.value;

          const payload = {
            registrationNumber: reg,
            make: make,
            model: model,
            year: year,
            sacco: sacco,
            routeId: routeId,
            vehicleType: isNonRevenue ? 'Personal / Non-Revenue' : 'Matatu',
            capacity: capacity,
            currentMileage: mileage,
            expectedDailyRemittance: target,
            expectedWeeklyRemittance: target * 6,
            initialDriverId: initDrvId ? parseInt(initDrvId) : null,
            initialDriverDailyTarget: target
          };
          const res = await fetch('/api/vehicles', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify(payload)
          });
          if (!res.ok) {
            const err = await res.json();
            throw new Error(err.message || 'Failed to create vehicle');
          }
        } else {
          const existingType = document.getElementById('veh-type')?.value || '14-Seater';
          const vehicleType = isNonRevenue ? 'Personal / Non-Revenue' : (existingType === 'Personal / Non-Revenue' ? '14-Seater' : existingType);
          const payload = {
            id: parseInt(id),
            make: make,
            model: model,
            year: year,
            sacco: sacco,
            routeId: routeId,
            vehicleType: vehicleType,
            capacity: capacity,
            currentMileage: mileage,
            expectedDailyRemittance: target,
            expectedWeeklyRemittance: target * 6
          };
          const res = await fetch(`/api/vehicles/${id}`, {
            method: 'PUT',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify(payload)
          });
          if (!res.ok) {
            const err = await res.json();
            throw new Error(err.message || 'Failed to update vehicle');
          }
          await fetch(`/api/vehicles/${id}/status`, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ vehicleId: parseInt(id), newStatus: status, effectiveDate: new Date().toISOString(), reason: 'Status updated via web dashboard' })
          });
        }
        this.closeModals();
        this.loadVehicles();
        if (this.currentVehicleDetailId && (!id || parseInt(id) === this.currentVehicleDetailId)) {
          await this.viewVehicleDetails(this.currentVehicleDetailId);
        }
      } catch (err) {
        alert(err.message);
      }
    },

    // 2. Driver Modal Handlers
    openNewDriverModal: function () {
      const form = document.getElementById('form-driver');
      if (form) form.reset();
      document.getElementById('driver-id').value = '';
      document.getElementById('modal-driver-title').textContent = 'Add Driver';
      document.getElementById('drv-date').value = new Date().toISOString().substring(0, 10);
      document.getElementById('drv-primary-alias-group').style.display = 'block';
      const aliasInput = document.getElementById('drv-alias');
      if (aliasInput) aliasInput.required = true;


      // Reset driver photo input & preview (optional)
      const photoInput = document.getElementById('drv-photo');
      if (photoInput) { photoInput.value = ''; }
      const previewImg = document.getElementById('drv-photo-preview');
      const placeholder = document.getElementById('drv-photo-placeholder');
      if (previewImg) { previewImg.src = ''; previewImg.style.display = 'none'; }
      if (placeholder) { placeholder.style.display = 'block'; }

      this.openModal('modal-driver');
    },

    editDriver: async function (id) {
      try {
        const res = await fetch(`/api/drivers/${id}`);
        if (!res.ok) throw new Error('Could not load driver details');
        const d = await res.json();
        document.getElementById('driver-id').value = d.id;
        document.getElementById('modal-driver-title').textContent = `Edit Driver (${d.fullName})`;
        document.getElementById('drv-name').value = d.fullName;
        document.getElementById('drv-phone').value = d.phoneNumber;
        document.getElementById('drv-idno').value = d.nationalId;
        document.getElementById('drv-altphone').value = d.alternativePhone || '';
        document.getElementById('drv-date').value = d.employmentStartDate ? d.employmentStartDate.substring(0, 10) : '';
        document.getElementById('drv-address').value = d.address || '';
        document.getElementById('drv-primary-alias-group').style.display = 'none';
        const aliasInput = document.getElementById('drv-alias');
        if (aliasInput) aliasInput.required = false;

        // Photo preview for edit (optional)
        const photoInput = document.getElementById('drv-photo');
        if (photoInput) { photoInput.value = ''; }
        const previewImg = document.getElementById('drv-photo-preview');
        const placeholder = document.getElementById('drv-photo-placeholder');
        if (d.photoUrl) {
          if (previewImg) { previewImg.src = d.photoUrl; previewImg.style.display = 'block'; }
          if (placeholder) { placeholder.style.display = 'none'; }
        } else {
          if (previewImg) { previewImg.src = ''; previewImg.style.display = 'none'; }
          if (placeholder) { placeholder.style.display = 'block'; }
        }

        this.openModal('modal-driver');
      } catch (err) {
        alert(err.message);
      }
    },

    handleDriverPhotoSelect: function (input) {
      if (!input || !input.files || input.files.length === 0) return;
      const file = input.files[0];
      if (file.size > 5 * 1024 * 1024) {
        alert('File size exceeds 5MB limit. Please select a smaller photo.');
        input.value = '';
        return;
      }
      const allowed = ['image/jpeg', 'image/png', 'image/webp'];
      if (!allowed.includes(file.type)) {
        alert('Only JPG, PNG, and WebP images are allowed.');
        input.value = '';
        return;
      }
      const reader = new FileReader();
      reader.onload = function (e) {
        const previewImg = document.getElementById('drv-photo-preview');
        const placeholder = document.getElementById('drv-photo-placeholder');
        if (previewImg) {
          previewImg.src = e.target.result;
          previewImg.style.display = 'block';
        }
        if (placeholder) {
          placeholder.style.display = 'none';
        }
      };
      reader.readAsDataURL(file);
    },

    previewDriverPhoto: function (photoUrl, name) {
      if (!photoUrl) return;
      let modal = document.getElementById('modal-photo-lightbox');
      if (!modal) {
        modal = document.createElement('div');
        modal.id = 'modal-photo-lightbox';
        modal.className = 'modal-backdrop';
        modal.style.cssText = 'position:fixed; top:0; left:0; width:100%; height:100%; background:rgba(0,0,0,0.75); backdrop-filter:blur(8px); display:flex; align-items:center; justify-content:center; z-index:9999;';
        modal.onclick = (e) => { if (e.target === modal) modal.style.display = 'none'; };
        modal.innerHTML = `
          <div style="background:var(--bg-card); border:1px solid var(--border-color); border-radius:18px; padding:22px; max-width:500px; width:92%; margin:auto; box-shadow:0 25px 50px -12px rgba(0,0,0,0.6); position:relative; text-align:center;">
            <button type="button" class="btn-icon-subtle" onclick="document.getElementById('modal-photo-lightbox').style.display='none'" style="position:absolute; top:14px; right:14px; background:var(--bg-input); border-radius:50%; width:32px; height:32px; display:flex; align-items:center; justify-content:center;" aria-label="Close">
              <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.5"><line x1="18" y1="6" x2="6" y2="18"></line><line x1="6" y1="6" x2="18" y2="18"></line></svg>
            </button>
            <div style="display:flex; align-items:center; gap:10px; margin-bottom:14px; text-align:left;">
              <div style="width:36px; height:36px; border-radius:8px; background:rgba(16, 185, 129, 0.15); color:#10B981; display:flex; align-items:center; justify-content:center;">
                <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M20 21v-2a4 4 0 0 0-4-4H8a4 4 0 0 0-4 4v2"></path><circle cx="12" cy="7" r="4"></circle></svg>
              </div>
              <div>
                <h3 id="photo-lightbox-title" style="margin:0; font-size:1.15rem; font-weight:700; color:var(--text-primary);">Driver Photo</h3>
                <span style="font-size:0.8rem; color:var(--text-muted);">Verified Identification Portrait</span>
              </div>
            </div>
            <div style="width:100%; max-height:420px; overflow:hidden; border-radius:14px; border:2px solid var(--border-color); background:#0B1120; display:flex; align-items:center; justify-content:center; box-shadow:inset 0 2px 8px rgba(0,0,0,0.5);">
              <img id="photo-lightbox-img" src="" alt="Driver Photo" style="max-width:100%; max-height:420px; object-fit:contain; display:block;">
            </div>
            <div style="margin-top:14px; display:flex; justify-content:flex-end;">
              <button type="button" class="btn btn-secondary" onclick="document.getElementById('modal-photo-lightbox').style.display='none'">Close</button>
            </div>
          </div>
        `;
        document.body.appendChild(modal);
      }
      document.getElementById('photo-lightbox-title').textContent = name || 'Driver Photo';
      document.getElementById('photo-lightbox-img').src = photoUrl;
      modal.style.display = 'flex';
    },

    saveDriver: async function (e) {
      e.preventDefault();
      const id = document.getElementById('driver-id').value;
      const name = document.getElementById('drv-name').value.trim();
      const phone = document.getElementById('drv-phone').value.trim();
      const idno = document.getElementById('drv-idno').value.trim();
      const altphone = document.getElementById('drv-altphone').value.trim();
      const date = document.getElementById('drv-date').value;
      const address = document.getElementById('drv-address').value.trim();
      const alias = document.getElementById('drv-alias').value.trim();
      const photoInput = document.getElementById('drv-photo');
      const photoFile = (photoInput && photoInput.files && photoInput.files.length > 0) ? photoInput.files[0] : null;

      // Mandatory validation
      if (!name) {
        alert('Full Name is required.');
        document.getElementById('drv-name')?.focus();
        return;
      }
      if (!phone) {
        alert('Phone Number is required.');
        document.getElementById('drv-phone')?.focus();
        return;
      }
      if (!idno) {
        alert('National ID Number is required.');
        document.getElementById('drv-idno')?.focus();
        return;
      }

      try {
        if (!id) {
          if (!alias) {
            alert('Primary Bank Depositor Name is mandatory.');
            document.getElementById('drv-alias')?.focus();
            return;
          }
          const drvType = document.getElementById('drv-type')?.value || 'PSV';
          const licIssue = document.getElementById('drv-license-issue')?.value || null;
          const priorExp = parseInt(document.getElementById('drv-prior-exp')?.value || '0', 10) || 0;
          const licClasses = document.getElementById('drv-license-classes')?.value.trim() || null;
          const primaryRouteIdVal = document.getElementById('drv-primary-route')?.value;
          const payload = {
            fullName: name,
            nationalId: idno,
            phoneNumber: phone,
            alternativePhone: altphone || null,
            address: address || null,
            employmentStartDate: date ? new Date(date).toISOString() : new Date().toISOString(),
            primaryBankPaymentName: alias,
            driverType: drvType,
            licenseIssueDate: licIssue,
            priorExperienceYears: priorExp,
            licenseClasses: licClasses,
            primaryRouteId: primaryRouteIdVal ? parseInt(primaryRouteIdVal, 10) : null
          };
          const res = await fetch('/api/drivers', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify(payload)
          });
          if (!res.ok) {
            const err = await res.json();
            throw new Error(err.message || 'Failed to create driver');
          }
          const createdDriver = await res.json();

          // Upload driver photo (optional)
          if (photoFile && createdDriver?.id) {
            const photoForm = new FormData();
            photoForm.append('photo', photoFile);
            const photoRes = await fetch(`/api/drivers/${createdDriver.id}/photo`, {
              method: 'POST',
              body: photoForm
            });
            if (!photoRes.ok) {
              const photoErr = await photoRes.json();
              console.warn('Driver photo upload warning:', photoErr.message);
            }
          }

        } else {
          const loanDed = parseFloat(document.getElementById('drv-autodeduct-loan')?.value || '');
          const savDed = parseFloat(document.getElementById('drv-autodeduct-savings')?.value || '');
          const drvType = document.getElementById('drv-type')?.value || 'PSV';
          const licIssue = document.getElementById('drv-license-issue')?.value || null;
          const priorExp = parseInt(document.getElementById('drv-prior-exp')?.value || '0', 10) || 0;
          const licClasses = document.getElementById('drv-license-classes')?.value.trim() || null;
          const primaryRouteIdVal = document.getElementById('drv-primary-route')?.value;
          const payload = {
            id: parseInt(id),
            fullName: name,
            phoneNumber: phone,
            alternativePhone: altphone || null,
            address: address || null,
            autoDeductLoanAmount: isNaN(loanDed) ? null : loanDed,
            autoDeductSavingsAmount: isNaN(savDed) ? null : savDed,
            driverType: drvType,
            licenseIssueDate: licIssue,
            priorExperienceYears: priorExp,
            licenseClasses: licClasses,
            primaryRouteId: primaryRouteIdVal ? parseInt(primaryRouteIdVal, 10) : null
          };
          const res = await fetch(`/api/drivers/${id}`, {
            method: 'PUT',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify(payload)
          });
          if (!res.ok) {
            const err = await res.json();
            throw new Error(err.message || 'Failed to update driver');
          }

          // If new photo was chosen during edit, upload it
          if (photoFile) {
            const photoForm = new FormData();
            photoForm.append('photo', photoFile);
            await fetch(`/api/drivers/${id}/photo`, {
              method: 'POST',
              body: photoForm
            });
          }

        }
        this.closeModals();
        this.loadDrivers();
      } catch (err) {
        alert(err.message);
      }
    },

    switchDriverStatementTab: function (tab) {
      ['shifts', 'loans', 'savings'].forEach(t => {
        const panel = document.getElementById(`ds-tab-${t}`);
        const btn = document.getElementById(`ds-tab-btn-${t}`);
        const active = t === tab;
        if (panel) panel.style.display = active ? '' : 'none';
        if (btn) btn.className = active ? 'btn btn-primary' : 'btn btn-secondary';
      });
    },

    openDriverStatementModal: async function (driverId) {
      const id = driverId || this.currentDriverDetailId || this._selectedHistoryDriverId;
      if (!id) { this.showToast('Open a driver profile first.', 'warning'); return; }
      this._statementDriverId = id;
      this.switchDriverStatementTab('shifts');
      const today = new Date().toISOString().substring(0, 10);
      const d = new Date(); d.setDate(1);
      const fromEl = document.getElementById('ds-from-date');
      const toEl = document.getElementById('ds-to-date');
      if (fromEl && !fromEl.value) fromEl.value = d.toISOString().substring(0, 10);
      if (toEl && !toEl.value) toEl.value = today;
      await this.loadDriverStatement();
    },

    loadDriverStatement: async function () {
      const id = this._statementDriverId;
      if (!id) return;
      const from = document.getElementById('ds-from-date')?.value || '';
      const to = document.getElementById('ds-to-date')?.value || '';
      const res = await fetch(`/api/drivers/${id}/statement?fromDate=${from}&toDate=${to}`);
      if (!res.ok) return;
      const st = await res.json();
      const title = document.getElementById('ds-modal-title');
      if (title) title.textContent = `Driver Statement — ${st.driverName} (${st.phoneNumber})`;
      document.getElementById('ds-kpi-shifts').textContent = `${st.shiftsWorked} / ${st.publicHolidaysCount} / ${st.daysOffCount}`;
      document.getElementById('ds-kpi-target').textContent = this.fmtMoney(st.totalIndicativeTarget);
      document.getElementById('ds-kpi-paid').textContent = this.fmtMoney(st.totalRemittancesCollected);
      document.getElementById('ds-kpi-balances').textContent = `${this.fmtMoney(st.outstandingLoanBalance)} / ${this.fmtMoney(st.currentSavingsBalance)}`;

      const sBody = document.getElementById('ds-shifts-body');
      if (sBody) {
        sBody.innerHTML = (st.shifts || []).length === 0
          ? '<tr><td colspan="6" style="text-align:center; color:var(--text-muted);">No shifts in period.</td></tr>'
          : st.shifts.map(s => `<tr><td>${(s.date || '').substring(0, 10)}</td><td>${this.escapeHtml(s.vehicleRegistration)}</td><td>${this.escapeHtml(s.shiftType)}</td><td>${s.isPublicHoliday ? `🟡 ${this.escapeHtml(s.publicHolidayName || 'Holiday')}` : this.escapeHtml(s.status)}</td><td class="num">${this.fmtMoney(s.indicativeTarget)}</td><td class="num">${this.fmtMoney(s.remittedAmount)}</td></tr>`).join('');
      }
      const lBody = document.getElementById('ds-loans-body');
      if (lBody) {
        lBody.innerHTML = (st.loanMovements || []).length === 0
          ? '<tr><td colspan="4" style="text-align:center; color:var(--text-muted);">No loan activity.</td></tr>'
          : st.loanMovements.map(l => `<tr><td>${(l.date || '').substring(0, 10)}</td><td><code>${this.escapeHtml(l.reference)}</code></td><td>${this.escapeHtml(l.type)}</td><td class="num">${this.fmtMoney(l.amount)}</td></tr>`).join('');
      }
      const svBody = document.getElementById('ds-savings-body');
      if (svBody) {
        svBody.innerHTML = (st.savingsMovements || []).length === 0
          ? '<tr><td colspan="4" style="text-align:center; color:var(--text-muted);">No savings activity.</td></tr>'
          : st.savingsMovements.map(sv => `<tr><td>${(sv.date || '').substring(0, 10)}</td><td><code>${this.escapeHtml(sv.reference)}</code></td><td>${this.escapeHtml(sv.type)}</td><td class="num">${this.fmtMoney(sv.amount)}</td></tr>`).join('');
      }
    },

    exportDriverStatementCsv: function () {
      const id = this._statementDriverId;
      if (!id) return;
      const from = document.getElementById('ds-from-date')?.value || '';
      const to = document.getElementById('ds-to-date')?.value || '';
      window.location.href = `/api/drivers/${id}/statement?fromDate=${from}&toDate=${to}&format=csv`;
    },

    // 3. Alias Handlers (Driver-Scoped)
    openNewAliasModal: async function () {
      const drvId = this.currentDriverDetailId;
      if (!drvId) {
        alert('Please open a driver profile first to add a depositor alias.');
        return;
      }
      const drvName = this.currentDriverDetailName || (document.getElementById('dd-title-name')?.textContent || 'Driver');
      const drvIdEl = document.getElementById('alias-driver-id');
      if (drvIdEl) drvIdEl.value = drvId;
      const drvDisplayEl = document.getElementById('alias-driver-display');
      if (drvDisplayEl) drvDisplayEl.value = drvName;

      document.getElementById('alias-id').value = '';
      document.getElementById('alias-name').value = '';
      document.getElementById('alias-is-primary').checked = false;
      const titleEl = document.getElementById('modal-alias-title');
      if (titleEl) titleEl.textContent = 'Add Depositor Alias';
      const saveBtn = document.getElementById('btn-save-alias');
      if (saveBtn) saveBtn.textContent = 'Save Alias';
      this.openModal('modal-alias');
    },

    openEditAliasModal: async function (id) {
      try {
        const aliasRes = await fetch(`/api/drivers/aliases/${id}`);
        if (!aliasRes.ok) {
          alert('Could not load alias details for editing.');
          return;
        }
        const alias = await aliasRes.json();

        const drvIdEl = document.getElementById('alias-driver-id');
        if (drvIdEl) drvIdEl.value = alias.driverId;
        const drvDisplayEl = document.getElementById('alias-driver-display');
        if (drvDisplayEl) drvDisplayEl.value = alias.driverName || this.currentDriverDetailName || 'Driver';

        document.getElementById('alias-id').value = alias.id;
        document.getElementById('alias-name').value = alias.recognizedName;
        document.getElementById('alias-is-primary').checked = !!alias.isPrimary;

        const titleEl = document.getElementById('modal-alias-title');
        if (titleEl) titleEl.textContent = 'Edit Depositor Alias';
        const saveBtn = document.getElementById('btn-save-alias');
        if (saveBtn) saveBtn.textContent = 'Update Alias';

        this.openModal('modal-alias');
      } catch (err) {
        alert('Error preparing edit alias: ' + err.message);
      }
    },

    saveAlias: async function (e) {
      e.preventDefault();
      const aliasId = document.getElementById('alias-id').value;
      const drvIdInput = document.getElementById('alias-driver-id');
      const driverId = parseInt((drvIdInput && drvIdInput.value) ? drvIdInput.value : this.currentDriverDetailId);
      const name = document.getElementById('alias-name').value.trim();
      const isPrimary = document.getElementById('alias-is-primary').checked;

      if (!driverId) {
        alert('Driver context is missing.');
        return;
      }
      if (!name) {
        alert('Please enter a recognized depositor name.');
        return;
      }

      try {
        let res;
        if (aliasId) {
          res = await fetch(`/api/drivers/aliases/${aliasId}`, {
            method: 'PUT',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ driverId: driverId, recognizedName: name, isPrimary: isPrimary })
          });
        } else {
          res = await fetch(`/api/drivers/${driverId}/aliases`, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ recognizedName: name, isPrimary: isPrimary })
          });
        }

        if (!res.ok) {
          const err = await res.json();
          throw new Error(err.message || 'Failed to save alias');
        }

        this.closeModals();
        if (typeof this.showToast === 'function') {
          this.showToast(`Depositor alias ${aliasId ? 'updated' : 'added'} successfully.`, 'success');
        }
        await this.viewDriverDetails(driverId, 'aliases');
      } catch (err) {
        alert(err.message);
      }
    },

    // 3.5. Compliance Handlers
    openComplianceModal: async function () {
      document.getElementById('form-compliance').reset();
      const drvId = this.currentDriverDetailId;
      if (!drvId) return;
      document.getElementById('comp-id').value = '';
      document.getElementById('comp-driver-id').value = drvId;
      const titleEl = document.getElementById('modal-compliance-title');
      if (titleEl) titleEl.textContent = 'Add Driver Document';
      const saveBtn = document.getElementById('btn-save-compliance');
      if (saveBtn) saveBtn.textContent = 'Save Document';
      const fileHelp = document.getElementById('comp-file-help');
      if (fileHelp) fileHelp.style.display = 'none';
      const fileCurrent = document.getElementById('comp-file-current');
      if (fileCurrent) fileCurrent.innerHTML = '';
      const fileInput = document.getElementById('comp-file');
      if (fileInput) fileInput.required = true;
      const fileStar = document.getElementById('comp-file-required-star');
      if (fileStar) fileStar.style.display = 'inline';

      try {
        const res = await fetch('/api/lookups/DriverDocumentType?activeOnly=true');
        if (res.ok) {
          const docTypes = await res.json();
          this._cachedDriverDocTypeLookups = docTypes || [];
          const compTypeSelect = document.getElementById('comp-type');
          if (compTypeSelect && docTypes && docTypes.length > 0) {
            compTypeSelect.innerHTML = '<option value="" disabled selected>-- Select Document Type --</option>' +
              docTypes.map(d => `<option value="${d.displayName}">${d.displayName}</option>`).join('');
          }
        }
      } catch (e) {
        console.error('Failed to load driver document types:', e);
      }

      const compTypeSelect = document.getElementById('comp-type');
      if (compTypeSelect) {
        compTypeSelect.value = '';
        compTypeSelect.onchange = () => this.updateComplianceFieldsHelp();
      }
      this.updateComplianceFieldsHelp();

      this.openModal('modal-compliance');
    },

    openEditComplianceModal: async function (complianceId) {
      document.getElementById('form-compliance').reset();
      const drvId = this.currentDriverDetailId;
      if (!drvId) return;

      const record = (this._currentDriverCompliance || []).find(c => c.id === complianceId);
      if (!record) {
        alert('Document record not found.');
        return;
      }

      document.getElementById('comp-id').value = record.id;
      document.getElementById('comp-driver-id').value = drvId;
      const titleEl = document.getElementById('modal-compliance-title');
      if (titleEl) titleEl.textContent = 'Edit Driver Document';
      const saveBtn = document.getElementById('btn-save-compliance');
      if (saveBtn) saveBtn.textContent = 'Update Document';
      const fileHelp = document.getElementById('comp-file-help');
      if (fileHelp) fileHelp.style.display = 'block';
      const fileInput = document.getElementById('comp-file');
      if (fileInput) fileInput.required = !record.documentUrl;
      const fileStar = document.getElementById('comp-file-required-star');
      if (fileStar) fileStar.style.display = record.documentUrl ? 'none' : 'inline';

      try {
        const res = await fetch('/api/lookups/DriverDocumentType?activeOnly=true');
        if (res.ok) {
          const docTypes = await res.json();
          this._cachedDriverDocTypeLookups = docTypes || [];
          const compTypeSelect = document.getElementById('comp-type');
          if (compTypeSelect && docTypes && docTypes.length > 0) {
            compTypeSelect.innerHTML = '<option value="" disabled>-- Select Document Type --</option>' +
              docTypes.map(d => `<option value="${d.displayName}">${d.displayName}</option>`).join('');
          }
        }
      } catch (e) {
        console.error('Failed to load driver document types:', e);
      }

      const compTypeSelect = document.getElementById('comp-type');
      if (compTypeSelect) {
        // If type is not in lookup options yet, add it
        const exists = Array.from(compTypeSelect.options).some(o => o.value === record.documentType);
        if (!exists && record.documentType) {
          const opt = document.createElement('option');
          opt.value = record.documentType;
          opt.textContent = record.documentType;
          compTypeSelect.appendChild(opt);
        }
        compTypeSelect.value = record.documentType;
        compTypeSelect.onchange = () => this.updateComplianceFieldsHelp();
      }

      const refInput = document.getElementById('comp-ref');
      if (refInput) refInput.value = record.referenceNumber || '';

      const expiryInput = document.getElementById('comp-expiry');
      if (expiryInput) {
        expiryInput.value = record.expiryDate ? record.expiryDate.substring(0, 10) : '';
      }

      const statusSelect = document.getElementById('comp-status');
      if (statusSelect) statusSelect.value = record.status || 'Active';

      const notesInput = document.getElementById('comp-notes');
      if (notesInput) notesInput.value = record.notes || '';

      const fileContainer = document.getElementById('comp-file-current');
      if (fileContainer) {
        if (record.documentUrl) {
          const rawName = record.documentUrl.substring(record.documentUrl.lastIndexOf('/') + 1);
          const ext = rawName.includes('.') ? rawName.substring(rawName.lastIndexOf('.') + 1).toUpperCase() : 'FILE';
          const driverName = (document.getElementById('dd-title-name')?.textContent || 'Driver').trim();
          fileContainer.innerHTML = `
            <div style="display:flex; align-items:center; justify-content:space-between; gap:10px; padding:8px 12px; background:rgba(var(--primary-rgb),0.08); border-radius:6px; border:1px solid rgba(var(--primary-rgb),0.25);">
              <div style="display:flex; align-items:center; gap:8px; overflow:hidden;">
                <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" style="color:var(--color-primary); flex-shrink:0;">
                  <path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"></path>
                  <polyline points="14 2 14 8 20 8"></polyline>
                  <line x1="16" y1="13" x2="8" y2="13"></line>
                  <line x1="16" y1="17" x2="8" y2="17"></line>
                </svg>
                <div style="overflow:hidden;">
                  <div style="font-size:0.85rem; font-weight:600; color:var(--text-main); text-overflow:ellipsis; overflow:hidden; white-space:nowrap;">${record.documentType} (${ext})</div>
                  <div style="font-size:0.75rem; color:var(--text-muted); text-overflow:ellipsis; overflow:hidden; white-space:nowrap;">${rawName}</div>
                </div>
              </div>
              <button type="button" class="btn btn-secondary" style="padding:3px 10px; font-size:0.75rem; flex-shrink:0;" onclick="FleetLedger.previewDocument('${record.documentUrl}', '${record.documentType.replace(/'/g, "\\'")}', '${driverName.replace(/'/g, "\\'")}')">
                Preview / View
              </button>
            </div>
          `;
        } else {
          fileContainer.innerHTML = '<div style="padding:6px 10px; background:var(--bg-input); border-radius:6px; border:1px dashed var(--border-color); font-size:0.82rem; color:var(--text-muted);">No scan copy currently uploaded.</div>';
        }
      }

      this.updateComplianceFieldsHelp();
      this.openModal('modal-compliance');
    },

    deleteCompliance: async function (complianceId) {
      const drvId = this.currentDriverDetailId;
      if (!drvId) return;

      const record = (this._currentDriverCompliance || []).find(c => c.id === complianceId);
      const docName = record ? (record.documentType + (record.referenceNumber ? ` (${record.referenceNumber})` : '')) : 'this document';

      if (!confirm(`Are you sure you want to permanently delete ${docName}? This action cannot be undone.`)) {
        return;
      }

      try {
        const res = await fetch(`/api/drivers/${drvId}/compliance/${complianceId}`, {
          method: 'DELETE'
        });
        if (!res.ok) {
          const err = await res.json().catch(() => ({}));
          throw new Error(err.message || 'Failed to delete driver document');
        }
        if (typeof this.showToast === 'function') {
          this.showToast('Driver document deleted successfully.', 'success');
        } else {
          alert('Driver document deleted successfully.');
        }
        await this.viewDriverDetails(drvId, 'compliance');
        this._dashboardCache = {};
        this._lastRenderedSignatures = {};
        this.loadDashboard(null, { silent: true, force: true });
      } catch (err) {
        alert(err.message);
      }
    },

    updateComplianceFieldsHelp: function () {
      const type = document.getElementById('comp-type')?.value || '';
      const refLabel = document.getElementById('comp-ref-label');
      const refInput = document.getElementById('comp-ref');
      const expiryLabel = document.getElementById('comp-expiry-label');
      const expiryInput = document.getElementById('comp-expiry');
      if (!refInput) return;

      const lower = type.toLowerCase();
      // Check configured metadataJson first, then fallback to name heuristic
      let configuredPermanent = null;
      const matchedLookup = (this._cachedDriverDocTypeLookups || []).find(
        d => (d.displayName || '').toLowerCase() === lower || (d.code || '').toLowerCase() === lower
      );
      if (matchedLookup && matchedLookup.metadataJson) {
        try {
          const meta = JSON.parse(matchedLookup.metadataJson);
          if (meta.requiresExpiry === false) configuredPermanent = true;
          else if (meta.requiresExpiry === true) configuredPermanent = false;
        } catch (_) { }
      }
      const isPermanent = configuredPermanent !== null
        ? configuredPermanent
        : (lower.includes('national id') || lower.includes('id copy') || lower.includes('birth') || lower.includes('contract') || lower.includes('agreement'));

      if (expiryLabel && expiryInput) {
        if (isPermanent) {
          expiryLabel.innerHTML = 'Expiry Date <span style="font-size:0.78rem; font-weight:normal; color:var(--text-muted);">(Optional / Permanent)</span>';
          expiryInput.required = false;
        } else {
          expiryLabel.innerHTML = 'Expiry Date <span class="text-danger">*</span>';
          expiryInput.required = true;
        }
      }

      if (!type) {
        if (refLabel) refLabel.innerHTML = 'Reference / Badge / Doc No. <span class="text-danger">*</span>';
        refInput.placeholder = 'e.g. DL / Badge / Certificate / ID Number';
      } else if (lower.includes('license') || lower.includes('dl')) {
        if (refLabel) refLabel.innerHTML = 'Driving License Number <span class="text-danger">*</span>';
        refInput.placeholder = 'e.g. DL-12345678';
      } else if (lower.includes('badge') || lower.includes('psv')) {
        if (refLabel) refLabel.innerHTML = 'PSV Badge Number <span class="text-danger">*</span>';
        refInput.placeholder = 'e.g. PSV-88219';
      } else if (lower.includes('good conduct') || lower.includes('clearance')) {
        if (refLabel) refLabel.innerHTML = 'Certificate / Clearance Ref <span class="text-danger">*</span>';
        refInput.placeholder = 'e.g. PCC-90214';
      } else if (lower.includes('id copy') || lower.includes('national id')) {
        if (refLabel) refLabel.innerHTML = 'National ID Number <span class="text-danger">*</span>';
        refInput.placeholder = 'e.g. 12345678';
      } else {
        if (refLabel) refLabel.innerHTML = 'Reference / Document Number <span class="text-danger">*</span>';
        refInput.placeholder = 'Enter reference or document number';
      }
    },

    saveCompliance: async function (e) {
      e.preventDefault();
      const driverId = document.getElementById('comp-driver-id').value;
      const compId = document.getElementById('comp-id').value;
      const isEdit = Boolean(compId);

      const docType = document.getElementById('comp-type').value;
      if (!docType) {
        alert('Please select a document type.');
        document.getElementById('comp-type')?.focus();
        return;
      }

      const refNo = document.getElementById('comp-ref').value.trim();
      if (!refNo) {
        alert('Please provide a Reference / Badge / Document Number.');
        document.getElementById('comp-ref')?.focus();
        return;
      }

      const lowerType = docType.toLowerCase();
      let configuredPermanent = null;
      const matchedLookup = (this._cachedDriverDocTypeLookups || []).find(
        d => (d.displayName || '').toLowerCase() === lowerType || (d.code || '').toLowerCase() === lowerType
      );
      if (matchedLookup && matchedLookup.metadataJson) {
        try {
          const meta = JSON.parse(matchedLookup.metadataJson);
          if (meta.requiresExpiry === false) configuredPermanent = true;
          else if (meta.requiresExpiry === true) configuredPermanent = false;
        } catch (_) { }
      }
      const isPermanent = configuredPermanent !== null
        ? configuredPermanent
        : (lowerType.includes('national id') || lowerType.includes('id copy') || lowerType.includes('birth') || lowerType.includes('contract') || lowerType.includes('agreement'));
      const expiryDate = document.getElementById('comp-expiry').value;
      if (!isPermanent && !expiryDate) {
        alert(`Expiry Date is mandatory for ${docType}. Please select a valid expiry date.`);
        document.getElementById('comp-expiry')?.focus();
        return;
      }

      const fileInput = document.getElementById('comp-file');
      const existingRecord = isEdit ? (this._currentDriverCompliance || []).find(c => c.id === parseInt(compId)) : null;
      const hasExistingFile = Boolean(existingRecord && existingRecord.documentUrl);

      if (!isEdit && (!fileInput || !fileInput.files || fileInput.files.length === 0)) {
        alert('Please select a document file (Image or PDF) to upload.');
        fileInput?.focus();
        return;
      }
      if (isEdit && !hasExistingFile && (!fileInput || !fileInput.files || fileInput.files.length === 0)) {
        alert('Please select a document file (Image or PDF) to attach.');
        fileInput?.focus();
        return;
      }

      const formData = new FormData();
      formData.append('documentType', docType);
      formData.append('referenceNumber', refNo);
      formData.append('expiryDate', expiryDate);
      formData.append('status', document.getElementById('comp-status').value);
      formData.append('notes', document.getElementById('comp-notes').value.trim());

      if (fileInput && fileInput.files.length > 0) {
        formData.append('documentFile', fileInput.files[0]);
      }

      const url = isEdit ? `/api/drivers/${driverId}/compliance/${compId}` : `/api/drivers/${driverId}/compliance`;
      const method = isEdit ? 'PUT' : 'POST';

      try {
        const res = await fetch(url, {
          method: method,
          body: formData
        });
        if (!res.ok) {
          const err = await res.json().catch(() => ({}));
          throw new Error(err.message || `Failed to ${isEdit ? 'update' : 'add'} compliance record`);
        }
        this.closeModals();
        if (typeof this.showToast === 'function') {
          this.showToast(`Driver document ${isEdit ? 'updated' : 'added'} successfully.`, 'success');
        }
        // Refresh the driver details tab staying on compliance tab
        await this.viewDriverDetails(driverId, 'compliance');
        this._dashboardCache = {};
        this._lastRenderedSignatures = {};
        this.loadDashboard(null, { silent: true, force: true });
      } catch (err) {
        alert(err.message);
      }
    },

    deleteAlias: async function (id, name) {
      const promptText = name
        ? `Remove recognized depositor alias "${name}"? Future bank & M-Pesa transactions under this name will require manual reconciliation.`
        : 'Remove this recognized depositor alias? Future transactions under this name will require manual review.';
      if (!confirm(promptText)) return;
      try {
        const res = await fetch(`/api/drivers/aliases/${id}`, { method: 'DELETE' });
        if (!res.ok) {
          const err = await res.json();
          throw new Error(err.message || 'Failed to delete alias');
        }
        if (typeof this.showToast === 'function') {
          this.showToast('Depositor alias removed.', 'success');
        }
        if (this.currentDriverDetailId) {
          await this.viewDriverDetails(this.currentDriverDetailId, 'aliases');
        }
      } catch (err) {
        alert(err.message);
      }
    },



    // 5. Route Handlers
    openNewRouteModal: function () {
      const form = document.getElementById('form-route');
      if (form) form.reset();
      const targetInput = document.getElementById('route-target');
      if (targetInput) targetInput.value = 0;
      this.openModal('modal-route');
    },

    saveRoute: async function (e) {
      e.preventDefault();
      const targetInput = document.getElementById('route-target');
      const payload = {
        routeName: document.getElementById('route-name').value.trim(),
        startingPoint: document.getElementById('route-start').value.trim(),
        destination: document.getElementById('route-dest').value.trim(),
        sacco: null,
        standardDailyTarget: targetInput ? (parseFloat(targetInput.value) || 0) : 0
      };

      try {
        const res = await fetch('/api/routes', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload)
        });
        if (!res.ok) {
          const err = await res.json();
          throw new Error(err.message || 'Failed to save route');
        }
        this.closeModals();
        this.loadRoutes();
      } catch (err) {
        alert(err.message);
      }
    },

    // 6. Expense Handlers (Standardized shared launcher)
    openExpenseModal: async function (optionsOrVehicleId = null) {
      const opts = (optionsOrVehicleId && typeof optionsOrVehicleId === 'object')
        ? optionsOrVehicleId
        : {
          vehicleId: optionsOrVehicleId ?? null,
          scope: optionsOrVehicleId ? 'Vehicle' : 'General',
          lockVehicle: false
        };
      const preselectedVehicleId = opts.vehicleId ?? null;
      const rawScope = opts.scope || (preselectedVehicleId ? 'Vehicle' : 'FleetGeneral');
      const requestedScope = rawScope === 'General' ? 'FleetGeneral' : rawScope;
      const lockVehicle = !!opts.lockVehicle && !!preselectedVehicleId;

      try {
        const [vehRes, catRes] = await Promise.all([
          fetch('/api/vehicles'),
          fetch('/api/lookups/ExpenseCategory?activeOnly=true')
        ]);
        const vehicles = await vehRes.json();
        this._expenseActiveVehicles = (Array.isArray(vehicles) ? vehicles : []).filter(v => v.status === 'Active' || v.status === 1);
        const sel = document.getElementById('exp-veh-select');
        sel.innerHTML = '<option value="">-- Select Vehicle --</option>' +
          (Array.isArray(vehicles) ? vehicles : []).map(v => `<option value="${v.id}">${this.escapeHtml(v.registrationNumber)}</option>`).join('');

        const catSelect = document.getElementById('exp-category');
        if (catSelect && catRes.ok) {
          const categories = await catRes.json();
          this._cachedExpenseCategories = categories || [];
          if (categories && categories.length > 0) {
            catSelect.innerHTML = '<option value="" disabled selected>-- Select Expense Category --</option>' +
              categories.map(c => `<option value="${this.escapeHtml(c.code)}">${this.escapeHtml(c.displayName)}</option>`).join('');
          }
        }

        this._expensePreselectedVehicleId = preselectedVehicleId;
        this._expenseLockedVehicleId = lockVehicle ? preselectedVehicleId : null;
        const form = document.getElementById('form-expense');
        if (form) form.reset();

        this.renderExpenseSplitVehicles();
        const lockBadge = document.getElementById('exp-veh-lock-badge');
        if (sel) {
          sel.value = preselectedVehicleId ? String(preselectedVehicleId) : '';
          sel.disabled = lockVehicle;
          sel.style.borderColor = lockVehicle ? 'var(--color-primary)' : '';
        }
        if (lockBadge) {
          lockBadge.style.display = lockVehicle ? 'inline-block' : 'none';
        }
        document.querySelectorAll('#exp-scope-selector [data-exp-scope]').forEach(btn => {
          btn.disabled = lockVehicle && btn.getAttribute('data-exp-scope') !== 'Vehicle';
        });
        this.setExpenseModalScope(preselectedVehicleId ? 'Vehicle' : requestedScope);

        if (catSelect) catSelect.value = '';
        document.getElementById('exp-date').value = new Date().toISOString().substring(0, 10);
        this.handleExpenseCategoryChange();
        this.openModal('modal-expense');
        setTimeout(() => document.getElementById('exp-amount')?.focus(), 120);

        // Auto-calculate amount if fuel litres and price are entered
        const litresInput = document.getElementById('exp-litres');
        const priceInput = document.getElementById('exp-price-litre');
        const amountInput = document.getElementById('exp-amount');
        const updateFuelTotal = () => {
          const l = parseFloat(litresInput?.value);
          const p = parseFloat(priceInput?.value);
          if (!isNaN(l) && !isNaN(p) && l > 0 && p > 0 && amountInput) {
            amountInput.value = (l * p).toFixed(2);
            this.updateExpenseSplitPreview();
          }
        };
        if (litresInput) litresInput.oninput = updateFuelTotal;
        if (priceInput) priceInput.oninput = updateFuelTotal;
      } catch (err) {
        alert('Could not open expense form: ' + err.message);
      }
    },

    setExpenseModalScope: function (mode) {
      const normalized = mode === 'Vehicle' ? 'Vehicle' : (mode === 'Split' ? 'Split' : 'FleetGeneral');
      const hidden = document.getElementById('exp-scope-mode');
      if (hidden) hidden.value = normalized;

      document.querySelectorAll('#exp-scope-selector [data-exp-scope]').forEach(btn => {
        const active = btn.getAttribute('data-exp-scope') === normalized;
        btn.className = `btn btn-sm ${active ? 'btn-primary' : 'btn-secondary'}`;
      });

      const presetsBox = document.getElementById('exp-general-presets');
      const splitPanel = document.getElementById('exp-split-panel');
      const vehGroup = document.getElementById('exp-vehicle-group');
      const odoGroup = document.getElementById('exp-odometer-group');
      const renewBox = document.getElementById('exp-compliance-renew-box');
      const hintBox = document.getElementById('exp-maint-redirect-hint');
      const vehSel = document.getElementById('exp-veh-select');

      if (presetsBox) presetsBox.style.display = (normalized === 'FleetGeneral' || normalized === 'Split') ? 'block' : 'none';
      if (splitPanel) splitPanel.style.display = normalized === 'Split' ? 'block' : 'none';
      if (vehGroup) vehGroup.style.display = normalized === 'Vehicle' ? 'block' : 'none';
      if (odoGroup) odoGroup.style.display = normalized === 'Vehicle' ? 'block' : 'none';
      if (renewBox) renewBox.style.display = normalized === 'Vehicle' ? 'grid' : 'none';
      if (hintBox) hintBox.style.display = normalized === 'Vehicle' ? 'flex' : 'none';
      if (vehSel) vehSel.required = (normalized === 'Vehicle');

      if (normalized === 'Split') {
        this.updateExpenseSplitPreview();
      }
    },

    selectExpensePreset: function (catCode) {
      const catSel = document.getElementById('exp-category');
      if (!catSel) return;
      if (!Array.from(catSel.options).some(o => o.value === catCode)) {
        const opt = document.createElement('option');
        opt.value = catCode;
        opt.textContent = catCode;
        catSel.appendChild(opt);
      }
      catSel.value = catCode;
      this.handleExpenseCategoryChange();
    },

    renderExpenseSplitVehicles: function () {
      const container = document.getElementById('exp-split-vehicles-list');
      if (!container) return;
      const list = Array.isArray(this._expenseActiveVehicles) ? this._expenseActiveVehicles : [];
      if (list.length === 0) {
        container.innerHTML = '<div style="font-size:0.8rem; color:var(--text-muted);">No active vehicles available for split allocation.</div>';
        return;
      }
      container.innerHTML = list.map(v => `
        <div style="display:flex; align-items:center; justify-content:space-between; gap:8px; padding:4px 8px; border-radius:4px; background:var(--bg-card); border:1px solid var(--border-color);">
          <label style="display:inline-flex; align-items:center; gap:7px; margin:0; cursor:pointer; font-size:0.82rem; font-weight:600;">
            <input type="checkbox" class="exp-split-veh-chk" value="${v.id}" checked onchange="FleetLedger.updateExpenseSplitPreview()">
            <span>${this.escapeHtml(v.registrationNumber)}</span>
          </label>
          <input type="number" class="form-control exp-split-veh-amt" data-veh-id="${v.id}" step="0.01" min="0" style="width:120px; padding:3px 6px; font-size:0.8rem; text-align:right;" readonly oninput="FleetLedger.updateExpenseSplitPreview()">
        </div>
      `).join('');
      this.updateExpenseSplitPreview();
    },

    toggleAllSplitVehicles: function (checked) {
      document.querySelectorAll('.exp-split-veh-chk').forEach(chk => { chk.checked = !!checked; });
      this.updateExpenseSplitPreview();
    },

    updateExpenseSplitPreview: function () {
      const mode = document.querySelector('input[name="exp-split-mode"]:checked')?.value || 'Equal';
      const total = parseFloat(document.getElementById('exp-amount')?.value || '0') || 0;
      const chks = Array.from(document.querySelectorAll('.exp-split-veh-chk'));
      const selectedIds = chks.filter(c => c.checked).map(c => c.value);
      const summaryEl = document.getElementById('exp-split-summary');

      const totalCents = Math.round(total * 100);
      const count = selectedIds.length;
      const baseCents = count > 0 ? Math.floor(totalCents / count) : 0;
      const remCents = count > 0 ? (totalCents % count) : 0;

      let customSum = 0;
      let selIdx = 0;
      chks.forEach(c => {
        const amtInput = document.querySelector(`.exp-split-veh-amt[data-veh-id="${c.value}"]`);
        if (!amtInput) return;
        if (!c.checked) {
          amtInput.value = '';
          amtInput.readOnly = true;
          amtInput.disabled = true;
          return;
        }
        amtInput.disabled = false;
        if (mode === 'Equal') {
          amtInput.readOnly = true;
          const cents = baseCents + (selIdx < remCents ? 1 : 0);
          amtInput.value = total > 0 ? (cents / 100).toFixed(2) : '0.00';
          customSum += cents / 100;
        } else {
          amtInput.readOnly = false;
          if (!amtInput.value && total > 0) {
            const cents = baseCents + (selIdx < remCents ? 1 : 0);
            amtInput.value = (cents / 100).toFixed(2);
          }
          customSum += parseFloat(amtInput.value || '0') || 0;
        }
        selIdx++;
      });

      if (summaryEl) {
        if (count === 0) {
          summaryEl.textContent = 'Select at least one active vehicle to split this expense.';
          summaryEl.style.color = '#EF4444';
        } else if (total <= 0) {
          summaryEl.textContent = `${count} active vehicle(s) selected. Enter receipt Amount (KES) below.`;
          summaryEl.style.color = 'var(--text-muted)';
        } else if (Math.abs(customSum - total) <= 0.005) {
          summaryEl.textContent = `Allocated KES ${customSum.toFixed(2)} across ${count} vehicle(s) — matches receipt total exactly.`;
          summaryEl.style.color = '#10B981';
        } else {
          summaryEl.textContent = `Allocated KES ${customSum.toFixed(2)} vs Receipt KES ${total.toFixed(2)} (difference: KES ${(total - customSum).toFixed(2)}).`;
          summaryEl.style.color = '#EF4444';
        }
      }
    },

    switchExpenseToMaintenanceModal: function () {
      const vehVal = this._expenseLockedVehicleId || document.getElementById('exp-veh-select')?.value || this.currentVehicleDetailId || null;
      const lockVehicle = !!this._expenseLockedVehicleId;
      this.closeModals();
      return this.openServiceDowntimeModal({
        vehicleId: vehVal ? parseInt(vehVal, 10) : null,
        mode: 'Maintenance',
        lockVehicle
      });
    },

    handleExpenseCategoryChange: function () {
      const cat = document.getElementById('exp-category')?.value;
      const fuelBox = document.getElementById('exp-fuel-fields');
      if (fuelBox) {
        fuelBox.style.display = (cat === 'Fuel') ? 'grid' : 'none';
      }

      // Apply defaultScope from ExpenseCategory lookup metadata when vehicle was not explicitly preselected
      if (cat && !this._expensePreselectedVehicleId && Array.isArray(this._cachedExpenseCategories)) {
        const matched = this._cachedExpenseCategories.find(c => c.code === cat);
        if (matched && matched.metadataJson) {
          try {
            const meta = JSON.parse(matched.metadataJson);
            const vehSel = document.getElementById('exp-veh-select');
            if (vehSel && meta.defaultScope === 'FleetGeneral') {
              vehSel.value = '';
            }
          } catch (_) { }
        }
      }
    },

    saveExpense: async function (e) {
      e.preventDefault();
      const scopeMode = document.getElementById('exp-scope-mode')?.value || 'FleetGeneral';
      const vehVal = this._expenseLockedVehicleId ? String(this._expenseLockedVehicleId) : (document.getElementById('exp-veh-select')?.value || '');
      const cat = document.getElementById('exp-category').value;
      if (!cat) {
        alert('Please select an expense category.');
        document.getElementById('exp-category')?.focus();
        return;
      }
      const matchedCat = (this._cachedExpenseCategories || []).find(c => c.code === cat);
      const catDisplayName = matchedCat?.displayName || cat;
      const amount = parseFloat(document.getElementById('exp-amount').value);
      const date = document.getElementById('exp-date').value;
      const rawDesc = document.getElementById('exp-desc').value.trim();
      const standardExpEnums = [
        'Fuel', 'Repairs', 'Maintenance', 'Tyres', 'Insurance', 'Inspection', 'Licence',
        'Parking', 'Cleaning', 'SpareParts', 'SaccoFee', 'LoanAmortization', 'AdminOverhead',
        'Other', 'PoliceBribe', 'ImpoundRelease', 'DriverAllowance', 'CarWash',
        'SaccoLeviesAndFees', 'PermitsAndLicenses', 'RentAndUtilities', 'AdminAndDispatchPayroll',
        'BankAndMobileMoneyFees', 'OfficeAndSharedSupplies', 'ProfessionalAndLegal'
      ];
      const isCustomCat = !standardExpEnums.includes(cat);
      const desc = isCustomCat
        ? (rawDesc ? `[${catDisplayName}] ${rawDesc}` : `${catDisplayName} expense`)
        : (rawDesc || `${catDisplayName} expense`);
      const receipt = document.getElementById('exp-receipt').value.trim();
      const supplier = document.getElementById('exp-supplier').value.trim();
      const paymentMethod = document.getElementById('exp-payment-method')?.value || 'Cash';

      try {
        if (scopeMode === 'Split') {
          const splitMode = document.querySelector('input[name="exp-split-mode"]:checked')?.value || 'Equal';
          const selectedChks = Array.from(document.querySelectorAll('.exp-split-veh-chk:checked'));
          if (selectedChks.length === 0) {
            alert('Please select at least one active vehicle to split this expense across.');
            return;
          }
          const allocations = selectedChks.map(c => {
            const amtEl = document.querySelector(`.exp-split-veh-amt[data-veh-id="${c.value}"]`);
            return {
              vehicleId: parseInt(c.value, 10),
              customAmount: splitMode === 'Custom' ? (parseFloat(amtEl?.value || '0') || 0) : null
            };
          });
          const res = await fetch('/api/expenses/split', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({
              category: isCustomCat ? 'Other' : cat,
              totalAmount: amount,
              expenseDate: new Date(date).toISOString(),
              description: desc,
              allocations,
              splitMode,
              paymentMethod,
              supplier: supplier || null,
              receiptPath: receipt || null
            })
          });
          const data = await res.json().catch(() => ({}));
          if (!res.ok) throw new Error(data.message || 'Failed to record split expense');
          this.showToast(`Split expense recorded across ${data.vehicleCount} vehicle(s) [${data.allocationGroupId}].`, 'success');
        } else {
          if (scopeMode === 'Vehicle' && !vehVal) {
            alert('Please select a vehicle for a vehicle-specific expense.');
            document.getElementById('exp-veh-select')?.focus();
            return;
          }
          const litres = parseFloat(document.getElementById('exp-litres').value) || null;
          const priceLitre = parseFloat(document.getElementById('exp-price-litre').value) || null;
          const odometerVal = parseInt(document.getElementById('exp-odometer')?.value || '', 10);

          const payload = {
            scope: scopeMode === 'Vehicle' ? 'Vehicle' : 'FleetGeneral',
            vehicleId: scopeMode === 'Vehicle' ? parseInt(vehVal, 10) : null,
            category: isCustomCat ? 'Other' : cat,
            amount: amount,
            expenseDate: new Date(date).toISOString(),
            description: desc,
            receiptPath: receipt || null,
            supplier: supplier || null,
            paymentMethod,
            odometerReading: (scopeMode === 'Vehicle' && !Number.isNaN(odometerVal) && odometerVal > 0) ? odometerVal : null,
            fuelLitres: cat === 'Fuel' ? litres : null,
            pricePerLitre: cat === 'Fuel' ? priceLitre : null,
            renewsDocumentType: scopeMode === 'Vehicle' ? (document.getElementById('exp-renews-doc')?.value || null) : null,
            newExpiryDate: scopeMode === 'Vehicle' ? (document.getElementById('exp-new-expiry')?.value || null) : null
          };

          const res = await fetch('/api/expenses', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify(payload)
          });
          if (!res.ok) {
            const err = await res.json().catch(() => ({}));
            throw new Error(err.message || 'Failed to record expense');
          }
        }
        this.closeModals();
        this._expenseLockedVehicleId = null;
        this._dashboardCache = { all: null, today: null, week: null, month: null, custom: null };
        await this.loadExpenses();
        if (this.activeSection === 'dashboard') {
          await this.loadDashboard();
        }
        const vdView = document.getElementById('view-vehicle-details');
        if (this.currentVehicleDetailId && vdView && vdView.style.display !== 'none') {
          await this.viewVehicleDetails(this.currentVehicleDetailId, this.currentVehicleActiveTab || 'expenses');
        }
      } catch (err) {
        alert(err.message);
      }
    },

    // 7. Unified Maintenance & Downtime Modal Handlers (Standardized shared launcher)
    openServiceDowntimeModal: function (optionsOrVehicleId = null) {
      const opts = (optionsOrVehicleId && typeof optionsOrVehicleId === 'object')
        ? optionsOrVehicleId
        : {
          vehicleId: optionsOrVehicleId ?? null,
          mode: 'Repair',
          lockVehicle: false,
          recordId: null
        };
      const rawMode = String(opts.mode || 'Repair').toLowerCase();
      const mode = (rawMode === 'downtime' || rawMode === 'offroad' || rawMode === 'off-road') ? 'downtime' : 'maintenance';
      return this.openUnifiedServiceModal(
        opts.vehicleId ?? null,
        opts.recordId ?? opts.editRecordId ?? null,
        mode,
        !!opts.lockVehicle
      );
    },

    openUnifiedServiceModal: async function (preselectedVehicleId = null, editRecordId = null, recordType = 'maintenance', lockVehicle = false) {
      const normalizedType = String(recordType || 'maintenance').toLowerCase() === 'downtime' ? 'downtime' : 'maintenance';
      try {
        const requests = [
          fetch('/api/vehicles'),
          fetch('/api/lookups/MaintenanceType?activeOnly=true'),
          fetch('/api/lookups/VehicleOccurrenceType?activeOnly=true')
        ];
        if (editRecordId) {
          requests.push(fetch(normalizedType === 'downtime'
            ? `/api/maintenance/downtime/${editRecordId}`
            : `/api/maintenance/${editRecordId}`));
        }
        const [vehRes, typeRes, occRes, recRes] = await Promise.all(requests);
        const vehicles = await vehRes.json();
        this._cachedMaintenanceVehicles = vehicles || [];
        const sel = document.getElementById('maint-veh-select');
        sel.innerHTML = vehicles.map(v => `<option value="${v.id}">${this.escapeHtml(v.registrationNumber)} (Odo: ${(v.currentMileage || 0).toLocaleString()} km)</option>`).join('');

        const typeSelect = document.getElementById('maint-type');
        const repairsOptGroup = document.getElementById('maint-type-group-repairs');
        const downtimeOptGroup = document.getElementById('maint-type-group-downtime');
        if (typeRes.ok) {
          const mTypes = await typeRes.json();
          this._cachedMaintenanceTypes = mTypes || [];
          if (mTypes && mTypes.length > 0 && repairsOptGroup) {
            repairsOptGroup.innerHTML = mTypes.map(t => `<option value="${this.escapeHtml(t.code)}">${this.escapeHtml(t.displayName)}</option>`).join('');
          }
        }
        if (occRes && occRes.ok) {
          const oTypes = await occRes.json();
          this._cachedOccurrenceTypeLookups = oTypes || [];
          if (oTypes && oTypes.length > 0 && downtimeOptGroup) {
            downtimeOptGroup.innerHTML = oTypes.map(t => `<option value="downtime:${this.escapeHtml(t.code)}">${this.escapeHtml(t.displayName)}</option>`).join('');
          }
        }

        const form = document.getElementById('form-maintenance');
        if (form) form.reset();

        const editRec = (editRecordId && recRes && recRes.ok) ? await recRes.json() : null;
        const idEl = document.getElementById('maint-id');
        const recTypeEl = document.getElementById('unified-record-type');
        const titleEl = document.getElementById('maint-modal-title');
        const submitBtn = document.getElementById('maint-submit-btn');
        const editExpNote = document.getElementById('maint-edit-expense-note');

        if (editRec) {
          const isDtEdit = normalizedType === 'downtime' && String(editRec.recordType || '').toLowerCase() === 'downtime';
          if (recTypeEl) recTypeEl.value = isDtEdit ? 'downtime' : 'maintenance';
          if (idEl) idEl.value = String(editRec.id);
          if (sel) { sel.value = String(editRec.vehicleId); sel.disabled = true; }

          if (isDtEdit) {
            if (titleEl) titleEl.textContent = `Edit Service / Downtime #${editRec.id} — ${editRec.vehicleRegistration}`;
            if (submitBtn) submitBtn.textContent = 'Save Changes';
            if (editExpNote) editExpNote.style.display = 'none';
            if (typeSelect) {
              const dtVal = `downtime:${editRec.rawCategory || editRec.categoryLabel || 'Breakdown'}`;
              if (!Array.from(typeSelect.options).some(o => o.value === dtVal)) {
                const opt = document.createElement('option');
                opt.value = dtVal;
                opt.textContent = editRec.categoryLabel || editRec.rawCategory || 'Downtime';
                typeSelect.appendChild(opt);
              }
              typeSelect.value = dtVal;
            }
            document.getElementById('maint-date').value = (editRec.date || '').substring(0, 10);
            document.getElementById('maint-status').value = editRec.status === 'Resolved' ? 'Completed' : 'InProgress';
            document.getElementById('maint-desc').value = editRec.description || '';
            document.getElementById('maint-notes').value = editRec.notes || '';
            document.getElementById('maint-cost').value = '0';
            document.getElementById('maint-also-expense').checked = true;

            const dtImpact = editRec.shiftImpactMode === 'PartialShiftReducedTarget' ? 'PartialShiftReducedTarget' : 'FullShiftExempt';
            document.querySelectorAll('input[name="maint-shift-impact"]').forEach(r => { r.checked = (r.value === dtImpact); });
            document.getElementById('maint-impact-start').value = (editRec.date || '').substring(0, 10);
            document.getElementById('maint-impact-end').value = (editRec.endDate || editRec.date || '').substring(0, 10);
            document.getElementById('maint-adjusted-target').value = editRec.adjustedExpectedAmount != null ? String(editRec.adjustedExpectedAmount) : '';
            this.onMaintenanceVehicleChange(false);
            this.onMaintenanceShiftImpactChange(dtImpact, true);
          } else {
            if (titleEl) titleEl.textContent = `Edit Service / Downtime #${editRec.id} — ${editRec.vehicleRegistration}`;
            if (submitBtn) submitBtn.textContent = 'Save Changes';
            if (editExpNote) editExpNote.style.display = editRec.expenseId ? 'block' : 'none';
            if (typeSelect) {
              const mTypeVal = editRec.maintenanceType || editRec.rawCategory || 'Other';
              if (!Array.from(typeSelect.options).some(o => o.value === mTypeVal)) {
                const opt = document.createElement('option');
                opt.value = mTypeVal;
                opt.textContent = mTypeVal;
                typeSelect.appendChild(opt);
              }
              typeSelect.value = mTypeVal;
            }
            document.getElementById('maint-date').value = (editRec.serviceDate || editRec.date || '').substring(0, 10);
            document.getElementById('maint-mileage').value = String(editRec.mileage ?? 0);
            document.getElementById('maint-cost').value = String(editRec.cost ?? editRec.costAmount ?? 0);
            document.getElementById('maint-garage').value = editRec.garage || '';
            document.getElementById('maint-status').value = editRec.status || 'Completed';
            document.getElementById('maint-invoice').value = editRec.invoiceNumber || '';
            document.getElementById('maint-next-date').value = editRec.nextServiceDate ? editRec.nextServiceDate.substring(0, 10) : '';
            document.getElementById('maint-next-mileage').value = editRec.nextServiceMileage != null ? String(editRec.nextServiceMileage) : '';
            document.getElementById('maint-desc').value = editRec.description || '';
            document.getElementById('maint-notes').value = editRec.notes || '';
            document.getElementById('maint-also-expense').checked = !!(editRec.expenseId || editRec.expensePosted);

            const impactMode = editRec.shiftImpactMode || 'NoShiftImpact';
            document.querySelectorAll('input[name="maint-shift-impact"]').forEach(r => { r.checked = (r.value === impactMode); });
            document.getElementById('maint-impact-start').value = (editRec.impactStartDate || editRec.serviceDate || editRec.date || '').substring(0, 10);
            document.getElementById('maint-impact-end').value = (editRec.impactEndDate || editRec.impactStartDate || editRec.serviceDate || editRec.date || '').substring(0, 10);
            document.getElementById('maint-adjusted-target').value = editRec.adjustedExpectedAmount != null ? String(editRec.adjustedExpectedAmount) : '';
            this.onMaintenanceVehicleChange(false);
            this.onMaintenanceShiftImpactChange(impactMode, true);
          }
        } else {
          if (idEl) idEl.value = '';
          if (recTypeEl) recTypeEl.value = normalizedType;
          if (titleEl) titleEl.textContent = 'Log Service / Vehicle Downtime';
          if (submitBtn) submitBtn.textContent = 'Save Service / Downtime';
          if (editExpNote) editExpNote.style.display = 'none';
          if (sel) {
            const shouldLock = !!lockVehicle && !!preselectedVehicleId;
            if (preselectedVehicleId) sel.value = String(preselectedVehicleId);
            sel.disabled = shouldLock;
            sel.style.borderColor = shouldLock ? 'var(--color-primary)' : '';
            const maintLockBadge = document.getElementById('maint-veh-lock-badge');
            if (maintLockBadge) maintLockBadge.style.display = shouldLock ? 'inline-block' : 'none';
          }
          const todayStr = new Date().toISOString().substring(0, 10);
          document.getElementById('maint-date').value = todayStr;
          document.getElementById('maint-cost').value = '0';
          document.getElementById('maint-also-expense').checked = true;
          document.getElementById('maint-impact-start').value = todayStr;
          document.getElementById('maint-impact-end').value = todayStr;

          if (normalizedType === 'downtime') {
            if (typeSelect) typeSelect.value = 'downtime:Breakdown';
            document.getElementById('maint-status').value = 'InProgress';
            document.querySelectorAll('input[name="maint-shift-impact"]').forEach(r => { r.checked = (r.value === 'FullShiftExempt'); });
            this.onMaintenanceShiftImpactChange('FullShiftExempt', true);
          } else {
            if (typeSelect) typeSelect.value = '';
            document.getElementById('maint-status').value = 'Completed';
            document.querySelectorAll('input[name="maint-shift-impact"]').forEach(r => { r.checked = (r.value === 'NoShiftImpact'); });
            this.onMaintenanceShiftImpactChange('NoShiftImpact', true);
          }

          this.onMaintenanceVehicleChange(true);
        }

        this.openModal('modal-maintenance');
      } catch (err) {
        this.showToast('Could not open service / downtime form: ' + err.message, 'error');
      }
    },

    onUnifiedEventTypeChange: function () {
      const val = document.getElementById('maint-type')?.value || '';
      const isDowntime = val.startsWith('downtime:');
      const recTypeEl = document.getElementById('unified-record-type');
      if (recTypeEl) recTypeEl.value = isDowntime ? 'downtime' : 'maintenance';

      const isCreating = !document.getElementById('maint-id')?.value;
      if (isCreating && isDowntime) {
        const curImpact = document.querySelector('input[name="maint-shift-impact"]:checked')?.value || 'NoShiftImpact';
        if (curImpact === 'NoShiftImpact') {
          document.querySelectorAll('input[name="maint-shift-impact"]').forEach(r => { r.checked = (r.value === 'FullShiftExempt'); });
          this.onMaintenanceShiftImpactChange('FullShiftExempt', false);
        }
      }
    },

    openMaintenanceModal: function (preselectedVehicleId = null, editRecordId = null) {
      return this.openUnifiedServiceModal(preselectedVehicleId, editRecordId, 'maintenance');
    },

    switchUnifiedModalMode: function (mode) {
      const m = String(mode || 'maintenance').toLowerCase() === 'downtime' ? 'downtime' : 'maintenance';
      const recTypeEl = document.getElementById('unified-record-type');
      const panelMaint = document.getElementById('panel-mode-maintenance');
      const panelDt = document.getElementById('panel-mode-downtime');
      const tabMaint = document.getElementById('tab-mode-maintenance');
      const tabDt = document.getElementById('tab-mode-downtime');

      if (recTypeEl) recTypeEl.value = m;
      if (panelMaint) panelMaint.style.display = m === 'maintenance' ? 'grid' : 'none';
      if (panelDt) panelDt.style.display = m === 'downtime' ? 'grid' : 'none';
      if (tabMaint) tabMaint.className = m === 'maintenance' ? 'btn btn-primary btn-sm' : 'btn btn-secondary btn-sm';
      if (tabDt) tabDt.className = m === 'downtime' ? 'btn btn-primary btn-sm' : 'btn btn-secondary btn-sm';

      const maintReqIds = ['maint-type', 'maint-date', 'maint-mileage', 'maint-garage', 'maint-status', 'maint-desc', 'maint-cost'];
      maintReqIds.forEach(id => {
        const el = document.getElementById(id);
        if (el) el.required = (m === 'maintenance');
      });

      const dtReqIds = ['dt-type', 'dt-status', 'dt-start-date', 'dt-reason'];
      dtReqIds.forEach(id => {
        const el = document.getElementById(id);
        if (el) el.required = (m === 'downtime');
      });

      if (m === 'maintenance') {
        const modeVal = document.querySelector('input[name="maint-shift-impact"]:checked')?.value || 'NoShiftImpact';
        this.onMaintenanceShiftImpactChange(modeVal, true);
      } else {
        const dtImpact = document.querySelector('input[name="dt-shift-impact"]:checked')?.value || 'FullShiftExempt';
        this.onDowntimeShiftImpactChange(dtImpact);
        this.onDowntimeAttachCostToggle(!!document.getElementById('dt-attach-cost')?.checked);
      }
    },

    onDowntimeShiftImpactChange: function (mode) {
      const isActiveMode = (document.getElementById('unified-record-type')?.value || 'maintenance') === 'downtime';
      const adjWrap = document.getElementById('dt-adjusted-target-wrap');
      const adjEl = document.getElementById('dt-adjusted-target');
      const showAdj = mode === 'PartialShiftReducedTarget';
      if (adjWrap) adjWrap.style.display = showAdj ? 'block' : 'none';
      if (adjEl) adjEl.required = isActiveMode && showAdj;
    },

    onDowntimeAttachCostToggle: function (checked) {
      const isActiveMode = (document.getElementById('unified-record-type')?.value || 'maintenance') === 'downtime';
      const box = document.getElementById('dt-cost-fields');
      const costEl = document.getElementById('dt-cost');
      if (box) box.style.display = checked ? 'grid' : 'none';
      if (costEl) costEl.required = isActiveMode && !!checked;
      if (checked) {
        const dtMil = document.getElementById('dt-mileage');
        const maintMil = document.getElementById('maint-mileage');
        if (dtMil && !dtMil.value && maintMil?.value) dtMil.value = maintMil.value;
      }
    },

    onMaintenanceVehicleChange: function (overwriteMileage = true) {
      const vehId = parseInt(document.getElementById('maint-veh-select')?.value);
      const mileageInput = document.getElementById('maint-mileage');
      const dtMileageInput = document.getElementById('dt-mileage');
      const previewEl = document.getElementById('maint-impact-driver-preview');
      const hintEl = document.getElementById('maint-std-target-hint');
      if (!vehId || !Array.isArray(this._cachedMaintenanceVehicles)) return;
      const veh = this._cachedMaintenanceVehicles.find(v => v.id === vehId);
      if (!veh) return;

      if (overwriteMileage && veh.currentMileage !== undefined && veh.currentMileage !== null) {
        if (mileageInput) mileageInput.value = veh.currentMileage;
        if (dtMileageInput) dtMileageInput.value = veh.currentMileage;
      }
      const stdTarget = veh.expectedDailyRemittance || 0;
      const drvName = veh.currentDriverName || 'Unassigned';
      if (previewEl) {
        previewEl.textContent = `Driver: ${drvName} • Standard Daily Target: ${this.fmtMoney(stdTarget)} (${veh.status || 'Active'})`;
      }
      if (hintEl) {
        hintEl.textContent = `Standard Target: ${this.fmtMoney(stdTarget)}`;
      }
      const adjEl = document.getElementById('maint-adjusted-target');
      if (adjEl && !adjEl.value && stdTarget > 0) {
        adjEl.placeholder = `e.g. ${Math.round(stdTarget * 0.5)}`;
      }
      const dtAdjEl = document.getElementById('dt-adjusted-target');
      if (dtAdjEl && !dtAdjEl.value && stdTarget > 0) {
        dtAdjEl.placeholder = `e.g. ${Math.round(stdTarget * 0.5)}`;
      }
    },

    syncMaintenanceDefaultImpactDates: function () {
      const svcDate = document.getElementById('maint-date')?.value;
      const sEl = document.getElementById('maint-impact-start');
      const eEl = document.getElementById('maint-impact-end');
      if (svcDate && sEl && !sEl.value) sEl.value = svcDate;
      if (svcDate && eEl && !eEl.value) eEl.value = svcDate;
    },

    onMaintenanceShiftImpactChange: function (mode, skipStatusAutoAdjust = false) {
      const datesWrap = document.getElementById('maint-impact-dates-wrap');
      const adjWrap = document.getElementById('maint-adjusted-target-wrap');
      const sEl = document.getElementById('maint-impact-start');
      const eEl = document.getElementById('maint-impact-end');
      const adjEl = document.getElementById('maint-adjusted-target');
      const showDates = mode !== 'NoShiftImpact';
      const showAdj = mode === 'PartialShiftReducedTarget';

      if (datesWrap) datesWrap.style.display = showDates ? 'grid' : 'none';
      if (adjWrap) adjWrap.style.display = showAdj ? 'block' : 'none';
      if (sEl) sEl.required = showDates;
      if (eEl) eEl.required = showDates;
      if (adjEl) adjEl.required = showAdj;
      if (showDates) this.syncMaintenanceDefaultImpactDates();

      const isCreating = !document.getElementById('maint-id')?.value;
      const statusEl = document.getElementById('maint-status');
      if (!skipStatusAutoAdjust && isCreating && statusEl) {
        if (mode === 'FullShiftExempt' && statusEl.value === 'Completed') {
          statusEl.value = 'InProgress';
        }
      }
    },

    openMaintenanceModalForIncident: function (incidentId) {
      const inc = (this._cachedUnifiedItems || []).find(i => i.id === incidentId);
      return this.openUnifiedServiceModal(inc ? inc.vehicleId : null, inc ? inc.id : null, inc ? inc.recordType : 'maintenance');
    },

    saveMaintenance: function (e) {
      return this.saveUnifiedServiceDowntime(e);
    },

    saveUnifiedServiceDowntime: async function (e) {
      e.preventDefault();
      const rawType = document.getElementById('maint-type')?.value || '';
      if (!rawType) {
        this.showToast('Please select a repair or downtime type.', 'warning');
        document.getElementById('maint-type')?.focus();
        return;
      }
      const isDowntimeEvent = rawType.startsWith('downtime:');
      const editIdRaw = document.getElementById('maint-id')?.value?.trim();
      const editId = editIdRaw ? parseInt(editIdRaw, 10) : null;
      const vehId = parseInt(document.getElementById('maint-veh-select').value, 10);

      const date = document.getElementById('maint-date').value;
      const mileageRaw = document.getElementById('maint-mileage')?.value;
      const mileage = mileageRaw !== '' && mileageRaw != null ? (parseInt(mileageRaw, 10) || 0) : 0;
      const cost = parseFloat(document.getElementById('maint-cost')?.value || '0') || 0;
      const garage = document.getElementById('maint-garage')?.value?.trim() || (isDowntimeEvent ? null : 'In-House / Roadside');
      const rawDesc = document.getElementById('maint-desc')?.value?.trim() || '';
      const alsoExpense = !!document.getElementById('maint-also-expense')?.checked && cost > 0;
      const status = document.getElementById('maint-status')?.value || 'Completed';
      const invoiceNumber = document.getElementById('maint-invoice')?.value?.trim() || null;
      const nextServiceDateRaw = document.getElementById('maint-next-date')?.value?.trim() || null;
      const nextServiceMileageRaw = document.getElementById('maint-next-mileage')?.value?.trim() || null;
      const notes = document.getElementById('maint-notes')?.value?.trim() || null;
      const shiftImpactMode = document.querySelector('input[name="maint-shift-impact"]:checked')?.value || 'NoShiftImpact';
      const impactStartDate = shiftImpactMode !== 'NoShiftImpact' ? (document.getElementById('maint-impact-start')?.value || date) : null;
      const impactEndDate = shiftImpactMode !== 'NoShiftImpact' ? (document.getElementById('maint-impact-end')?.value || impactStartDate) : null;
      const adjustedExpectedAmount = shiftImpactMode === 'PartialShiftReducedTarget'
        ? parseFloat(document.getElementById('maint-adjusted-target')?.value || '0')
        : null;

      try {
        if (isDowntimeEvent) {
          const downtimeType = rawType.substring('downtime:'.length) || 'Breakdown';
          const dtStatus = status === 'Completed' ? 'Resolved' : 'Active';
          const startDate = impactStartDate || date;
          const endDate = impactEndDate || startDate;
          const dtShiftImpact = shiftImpactMode === 'PartialShiftReducedTarget' ? 'PartialShiftReducedTarget' : 'FullShiftExempt';
          const attachCost = cost > 0;

          const dtPayload = {
            id: editId || undefined,
            vehicleId: vehId,
            downtimeType,
            reason: rawDesc || downtimeType,
            startDate: new Date(startDate).toISOString(),
            endDate: endDate ? new Date(endDate).toISOString() : null,
            shiftImpactMode: dtShiftImpact,
            adjustedExpectedAmount,
            notes,
            status: dtStatus,
            alsoLogMaintenanceCost: attachCost,
            maintenanceType: attachCost ? 'Other' : null,
            cost: attachCost ? cost : null,
            mileage: attachCost ? mileage : null,
            garage: attachCost ? garage : null,
            invoiceNumber: attachCost ? invoiceNumber : null,
            alsoRecordExpense: alsoExpense
          };

          const url = editId ? `/api/maintenance/downtime/${editId}` : '/api/maintenance/downtime';
          const res = await fetch(url, {
            method: editId ? 'PUT' : 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify(dtPayload)
          });
          await this._parseApiResponseSafe(res, editId ? 'Failed to update downtime' : 'Failed to log downtime');
          this.showToast(
            editId ? 'Service / Downtime Updated' : 'Downtime Logged',
            attachCost
              ? `${downtimeType} linked to Maintenance & GL 5020 expense cleanly.`
              : `${downtimeType} recorded (${dtShiftImpact}).`,
            'success'
          );
        } else {
          const type = rawType;
          const matchedType = (this._cachedMaintenanceTypes || []).find(t => t.code === type);
          const typeDisplayName = matchedType?.displayName || type;
          const standardMaintEnums = ['EngineService', 'OilChange', 'BrakeService', 'Tyres', 'Electrical', 'BodyWork', 'Suspension', 'Other'];
          const isCustomMaint = !standardMaintEnums.includes(type);
          const desc = (isCustomMaint && !rawDesc.startsWith(`[${typeDisplayName}]`)) ? `[${typeDisplayName}] ${rawDesc}` : rawDesc;

          const payload = {
            id: editId || undefined,
            vehicleId: vehId,
            serviceDate: new Date(date).toISOString(),
            maintenanceType: isCustomMaint ? 'Other' : type,
            mileage: mileage,
            cost: cost,
            garage: garage,
            description: desc,
            nextServiceDate: nextServiceDateRaw ? new Date(nextServiceDateRaw).toISOString() : null,
            nextServiceMileage: nextServiceMileageRaw ? parseInt(nextServiceMileageRaw, 10) : null,
            invoiceNumber: invoiceNumber,
            notes: notes,
            alsoRecordExpense: alsoExpense,
            initialStatus: status,
            status: status,
            shiftImpactMode: shiftImpactMode,
            impactStartDate: impactStartDate ? new Date(impactStartDate).toISOString() : null,
            impactEndDate: impactEndDate ? new Date(impactEndDate).toISOString() : null,
            adjustedExpectedAmount: adjustedExpectedAmount
          };

          const url = editId ? `/api/maintenance/${editId}` : '/api/maintenance';
          const res = await fetch(url, {
            method: editId ? 'PUT' : 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify(payload)
          });
          await this._parseApiResponseSafe(res, editId ? 'Failed to update maintenance' : 'Failed to log maintenance');
          this.showToast(
            editId ? 'Maintenance Updated' : 'Maintenance Recorded',
            `${alsoExpense ? 'GL 5020 expense & ' : ''}${shiftImpactMode} shift impact saved.`,
            'success'
          );
        }

        this.closeModals();
        this._dashboardCache = { all: null, today: null, week: null, month: null, custom: null };
        await Promise.all([
          this.loadMaintenance(),
          this.loadExpenses(),
          this.loadVehicles(),
          this.loadActionCenter({ allowToast: false })
        ]);
        if (this.activeSection === 'dashboard') await this.loadDashboard();
        if (this.activeSection === 'shifts') await this.loadShifts();
        if (this.activeSection === 'remittances' || this.activeSection === 'financial-hub') await this.loadRemittances();
        const vdView = document.getElementById('view-vehicle-details');
        if (this.currentVehicleDetailId && vdView && vdView.style.display !== 'none') {
          await this.viewVehicleDetails(this.currentVehicleDetailId, this.currentVehicleActiveTab || 'maintenance');
        }
      } catch (err) {
        this.showToast(err.message, 'error');
      }
    },

    transitionMaintenanceStatus: function (id, newStatus) {
      return this.transitionUnifiedStatus(id, 'Maintenance', newStatus);
    },

    transitionUnifiedStatus: async function (id, recordType, newStatus) {
      const isDowntime = String(recordType || '').toLowerCase() === 'downtime';
      let reason = null;
      if (newStatus === 'Cancelled') {
        reason = prompt(isDowntime
          ? 'Enter reason for cancelling downtime (shift targets & vehicle status will be restored):'
          : 'Enter reason for cancelling maintenance (linked GL 5020 expense & shift exemptions will be reversed):',
          'Cancelled by user');
        if (reason === null) return;
      } else if (isDowntime && newStatus === 'Resolved') {
        reason = prompt('Resolution notes (vehicle will return to Active if no other groundings exist):', 'Returned to active service');
        if (reason === null) return;
      }

      try {
        const endpoint = isDowntime
          ? `/api/maintenance/downtime/${id}/status`
          : `/api/maintenance/${id}/status`;
        const res = await fetch(endpoint, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ newStatus, reason })
        });
        await this._parseApiResponseSafe(res, 'Failed to update status');
        this._dashboardCache = { all: null, today: null, week: null, month: null, custom: null };
        await Promise.all([
          this.loadMaintenance(),
          this.loadExpenses(),
          this.loadVehicles(),
          this.loadActionCenter({ allowToast: false })
        ]);
        if (this.activeSection === 'shifts') await this.loadShifts();
        this.showToast(`${isDowntime ? 'Downtime' : 'Maintenance'} #${id} marked '${newStatus}'.`, 'success');
      } catch (err) {
        this.showToast(err.message, 'error');
      }
    },

    // 8. Remittance Details & Adjustment Handlers
    viewAllocationsModal: async function (id) {
      const targetRow = window.event?.target?.closest('tr') || document.querySelector(`tr[data-remittance-id="${id}"]`);
      if (targetRow) this.highlightTableRow(targetRow);
      try {
        const res = await fetch(`/api/remittances/${id}`);
        if (!res.ok) throw new Error('Could not load remittance details');
        const detail = await res.json();
        const r = detail.remittance;

        document.getElementById('remit-modal-title').textContent = `Remittance Details — ${r.vehicleRegistration}`;
        document.getElementById('adjust-remit-id').value = r.id;
        document.getElementById('adjust-amount').value = '';
        document.getElementById('adjust-reason').value = '';

        const expected = r.effectiveTarget || r.originalTarget || 0;
        const paid = r.authoritativeReceivedAmount || 0;
        const deficit = r.outstandingDeficit || 0;
        const isPaid = deficit <= 0 && paid > 0;
        const statusBadge = isPaid
          ? `<span class="badge badge-success" style="font-size:0.8rem; padding:4px 10px;">✅ Fully Paid</span>`
          : deficit > 0 && paid > 0
            ? `<span class="badge badge-warning" style="font-size:0.8rem; padding:4px 10px;">⚠️ Underpaid</span>`
            : deficit > 0
              ? `<span class="badge badge-danger" style="font-size:0.8rem; padding:4px 10px;">⏳ Unpaid</span>`
              : `<span class="badge badge-secondary" style="font-size:0.8rem; padding:4px 10px;">Exempted</span>`;

        const summaryBox = document.getElementById('remit-summary-container');
        summaryBox.innerHTML = `
          <div style="background:var(--bg-card); border:1px solid var(--border-color); border-radius:10px; padding:16px;">
            <div style="display:flex; justify-content:space-between; align-items:center; margin-bottom:14px; flex-wrap:wrap; gap:8px;">
              <div>
                <div style="font-size:1.2rem; font-weight:700; color:var(--text-primary); display:flex; align-items:center; gap:8px;">
                  <span>${r.vehicleRegistration}</span>
                  <span style="font-size:0.88rem; font-weight:normal; color:var(--text-muted);">&bull; Driver: <strong>${r.driverName || 'Unassigned'}</strong></span>
                </div>
                <div style="font-size:0.82rem; color:var(--text-muted); margin-top:2px;">
                  Shift Date: <strong>${r.remittanceDate ? r.remittanceDate.substring(0, 10) : '-'}</strong>
                </div>
              </div>
              <div>
                ${statusBadge}
              </div>
            </div>

            <div style="display:grid; grid-template-columns:1fr 1fr 1fr; gap:12px; background:var(--bg-input); border:1px solid var(--border-color); border-radius:8px; padding:12px 16px; text-align:center;">
              <div>
                <div style="font-size:0.72rem; text-transform:uppercase; color:var(--text-muted); font-weight:600; letter-spacing:0.5px;">Daily Target</div>
                <div style="font-size:1.15rem; font-weight:700; color:var(--text-primary); margin-top:2px;">${this.fmtMoney(expected)}</div>
              </div>
              <div style="border-left:1px solid var(--border-color); border-right:1px solid var(--border-color);">
                <div style="font-size:0.72rem; text-transform:uppercase; color:var(--text-muted); font-weight:600; letter-spacing:0.5px;">Paid So Far</div>
                <div style="font-size:1.15rem; font-weight:700; color:#10B981; margin-top:2px;">${this.fmtMoney(paid)}</div>
              </div>
              <div>
                <div style="font-size:0.72rem; text-transform:uppercase; color:var(--text-muted); font-weight:600; letter-spacing:0.5px;">${deficit > 0 ? 'Shortfall' : 'Balance'}</div>
                <div style="font-size:1.15rem; font-weight:700; color:${deficit > 0 ? '#EF4444' : '#10B981'}; margin-top:2px;">${this.fmtMoney(deficit > 0 ? deficit : Math.abs(expected - paid))}</div>
              </div>
            </div>
          </div>
        `;

        const allocContainer = document.getElementById('remit-allocations-container');
        const countSpan = document.getElementById('remit-payments-count');
        if (detail.allocations && detail.allocations.length > 0) {
          const activeAllocs = detail.allocations.filter(a => a.status === 'Active' || a.status === 'Allocated' || !a.status || a.status === 1);
          if (countSpan) countSpan.textContent = `${activeAllocs.length} payment(s)`;

          allocContainer.innerHTML = detail.allocations.map(a => {
            const isActive = (a.status === 'Active' || a.status === 'Allocated' || a.status === 1 || !a.status);
            const sourceLabel = a.sourceType === 'BankStatement' ? 'Bank Deposit' : (a.sourceType || 'Deposit');
            return `
            <div style="display:flex; justify-content:space-between; align-items:center; padding:12px 16px; background:var(--bg-card); border:1px solid var(--border-color); border-radius:8px; margin-bottom:8px; gap:12px; flex-wrap:wrap;">
              <div style="display:flex; align-items:center; gap:12px;">
                <div style="width:38px; height:38px; border-radius:8px; background:rgba(16, 185, 129, 0.12); color:#10B981; display:flex; align-items:center; justify-content:center; font-size:1.2rem; flex-shrink:0;">
                  💵
                </div>
                <div>
                  <div style="display:flex; align-items:center; gap:8px;">
                    <span style="font-size:1.1rem; font-weight:700; color:var(--text-primary);">${this.fmtMoney(a.allocatedAmount)}</span>
                    <span class="badge ${isActive ? 'badge-success' : 'badge-secondary'}" style="font-size:0.72rem; padding:2px 6px;">${isActive ? 'Active' : 'Moved'}</span>
                  </div>
                  <div style="font-size:0.78rem; color:var(--text-muted); margin-top:2px;">
                    <span>${sourceLabel}</span>
                    ${a.paymentDate ? `<span style="margin: 0 4px;">&bull;</span><span>${a.paymentDate.substring(0, 10)}</span>` : ''}
                  </div>
                </div>
              </div>
              <div style="display:flex; gap:6px; align-items:center;">
                ${isActive ? `
                  <button type="button" class="btn btn-secondary btn-sm" style="font-size:0.8rem; padding:6px 12px; display:inline-flex; align-items:center; gap:6px; font-weight:500;" onclick="FleetLedger.closeModals(); FleetLedger.openReallocateModal(${a.allocationId || a.id}, '${r.vehicleRegistration || ''}', ${a.allocatedAmount}, '${r.remittanceDate.substring(0, 10)}', '${sourceLabel}')" title="Move this payment to yesterday or another date">
                    🔄 Move Date
                  </button>
                  <button type="button" class="btn btn-danger btn-sm" style="font-size:0.8rem; padding:6px 12px; display:inline-flex; align-items:center; gap:6px; font-weight:500; background:rgba(239, 68, 68, 0.15); color:#EF4444; border:1px solid rgba(239, 68, 68, 0.3);" onclick="FleetLedger.openReversalModal('PaymentAllocation', ${a.allocationId || a.id}, { ref: '${sourceLabel} (#${a.allocationId || a.id})', entity: '${r.vehicleRegistration || 'Vehicle'} (${r.remittanceDate.substring(0, 10)})', amount: ${a.allocatedAmount}, eligibleAmount: ${a.allocatedAmount} })" title="Financially reverse this allocation (restores unallocated balance)">
                    🚫 Reverse
                  </button>
                ` : (a.status === 'Reversed' ? '<span class="badge badge-secondary" style="font-size:0.75rem;">Reversed</span>' : '<span style="font-size:0.8rem; color:var(--text-muted);">Reassigned</span>')}
              </div>
            </div>
          `;
          }).join('');
        } else {
          if (countSpan) countSpan.textContent = '0 payments';
          allocContainer.innerHTML = `
            <div style="text-align:center; padding:20px 16px; background:var(--bg-card); border:1px dashed var(--border-color); border-radius:8px; color:var(--text-muted);">
              <div style="font-size:1.6rem; margin-bottom:4px;">📭</div>
              <div style="font-weight:600; font-size:0.9rem; color:var(--text-primary);">No payments credited for this shift yet</div>
              <div style="font-size:0.8rem; margin-top:2px;">Bank deposits and M-Pesa receipts matching this driver/vehicle will appear here.</div>
            </div>
          `;
        }

        // Render driver shifts
        const shiftsContainer = document.getElementById('remit-driver-shifts-container');
        this._currentRemittanceDetail = detail;
        if (shiftsContainer) {
          if (detail.driverShifts && detail.driverShifts.length > 0) {
            shiftsContainer.innerHTML = detail.driverShifts.map(s => `
              <div style="display:flex; justify-content:space-between; align-items:center; padding:8px 12px; background:var(--bg-input); border-radius:6px; margin-bottom:6px; font-size:0.85rem;">
                <div>
                  <strong>${s.driverName || 'Driver'}</strong>
                  <span class="badge ${s.isDayOff ? 'badge-secondary' : 'badge-primary'}" style="margin-left:6px; font-size:0.72rem;">
                    ${s.isDayOff ? 'Day Off' : s.shiftType}
                  </span>
                  ${s.isReplacementDriver ? '<span class="badge badge-warning" style="margin-left:4px; font-size:0.7rem;">Replacement</span>' : ''}
                </div>
                <div style="text-align:right;">
                  <span style="color:var(--text-muted); font-size:0.78rem;">Shift Portion:</span>
                  <strong style="color:var(--text-primary); margin-left:4px;">${this.fmtMoney(s.indicativeTarget)}</strong>
                </div>
              </div>
            `).join('');
          } else {
            shiftsContainer.innerHTML = `
              <div style="font-size:0.82rem; color:var(--text-muted); padding:6px 0;">
                Primary Driver: <strong>${r.driverName || 'Unassigned'}</strong> (Full Day Target: ${this.fmtMoney(expected)})
              </div>
            `;
          }
        }

        this.openModal('modal-remittance-detail');
      } catch (err) {
        alert(err.message);
      }
    },

    openShiftConfigModal: async function () {
      if (!this._currentRemittanceDetail) return;
      const detail = this._currentRemittanceDetail;
      const r = detail.remittance;
      document.getElementById('shift-config-remit-id').value = r.id;
      const target = r.originalTarget || r.effectiveTarget || 0;
      const vehTargetEl = document.getElementById('shift-config-vehicle-target');
      if (vehTargetEl) {
        vehTargetEl.textContent = this.fmtMoney(target);
        vehTargetEl.dataset.target = target;
      }

      try {
        const [drvRes, typeRes] = await Promise.all([
          (!this._cachedDrivers || this._cachedDrivers.length === 0) ? fetch('/api/drivers') : Promise.resolve(null),
          fetch('/api/lookups/ShiftType?activeOnly=true')
        ]);
        if (drvRes && drvRes.ok) {
          this._cachedDrivers = await drvRes.json();
        }
        if (typeRes && typeRes.ok) {
          this._cachedShiftTypeLookups = await typeRes.json();
        }
      } catch (_) { }

      const container = document.getElementById('shift-rows-container');
      if (container) container.innerHTML = '';

      const shifts = detail.driverShifts && detail.driverShifts.length > 0
        ? detail.driverShifts
        : (r.driverId ? [{ driverId: r.driverId, driverName: r.driverName, shiftType: 'FullDay', indicativeTarget: target, isDayOff: false }] : []);

      if (shifts.length === 0) {
        this.addShiftRow();
      } else {
        shifts.forEach(s => this.addShiftRow(s));
      }

      this.recalculateShiftConfigTotals();
      this.openModal('modal-configure-shifts');
    },

    closeShiftConfigModal: function () {
      this.closeModals();
    },

    getShiftTypeTargetRatio: function (shiftCode) {
      if (!shiftCode || shiftCode === 'DayOff') return 0;
      const items = this._cachedShiftTypeLookups || [];
      const matched = items.find(i => (i.code || '').toLowerCase() === shiftCode.toLowerCase() || (i.displayName || '').toLowerCase() === shiftCode.toLowerCase());
      if (matched && matched.metadataJson) {
        try {
          const meta = JSON.parse(matched.metadataJson);
          if (meta.defaultTargetPercent !== undefined && meta.defaultTargetPercent !== null && meta.defaultTargetPercent !== '') {
            return parseFloat(meta.defaultTargetPercent) / 100.0;
          }
          if (meta.targetRatio !== undefined && meta.targetRatio !== null && meta.targetRatio !== '') {
            return parseFloat(meta.targetRatio);
          }
        } catch (_) { }
      }
      if (shiftCode === 'HalfDay') return 0.5;
      if (shiftCode === 'QuarterDay') return 0.25;
      return 1.0;
    },

    addShiftRow: function (existing = null) {
      const container = document.getElementById('shift-rows-container');
      if (!container) return;

      const row = document.createElement('div');
      row.className = 'shift-row';
      row.style.cssText = 'display:grid; grid-template-columns: 1.8fr 1.6fr 1fr auto; gap:8px; align-items:center; margin-bottom:8px; padding:8px; background:var(--bg-card); border:1px solid var(--border-color); border-radius:6px;';

      const driverOptions = (this._cachedDrivers || []).map(d => `
        <option value="${d.id}" ${existing && existing.driverId === d.id ? 'selected' : ''}>${this.escapeHtml(d.fullName)}</option>
      `).join('');

      const lookupTypes = (this._cachedShiftTypeLookups && this._cachedShiftTypeLookups.length > 0)
        ? this._cachedShiftTypeLookups
        : [
          { code: 'FullDay', displayName: 'Full Day Shift', metadataJson: '{"defaultTargetPercent":100}' },
          { code: 'Morning', displayName: 'Morning Shift', metadataJson: '{"defaultTargetPercent":60}' },
          { code: 'Evening', displayName: 'Evening Shift', metadataJson: '{"defaultTargetPercent":40}' },
          { code: 'HalfDay', displayName: 'Half Day', metadataJson: '{"defaultTargetPercent":50}' },
          { code: 'QuarterDay', displayName: 'Quarter Day', metadataJson: '{"defaultTargetPercent":25}' }
        ];

      const selectedCode = existing && existing.isDayOff ? 'DayOff' : (existing?.shiftType || 'FullDay');
      const shiftOptionsHtml = lookupTypes.map(t => {
        let pct = 100;
        if (t.metadataJson) {
          try {
            const m = JSON.parse(t.metadataJson);
            if (m.defaultTargetPercent !== undefined) pct = parseFloat(m.defaultTargetPercent);
            else if (m.targetRatio !== undefined) pct = Math.round(parseFloat(m.targetRatio) * 100);
          } catch (_) { }
        }
        return `<option value="${this.escapeHtml(t.code)}" data-pct="${pct}" ${selectedCode === t.code ? 'selected' : ''}>${this.escapeHtml(t.displayName)} (${pct}%)</option>`;
      }).join('') + `<option value="DayOff" data-pct="0" ${selectedCode === 'DayOff' ? 'selected' : ''}>Day Off (0%)</option>`;

      row.innerHTML = `
        <div>
          <label style="font-size:0.72rem; color:var(--text-muted); display:block; margin-bottom:2px;">Driver</label>
          <select class="form-control shift-driver-select" style="font-size:0.82rem; padding:4px 8px;">
            ${driverOptions || '<option value="">No drivers available</option>'}
          </select>
        </div>
        <div>
          <label style="font-size:0.72rem; color:var(--text-muted); display:block; margin-bottom:2px;">Shift / Duty (Ratio)</label>
          <select class="form-control shift-type-select" style="font-size:0.82rem; padding:4px 8px;" onchange="FleetLedger.recalculateShiftConfigTotals()">
            ${shiftOptionsHtml}
          </select>
        </div>
        <div>
          <label style="font-size:0.72rem; color:var(--text-muted); display:block; margin-bottom:2px;">Shift Target</label>
          <div class="shift-row-target-preview" style="font-size:0.84rem; font-weight:700; color:var(--color-primary); padding:5px 4px;">KES 0</div>
        </div>
        <div style="padding-top:16px;">
          <button type="button" class="btn btn-icon-subtle" onclick="this.closest('.shift-row').remove(); FleetLedger.recalculateShiftConfigTotals();" title="Remove" style="color:#EF4444;">✕</button>
        </div>
      `;

      container.appendChild(row);
      this.recalculateShiftConfigTotals();
    },

    handleShiftTypeChange: function () {
      this.recalculateShiftConfigTotals();
    },

    recalculateShiftConfigTotals: function () {
      const vehTargetEl = document.getElementById('shift-config-vehicle-target');
      const baseTarget = parseFloat(vehTargetEl?.dataset?.target || 0);
      const rows = document.querySelectorAll('#shift-rows-container .shift-row');
      rows.forEach(r => {
        const sel = r.querySelector('.shift-type-select');
        const preview = r.querySelector('.shift-row-target-preview');
        const shiftType = sel?.value || 'FullDay';
        const ratio = this.getShiftTypeTargetRatio(shiftType);
        const portion = shiftType === 'DayOff' ? 0 : Math.round(baseTarget * ratio * 100) / 100;
        if (r) r.dataset.indicativeTarget = String(portion);
        if (preview) {
          preview.textContent = shiftType === 'DayOff' ? 'Day Off (KES 0)' : this.fmtMoney(portion);
        }
      });
    },

    saveShiftConfiguration: async function (e) {
      e.preventDefault();
      const remitId = parseInt(document.getElementById('shift-config-remit-id').value);
      const reason = document.getElementById('shift-config-reason')?.value || null;
      this.recalculateShiftConfigTotals();

      const rows = document.querySelectorAll('.shift-row');
      const shifts = [];
      rows.forEach(r => {
        const driverId = parseInt(r.querySelector('.shift-driver-select').value);
        const shiftType = r.querySelector('.shift-type-select').value;
        const isDayOff = shiftType === 'DayOff';
        const indicativeTarget = isDayOff ? 0 : (parseFloat(r.dataset.indicativeTarget) || 0);
        if (driverId) {
          shifts.push({
            driverId,
            shiftType,
            indicativeTarget,
            isDayOff
          });
        }
      });

      if (shifts.length === 0) {
        alert('Please add at least one driver shift.');
        return;
      }

      try {
        const res = await fetch(`/api/remittances/${remitId}/configure-shifts`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            remittanceId: remitId,
            shifts,
            configuredBy: 'Owner',
            reason
          })
        });

        if (!res.ok) {
          const err = await res.json();
          alert(err.message || 'Failed to configure shifts.');
          return;
        }

        this.closeShiftConfigModal();
        await this.viewAllocationsModal(remitId);
        await this.loadRemittances();
      } catch (err) {
        console.error('Error saving shifts:', err);
        alert('Error saving shifts.');
      }
    },

    // ==========================================
    // SHIFTS & SCHEDULE MANAGEMENT
    // ==========================================
    _shiftsCurrentView: 'daily',
    _currentWeeklyStartDate: null,
    _shiftSearchDebounceTimer: null,
    _currentDailySchedules: [],
    _cachedShiftVehicles: [],
    _cachedShiftDrivers: [],

    switchShiftView: function (mode) {
      this._shiftsCurrentView = mode;
      const dailyBtn = document.getElementById('shift-view-daily-btn');
      const weeklyBtn = document.getElementById('shift-view-weekly-btn');
      const historyBtn = document.getElementById('shift-view-history-btn');

      const datePickerWrap = document.getElementById('shifts-daily-date-picker-wrap');
      const vehFilter = document.getElementById('shifts-vehicle-filter');
      const driverSearch = document.getElementById('shifts-driver-search');
      const addShiftBtn = document.getElementById('shifts-add-btn');
      const historyControlsWrap = document.getElementById('shifts-history-controls-wrap');

      const kpiGrid = document.getElementById('shifts-schedule-kpi-grid');
      const dailyContainer = document.getElementById('shifts-daily-view-container');
      const weeklyContainer = document.getElementById('shifts-weekly-view-container');
      const historyContainer = document.getElementById('shifts-history-view-container');

      if (mode === 'daily') {
        if (dailyBtn) dailyBtn.className = 'btn btn-primary';
        if (weeklyBtn) weeklyBtn.className = 'btn btn-secondary';
        if (historyBtn) historyBtn.className = 'btn btn-secondary';

        if (datePickerWrap) datePickerWrap.style.display = 'inline-flex';
        if (vehFilter) vehFilter.style.display = 'inline-block';
        if (driverSearch) driverSearch.style.display = 'inline-block';
        if (addShiftBtn) addShiftBtn.style.display = 'inline-flex';
        if (historyControlsWrap) historyControlsWrap.style.display = 'none';

        if (kpiGrid) kpiGrid.style.display = 'grid';
        if (dailyContainer) dailyContainer.style.display = 'block';
        if (weeklyContainer) weeklyContainer.style.display = 'none';
        if (historyContainer) historyContainer.style.display = 'none';

        this.loadDailyShifts();
      } else if (mode === 'weekly') {
        if (dailyBtn) dailyBtn.className = 'btn btn-secondary';
        if (weeklyBtn) weeklyBtn.className = 'btn btn-primary';
        if (historyBtn) historyBtn.className = 'btn btn-secondary';

        if (datePickerWrap) datePickerWrap.style.display = 'none';
        if (vehFilter) vehFilter.style.display = 'inline-block';
        if (driverSearch) driverSearch.style.display = 'inline-block';
        if (addShiftBtn) addShiftBtn.style.display = 'inline-flex';
        if (historyControlsWrap) historyControlsWrap.style.display = 'none';

        if (kpiGrid) kpiGrid.style.display = 'grid';
        if (dailyContainer) dailyContainer.style.display = 'none';
        if (weeklyContainer) weeklyContainer.style.display = 'block';
        if (historyContainer) historyContainer.style.display = 'none';

        this.loadWeeklyShifts();
      } else if (mode === 'history') {
        if (dailyBtn) dailyBtn.className = 'btn btn-secondary';
        if (weeklyBtn) weeklyBtn.className = 'btn btn-secondary';
        if (historyBtn) historyBtn.className = 'btn btn-primary';

        if (datePickerWrap) datePickerWrap.style.display = 'none';
        if (vehFilter) vehFilter.style.display = 'none';
        if (driverSearch) driverSearch.style.display = 'none';
        if (addShiftBtn) addShiftBtn.style.display = 'none';
        if (historyControlsWrap) historyControlsWrap.style.display = 'inline-flex';

        if (kpiGrid) kpiGrid.style.display = 'none';
        if (dailyContainer) dailyContainer.style.display = 'none';
        if (weeklyContainer) weeklyContainer.style.display = 'none';
        if (historyContainer) historyContainer.style.display = 'block';

        this.initDriverShiftHistoryView();
      }
    },

    // Shifts & Schedule: Navigation & Driver History State
    navDailySchedule: function (direction) {
      const dateInput = document.getElementById('shifts-date-filter');
      if (!dateInput) return;
      const curDate = dateInput.value ? new Date(dateInput.value) : new Date();
      curDate.setDate(curDate.getDate() + direction);
      dateInput.value = curDate.toISOString().substring(0, 10);
      this.loadShifts();
    },

    _selectedHistoryDriverId: null,
    _currentDriverHistoryData: null,
    _historyCurrentYear: new Date().getFullYear(),
    _historyCurrentMonth: new Date().getMonth() + 1,
    _historyFilterType: 'all',
    _historySearchTerm: '',
    _historyPage: 1,
    _historyPageSize: 25,
    _historyFromDate: null,
    _historyToDate: null,
    _historySearchDebounce: null,

    navDriverSelection: function (direction) {
      if (!this._cachedShiftDrivers || this._cachedShiftDrivers.length === 0) return;
      const currentId = parseInt(this._selectedHistoryDriverId);
      let idx = this._cachedShiftDrivers.findIndex(d => d.id === currentId);
      if (idx === -1) idx = 0;
      idx += direction;
      if (idx < 0) idx = this._cachedShiftDrivers.length - 1;
      if (idx >= this._cachedShiftDrivers.length) idx = 0;

      const nextDriver = this._cachedShiftDrivers[idx];
      if (nextDriver) {
        const select = document.getElementById('shifts-history-driver-select');
        if (select) select.value = nextDriver.id;
        this.loadSelectedDriverHistory(nextDriver.id);
      }
    },

    initDriverShiftHistoryView: async function (driverIdToSelect = null) {
      const select = document.getElementById('shifts-history-driver-select');
      if (!select) return;

      // Populate year and month selectors to current date if not set
      const mSel = document.getElementById('dh-filter-month');
      const ySel = document.getElementById('dh-filter-year');
      if (mSel) mSel.value = this._historyCurrentMonth.toString();
      if (ySel) ySel.value = this._historyCurrentYear.toString();

      try {
        const res = await fetch('/api/drivers');
        if (!res.ok) return;
        const drivers = await res.json();
        this._cachedShiftDrivers = drivers;

        select.innerHTML = '<option value="">Select Driver...</option>' +
          drivers.map(d => `<option value="${d.id}">${d.fullName} (${d.currentVehicleReg || 'Unassigned'})</option>`).join('');

        const targetId = driverIdToSelect || this._selectedHistoryDriverId || (drivers.length > 0 ? drivers[0].id : null);
        if (targetId) {
          select.value = targetId;
          this._selectedHistoryDriverId = targetId;
          await this.loadSelectedDriverHistory(targetId);
        }
      } catch (e) {
        console.error('Failed to initialize driver shift history:', e);
      }
    },

    loadSelectedDriverHistory: async function (driverId = null) {
      const select = document.getElementById('shifts-history-driver-select');
      const id = driverId || (select ? select.value : null) || this._selectedHistoryDriverId;
      if (!id) return;
      this._selectedHistoryDriverId = id;
      if (select && select.value !== id.toString()) select.value = id;

      const tbody = document.getElementById('dh-history-tbody');
      if (tbody) tbody.innerHTML = '<tr><td colspan="8" style="text-align:center; padding:30px; color:var(--text-muted);"><span class="spinner-border spinner-border-sm" role="status"></span> Loading driver shift history...</td></tr>';

      const calGrid = document.getElementById('dh-calendar-grid');
      if (calGrid) calGrid.innerHTML = '<div style="grid-column:1/-1; text-align:center; padding:30px; color:var(--text-muted);">Loading monthly schedule...</div>';

      try {
        let url = `/api/shifts/driver/${id}/history?page=${this._historyPage}&pageSize=${this._historyPageSize}&filterType=${encodeURIComponent(this._historyFilterType)}`;
        if (this._historyFromDate && this._historyToDate) {
          url += `&fromDate=${encodeURIComponent(this._historyFromDate)}&toDate=${encodeURIComponent(this._historyToDate)}`;
        } else {
          url += `&year=${this._historyCurrentYear}&month=${this._historyCurrentMonth}`;
        }
        if (this._historySearchTerm) {
          url += `&search=${encodeURIComponent(this._historySearchTerm)}`;
        }

        const res = await fetch(url);
        if (!res.ok) {
          const err = await res.json();
          throw new Error(err.message || 'Failed to load driver history.');
        }

        const data = await res.json();
        this._currentDriverHistoryData = data;

        // Populate Profile Header
        const avatarEl = document.getElementById('dh-avatar-wrap');
        if (avatarEl) {
          if (data.driverPhotoUrl) {
            avatarEl.innerHTML = `<img src="${data.driverPhotoUrl}" alt="${data.driverName}" style="width:100%; height:100%; object-fit:cover;">`;
          } else {
            avatarEl.textContent = data.driverName.substring(0, 2).toUpperCase();
          }
        }

        const nameEl = document.getElementById('dh-driver-name');
        if (nameEl) nameEl.textContent = data.driverName;

        const badgeEl = document.getElementById('dh-driver-status-badge');
        if (badgeEl) {
          badgeEl.className = 'badge ' + (data.driverStatus === 'Active' ? 'badge-success' : 'badge-secondary');
          badgeEl.textContent = data.driverStatus;
        }

        const metaEl = document.getElementById('dh-driver-meta');
        if (metaEl) {
          metaEl.textContent = `Phone: ${data.driverPhoneNumber} • Current Matatu: ${data.activeVehicleRegistration || 'Unassigned'}`;
        }

        const routineLabel = document.getElementById('dh-routine-day-label');
        if (routineLabel) {
          routineLabel.textContent = data.routineDayOffName && data.routineDayOffName !== 'None'
            ? `Every ${data.routineDayOffName}`
            : 'None (Not Set)';
        }

        // Stats
        const matatuStat = document.getElementById('dh-stat-matatu');
        if (matatuStat) matatuStat.textContent = data.activeVehicleRegistration || 'None';

        const shiftsStat = document.getElementById('dh-stat-shifts');
        if (shiftsStat) shiftsStat.textContent = data.totalShiftsWorked;

        const daysOffStat = document.getElementById('dh-stat-days-off');
        if (daysOffStat) daysOffStat.textContent = data.totalDaysOff;

        const offRoadStat = document.getElementById('dh-stat-offroad');
        if (offRoadStat) offRoadStat.textContent = data.totalOffRoadDays;

        const countBadge = document.getElementById('dh-table-count-badge');
        if (countBadge) countBadge.textContent = `${data.totalCount || 0} records`;

        // Update Year Dropdown Options if new available years returned
        const ySel = document.getElementById('dh-filter-year');
        if (ySel && data.availableYears && data.availableYears.length > 0) {
          const curYear = data.selectedYear.toString();
          ySel.innerHTML = data.availableYears.map(y => `<option value="${y}" ${y.toString() === curYear ? 'selected' : ''}>${y}</option>`).join('');
        }
        const mSel = document.getElementById('dh-filter-month');
        if (mSel) mSel.value = data.selectedMonth.toString();

        const monthNames = ['', 'January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December'];
        const calHeaderTitle = document.getElementById('dh-calendar-header-title');
        if (calHeaderTitle) {
          calHeaderTitle.textContent = `${monthNames[data.selectedMonth]} ${data.selectedYear} Shift & Rest Schedule`;
        }

        // Render Monthly Calendar Grid
        this.renderDriverHistoryCalendar(data.monthCalendar, data.selectedYear, data.selectedMonth);

        // Render Chronological Table
        this.renderDriverHistoryTable(data);

      } catch (err) {
        if (tbody) tbody.innerHTML = `<tr><td colspan="8" style="text-align:center; padding:20px; color:var(--color-danger);">${err.message}</td></tr>`;
      }
    },

    renderDriverHistoryCalendar: function (monthDays, year, month) {
      const container = document.getElementById('dh-calendar-grid');
      if (!container) return;

      if (!monthDays || monthDays.length === 0) {
        container.innerHTML = '<div style="grid-column:1/-1; text-align:center; padding:24px; color:var(--text-muted);">No calendar data available for this month.</div>';
        return;
      }

      // Calculate the day of the week for the 1st day (0 = Sunday, 1 = Monday ... 6 = Saturday)
      const firstDate = new Date(year, month - 1, 1);
      let startingDay = firstDate.getDay();
      // Adjust so Monday is 0, Sunday is 6
      startingDay = (startingDay === 0) ? 6 : startingDay - 1;

      let html = '';
      // Preceding blank slots
      for (let i = 0; i < startingDay; i++) {
        html += `<div style="min-height:76px; background:rgba(0,0,0,0.02); border:1px dashed var(--border-color); border-radius:6px; opacity:0.4;"></div>`;
      }

      const todayStr = new Date().toISOString().substring(0, 10);

      monthDays.forEach(day => {
        const isToday = day.date === todayStr;
        let cardBg = 'var(--bg-card)';
        let borderColor = 'var(--border-color)';
        let badgeBg = 'rgba(0,0,0,0.06)';
        let badgeColor = 'var(--text-muted)';
        let badgeText = 'No Shift';
        let subText = '';

        if (day.isPublicHoliday) {
          borderColor = 'rgba(245, 158, 11, 0.55)';
          badgeBg = 'rgba(245, 158, 11, 0.16)';
          badgeColor = '#D97706';
          badgeText = `🟡 ${day.publicHolidayName || 'Holiday'}`;
          subText = `${day.status === 'Scheduled' || day.status === 'Worked' ? 'Working • ' : ''}KES 0 Target`;
        } else if (day.status === 'Worked') {
          borderColor = 'rgba(16, 185, 129, 0.4)';
          badgeBg = 'rgba(16, 185, 129, 0.15)';
          badgeColor = '#10B981';
          const shiftSuffix = day.shiftType && day.shiftType !== 'FullDay' ? ` • ${day.shiftType}` : '';
          badgeText = (day.vehicleRegistration || 'Worked') + shiftSuffix;
          subText = `Target: ${this.fmtMoney(day.expectedRemittance)}`;
        } else if (day.status === 'Scheduled') {
          borderColor = 'rgba(16, 185, 129, 0.28)';
          badgeBg = 'rgba(16, 185, 129, 0.1)';
          badgeColor = '#10B981';
          const shiftSuffix = day.shiftType && day.shiftType !== 'FullDay' ? ` • ${day.shiftType}` : '';
          badgeText = (day.vehicleRegistration || 'Scheduled') + shiftSuffix;
          subText = `Scheduled • ${this.fmtMoney(day.expectedRemittance)}`;
        } else if (day.status === 'RoutineDayOff') {
          borderColor = 'rgba(139, 92, 246, 0.4)';
          badgeBg = 'rgba(139, 92, 246, 0.15)';
          badgeColor = '#8B5CF6';
          badgeText = 'Routine Rest Day';
          subText = 'Every ' + day.dayOfWeek;
        } else if (day.status === 'SwappedDayOff') {
          borderColor = 'rgba(59, 130, 246, 0.4)';
          badgeBg = 'rgba(59, 130, 246, 0.15)';
          badgeColor = '#3B82F6';
          badgeText = 'Swapped Day Off';
          subText = 'Weekly Exception';
        } else if (day.status === 'AdHocDayOff') {
          borderColor = 'rgba(236, 72, 153, 0.4)';
          badgeBg = 'rgba(236, 72, 153, 0.15)';
          badgeColor = '#EC4899';
          badgeText = 'Approved Day Off';
          subText = day.notes ? day.notes.substring(0, 18) : 'Granted Rest';
        } else if (day.status === 'VehicleDowntime') {
          borderColor = 'rgba(239, 68, 68, 0.4)';
          badgeBg = 'rgba(239, 68, 68, 0.15)';
          badgeColor = '#EF4444';
          badgeText = '⚠️ Grounded';
          subText = day.occurrenceReason || 'Vehicle Downtime';
        }

        const todayIndicator = isToday ? '<span style="display:inline-block; width:6px; height:6px; border-radius:50%; background:var(--color-primary); margin-left:4px;"></span>' : '';

        html += `
          <div class="calendar-day-tile" onclick="FleetLedger.inspectCalendarDay('${day.date}')" style="min-width:0; overflow:hidden; min-height:76px; padding:6px 8px; background:${cardBg}; border:1px solid ${borderColor}; border-radius:6px; cursor:pointer; transition:transform 0.15s ease, box-shadow 0.15s ease; display:flex; flex-direction:column; justify-content:space-between; text-align:left;" title="${this.escapeHtml(badgeText)}${subText ? ' — ' + this.escapeHtml(subText) : ''}">
            <div style="display:flex; justify-content:space-between; align-items:center;">
              <span style="font-weight:700; font-size:0.85rem; color:var(--text-primary);">${day.day}${todayIndicator}</span>
              <span style="font-size:0.68rem; color:var(--text-muted);">${day.dayOfWeek.substring(0, 3)}</span>
            </div>
            <div style="margin-top:4px;">
              <span style="display:inline-block; font-size:0.72rem; font-weight:600; padding:1px 6px; border-radius:4px; background:${badgeBg}; color:${badgeColor}; max-width:100%; white-space:nowrap; overflow:hidden; text-overflow:ellipsis;">
                ${badgeText}
              </span>
            </div>
            <div style="font-size:0.68rem; color:var(--text-muted); white-space:nowrap; overflow:hidden; text-overflow:ellipsis; margin-top:2px;">
              ${subText}
            </div>
          </div>
        `;
      });

      container.innerHTML = html;
    },

    inspectCalendarDay: function (dateStr) {
      if (!this._currentDriverHistoryData || !this._currentDriverHistoryData.monthCalendar) return;
      const dayData = this._currentDriverHistoryData.monthCalendar.find(d => d.date === dateStr);
      if (!dayData) return;

      const dock = document.getElementById('dh-day-inspector-card');
      if (!dock) return;

      const titleEl = document.getElementById('dh-inspector-title');
      const subEl = document.getElementById('dh-inspector-sub');
      const actionsEl = document.getElementById('dh-inspector-actions');
      const iconEl = document.getElementById('dh-inspector-icon');

      const driverId = this._currentDriverHistoryData.driverId;
      const driverName = this._currentDriverHistoryData.driverName;

      let icon = '📅';
      let title = `${dayData.dayOfWeek}, ${dayData.date}`;
      let sub = '';
      let actions = '';

      if (dayData.status === 'Worked' || dayData.status === 'Scheduled') {
        icon = '🟢';
        const stateWord = dayData.status === 'Scheduled' ? 'Scheduled on' : 'Working on';
        sub = `${stateWord} ${dayData.vehicleRegistration || 'Vehicle'} • Target: ${this.fmtMoney(dayData.expectedRemittance)} • Shift: ${dayData.shiftType || 'FullDay'}`;
        actions = `
          <button type="button" class="btn btn-primary btn-sm" onclick="FleetLedger.openChangeDriverDayShift('${dateStr}')">
            ✏️ Change Shift Type
          </button>
          <button type="button" class="btn btn-secondary btn-sm" onclick="FleetLedger.openDriverAdHocDayOffModal(${driverId}, '${dateStr}')">
            ☕ Grant Day Off
          </button>
        `;
      } else if (dayData.status === 'RoutineDayOff' || dayData.status === 'SwappedDayOff' || dayData.status === 'AdHocDayOff') {
        icon = '🟣';
        sub = `Approved Day Off (${dayData.status === 'RoutineDayOff' ? 'Weekly Routine' : (dayData.status === 'SwappedDayOff' ? 'Swapped for this week' : 'Ad-Hoc Approved')}) • Remittance Target Exempted`;
        actions = `
          <button type="button" class="btn btn-primary btn-sm" onclick="FleetLedger.openSwapDayOffModal(${driverId}, '${dateStr}')">
            🔄 Swap Rest Day
          </button>
          <button type="button" class="btn btn-secondary btn-sm" onclick="FleetLedger.cancelDriverDayOff(${driverId}, '${dateStr}')" style="color:var(--color-danger);">
            Restore Duty
          </button>
        `;
      } else if (dayData.status === 'VehicleDowntime') {
        icon = '🔴';
        sub = `Vehicle Grounded: ${dayData.occurrenceReason || 'Breakdown / Maintenance'} • Remittance Target Exempted`;
        actions = `
          <button type="button" class="btn btn-secondary btn-sm" onclick="FleetLedger.openDriverAdHocDayOffModal(${driverId}, '${dateStr}')">
            Set Approved Day Off
          </button>
        `;
      } else {
        icon = '⚪';
        sub = `No scheduled shift recorded on ${dateStr}.`;
        actions = `
          <button type="button" class="btn btn-primary btn-sm" onclick="FleetLedger.openDriverAdHocDayOffModal(${driverId}, '${dateStr}')">
            + Grant Day Off
          </button>
        `;
      }

      if (titleEl) titleEl.textContent = title;
      if (subEl) subEl.textContent = sub;
      if (iconEl) iconEl.textContent = icon;
      if (actionsEl) actionsEl.innerHTML = actions;

      dock.style.display = 'block';
      dock.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
    },

    openChangeDriverDayShift: function (dateStr) {
      if (!this._currentDriverHistoryData || !this._currentDriverHistoryData.monthCalendar) return;
      const dayData = this._currentDriverHistoryData.monthCalendar.find(d => d.date === dateStr);
      const driverId = this._currentDriverHistoryData.driverId;
      const vehicleId = dayData?.vehicleId || this._currentDriverHistoryData.activeVehicleId;

      if (dayData && dayData.shiftId) {
        this.openEditShiftModal(dayData.shiftId);
      } else {
        this.openAddShiftModal(dateStr, vehicleId, driverId);
      }
    },

    renderDriverHistoryTable: function (data) {
      const tbody = document.getElementById('dh-history-tbody');
      if (!tbody) return;

      if (!data.history || data.history.length === 0) {
        tbody.innerHTML = '<tr><td colspan="8" style="text-align:center; padding:30px; color:var(--text-muted);">No shifts or rest day records match the chosen filter. Use the Month/Year navigator or presets above to inspect other periods.</td></tr>';
        this.updateHistoryPagination(data);
        return;
      }

      tbody.innerHTML = data.history.map(item => {
        const dateStr = item.date.substring(0, 10);

        let statusBadge = '';
        if (item.isDayOff) {
          if (item.dayOffType === 'Routine') {
            statusBadge = `<span class="badge" style="background:rgba(139, 92, 246, 0.15); color:#8B5CF6; border:1px solid rgba(139, 92, 246, 0.3);">Routine Rest Day (${item.dayOfWeek})</span>`;
          } else if (item.dayOffType === 'Swapped') {
            statusBadge = `<span class="badge" style="background:rgba(59, 130, 246, 0.15); color:#3B82F6; border:1px solid rgba(59, 130, 246, 0.3);">Swapped Rest Day</span>`;
          } else {
            statusBadge = `<span class="badge" style="background:rgba(236, 72, 153, 0.15); color:#EC4899; border:1px solid rgba(236, 72, 153, 0.3);">Approved Day Off</span>`;
          }
        } else if (item.isVehicleOffRoad) {
          statusBadge = `<span class="badge" style="background:rgba(239, 68, 68, 0.15); color:#EF4444; border:1px solid rgba(239, 68, 68, 0.3);">⚠️ Grounded / Downtime</span>`;
        } else if (item.scheduleStatus === 'Completed') {
          statusBadge = `<span class="badge badge-success">Completed</span>`;
        } else if (item.scheduleStatus === 'Cancelled') {
          statusBadge = `<span class="badge badge-secondary">Cancelled</span>`;
        } else {
          statusBadge = `<span class="badge badge-info">${item.scheduleStatus || 'Scheduled'}</span>`;
        }

        let detailsText = item.notes || '-';
        if (item.occurrenceReason) {
          detailsText = `<strong style="color:#EF4444;">⚠️ ${item.occurrenceReason}</strong>` + (item.notes ? `<br><small style="color:var(--text-muted);">${item.notes}</small>` : '');
        }

        let remText = '';
        if (item.remittanceStatus === 'Exempted') {
          remText = `<span style="color:#10B981; font-weight:600;">KES 0</span> <span class="badge badge-secondary" style="font-size:0.7rem;">Exempted</span>`;
        } else {
          remText = `<strong>${this.fmtMoney(item.remittanceExpectedAmount)}</strong> <span class="badge badge-info" style="font-size:0.7rem;">${item.remittanceStatus || 'Active'}</span>`;
        }

        let actionButtons = '';
        if (item.isDayOff) {
          actionButtons = `
            <div style="display:flex; justify-content:flex-end; gap:6px;">
              <button type="button" class="btn btn-secondary btn-sm" onclick="FleetLedger.openSwapDayOffModal(${data.driverId}, '${dateStr}')" title="Swap this rest day for another day this week" style="font-size:0.75rem; padding:3px 8px;">
                🔄 Swap Day
              </button>
              <button type="button" class="btn btn-secondary btn-sm" onclick="FleetLedger.cancelDriverDayOff(${data.driverId}, '${dateStr}')" title="Cancel rest day and restore driver to duty" style="font-size:0.75rem; padding:3px 8px; color:var(--color-danger);">
                Restore Duty
              </button>
            </div>
          `;
        } else {
          actionButtons = `
            <div style="display:flex; justify-content:flex-end; gap:6px;">
              <button type="button" class="btn btn-primary btn-sm" onclick="FleetLedger.openEditShiftModal(${item.shiftId})" title="Change shift type (Full Day, Half Day, Morning, Evening...)" style="font-size:0.75rem; padding:3px 8px;">
                ✏️ Change Shift
              </button>
              <button type="button" class="btn btn-secondary btn-sm" onclick="FleetLedger.openDriverAdHocDayOffModal(${data.driverId}, '${dateStr}')" title="Give driver day off on this date" style="font-size:0.75rem; padding:3px 8px;">
                Set Day Off
              </button>
            </div>
          `;
        }

        return `
          <tr id="dh-row-${dateStr}">
            <td><strong>${dateStr}</strong></td>
            <td>${item.dayOfWeek}</td>
            <td><strong>${item.vehicleRegistration}</strong></td>
            <td>${item.shiftType}</td>
            <td>${statusBadge}</td>
            <td>${detailsText}</td>
            <td class="num">${remText}</td>
            <td style="text-align:right;">${actionButtons}</td>
          </tr>
        `;
      }).join('');

      this.updateHistoryPagination(data);
    },

    updateHistoryPagination: function (data) {
      const pageInfo = document.getElementById('dh-pagination-info');
      const curPageSpan = document.getElementById('dh-pagination-current');
      const prevBtn = document.getElementById('dh-btn-prev-page');
      const nextBtn = document.getElementById('dh-btn-next-page');

      const total = data.totalCount || 0;
      const page = data.page || 1;
      const pageSize = data.pageSize || 25;
      const totalPages = data.totalPages || 1;

      const from = total === 0 ? 0 : (page - 1) * pageSize + 1;
      const to = Math.min(page * pageSize, total);

      if (pageInfo) pageInfo.textContent = `Showing ${from} to ${to} of ${total} entries`;
      if (curPageSpan) curPageSpan.textContent = `Page ${page} of ${Math.max(1, totalPages)}`;

      if (prevBtn) prevBtn.disabled = page <= 1;
      if (nextBtn) nextBtn.disabled = page >= totalPages;
    },

    navHistoryMonth: function (direction) {
      let m = this._historyCurrentMonth + direction;
      let y = this._historyCurrentYear;
      if (m < 1) {
        m = 12;
        y -= 1;
      } else if (m > 12) {
        m = 1;
        y += 1;
      }
      this._historyCurrentMonth = m;
      this._historyCurrentYear = y;
      this._historyPage = 1;
      this._historyFromDate = null;
      this._historyToDate = null;

      const mSel = document.getElementById('dh-filter-month');
      const ySel = document.getElementById('dh-filter-year');
      if (mSel) mSel.value = m.toString();
      if (ySel) ySel.value = y.toString();

      this.loadSelectedDriverHistory();
    },

    onHistoryFilterChange: function () {
      const mSel = document.getElementById('dh-filter-month');
      const ySel = document.getElementById('dh-filter-year');
      const typeSel = document.getElementById('dh-filter-type');

      if (mSel) this._historyCurrentMonth = parseInt(mSel.value) || 1;
      if (ySel) this._historyCurrentYear = parseInt(ySel.value) || new Date().getFullYear();
      if (typeSel) this._historyFilterType = typeSel.value || 'all';

      this._historyPage = 1;
      this._historyFromDate = null;
      this._historyToDate = null;

      this.loadSelectedDriverHistory();
    },

    debounceHistorySearch: function () {
      clearTimeout(this._historySearchDebounce);
      this._historySearchDebounce = setTimeout(() => {
        const searchInput = document.getElementById('dh-filter-search');
        this._historySearchTerm = searchInput ? searchInput.value.trim() : '';
        this._historyPage = 1;
        this.loadSelectedDriverHistory();
      }, 300);
    },

    jumpToHistoryDate: function () {
      const jumpInput = document.getElementById('dh-jump-date');
      if (!jumpInput || !jumpInput.value) {
        alert('Please choose a date to jump to.');
        return;
      }
      const targetDate = jumpInput.value;
      const parts = targetDate.split('-');
      if (parts.length === 3) {
        this._historyCurrentYear = parseInt(parts[0]);
        this._historyCurrentMonth = parseInt(parts[1]);
        this._historyPage = 1;
        this._historyFromDate = null;
        this._historyToDate = null;

        const mSel = document.getElementById('dh-filter-month');
        const ySel = document.getElementById('dh-filter-year');
        if (mSel) mSel.value = this._historyCurrentMonth.toString();
        if (ySel) ySel.value = this._historyCurrentYear.toString();

        this.loadSelectedDriverHistory().then(() => {
          setTimeout(() => {
            this.inspectCalendarDay(targetDate);
            const row = document.getElementById(`dh-row-${targetDate}`);
            if (row) {
              row.scrollIntoView({ behavior: 'smooth', block: 'center' });
              row.classList.add('selected-view-row');
            }
          }, 300);
        });
      }
    },

    setHistoryPreset: function (preset) {
      const now = new Date();
      this._historyPage = 1;

      if (preset === 'this_month') {
        this._historyCurrentYear = now.getFullYear();
        this._historyCurrentMonth = now.getMonth() + 1;
        this._historyFromDate = null;
        this._historyToDate = null;
      } else if (preset === 'last_month') {
        let m = now.getMonth();
        let y = now.getFullYear();
        if (m === 0) { m = 12; y -= 1; }
        this._historyCurrentYear = y;
        this._historyCurrentMonth = m;
        this._historyFromDate = null;
        this._historyToDate = null;
      } else if (preset === 'last_90_days') {
        const fromD = new Date();
        fromD.setDate(fromD.getDate() - 90);
        this._historyFromDate = fromD.toISOString().substring(0, 10);
        this._historyToDate = now.toISOString().substring(0, 10);
      } else if (preset === 'this_year') {
        this._historyCurrentYear = now.getFullYear();
        this._historyFromDate = `${now.getFullYear()}-01-01`;
        this._historyToDate = `${now.getFullYear()}-12-31`;
      } else if (preset === 'all_time') {
        this._historyFromDate = '2020-01-01';
        this._historyToDate = '2030-12-31';
      }

      const mSel = document.getElementById('dh-filter-month');
      const ySel = document.getElementById('dh-filter-year');
      if (mSel) mSel.value = this._historyCurrentMonth.toString();
      if (ySel) ySel.value = this._historyCurrentYear.toString();

      this.loadSelectedDriverHistory();
    },

    setHistoryViewMode: function (mode) {
      const calContainer = document.getElementById('dh-monthly-calendar-container');
      if (calContainer) calContainer.style.display = 'block';
    },

    navHistoryPage: function (direction) {
      this._historyPage += direction;
      if (this._historyPage < 1) this._historyPage = 1;
      this.loadSelectedDriverHistory();
    },

    onHistoryPageSizeChange: function () {
      const sizeSel = document.getElementById('dh-table-page-size');
      if (sizeSel) {
        this._historyPageSize = parseInt(sizeSel.value) || 25;
        this._historyPage = 1;
        this.loadSelectedDriverHistory();
      }
    },

    openSetRoutineDayOffModal: function (driverId = null) {
      const id = driverId || this._selectedHistoryDriverId;
      if (!id) {
        alert('Please select a driver first.');
        return;
      }

      const driver = (this._cachedShiftDrivers && this._cachedShiftDrivers.find(d => d.id === parseInt(id))) || this._currentDriverHistoryData;
      document.getElementById('routine-driver-id').value = id;
      document.getElementById('routine-driver-name').value = driver ? (driver.fullName || driver.driverName) : `Driver #${id}`;

      const curVal = this._currentDriverHistoryData && this._currentDriverHistoryData.routineDayOff !== null && this._currentDriverHistoryData.routineDayOff !== undefined
        ? this._currentDriverHistoryData.routineDayOff.toString()
        : '';
      document.getElementById('routine-day-select').value = curVal;
      document.getElementById('routine-reason').value = '';

      this.openModal('modal-driver-routine-day-off');
    },

    submitRoutineDayOff: async function (e) {
      if (e) e.preventDefault();
      const driverId = document.getElementById('routine-driver-id').value;
      const daySelect = document.getElementById('routine-day-select').value;
      const reason = document.getElementById('routine-reason').value.trim();

      const dayOfWeekVal = daySelect === '' ? null : parseInt(daySelect);

      try {
        const res = await fetch(`/api/shifts/driver/${driverId}/routine-day-off`, {
          method: 'PUT',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ dayOfWeek: dayOfWeekVal, reason: reason })
        });

        if (!res.ok) {
          const err = await res.json();
          throw new Error(err.message || 'Failed to update routine rest day.');
        }

        const data = await res.json();
        this.closeModals();
        this.showToast('Routine Rest Day Saved', `Driver routine rest day updated to ${data.routineDayOffName}.`, 'success');
        await this.loadSelectedDriverHistory(driverId);
        await this.loadShifts();
        if (this._selectedModalHistoryDriverId) await this.refreshModalHistory();
      } catch (err) {
        alert(err.message);
      }
    },

    openSwapDayOffModal: function (driverId = null, fromDate = null) {
      const id = driverId || this._selectedHistoryDriverId;
      if (!id) {
        alert('Please select a driver first.');
        return;
      }

      const driver = (this._cachedShiftDrivers && this._cachedShiftDrivers.find(d => d.id === parseInt(id))) || this._currentDriverHistoryData;
      document.getElementById('swap-driver-id').value = id;
      document.getElementById('swap-driver-name').value = driver ? (driver.fullName || driver.driverName) : `Driver #${id}`;

      if (fromDate) {
        document.getElementById('swap-from-date').value = fromDate;
      } else {
        document.getElementById('swap-from-date').value = new Date().toISOString().substring(0, 10);
      }
      document.getElementById('swap-to-date').value = '';
      document.getElementById('swap-reason').value = '';

      this.openModal('modal-swap-day-off');
    },

    submitSwapDayOff: async function (e) {
      if (e) e.preventDefault();
      const driverId = document.getElementById('swap-driver-id').value;
      const fromDate = document.getElementById('swap-from-date').value;
      const toDate = document.getElementById('swap-to-date').value;
      const reason = document.getElementById('swap-reason').value.trim();

      if (!fromDate || !toDate) {
        alert('Please specify both the date to move from and the new rest date.');
        return;
      }

      try {
        const res = await fetch(`/api/shifts/driver/${driverId}/swap-day-off`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ fromDate, toDate, reason })
        });

        if (!res.ok) {
          const err = await res.json();
          throw new Error(err.message || 'Failed to swap rest day.');
        }

        this.closeModals();
        this.showToast('Rest Day Swapped', `Moved rest day from ${fromDate} to ${toDate} for this week.`, 'success');
        await this.loadSelectedDriverHistory(driverId);
        await this.loadShifts();
        if (this._selectedModalHistoryDriverId) await this.refreshModalHistory();
      } catch (err) {
        alert(err.message);
      }
    },

    openDriverAdHocDayOffModal: function (driverId = null, targetDate = null) {
      const id = driverId || this._selectedHistoryDriverId;
      if (!id) {
        alert('Please select a driver first.');
        return;
      }

      const driver = (this._cachedShiftDrivers && this._cachedShiftDrivers.find(d => d.id === parseInt(id))) || this._currentDriverHistoryData;
      document.getElementById('adhoc-driver-id').value = id;
      document.getElementById('adhoc-driver-name').value = driver ? (driver.fullName || driver.driverName) : `Driver #${id}`;
      document.getElementById('adhoc-date').value = targetDate || new Date().toISOString().substring(0, 10);
      document.getElementById('adhoc-reason').value = '';
      document.getElementById('adhoc-exempt-remittance').checked = true;

      this.openModal('modal-driver-adhoc-day-off');
    },

    submitDriverAdHocDayOff: async function (e) {
      if (e) e.preventDefault();
      const driverId = document.getElementById('adhoc-driver-id').value;
      const date = document.getElementById('adhoc-date').value;
      const reason = document.getElementById('adhoc-reason').value.trim();
      const exemptTarget = document.getElementById('adhoc-exempt-remittance').checked;

      if (!date) {
        alert('Please choose a date.');
        return;
      }

      try {
        const res = await fetch(`/api/shifts/driver/${driverId}/adhoc-day-off`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ date, reason, exemptVehicleTarget: exemptTarget })
        });

        if (!res.ok) {
          const err = await res.json();
          throw new Error(err.message || 'Failed to grant day off.');
        }

        this.closeModals();
        this.showToast('Day Off Approved', `Approved day off on ${date}.`, 'success');
        await this.loadSelectedDriverHistory(driverId);
        await this.loadShifts();
        if (this._selectedModalHistoryDriverId) await this.refreshModalHistory();
      } catch (err) {
        alert(err.message);
      }
    },

    cancelDriverDayOff: async function (driverId, date) {
      if (!confirm(`Are you sure you want to cancel the day off on ${date} and restore the driver to regular working duty?`)) return;

      try {
        const res = await fetch(`/api/shifts/driver/${driverId}/cancel-day-off`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ date, reason: 'Restored to duty by fleet owner' })
        });

        if (!res.ok) {
          const err = await res.json();
          throw new Error(err.message || 'Failed to cancel day off.');
        }

        this.showToast('Restored to Duty', `Driver restored to working schedule on ${date}.`, 'info');
        await this.loadSelectedDriverHistory(driverId);
        await this.loadShifts();
        if (this._selectedModalHistoryDriverId) await this.refreshModalHistory();
      } catch (err) {
        alert(err.message);
      }
    },

    openVehicleOccurrenceModal: function (vehicleId = null) {
      return this.openUnifiedServiceModal(vehicleId, null, 'downtime');
    },

    onOccurrenceTypeSelectChange: function () {
      const typeSelect = document.getElementById('occurrence-type-select');
      const selectedVal = typeSelect?.value || '';
      const exemptEl = document.getElementById('occurrence-exempt-remittance');
      const customWrap = document.getElementById('occurrence-custom-target-wrap');
      const updateStatusEl = document.getElementById('occurrence-update-vehicle-status');
      const hintEl = document.getElementById('occurrence-type-impact-hint');

      let exemptTarget = true;
      let vehicleStatus = 'UnderMaintenance';

      if (Array.isArray(this._cachedOccurrenceTypeLookups) && selectedVal) {
        const matched = this._cachedOccurrenceTypeLookups.find(t =>
          (t.code || '').toLowerCase() === selectedVal.toLowerCase() ||
          (t.displayName || '').toLowerCase() === selectedVal.toLowerCase()
        );
        if (matched && matched.metadataJson) {
          try {
            const meta = JSON.parse(matched.metadataJson);
            if (typeof meta.exemptTarget === 'boolean') exemptTarget = meta.exemptTarget;
            if (meta.vehicleStatus) vehicleStatus = meta.vehicleStatus;
          } catch (_) { }
        }
      }

      if (exemptEl) exemptEl.checked = exemptTarget;
      if (customWrap) customWrap.style.display = exemptTarget ? 'none' : 'block';
      if (updateStatusEl) {
        updateStatusEl.checked = (vehicleStatus === 'UnderMaintenance' || vehicleStatus === 'Suspended');
      }
      if (hintEl) {
        const targetLabel = exemptTarget ? 'Exempts Daily Target (KES 0)' : 'Custom / Reduced Daily Target';
        hintEl.textContent = `Default policy for this type: ${targetLabel} • Vehicle Status → ${vehicleStatus}`;
      }
    },

    submitVehicleOccurrence: async function (e) {
      if (e) e.preventDefault();
      const vehicleId = document.getElementById('occurrence-vehicle-select').value;
      const startDate = document.getElementById('occurrence-start-date').value;
      const endDate = document.getElementById('occurrence-end-date').value;
      const occurrenceType = document.getElementById('occurrence-type-select').value;
      const reason = document.getElementById('occurrence-reason').value.trim();
      const exemptRemittance = document.getElementById('occurrence-exempt-remittance').checked;
      const customTargetVal = document.getElementById('occurrence-custom-target')?.value;
      const customExpectedAmount = (!exemptRemittance && customTargetVal !== '' && customTargetVal !== undefined)
        ? parseFloat(customTargetVal)
        : null;
      const updateVehicleStatus = document.getElementById('occurrence-update-vehicle-status')?.checked ?? true;

      if (!vehicleId || !startDate || !reason) {
        alert('Please fill out vehicle, start date, and reason.');
        return;
      }

      try {
        const res = await fetch('/api/shifts/vehicle-occurrence', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            vehicleId: parseInt(vehicleId),
            startDate,
            endDate: endDate || null,
            occurrenceType,
            reason,
            exemptRemittance,
            customExpectedAmount,
            updateVehicleStatus
          })
        });

        if (!res.ok) {
          const err = await res.json();
          throw new Error(err.message || 'Failed to log occurrence.');
        }

        this.closeModals();
        this.showToast('Occurrence Logged', 'Vehicle downtime recorded. Vehicle status, expected remittances, and driver shifts updated.', 'success');
        this._dashboardCache = {};
        this._lastRenderedSignatures = {};
        this.loadDashboard(null, { silent: true, force: true });

        if (this.activeSection === 'vehicle-downtime') {
          await this.loadVehicleDowntimePage();
        } else if (this._shiftsCurrentView === 'history' && this._selectedHistoryDriverId) {
          await this.loadSelectedDriverHistory(this._selectedHistoryDriverId);
        } else if (this.activeSection === 'shifts') {
          await this.loadShifts();
        }
      } catch (err) {
        alert(err.message);
      }
    },

    _cachedVehicleDowntimeItems: [],
    _cachedVehicleDowntimeIncidents: [],

    groupVehicleDowntimeIncidents: function (items) {
      if (!Array.isArray(items) || items.length === 0) return [];

      // Sort ascending by vehicleId, then date so contiguous days for the same incident merge cleanly
      const sorted = [...items].sort((a, b) => {
        if (a.vehicleId !== b.vehicleId) return a.vehicleId - b.vehicleId;
        return (a.date || '').localeCompare(b.date || '');
      });

      const incidents = [];
      let current = null;

      for (const item of sorted) {
        const occKey = `${item.occurrenceType || ''}||${item.occurrenceReason || ''}`.toLowerCase();
        let isContiguousSameIncident = false;

        if (current && current.vehicleId === item.vehicleId && current._occKey === occKey) {
          const prevDate = new Date(current.endDate + 'T00:00:00');
          const curDate = new Date(item.date + 'T00:00:00');
          const diffDays = Math.round((curDate - prevDate) / (1000 * 60 * 60 * 24));
          if (diffDays >= 0 && diffDays <= 1) {
            isContiguousSameIncident = true;
          }
        }

        if (!isContiguousSameIncident) {
          current = {
            incidentId: `inc_${item.vehicleId}_${item.remittanceId}`,
            _occKey: occKey,
            vehicleId: item.vehicleId,
            vehicleRegistration: item.vehicleRegistration,
            vehicleMakeModel: item.vehicleMakeModel,
            vehicleStatus: item.vehicleStatus,
            driverId: item.driverId,
            driverName: item.driverName,
            driverNames: item.driverName ? [item.driverName] : [],
            occurrenceType: item.occurrenceType,
            occurrenceReason: item.occurrenceReason,
            fullOccurrenceText: item.fullOccurrenceText,
            startDate: item.date,
            endDate: item.date,
            startDayOfWeek: item.dayOfWeek,
            endDayOfWeek: item.dayOfWeek,
            daysCount: 1,
            isActiveToday: !!item.isToday,
            totalStandardTarget: item.standardTarget || 0,
            totalAdjustedTarget: item.adjustedTarget || 0,
            totalExemptedAmount: item.exemptedAmount || 0,
            isFullExemption: !!item.isFullExemption,
            remittanceIds: [item.remittanceId],
            days: [item]
          };
          incidents.push(current);
        } else {
          current.endDate = item.date;
          current.endDayOfWeek = item.dayOfWeek;
          current.daysCount += 1;
          if (item.isToday) current.isActiveToday = true;
          current.totalStandardTarget += (item.standardTarget || 0);
          current.totalAdjustedTarget += (item.adjustedTarget || 0);
          current.totalExemptedAmount += (item.exemptedAmount || 0);
          if (!item.isFullExemption) current.isFullExemption = false;
          if (item.driverName && !current.driverNames.includes(item.driverName)) {
            current.driverNames.push(item.driverName);
          }
          current.driverName = current.driverNames.join(', ');
          current.remittanceIds.push(item.remittanceId);
          current.days.push(item);
        }
      }

      // Sort incidents most recent first (by endDate desc, then startDate desc)
      return incidents.sort((a, b) => {
        const cmp = (b.endDate || '').localeCompare(a.endDate || '');
        return cmp !== 0 ? cmp : (b.startDate || '').localeCompare(a.startDate || '');
      });
    },

    loadVehicleDowntimePage: function () {
      this._unifiedFilterCategory = 'downtime';
      return this.loadMaintenance();
    },

    renderVehicleDowntimeTable: function () {
      const tbody = document.getElementById('downtime-table-body');
      if (!tbody) return;

      const searchTerm = (document.getElementById('downtime-search-filter')?.value || '').trim().toLowerCase();
      let incidents = this._cachedVehicleDowntimeIncidents || [];

      if (searchTerm) {
        incidents = incidents.filter(inc =>
          (inc.vehicleRegistration || '').toLowerCase().includes(searchTerm) ||
          (inc.driverName || '').toLowerCase().includes(searchTerm) ||
          (inc.occurrenceType || '').toLowerCase().includes(searchTerm) ||
          (inc.occurrenceReason || '').toLowerCase().includes(searchTerm) ||
          (inc.startDate || '').toLowerCase().includes(searchTerm) ||
          (inc.endDate || '').toLowerCase().includes(searchTerm)
        );
      }

      if (incidents.length === 0) {
        tbody.innerHTML = `
          <tr>
            <td colspan="8" style="text-align:center; padding:36px 20px; color:var(--text-muted);">
              No vehicle downtime or off-road servicing occurrences recorded yet.<br>
              <small>Click <strong>"+ Log Vehicle Downtime / Servicing"</strong> above when a vehicle goes to the garage or has a breakdown.</small>
            </td>
          </tr>
        `;
        return;
      }

      tbody.innerHTML = incidents.map(inc => {
        const vehStatusBadge = inc.vehicleStatus === 'Active'
          ? '<span class="badge badge-success" style="font-size:0.68rem;">Active</span>'
          : `<span class="badge badge-warning" style="font-size:0.68rem;">${this.escapeHtml(inc.vehicleStatus)}</span>`;

        const periodHtml = inc.daysCount === 1
          ? `<div><strong>${this.escapeHtml(inc.startDate)}</strong></div>
             <div style="font-size:0.75rem; color:var(--text-muted); margin-top:2px;">
               ${this.escapeHtml(inc.startDayOfWeek)} &bull; <span class="badge badge-secondary" style="font-size:0.68rem; padding:1px 6px;">1 Day</span>
               ${inc.isActiveToday ? ' &bull; <strong style="color:#F59E0B;">Today</strong>' : ''}
             </div>`
          : `<div><strong>${this.escapeHtml(inc.startDate)}</strong> <span style="color:var(--text-muted);">→</span> <strong>${this.escapeHtml(inc.endDate)}</strong></div>
             <div style="font-size:0.75rem; color:var(--text-muted); margin-top:3px; display:flex; align-items:center; gap:6px; flex-wrap:wrap;">
               <span class="badge badge-info" style="font-size:0.7rem; padding:1px 7px; font-weight:700;">${inc.daysCount} Days</span>
               <span>${this.escapeHtml(inc.startDayOfWeek.substring(0, 3))} – ${this.escapeHtml(inc.endDayOfWeek.substring(0, 3))}</span>
               ${inc.isActiveToday ? '<span class="badge badge-warning" style="font-size:0.68rem; padding:1px 6px;">Active Today</span>' : ''}
             </div>`;

        const targetCell = inc.isFullExemption
          ? `<span class="badge badge-warning" style="font-weight:700;">KES 0 (Exempted)</span>
             <div style="font-size:0.72rem; color:#F59E0B; margin-top:2px;">Waived: ${this.fmtMoney(inc.totalExemptedAmount)}</div>`
          : `<strong>${this.fmtMoney(inc.totalAdjustedTarget)}</strong>
             <div style="font-size:0.72rem; color:#F59E0B; margin-top:2px;">Waived: -${this.fmtMoney(inc.totalExemptedAmount)}</div>`;

        const impactBadge = inc.isFullExemption
          ? `<span class="badge badge-danger" style="font-size:0.74rem;">🔴 Grounded (${inc.daysCount}d) &bull; Target Waived</span>`
          : `<span class="badge badge-warning" style="font-size:0.74rem;">🟠 Partial (${inc.daysCount}d) &bull; Target Reduced</span>`;

        const driverCell = inc.driverId
          ? `<button type="button" class="btn-link" onclick="FleetLedger.viewDriverDetails(${inc.driverId})" style="padding:0; background:none; border:none; color:var(--color-primary); font-weight:600; cursor:pointer; text-decoration:underline;">${this.escapeHtml(inc.driverName)}</button>`
          : `<span style="color:var(--text-muted);">Unassigned</span>`;

        return `
          <tr>
            <td data-label="Period & Duration">${periodHtml}</td>
            <td data-label="Vehicle">
              <div style="display:flex; align-items:center; gap:6px; flex-wrap:wrap;">
                <button type="button" class="btn-link" onclick="FleetLedger.viewVehicleDetails(${inc.vehicleId})" style="padding:0; background:none; border:none; color:var(--text-primary); font-weight:700; cursor:pointer; text-decoration:underline;">
                  ${this.escapeHtml(inc.vehicleRegistration)}
                </button>
                ${vehStatusBadge}
              </div>
              <div style="font-size:0.75rem; color:var(--text-muted);">${this.escapeHtml(inc.vehicleMakeModel || '')}</div>
            </td>
            <td data-label="Assigned Driver">${driverCell}</td>
            <td data-label="Occurrence & Reason" style="max-width:260px; word-break:break-word;">
              <div style="font-weight:600; color:#F59E0B; font-size:0.84rem;">${this.escapeHtml(inc.occurrenceType)}</div>
              <div style="font-size:0.8rem; color:var(--text-secondary);">${this.escapeHtml(inc.occurrenceReason)}</div>
            </td>
            <td data-label="Total Standard Target" class="num" style="color:var(--text-muted); text-decoration:${inc.totalExemptedAmount > 0 ? 'line-through' : 'none'};">
              ${this.fmtMoney(inc.totalStandardTarget)}
            </td>
            <td data-label="Adjusted Target" class="num">${targetCell}</td>
            <td data-label="Shift & Remittance Impact">${impactBadge}</td>
            <td data-label="Actions" style="text-align:right;">
              <div class="table-actions" style="display:inline-flex; gap:6px; align-items:center; justify-content:flex-end; white-space:nowrap;">
                <button type="button" class="btn btn-primary btn-sm" style="font-size:0.76rem; padding:5px 11px; display:inline-flex; align-items:center; gap:5px;" onclick="FleetLedger.viewVehicleOccurrenceDetails('${inc.incidentId}')" title="View full incident details and affected daily breakdown">
                  👁️ View
                </button>
                <button type="button" class="btn btn-secondary btn-sm" style="font-size:0.76rem; padding:5px 10px;" onclick="FleetLedger.restoreVehicleOccurrenceIncident('${inc.incidentId}')" title="Restore entire incident to active service">
                  Restore
                </button>
              </div>
            </td>
          </tr>
        `;
      }).join('');
    },

    viewVehicleOccurrenceDetails: function (incidentId) {
      const inc = (this._cachedVehicleDowntimeIncidents || []).find(i => i.incidentId === incidentId);
      if (!inc) return;

      this._currentViewedIncidentId = incidentId;

      const listContainer = document.getElementById('downtime-list-view-container');
      const detailContainer = document.getElementById('downtime-detail-view-container');
      if (listContainer) listContainer.style.display = 'none';
      if (detailContainer) detailContainer.style.display = 'block';

      const pageTitle = document.getElementById('page-title');
      if (pageTitle) {
        pageTitle.textContent = `Vehicle Downtime Incident - ${inc.vehicleRegistration}`;
      }

      const titleEl = document.getElementById('voc-detail-title');
      const statusBadge = document.getElementById('voc-detail-status-badge');
      const activeBadge = document.getElementById('voc-detail-active-badge');
      const subtitleEl = document.getElementById('voc-detail-subtitle');

      if (titleEl) titleEl.textContent = `${inc.vehicleRegistration} — ${inc.occurrenceType}`;
      if (statusBadge) {
        statusBadge.textContent = inc.vehicleStatus || 'UnderMaintenance';
        statusBadge.className = inc.vehicleStatus === 'Active' ? 'badge badge-success' : 'badge badge-warning';
      }
      if (activeBadge) {
        activeBadge.style.display = inc.isActiveToday ? 'inline-block' : 'none';
      }
      if (subtitleEl) {
        subtitleEl.textContent = `${inc.vehicleMakeModel || 'Fleet Vehicle'} • ${inc.daysCount === 1 ? inc.startDate : `${inc.startDate} to ${inc.endDate}`} (${inc.daysCount} ${inc.daysCount === 1 ? 'Day' : 'Days'})`;
      }

      const durEl = document.getElementById('voc-detail-duration');
      const datesEl = document.getElementById('voc-detail-dates');
      const drvEl = document.getElementById('voc-detail-driver');
      const impEl = document.getElementById('voc-detail-impact');
      const stdEl = document.getElementById('voc-detail-std-target');
      const adjEl = document.getElementById('voc-detail-adj-target');
      const exmEl = document.getElementById('voc-detail-exempted');
      const typeEl = document.getElementById('voc-detail-type');
      const reasonEl = document.getElementById('voc-detail-reason');
      const daysBadge = document.getElementById('voc-detail-days-badge');

      if (durEl) durEl.textContent = `${inc.daysCount} ${inc.daysCount === 1 ? 'Day' : 'Days'}`;
      if (datesEl) datesEl.textContent = inc.daysCount === 1 ? `${inc.startDate} (${inc.startDayOfWeek})` : `${inc.startDate} → ${inc.endDate}`;
      if (drvEl) drvEl.textContent = inc.driverName || 'Unassigned';
      if (impEl) impEl.textContent = inc.isFullExemption ? 'Off-Road (Grounded • Target Waived)' : 'Partial Shift (Target Reduced)';
      if (stdEl) stdEl.textContent = this.fmtMoney(inc.totalStandardTarget);
      if (adjEl) adjEl.textContent = `Adjusted Target: ${this.fmtMoney(inc.totalAdjustedTarget)}`;
      if (exmEl) exmEl.textContent = this.fmtMoney(inc.totalExemptedAmount);
      if (typeEl) typeEl.textContent = inc.occurrenceType || 'Maintenance';
      if (reasonEl) reasonEl.textContent = inc.occurrenceReason || '-';
      if (daysBadge) daysBadge.textContent = `${inc.daysCount} affected ${inc.daysCount === 1 ? 'day' : 'days'}`;

      const viewVehBtn = document.getElementById('btn-voc-view-vehicle');
      if (viewVehBtn) {
        viewVehBtn.onclick = () => this.viewVehicleDetails(inc.vehicleId);
      }

      const viewDrvBtn = document.getElementById('btn-voc-view-driver');
      if (viewDrvBtn) {
        if (inc.driverId) {
          viewDrvBtn.style.display = 'inline-flex';
          viewDrvBtn.onclick = () => {
            this.navigateTo('shifts');
            this.openDriverShiftHistoryView(inc.driverId, inc.driverName || 'Driver');
          };
        } else {
          viewDrvBtn.style.display = 'none';
        }
      }

      const restoreAllBtn = document.getElementById('btn-voc-restore-all');
      if (restoreAllBtn) {
        restoreAllBtn.onclick = () => this.restoreVehicleOccurrenceIncident(inc.incidentId);
      }

      const logMaintBtn = document.getElementById('btn-voc-log-maintenance');
      if (logMaintBtn) {
        logMaintBtn.onclick = () => this.openMaintenanceModalForIncident(inc.incidentId);
      }
      const logMaintCardBtn = document.getElementById('btn-voc-log-maintenance-card');
      if (logMaintCardBtn) {
        logMaintCardBtn.onclick = () => this.openMaintenanceModalForIncident(inc.incidentId);
      }

      const daysTbody = document.getElementById('voc-detail-days-tbody');
      if (daysTbody) {
        daysTbody.innerHTML = (inc.days || []).map(day => {
          const dayStatusBadge = day.isFullExemption
            ? '<span class="badge badge-danger" style="font-size:0.72rem;">🔴 Grounded (Target Exempted)</span>'
            : `<span class="badge badge-warning" style="font-size:0.72rem;">🟠 ${this.escapeHtml(day.shiftStatus || 'Reduced Shift')}</span>`;

          const dayDriverCell = day.driverId
            ? `<button type="button" class="btn-link" onclick="FleetLedger.viewDriverDetails(${day.driverId})" style="padding:0; background:none; border:none; color:var(--color-primary); font-weight:600; cursor:pointer; text-decoration:underline;">${this.escapeHtml(day.driverName)}</button>`
            : `<span style="color:var(--text-muted);">${this.escapeHtml(day.driverName || 'Unassigned')}</span>`;

          return `
            <tr>
              <td data-label="Operating Date">
                <strong>${this.escapeHtml(day.date)}</strong>
                ${day.isToday ? '<span class="badge badge-warning" style="font-size:0.65rem; margin-left:4px;">Today</span>' : ''}
              </td>
              <td data-label="Day of Week">${this.escapeHtml(day.dayOfWeek)}</td>
              <td data-label="Assigned Driver">${dayDriverCell}</td>
              <td data-label="Logged Notes" style="max-width:260px; word-break:break-word; color:var(--text-secondary); font-size:0.82rem;">
                ${this.escapeHtml(day.occurrenceReason || inc.occurrenceReason || '-')}
              </td>
              <td data-label="Standard Target" class="num" style="color:var(--text-muted); text-decoration:${day.exemptedAmount > 0 ? 'line-through' : 'none'};">${this.fmtMoney(day.standardTarget)}</td>
              <td data-label="Adjusted Target" class="num"><strong>${day.isFullExemption ? 'KES 0 (Exempted)' : this.fmtMoney(day.adjustedTarget)}</strong></td>
              <td data-label="Shift & Remittance Status">${dayStatusBadge}</td>
              <td data-label="Action" style="text-align:right;">
                <button type="button" class="btn btn-secondary btn-sm" style="font-size:0.76rem; padding:4px 10px;" onclick="FleetLedger.restoreVehicleOccurrence(${day.remittanceId}, '${this.escapeHtml(day.vehicleRegistration)}', '${this.escapeHtml(day.date)}')">
                  Restore Day
                </button>
              </td>
            </tr>
          `;
        }).join('');
      }

      this.loadIncidentMaintenanceRecords(inc);
      window.scrollTo({ top: 0, behavior: 'smooth' });
    },

    loadIncidentMaintenanceRecords: async function (inc) {
      const tbody = document.getElementById('voc-detail-maintenance-tbody');
      const totalBadge = document.getElementById('voc-detail-maint-total-badge');
      if (!tbody || !inc) return;

      tbody.innerHTML = '<tr><td colspan="6" style="text-align:center; padding:18px; color:var(--text-muted);">Loading workshop repair records...</td></tr>';

      try {
        const res = await fetch(`/api/maintenance?vehicleId=${inc.vehicleId}`);
        if (!res.ok) throw new Error('Failed to load maintenance logs');
        const allRecords = await res.json();

        // Filter records falling within or near the incident window (-2 days to +7 days) or matching the incident reason
        const startDt = new Date((inc.startDate || '2000-01-01') + 'T00:00:00');
        startDt.setDate(startDt.getDate() - 2);
        const endDt = new Date((inc.endDate || inc.startDate || '2099-12-31') + 'T23:59:59');
        endDt.setDate(endDt.getDate() + 7);
        const reasonLower = (inc.occurrenceReason || '').toLowerCase();

        const periodRecords = (allRecords || []).filter(m => {
          const mDate = m.serviceDate ? new Date(m.serviceDate) : null;
          const inWindow = mDate && mDate >= startDt && mDate <= endDt;
          const matchesDesc = reasonLower && (m.description || '').toLowerCase().includes(reasonLower);
          return inWindow || matchesDesc;
        });

        const recordsToShow = periodRecords.length > 0 ? periodRecords : (allRecords || []).slice(0, 5);
        const totalCost = periodRecords.reduce((sum, m) => sum + (m.cost || 0), 0);
        if (totalBadge) {
          totalBadge.textContent = `Incident Repair Cost: ${this.fmtMoney(totalCost)}`;
        }

        if (recordsToShow.length === 0) {
          tbody.innerHTML = `
            <tr>
              <td colspan="6" style="text-align:center; padding:24px 16px; color:var(--text-muted);">
                No workshop repair or service costs logged for <strong>${this.escapeHtml(inc.vehicleRegistration)}</strong> during this downtime yet.<br>
                <small>Click <strong>"+ Log Repair Cost for this Incident"</strong> above to record the garage bill and automatically post it to Expenses.</small>
              </td>
            </tr>
          `;
          return;
        }

        tbody.innerHTML = recordsToShow.map(m => {
          const sDate = m.serviceDate ? m.serviceDate.substring(0, 10) : '-';
          const isDuringIncident = periodRecords.includes(m);
          return `
            <tr>
              <td data-label="Service Date">
                <strong>${this.escapeHtml(sDate)}</strong>
                ${isDuringIncident ? '<span class="badge badge-info" style="font-size:0.65rem; margin-left:4px;">Linked Period</span>' : '<span class="badge badge-secondary" style="font-size:0.65rem; margin-left:4px;">Vehicle History</span>'}
              </td>
              <td data-label="Service Type"><span class="badge badge-warning">${this.escapeHtml(m.maintenanceType || 'Service')}</span></td>
              <td data-label="Workshop / Garage">${this.escapeHtml(m.garage || '-')}</td>
              <td data-label="Odometer" class="num">${(m.mileage || 0).toLocaleString()} km</td>
              <td data-label="Work Performed">${this.escapeHtml(m.description || '-')}</td>
              <td data-label="Repair Cost" class="num"><strong>${this.fmtMoney(m.cost || 0)}</strong></td>
            </tr>
          `;
        }).join('');
      } catch (err) {
        tbody.innerHTML = '<tr><td colspan="6" style="text-align:center; padding:18px; color:var(--color-danger);">Could not load maintenance records.</td></tr>';
      }
    },

    backToVehicleDowntimeList: function (skipScroll) {
      this._currentViewedIncidentId = null;
      const listContainer = document.getElementById('downtime-list-view-container');
      const detailContainer = document.getElementById('downtime-detail-view-container');
      if (detailContainer) detailContainer.style.display = 'none';
      if (listContainer) listContainer.style.display = 'block';

      const pageTitle = document.getElementById('page-title');
      if (pageTitle) {
        pageTitle.textContent = 'Vehicle Downtime & Occurrences';
      }
      if (!skipScroll) {
        window.scrollTo({ top: 0, behavior: 'smooth' });
      }
    },

    restoreVehicleOccurrenceIncident: async function (incidentId) {
      const inc = (this._cachedVehicleDowntimeIncidents || []).find(i => i.incidentId === incidentId);
      if (!inc) return;

      const periodLabel = inc.daysCount === 1
        ? inc.startDate
        : `${inc.startDate} to ${inc.endDate} (${inc.daysCount} days)`;

      if (!confirm(`Restore ${inc.vehicleRegistration} to active service for ${periodLabel}?\n\nThis will:\n• Restore standard daily remittance targets across all ${inc.daysCount} day(s)\n• Restore the assigned driver's shift schedule back to normal duty\n• Set the vehicle status back to Active`)) {
        return;
      }

      try {
        const res = await fetch('/api/shifts/vehicle-occurrence/restore', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ remittanceIds: inc.remittanceIds })
        });

        if (!res.ok) {
          const err = await res.json().catch(() => ({}));
          throw new Error(err.message || 'Failed to restore incident to service.');
        }

        this.backToVehicleDowntimeList();
        this.showToast('Restored to Service', `${inc.vehicleRegistration} restored to active service for ${periodLabel}.`, 'success');
        this._dashboardCache = {};
        this._lastRenderedSignatures = {};
        this.loadDashboard(null, { silent: true, force: true });
        await this.loadVehicleDowntimePage();
      } catch (err) {
        alert(err.message);
      }
    },

    restoreVehicleOccurrence: async function (remittanceId, vehicleReg, dateStr) {
      if (!confirm(`Restore ${vehicleReg} to active service on ${dateStr}?\n\nThis will:\n• Restore the vehicle's standard daily remittance target\n• Restore the assigned driver's shift back to normal duty\n• Set the vehicle status back to Active`)) {
        return;
      }

      try {
        const res = await fetch('/api/shifts/vehicle-occurrence/restore', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ remittanceId })
        });

        if (!res.ok) {
          const err = await res.json().catch(() => ({}));
          throw new Error(err.message || 'Failed to restore vehicle to service.');
        }

        this.showToast('Restored to Service', `${vehicleReg} restored to active service on ${dateStr}.`, 'success');
        this._dashboardCache = {};
        this._lastRenderedSignatures = {};
        this.loadDashboard(null, { silent: true, force: true });
        await this.loadVehicleDowntimePage();
        if (this._currentViewedIncidentId) {
          const stillExists = (this._cachedVehicleDowntimeIncidents || []).find(i => i.incidentId === this._currentViewedIncidentId);
          if (stillExists) {
            this.viewVehicleOccurrenceDetails(this._currentViewedIncidentId);
          } else {
            this.backToVehicleDowntimeList();
          }
        }
      } catch (err) {
        alert(err.message);
      }
    },

    setShiftDatePreset: function (preset) {
      const dt = new Date();
      if (preset === 'tomorrow') {
        dt.setDate(dt.getDate() + 1);
      }
      const str = dt.toISOString().substring(0, 10);
      const dateInput = document.getElementById('shifts-date-filter');
      if (dateInput) dateInput.value = str;
      this.loadShifts();
    },

    debounceShiftSearch: function () {
      clearTimeout(this._shiftSearchDebounceTimer);
      this._shiftSearchDebounceTimer = setTimeout(() => {
        this.loadShifts();
      }, 300);
    },

    navWeeklySchedule: function (deltaWeeks) {
      let base = this._currentWeeklyStartDate ? new Date(this._currentWeeklyStartDate) : new Date();
      base.setDate(base.getDate() + (deltaWeeks * 7));
      this._currentWeeklyStartDate = base.toISOString().substring(0, 10);
      this.loadWeeklyShifts();
    },

    openAddShiftModal: async function (preselectDate = null, preselectVehicleId = null, preselectDriverId = null) {
      try {
        const titleEl = document.getElementById('modal-shift-title');
        if (titleEl) titleEl.textContent = 'Add Driver Shift';

        const idEl = document.getElementById('shift-form-id');
        if (idEl) idEl.value = '';

        const reasonGroup = document.getElementById('shift-reason-group');
        if (reasonGroup) reasonGroup.style.display = 'none';
        const reasonInput = document.getElementById('shift-form-reason');
        if (reasonInput) reasonInput.value = '';

        const notesInput = document.getElementById('shift-form-notes');
        if (notesInput) notesInput.value = '';

        const conflictBanner = document.getElementById('shift-conflict-banner');
        if (conflictBanner) conflictBanner.style.display = 'none';
        const conflictOverride = document.getElementById('shift-override-conflicts');
        if (conflictOverride) conflictOverride.checked = false;

        const statusSelect = document.getElementById('shift-form-status');
        if (statusSelect) statusSelect.value = 'Scheduled';

        const typeSelect = document.getElementById('shift-form-type');
        if (typeSelect) typeSelect.value = 'FullDay';

        const timesRow = document.getElementById('shift-times-row');
        if (timesRow) timesRow.style.display = 'grid';

        const startTimeInput = document.getElementById('shift-form-start-time');
        const endTimeInput = document.getElementById('shift-form-end-time');
        if (startTimeInput) startTimeInput.value = '06:00';
        if (endTimeInput) endTimeInput.value = '20:00';

        const dateInput = document.getElementById('shift-form-date');
        const filterDate = document.getElementById('shifts-date-filter')?.value;
        const targetDate = preselectDate || filterDate || new Date().toISOString().substring(0, 10);
        if (dateInput) dateInput.value = targetDate;

        // Fetch vehicles, drivers & shift types
        const [vehRes, drvRes, typeRes] = await Promise.all([
          fetch('/api/vehicles'),
          fetch('/api/drivers'),
          fetch('/api/lookups/ShiftType?activeOnly=true')
        ]);

        if (typeRes.ok) {
          const shiftTypes = await typeRes.json();
          this._cachedShiftTypeLookups = shiftTypes || [];
          const typeSelectEl = document.getElementById('shift-form-type');
          if (typeSelectEl && shiftTypes && shiftTypes.length > 0) {
            const hasDayOff = shiftTypes.some(s => s.code === 'DayOff');
            typeSelectEl.innerHTML = shiftTypes.map(s => `<option value="${s.code}">${s.displayName}</option>`).join('') +
              (!hasDayOff ? '<option value="DayOff">Day Off (Not Working)</option>' : '');
            typeSelectEl.value = 'FullDay';
          }
        }

        if (vehRes.ok) {
          this._cachedShiftVehicles = await vehRes.json();
          const vehSelect = document.getElementById('shift-form-vehicle');
          if (vehSelect) {
            const activeVehs = this._cachedShiftVehicles.filter(v => v.status === 'Active' || v.status === 'UnderMaintenance' || (preselectVehicleId && v.id === preselectVehicleId));
            vehSelect.innerHTML = '<option value="">Select vehicle...</option>' +
              activeVehs.map(v => `<option value="${v.id}" ${preselectVehicleId === v.id ? 'selected' : ''}>${v.registrationNumber} (${v.make} ${v.model})</option>`).join('');
          }
        }

        if (drvRes.ok) {
          this._cachedShiftDrivers = await drvRes.json();
          const drvSelect = document.getElementById('shift-form-driver');
          if (drvSelect) {
            const activeDrvs = this._cachedShiftDrivers.filter(d => d.status === 'Active' || (preselectDriverId && d.id === preselectDriverId));
            drvSelect.innerHTML = '<option value="">Select driver...</option>' +
              activeDrvs.map(d => `<option value="${d.id}" ${preselectDriverId === d.id ? 'selected' : ''}>${d.fullName} (${d.phoneNumber})</option>`).join('');
          }
        }

        this.updateShiftFormTargetHint();
        this.openModal('modal-add-edit-shift');
      } catch (err) {
        console.error('Failed to prepare shift modal:', err);
        this.showToast('Error', 'Failed to load vehicle and driver options: ' + err.message, 'danger');
      }
    },

    openEditShiftModal: async function (shiftId) {
      try {
        let shift = null;
        if (this._currentDailySchedules) {
          for (const veh of this._currentDailySchedules) {
            if (veh.shifts) {
              const found = veh.shifts.find(s => s.id === shiftId);
              if (found) { shift = found; break; }
            }
          }
        }
        if (!shift && this._currentDriverHistoryData) {
          const hItem = (this._currentDriverHistoryData.history || []).find(h => h.shiftId === shiftId);
          if (hItem) {
            shift = {
              id: hItem.shiftId,
              vehicleId: hItem.vehicleId || this._currentDriverHistoryData.activeVehicleId,
              driverId: this._currentDriverHistoryData.driverId,
              driverName: this._currentDriverHistoryData.driverName,
              shiftType: hItem.shiftType,
              scheduleStatus: hItem.scheduleStatus,
              isDayOff: hItem.isDayOff,
              notes: hItem.notes,
              operatingDate: hItem.date
            };
          } else {
            const calItem = (this._currentDriverHistoryData.monthCalendar || []).find(c => c.shiftId === shiftId);
            if (calItem) {
              shift = {
                id: calItem.shiftId,
                vehicleId: calItem.vehicleId || this._currentDriverHistoryData.activeVehicleId,
                driverId: this._currentDriverHistoryData.driverId,
                driverName: this._currentDriverHistoryData.driverName,
                shiftType: calItem.shiftType || 'FullDay',
                scheduleStatus: calItem.status === 'Scheduled' ? 'Scheduled' : 'Completed',
                isDayOff: false,
                notes: calItem.notes,
                operatingDate: calItem.date
              };
            }
          }
        }
        if (!shift && this._currentModalDriverHistory && this._currentModalDriverHistory.history) {
          const hItem = this._currentModalDriverHistory.history.find(h => h.shiftId === shiftId);
          if (hItem) {
            shift = {
              id: hItem.shiftId,
              vehicleId: hItem.vehicleId,
              driverId: this._currentModalDriverHistory.driverId,
              driverName: this._currentModalDriverHistory.driverName,
              shiftType: hItem.shiftType,
              scheduleStatus: hItem.scheduleStatus,
              isDayOff: hItem.isDayOff,
              notes: hItem.notes,
              operatingDate: hItem.date
            };
          }
        }
        if (!shift && this._cachedRosterItems) {
          const rItem = this._cachedRosterItems.find(r => r.shiftId === shiftId);
          if (rItem) shift = rItem;
        }

        const titleEl = document.getElementById('modal-shift-title');
        if (titleEl) titleEl.textContent = 'Edit Driver Shift';

        const idEl = document.getElementById('shift-form-id');
        if (idEl) idEl.value = shiftId;

        const reasonGroup = document.getElementById('shift-reason-group');
        if (reasonGroup) reasonGroup.style.display = 'block';
        const reasonInput = document.getElementById('shift-form-reason');
        if (reasonInput) reasonInput.value = '';

        const conflictBanner = document.getElementById('shift-conflict-banner');
        if (conflictBanner) conflictBanner.style.display = 'none';
        const conflictOverride = document.getElementById('shift-override-conflicts');
        if (conflictOverride) conflictOverride.checked = false;

        // Ensure vehicles, drivers, and shift types loaded
        if (!this._cachedShiftVehicles || this._cachedShiftVehicles.length === 0) {
          const vehRes = await fetch('/api/vehicles');
          if (vehRes.ok) this._cachedShiftVehicles = await vehRes.json();
        }
        if (!this._cachedShiftDrivers || this._cachedShiftDrivers.length === 0) {
          const drvRes = await fetch('/api/drivers');
          if (drvRes.ok) this._cachedShiftDrivers = await drvRes.json();
        }

        try {
          const typeRes = await fetch('/api/lookups/ShiftType?activeOnly=true');
          if (typeRes.ok) {
            const shiftTypes = await typeRes.json();
            this._cachedShiftTypeLookups = shiftTypes || [];
            const typeSelectEl = document.getElementById('shift-form-type');
            if (typeSelectEl && shiftTypes && shiftTypes.length > 0) {
              const hasDayOff = shiftTypes.some(s => s.code === 'DayOff');
              typeSelectEl.innerHTML = shiftTypes.map(s => `<option value="${s.code}">${s.displayName}</option>`).join('') +
                (!hasDayOff ? '<option value="DayOff">Day Off (Not Working)</option>' : '');
            }
          }
        } catch (_) { }

        const vehSelect = document.getElementById('shift-form-vehicle');
        if (vehSelect && this._cachedShiftVehicles) {
          vehSelect.innerHTML = '<option value="">Select vehicle...</option>' +
            this._cachedShiftVehicles.map(v => `<option value="${v.id}" ${shift && shift.vehicleId === v.id ? 'selected' : ''}>${v.registrationNumber} (${v.make} ${v.model})</option>`).join('');
        }

        const drvSelect = document.getElementById('shift-form-driver');
        if (drvSelect && this._cachedShiftDrivers) {
          drvSelect.innerHTML = '<option value="">Select driver...</option>' +
            this._cachedShiftDrivers.map(d => `<option value="${d.id}" ${shift && shift.driverId === d.id ? 'selected' : ''}>${d.fullName} (${d.phoneNumber})</option>`).join('');
        }

        if (shift) {
          const dateInput = document.getElementById('shift-form-date');
          if (dateInput && shift.operatingDate) {
            dateInput.value = shift.operatingDate.substring(0, 10);
          }
          const typeSelect = document.getElementById('shift-form-type');
          if (typeSelect) typeSelect.value = shift.shiftType || 'FullDay';

          const statusSelect = document.getElementById('shift-form-status');
          if (statusSelect) statusSelect.value = shift.scheduleStatus || 'Scheduled';

          const timesRow = document.getElementById('shift-times-row');
          if (timesRow) timesRow.style.display = (shift.shiftType === 'DayOff' || shift.isDayOff) ? 'none' : 'grid';

          const startTimeInput = document.getElementById('shift-form-start-time');
          const endTimeInput = document.getElementById('shift-form-end-time');
          if (startTimeInput) startTimeInput.value = shift.startTime ? shift.startTime.substring(0, 5) : '';
          if (endTimeInput) endTimeInput.value = shift.endTime ? shift.endTime.substring(0, 5) : '';

          const notesInput = document.getElementById('shift-form-notes');
          if (notesInput) notesInput.value = shift.notes || '';
        }

        this.updateShiftFormTargetHint();
        this.openModal('modal-add-edit-shift');
      } catch (err) {
        console.error('Failed to open edit shift modal:', err);
        this.showToast('Error', 'Failed to load shift details: ' + err.message, 'danger');
      }
    },

    updateShiftFormTargetHint: function () {
      const hintEl = document.getElementById('shift-form-target-hint');
      if (!hintEl) return;
      const type = document.getElementById('shift-form-type')?.value || 'FullDay';
      const status = document.getElementById('shift-form-status')?.value || 'Scheduled';
      const vehicleId = parseInt(document.getElementById('shift-form-vehicle')?.value);

      if (type === 'DayOff' || status === 'DayOff') {
        hintEl.textContent = 'Day Off • Target Portion: KES 0 (0%)';
        return;
      }

      const ratio = this.getShiftTypeTargetRatio(type);
      const pct = Math.round(ratio * 100);
      const veh = (this._cachedShiftVehicles || []).find(v => v.id === vehicleId);
      if (veh && veh.dailyRemittanceTarget) {
        const portion = Math.round(veh.dailyRemittanceTarget * ratio * 100) / 100;
        hintEl.textContent = `Target Ratio: ${pct}% of ${this.fmtMoney(veh.dailyRemittanceTarget)} = ${this.fmtMoney(portion)} shift target`;
      } else {
        hintEl.textContent = `Configured Target Ratio: ${pct}% of selected vehicle's daily target`;
      }
    },

    onShiftTypeChange: function () {
      const type = document.getElementById('shift-form-type')?.value;
      const startTimeInput = document.getElementById('shift-form-start-time');
      const endTimeInput = document.getElementById('shift-form-end-time');
      const timesRow = document.getElementById('shift-times-row');
      const statusSelect = document.getElementById('shift-form-status');
      const exemptGroup = document.getElementById('shift-day-off-exempt-group');

      if (type === 'Morning') {
        if (exemptGroup) exemptGroup.style.display = 'none';
        if (timesRow) timesRow.style.display = 'grid';
        if (startTimeInput) startTimeInput.value = '06:00';
        if (endTimeInput) endTimeInput.value = '14:00';
        if (statusSelect && statusSelect.value === 'DayOff') statusSelect.value = 'Scheduled';
      } else if (type === 'Evening') {
        if (exemptGroup) exemptGroup.style.display = 'none';
        if (timesRow) timesRow.style.display = 'grid';
        if (startTimeInput) startTimeInput.value = '14:00';
        if (endTimeInput) endTimeInput.value = '22:00';
        if (statusSelect && statusSelect.value === 'DayOff') statusSelect.value = 'Scheduled';
      } else if (type === 'Night') {
        if (exemptGroup) exemptGroup.style.display = 'none';
        if (timesRow) timesRow.style.display = 'grid';
        if (startTimeInput) startTimeInput.value = '22:00';
        if (endTimeInput) endTimeInput.value = '06:00';
        if (statusSelect && statusSelect.value === 'DayOff') statusSelect.value = 'Scheduled';
      } else if (type === 'HalfDay') {
        if (exemptGroup) exemptGroup.style.display = 'none';
        if (timesRow) timesRow.style.display = 'grid';
        if (startTimeInput) startTimeInput.value = '06:00';
        if (endTimeInput) endTimeInput.value = '13:00';
        if (statusSelect && statusSelect.value === 'DayOff') statusSelect.value = 'Scheduled';
      } else if (type === 'QuarterDay') {
        if (exemptGroup) exemptGroup.style.display = 'none';
        if (timesRow) timesRow.style.display = 'grid';
        if (startTimeInput) startTimeInput.value = '06:00';
        if (endTimeInput) endTimeInput.value = '10:00';
        if (statusSelect && statusSelect.value === 'DayOff') statusSelect.value = 'Scheduled';
      } else if (type === 'DayOff') {
        if (exemptGroup) exemptGroup.style.display = 'block';
        if (timesRow) timesRow.style.display = 'none';
        if (startTimeInput) startTimeInput.value = '';
        if (endTimeInput) endTimeInput.value = '';
        if (statusSelect) statusSelect.value = 'DayOff';
      } else {
        // FullDay or Custom
        if (exemptGroup) exemptGroup.style.display = 'none';
        if (timesRow) timesRow.style.display = 'grid';
        if (startTimeInput && !startTimeInput.value) startTimeInput.value = '06:00';
        if (endTimeInput && !endTimeInput.value) endTimeInput.value = '20:00';
        if (statusSelect && statusSelect.value === 'DayOff') statusSelect.value = 'Scheduled';
      }

      this.updateShiftFormTargetHint();
      this.onShiftFormChange();
    },

    onShiftFormChange: async function () {
      this.updateShiftFormTargetHint();
      const driverId = parseInt(document.getElementById('shift-form-driver')?.value);
      const vehicleId = parseInt(document.getElementById('shift-form-vehicle')?.value);
      const date = document.getElementById('shift-form-date')?.value;
      const type = document.getElementById('shift-form-type')?.value;
      const status = document.getElementById('shift-form-status')?.value;
      const shiftId = document.getElementById('shift-form-id')?.value;

      if (!driverId || !vehicleId || !date || shiftId) {
        return;
      }

      try {
        const res = await fetch('/api/shifts/validate', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            vehicleId: vehicleId,
            driverId: driverId,
            operatingDate: date,
            shiftType: type || 'FullDay',
            scheduleStatus: status || 'Scheduled',
            isDayOff: type === 'DayOff' || status === 'DayOff'
          })
        });

        if (res.ok) {
          const val = await res.json();
          const banner = document.getElementById('shift-conflict-banner');
          const msg = document.getElementById('shift-conflict-message');
          if (val.hasConflict) {
            if (banner) banner.style.display = 'block';
            if (msg) msg.textContent = val.conflictMessage || 'Driver has another shift scheduled on this date.';
          } else {
            if (banner) banner.style.display = 'none';
          }
        }
      } catch (e) {
        // Opportunistic validation; ignore network blips
      }
    },

    saveShift: async function (e) {
      e.preventDefault();
      const shiftIdStr = document.getElementById('shift-form-id')?.value;
      const shiftId = shiftIdStr ? parseInt(shiftIdStr) : null;
      const vehicleId = parseInt(document.getElementById('shift-form-vehicle')?.value);
      const driverId = parseInt(document.getElementById('shift-form-driver')?.value);
      const date = document.getElementById('shift-form-date')?.value;
      const type = document.getElementById('shift-form-type')?.value || 'FullDay';
      const status = document.getElementById('shift-form-status')?.value || 'Scheduled';
      const startTime = document.getElementById('shift-form-start-time')?.value;
      const endTime = document.getElementById('shift-form-end-time')?.value;
      const notes = document.getElementById('shift-form-notes')?.value.trim();
      const reason = document.getElementById('shift-form-reason')?.value.trim() || null;
      const overrideConflicts = document.getElementById('shift-override-conflicts')?.checked || false;
      const isDayOff = type === 'DayOff' || status === 'DayOff';
      const exemptVehicleTarget = isDayOff && (document.getElementById('shift-form-exempt-target')?.checked ?? false);

      if (!vehicleId || !driverId || !date) {
        this.showToast('Missing Fields', 'Please select a vehicle, driver, and operating date.', 'warning');
        return;
      }

      const saveBtn = document.getElementById('btn-save-shift');
      if (saveBtn) {
        saveBtn.disabled = true;
        saveBtn.textContent = 'Saving...';
      }

      const payload = {
        id: shiftId,
        vehicleId: vehicleId,
        driverId: driverId,
        operatingDate: date,
        shiftType: type,
        scheduleStatus: status,
        startTime: startTime ? `${startTime}:00` : null,
        endTime: endTime ? `${endTime}:00` : null,
        isDayOff: isDayOff,
        notes: notes || null,
        reason: reason,
        overrideConflicts: overrideConflicts,
        exemptVehicleTarget: exemptVehicleTarget
      };

      try {
        const url = shiftId ? `/api/shifts/${shiftId}` : '/api/shifts';
        const method = shiftId ? 'PUT' : 'POST';
        const res = await fetch(url, {
          method: method,
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload)
        });

        if (res.status === 409) {
          const conflictData = await res.json();
          const banner = document.getElementById('shift-conflict-banner');
          const msg = document.getElementById('shift-conflict-message');
          if (banner) banner.style.display = 'block';
          if (msg) msg.textContent = conflictData.conflictMessage || 'Driver is already scheduled for this date.';
          this.showToast('Schedule Conflict', 'Driver is scheduled on another vehicle. Check the authorization checkbox to override.', 'warning');
          return;
        }

        if (!res.ok) {
          const errData = await res.json();
          throw new Error(errData.message || 'Failed to save shift.');
        }

        this.closeModal('modal-add-edit-shift');
        const successMsg = isDayOff && exemptVehicleTarget
          ? 'Driver marked as Day Off and vehicle target exempted (KES 0 expected).'
          : (shiftId ? 'Driver shift and daily remittance target updated.' : 'Driver shift scheduled and daily remittance target updated.');
        this.showToast('Shift Saved', successMsg, 'success');
        this._dashboardCache = {};
        await this.loadShifts();
        if (this._shiftsCurrentView === 'history' && this._selectedHistoryDriverId) {
          await this.loadSelectedDriverHistory(this._selectedHistoryDriverId);
        }
        if (this._selectedModalHistoryDriverId) await this.refreshModalHistory();
      } catch (err) {
        console.error('Error saving shift:', err);
        this.showToast('Save Error', err.message || 'Failed to save shift.', 'danger');
      } finally {
        if (saveBtn) {
          saveBtn.disabled = false;
          saveBtn.textContent = 'Save Shift';
        }
      }
    },

    markShiftDayOff: async function (shiftId) {
      const reason = prompt('Please enter an optional reason for the day off (e.g. Driver rest day / Vehicle grounded):');
      if (reason === null) return;

      const exemptTarget = confirm(
        'Do you also want to exempt the vehicle payment target for this day?\n\n' +
        '• Click OK: Vehicle is grounded (Target set to KES 0 / Exempted, no arrears accrued).\n' +
        '• Click Cancel: Keep payment target intact (e.g. if a relief driver will operate it).'
      );

      try {
        const res = await fetch(`/api/shifts/${shiftId}/day-off`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            reason: reason.trim() || 'Driver day off',
            exemptVehicleTarget: exemptTarget
          })
        });

        if (!res.ok) {
          const err = await res.json();
          throw new Error(err.message || 'Failed to record day off.');
        }

        const msg = exemptTarget
          ? 'Driver marked as Day Off and vehicle remittance target exempted (KES 0 expected).'
          : 'Driver marked as Day Off. Vehicle remittance target remains intact.';
        this.showToast('Day Off Recorded', msg, 'success');
        await this.loadShifts();
      } catch (err) {
        this.showToast('Action Failed', err.message, 'danger');
      }
    },

    cancelShift: async function (shiftId) {
      if (!confirm('Are you sure you want to cancel this scheduled shift?')) return;
      const reason = prompt('Reason for cancelling shift (optional):');
      if (reason === null) return;

      try {
        const res = await fetch(`/api/shifts/${shiftId}/cancel`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ reason: reason.trim() || 'Shift cancelled by fleet manager' })
        });

        if (!res.ok) {
          const err = await res.json();
          throw new Error(err.message || 'Failed to cancel shift.');
        }

        this.showToast('Shift Cancelled', 'The shift has been marked as cancelled.', 'info');
        await this.loadShifts();
      } catch (err) {
        this.showToast('Cancellation Failed', err.message, 'danger');
      }
    },

    loadShifts: async function () {
      const dateFilter = document.getElementById('shifts-date-filter');
      if (dateFilter && !dateFilter.value) {
        dateFilter.value = new Date().toISOString().substring(0, 10);
      }
      const targetDate = dateFilter ? dateFilter.value : new Date().toISOString().substring(0, 10);

      // Populate vehicle filter if empty
      const vehFilter = document.getElementById('shifts-vehicle-filter');
      if (vehFilter && vehFilter.options.length <= 1) {
        try {
          const vRes = await fetch('/api/vehicles');
          if (vRes.ok) {
            const vehs = await vRes.json();
            this._cachedShiftVehicles = vehs;
            vehFilter.innerHTML = '<option value="">All Vehicles</option>' +
              vehs.map(v => `<option value="${v.id}">${v.registrationNumber}</option>`).join('');
          }
        } catch (e) {
          console.error('Failed to populate vehicle filter:', e);
        }
      }

      // Load Summary KPIs
      try {
        const sumRes = await fetch(`/api/shifts/summary?date=${targetDate}`);
        if (sumRes.ok) {
          const summary = await sumRes.json();
          const vehKpi = document.getElementById('shifts-kpi-vehicles');
          const drvKpi = document.getElementById('shifts-kpi-drivers');
          const attKpi = document.getElementById('shifts-kpi-attention');
          if (vehKpi) vehKpi.textContent = summary.vehiclesScheduled ?? 0;
          if (drvKpi) drvKpi.textContent = summary.driversScheduled ?? 0;
          if (attKpi) attKpi.textContent = summary.shiftsRequiringAttention ?? 0;
        }
      } catch (e) {
        console.error('Failed to load shift summary KPIs:', e);
      }

      if (this._shiftsCurrentView !== 'history') {
        this._shiftsCurrentView = 'daily';
        const datePickerWrap = document.getElementById('shifts-daily-date-picker-wrap');
        const vehFilter = document.getElementById('shifts-vehicle-filter');
        const driverSearch = document.getElementById('shifts-driver-search');
        const addShiftBtn = document.getElementById('shifts-add-btn');
        const kpiGrid = document.getElementById('shifts-schedule-kpi-grid');
        const dailyContainer = document.getElementById('shifts-daily-view-container');
        const historyContainer = document.getElementById('shifts-history-view-container');

        if (datePickerWrap) datePickerWrap.style.display = 'inline-flex';
        if (vehFilter) vehFilter.style.display = 'inline-block';
        if (driverSearch) driverSearch.style.display = 'inline-block';
        if (addShiftBtn) addShiftBtn.style.display = 'inline-flex';
        if (kpiGrid) kpiGrid.style.display = 'grid';
        if (dailyContainer) dailyContainer.style.display = 'block';
        if (historyContainer) historyContainer.style.display = 'none';

        const pageTitle = document.getElementById('page-title');
        if (pageTitle) pageTitle.textContent = 'Shifts & Schedule';

        const headingEl = document.getElementById('shifts-page-main-heading');
        const subheadingEl = document.getElementById('shifts-page-main-subheading');
        if (headingEl) headingEl.textContent = 'Shifts & Schedule';
        if (subheadingEl) subheadingEl.textContent = 'Fleet Operations • Driver working shifts, rest day routines & vehicle downtime';

        await this.loadDailyShifts();
      } else if (this._selectedHistoryDriverId) {
        await this.loadSelectedDriverHistory(this._selectedHistoryDriverId);
      }
    },

    loadDailyShifts: async function () {
      const tbody = document.getElementById('shifts-daily-table-tbody');
      if (!tbody) return;

      const date = document.getElementById('shifts-date-filter')?.value || new Date().toISOString().substring(0, 10);
      const vehicleId = document.getElementById('shifts-vehicle-filter')?.value || '';
      const search = document.getElementById('shifts-driver-search')?.value.trim() || '';

      const countBadge = document.getElementById('shifts-roster-count-badge');
      const subtitle = document.getElementById('shifts-roster-date-subtitle');
      if (subtitle) {
        const dObj = new Date(date + 'T00:00:00');
        const formattedDate = isNaN(dObj.getTime()) ? date : dObj.toLocaleDateString('en-GB', { weekday: 'long', day: 'numeric', month: 'short', year: 'numeric' });
        subtitle.textContent = `Driver roster, assigned vehicle allocations, on-duty working shifts & rest days for ${formattedDate}`;
      }

      tbody.innerHTML = '<tr><td colspan="5" style="text-align:center; padding:35px; color:var(--text-muted);"><span class="spinner-border spinner-border-sm" role="status" aria-hidden="true"></span> Loading shifts and driver roster...</td></tr>';

      try {
        const [dailyRes, driversRes] = await Promise.all([
          fetch(`/api/shifts/daily?date=${date}&vehicleId=${vehicleId}&searchTerm=${encodeURIComponent(search)}`),
          fetch('/api/drivers')
        ]);

        if (!dailyRes.ok) throw new Error('Failed to load daily schedule.');
        const dailyData = await dailyRes.json();
        this._currentDailySchedules = dailyData;

        let driversList = [];
        if (driversRes.ok) {
          driversList = await driversRes.json();
          this._cachedShiftDrivers = driversList;
        }

        const rosterItems = [];
        const seenDriverIds = new Set();

        if (dailyData && dailyData.length > 0) {
          for (const veh of dailyData) {
            if (veh.shifts && veh.shifts.length > 0) {
              for (const s of veh.shifts) {
                seenDriverIds.add(s.driverId);
                const matchedDriver = driversList.find(d => d.id === s.driverId);
                rosterItems.push({
                  shiftId: s.id,
                  dailyRemittanceId: s.dailyRemittanceId,
                  driverId: s.driverId,
                  driverName: s.driverName || (matchedDriver ? matchedDriver.fullName : `Driver ${s.driverId}`),
                  driverPhone: s.driverPhoneNumber || (matchedDriver ? matchedDriver.phoneNumber : ''),
                  driverPhotoUrl: (matchedDriver && matchedDriver.photoUrl) || s.driverPhotoUrl || null,
                  driverStatus: matchedDriver ? matchedDriver.status : 'Active',
                  vehicleId: veh.vehicleId,
                  vehicleRegistration: veh.vehicleRegistration,
                  vehicleMakeModel: veh.vehicleMakeModel,
                  vehicleStatus: veh.vehicleStatus,
                  shiftType: s.shiftType,
                  scheduleStatus: s.scheduleStatus,
                  startTime: s.startTime,
                  endTime: s.endTime,
                  isDayOff: s.isDayOff || s.shiftType === 'DayOff' || s.scheduleStatus === 'DayOff',
                  dayOffType: s.dayOffType || (s.isDayOff ? 'Rest Day' : null),
                  isReplacementDriver: s.isReplacementDriver,
                  notes: s.notes,
                  operatingDate: s.operatingDate || date,
                  isPublicHoliday: !!(s.isPublicHoliday || veh.isPublicHoliday),
                  publicHolidayName: s.publicHolidayName || veh.publicHolidayName || null,
                  publicHolidayId: veh.publicHolidayId || null,
                  holidayDecisionStatus: s.holidayDecisionStatus || veh.holidayDecisionStatus || null,
                  isHolidayDecisionPending: !!(s.isHolidayDecisionPending || veh.isHolidayDecisionPending),
                  holidayTargetPercentage: veh.holidayTargetPercentage ?? null,
                  holidayFallbackApplied: !!veh.holidayFallbackApplied,
                  holidayWorkOutcome: s.holidayWorkOutcome || 'NotApplicable',
                  indicativeTarget: s.indicativeTarget ?? 0
                });
              }
            }
          }
        }

        // Include fleet drivers who do not currently have a shift recorded for this date
        for (const drv of driversList) {
          if (!seenDriverIds.has(drv.id)) {
            if (vehicleId && drv.currentVehicleId != vehicleId) {
              continue;
            }
            if (search) {
              const term = search.toLowerCase();
              const matchName = drv.fullName && drv.fullName.toLowerCase().includes(term);
              const matchPhone = drv.phoneNumber && drv.phoneNumber.includes(term);
              const matchVeh = drv.currentVehicleReg && drv.currentVehicleReg.toLowerCase().includes(term);
              if (!matchName && !matchPhone && !matchVeh) continue;
            }

            const targetDateObj = new Date(date + 'T00:00:00');
            const dayOfWeekNum = targetDateObj.getDay();
            const isRoutineDayOff = (drv.routineDayOff !== null && drv.routineDayOff !== undefined && drv.routineDayOff === dayOfWeekNum);

            rosterItems.push({
              shiftId: null,
              dailyRemittanceId: null,
              driverId: drv.id,
              driverName: drv.fullName,
              driverPhone: drv.phoneNumber,
              driverPhotoUrl: drv.photoUrl || null,
              driverStatus: drv.status || 'Active',
              vehicleId: drv.currentVehicleId || null,
              vehicleRegistration: drv.currentVehicleReg || 'Unassigned',
              vehicleMakeModel: '',
              vehicleStatus: 'Active',
              shiftType: isRoutineDayOff ? 'DayOff' : 'Unscheduled',
              scheduleStatus: isRoutineDayOff ? 'DayOff' : 'Unscheduled',
              startTime: null,
              endTime: null,
              isDayOff: isRoutineDayOff,
              dayOffType: isRoutineDayOff ? 'Routine' : null,
              isReplacementDriver: false,
              notes: isRoutineDayOff ? 'Routine weekly rest day' : null,
              operatingDate: date,
              isPublicHoliday: (vehSchedules || []).some(v => v.isPublicHoliday),
              publicHolidayName: ((vehSchedules || []).find(v => v.isPublicHoliday) || {}).publicHolidayName || null,
              publicHolidayId: ((vehSchedules || []).find(v => v.isPublicHoliday) || {}).publicHolidayId || null,
              holidayDecisionStatus: ((vehSchedules || []).find(v => v.isPublicHoliday) || {}).holidayDecisionStatus || null,
              isHolidayDecisionPending: (vehSchedules || []).some(v => v.isHolidayDecisionPending),
              holidayTargetPercentage: ((vehSchedules || []).find(v => v.isPublicHoliday) || {}).holidayTargetPercentage ?? null,
              holidayWorkOutcome: 'NotApplicable',
              indicativeTarget: 0
            });
          }
        }

        this._cachedRosterItems = rosterItems;

        const filterType = this._currentRosterFilter || 'all';
        let filtered = rosterItems;
        if (filterType === 'working') {
          filtered = rosterItems.filter(r => !r.isDayOff && r.scheduleStatus !== 'Cancelled' && r.shiftType !== 'Unscheduled' && r.shiftType !== 'DayOff');
        } else if (filterType === 'daysoff') {
          filtered = rosterItems.filter(r => r.isDayOff || r.shiftType === 'DayOff' || r.scheduleStatus === 'DayOff');
        } else if (filterType === 'holiday') {
          filtered = rosterItems.filter(r => !!r.isPublicHoliday);
        } else if (filterType === 'unscheduled') {
          filtered = rosterItems.filter(r => !r.shiftId && r.scheduleStatus === 'Unscheduled');
        }

        if (countBadge) countBadge.textContent = `${filtered.length} driver${filtered.length === 1 ? '' : 's'}`;

        if (filtered.length === 0) {
          tbody.innerHTML = `
            <tr>
              <td colspan="5" style="text-align:center; padding:40px 20px;">
                <div style="font-size:2rem; margin-bottom:8px;">🚗</div>
                <h4 style="margin:0 0 6px; font-size:1.05rem; color:var(--text-primary);">No Drivers or Shifts Found</h4>
                <p style="color:var(--text-muted); font-size:0.85rem; max-width:420px; margin:0 auto 16px;">
                  No driver schedule records match the current filter criteria for <strong>${date}</strong>.
                </p>
                ${this.hasPermission('fleet.shifts') ? `<button type="button" class="btn btn-primary btn-sm" onclick="FleetLedger.openAddShiftModal('${date}')" style="display:inline-flex; align-items:center; gap:6px;">
                  <span>+</span> Schedule Shift
                </button>` : ''}
              </td>
            </tr>
          `;
          return;
        }

        tbody.innerHTML = filtered.map(item => {
          // Driver Column with high-res portrait avatar
          let avatarHtml = '';
          const initials = (item.driverName || 'Driver').split(' ').map(p => p[0]).join('').substring(0, 2).toUpperCase();
          if (item.driverPhotoUrl) {
            avatarHtml = `
              <div style="width:46px; height:46px; border-radius:50%; overflow:hidden; border:2px solid var(--border-color); flex-shrink:0; cursor:pointer; background:var(--bg-card); transition:transform 0.15s ease;"
                   onclick="FleetLedger.openPhotoLightbox('${item.driverPhotoUrl}', '${this.escapeHtml(item.driverName)}')"
                   title="Click to view full photo"
                   onmouseover="this.style.transform='scale(1.06)'" onmouseout="this.style.transform='none'">
                <img src="${item.driverPhotoUrl}" alt="${this.escapeHtml(item.driverName)}" style="width:100%; height:100%; object-fit:cover;">
              </div>
            `;
          } else {
            avatarHtml = `
              <div style="width:46px; height:46px; border-radius:50%; background:rgba(var(--primary-rgb), 0.12); color:var(--color-primary); display:flex; align-items:center; justify-content:center; font-weight:700; font-size:1.05rem; border:2px solid var(--border-color); flex-shrink:0;">
                ${initials}
              </div>
            `;
          }

          const driverCol = `
            <div style="display:flex; align-items:center; gap:12px;">
              ${avatarHtml}
              <div>
                <a href="javascript:void(0)" onclick="FleetLedger.openDriverShiftHistoryView(${item.driverId}, '${this.escapeHtml(item.driverName)}')" style="font-weight:700; font-size:0.92rem; color:var(--text-primary); text-decoration:none; display:inline-block;" title="Click to view full shift history">
                  ${this.escapeHtml(item.driverName)}
                </a>
                <div style="font-size:0.78rem; color:var(--text-muted); margin-top:2px; display:flex; align-items:center; gap:5px;">
                  <span>📞</span>
                  <span>${item.driverPhone ? this.escapeHtml(item.driverPhone) : 'No phone'}</span>
                </div>
              </div>
            </div>
          `;

          // Allocated Vehicle Column
          let vehCol = '';
          if (item.vehicleRegistration && item.vehicleRegistration !== 'Unassigned') {
            vehCol = `
              <div>
                <span class="badge" style="font-family:monospace; font-size:0.86rem; font-weight:700; letter-spacing:0.5px; background:var(--bg-input); border:1px solid var(--border-color); color:var(--text-primary); padding:3px 8px; border-radius:4px;">
                  ${this.escapeHtml(item.vehicleRegistration)}
                </span>
                ${item.vehicleMakeModel ? `<div style="font-size:0.75rem; color:var(--text-muted); margin-top:3px;">${this.escapeHtml(item.vehicleMakeModel)}</div>` : ''}
              </div>
            `;
          } else {
            vehCol = `<span class="badge badge-secondary" style="font-size:0.76rem;">Unassigned</span>`;
          }

          // Shift Type & Hours Column
          let shiftTypeColor = '#3B82F6';
          if (item.shiftType === 'Morning') shiftTypeColor = '#10B981';
          else if (item.shiftType === 'Evening') shiftTypeColor = '#8B5CF6';
          else if (item.shiftType === 'Night') shiftTypeColor = '#6366F1';
          else if (item.shiftType === 'DayOff' || item.isDayOff) shiftTypeColor = '#9CA3AF';

          let timesStr = '';
          if (item.isDayOff) {
            timesStr = 'Off Duty (Rest Day)';
          } else if (item.startTime && item.endTime) {
            timesStr = `${item.startTime.substring(0, 5)} – ${item.endTime.substring(0, 5)}`;
          } else if (item.shiftType === 'Unscheduled') {
            timesStr = 'No shift scheduled';
          } else {
            timesStr = 'Full Day Operations (06:00 – 20:00)';
          }

          const shiftCol = `
            <div>
              <div style="display:flex; align-items:center; gap:6px;">
                <span style="display:inline-block; width:8px; height:8px; border-radius:50%; background:${shiftTypeColor};"></span>
                <span style="font-weight:700; font-size:0.84rem; color:${shiftTypeColor};">${item.shiftType || 'FullDay'}</span>
              </div>
              <div style="font-size:0.78rem; color:var(--text-muted); margin-top:2px;">
                <span>⏰ ${timesStr}</span>
              </div>
              ${item.isPublicHoliday ? (item.isHolidayDecisionPending
              ? `<div style="font-size:0.74rem; color:#D97706; font-weight:700; margin-top:2px;">Target Held (Pending Decision)</div>`
              : (item.holidayDecisionStatus === 'Exempted' || (item.indicativeTarget || 0) === 0
                ? `<div style="font-size:0.74rem; color:#D97706; font-weight:700; margin-top:2px;">KES 0 (Holiday Exempt)</div>`
                : `<div style="font-size:0.74rem; color:#10B981; font-weight:700; margin-top:2px;">Target: ${this.fmtMoney(item.indicativeTarget)} (${this.escapeHtml(item.holidayWorkOutcome || 'Worked')})</div>`)) : ''}
              ${item.notes ? `<div style="font-size:0.73rem; color:var(--text-muted); font-style:italic; margin-top:2px;">"${this.escapeHtml(item.notes)}"</div>` : ''}
            </div>
          `;

          // Status / Activity Column
          let statusCol = '';
          if (item.isPublicHoliday) {
            const holLabel = item.publicHolidayName ? `Holiday — ${this.escapeHtml(item.publicHolidayName)}` : 'Public Holiday';
            const decStatus = item.isHolidayDecisionPending ? 'Pending' : (item.holidayDecisionStatus || 'Pending');
            let decBadge = '<span class="badge badge-warning" style="font-size:0.7rem; margin-left:6px;">Pending Decision</span>';
            if (decStatus === 'Exempted') decBadge = '<span class="badge badge-secondary" style="font-size:0.7rem; margin-left:6px;">Exempted (0%)</span>';
            else if (decStatus === 'Enforced') decBadge = '<span class="badge badge-success" style="font-size:0.7rem; margin-left:6px;">Enforced (100%)</span>';
            else if (decStatus === 'Reduced') decBadge = `<span class="badge badge-info" style="font-size:0.7rem; margin-left:6px;">Reduced (${item.holidayTargetPercentage ?? 0}%)</span>`;
            else if (decStatus === 'PerDriver') decBadge = '<span class="badge badge-info" style="font-size:0.7rem; margin-left:6px;">Per-Driver</span>';

            const currentOutcome = item.holidayWorkOutcome && item.holidayWorkOutcome !== 'NotApplicable' && item.holidayWorkOutcome !== 'Pending'
              ? item.holidayWorkOutcome
              : (item.isDayOff ? 'HolidayOff' : 'Worked');
            const canMarkAttendance = this.hasPermission('Shifts.Holiday.MarkAttendance');
            const outcomeControl = item.shiftId
              ? `<select class="form-control" data-prev-outcome="${this.escapeHtml(currentOutcome)}" style="padding:2px 6px; font-size:0.74rem; width:auto; display:inline-block; margin-left:4px;" ${canMarkAttendance ? '' : 'disabled'} onchange="FleetLedger.updateHolidayShiftOutcome(${item.shiftId}, this)">
                  <option value="Worked" ${currentOutcome === 'Worked' ? 'selected' : ''}>Worked</option>
                  <option value="HolidayOff" ${currentOutcome === 'HolidayOff' ? 'selected' : ''}>Holiday Off</option>
                  <option value="PartialShift" ${currentOutcome === 'PartialShift' ? 'selected' : ''}>Partial Shift</option>
                  <option value="ReliefWorked" ${currentOutcome === 'ReliefWorked' ? 'selected' : ''}>Relief Worked</option>
                </select>`
              : `<span style="font-size:0.72rem; color:var(--text-muted); font-weight:600; margin-left:6px;">• ${this.escapeHtml(item.holidayWorkOutcome || 'Holiday')}</span>`;

            const canActOnDecision = item.isHolidayDecisionPending
              ? this.hasPermission('Shifts.Holiday.ApproveDecision')
              : this.hasPermission('Shifts.Holiday.OverrideDecision');
            const changeBtn = (item.publicHolidayId && canActOnDecision)
              ? `<button type="button" class="btn btn-secondary btn-sm" style="font-size:0.7rem; padding:2px 7px; margin-left:6px;" onclick="FleetLedger.openHolidayDecisionModal(${item.publicHolidayId}, '${date}')">${item.isHolidayDecisionPending ? 'Decide Targets' : 'Change Decision'}</button>`
              : '';
            statusCol = `
              <div style="display:flex; align-items:center; flex-wrap:wrap; gap:4px;">
                <span class="badge badge-holiday" style="display:inline-flex; align-items:center; gap:5px;">
                  🟡 ${holLabel}
                </span>${decBadge}${outcomeControl}${changeBtn}
              </div>
            `;
          } else if (item.isDayOff) {
            const dayOffLabel = item.dayOffType === 'Routine'
              ? 'Routine Rest Day'
              : (item.dayOffType === 'Swapped' ? 'Swapped Day Off' : 'Approved Day Off');
            statusCol = `
              <span class="badge" style="background:rgba(139, 92, 246, 0.15); color:#8B5CF6; border:1px solid rgba(139, 92, 246, 0.3); font-weight:700; display:inline-flex; align-items:center; gap:5px;">
                ☕ ${dayOffLabel}
              </span>
            `;
          } else if (item.scheduleStatus === 'VehicleOffRoad') {
            statusCol = `<span class="badge badge-danger" style="font-size:0.75rem;">Off-Road (Maintenance)</span>`;
          } else if (item.scheduleStatus === 'PartialShift') {
            statusCol = `<span class="badge badge-warning" style="font-size:0.75rem;">Partial Shift (Maintenance)</span>`;
          } else if (item.scheduleStatus === 'Cancelled') {
            statusCol = `<span class="badge badge-secondary" style="font-size:0.75rem;">Cancelled</span>`;
          } else if (item.shiftType === 'Unscheduled') {
            statusCol = `<span class="badge" style="background:rgba(156, 163, 175, 0.15); color:var(--text-muted); border:1px solid var(--border-color); font-weight:600;">⚪ Unscheduled</span>`;
          } else {
            statusCol = `
              <span class="badge" style="background:rgba(16, 185, 129, 0.15); color:#10B981; border:1px solid rgba(16, 185, 129, 0.3); font-weight:700; display:inline-flex; align-items:center; gap:6px;">
                <span style="width:7px; height:7px; border-radius:50%; background:#10B981; display:inline-block; box-shadow:0 0 6px #10B981;"></span>
                Active Working
              </span>
            `;
          }

          // Actions Column (View or Edit)
          const actionsCol = `
            <div style="display:flex; justify-content:flex-end; align-items:center; gap:6px;">
              <button type="button" class="btn btn-secondary btn-sm" onclick="FleetLedger.openDriverShiftHistoryView(${item.driverId}, '${this.escapeHtml(item.driverName)}')" title="View complete shift history for this driver" style="display:inline-flex; align-items:center; gap:4px; font-size:0.78rem; font-weight:600; padding:5px 11px;">
                👁️ View
              </button>
              <button type="button" class="btn btn-primary btn-sm" data-perm-any="fleet.shifts" onclick="FleetLedger.openEditOrAssignShift(${item.shiftId || 'null'}, '${date}', ${item.vehicleId || 'null'}, ${item.driverId})" title="Edit or adjust shift" style="display:inline-flex; align-items:center; gap:4px; font-size:0.78rem; font-weight:600; padding:5px 11px;">
                ✏️ Edit
              </button>
            </div>
          `;

          return `
            <tr id="roster-row-drv-${item.driverId}">
              <td data-label="Driver">${driverCol}</td>
              <td data-label="Allocated Vehicle">${vehCol}</td>
              <td data-label="Shift & Hours">${shiftCol}</td>
              <td data-label="Status">${statusCol}</td>
              <td data-label="Actions" style="text-align:right;">${actionsCol}</td>
            </tr>
          `;
        }).join('');
        this.applyElementPermissions();

      } catch (err) {
        console.error('Error loading daily shifts:', err);
        tbody.innerHTML = `<tr><td colspan="5" style="text-align:center; padding:30px; color:var(--color-danger);">Failed to load daily schedule: ${err.message}</td></tr>`;
      } finally {
        this.loadHolidayDecisionBanner('shifts-holiday-decision-banner');
      }
    },

    setRosterFilter: function (filterType) {
      this._currentRosterFilter = filterType;
      const btnAll = document.getElementById('shifts-filter-all-btn');
      const btnWork = document.getElementById('shifts-filter-working-btn');
      const btnOff = document.getElementById('shifts-filter-daysoff-btn');
      const btnHol = document.getElementById('shifts-filter-holiday-btn');
      const btnUnsch = document.getElementById('shifts-filter-unscheduled-btn');
      if (btnAll) btnAll.className = filterType === 'all' ? 'btn btn-primary btn-sm' : 'btn btn-secondary btn-sm';
      if (btnWork) btnWork.className = filterType === 'working' ? 'btn btn-primary btn-sm' : 'btn btn-secondary btn-sm';
      if (btnOff) btnOff.className = filterType === 'daysoff' ? 'btn btn-primary btn-sm' : 'btn btn-secondary btn-sm';
      if (btnHol) btnHol.className = filterType === 'holiday' ? 'btn btn-primary btn-sm' : 'btn btn-secondary btn-sm';
      if (btnUnsch) btnUnsch.className = filterType === 'unscheduled' ? 'btn btn-primary btn-sm' : 'btn btn-secondary btn-sm';
      this.loadDailyShifts();
    },

    _actionCenterExtendedHorizon: false,
    _actionCenterCategory: 'All',
    _actionCenterItems: [],
    _actionCenterData: null,
    _holidayNotifOpen: false,
    _holidayNotifGlobalsInit: false,

    _initHolidayNotifGlobals: function () {
      if (this._holidayNotifGlobalsInit) return;
      this._holidayNotifGlobalsInit = true;
      document.addEventListener('click', (evt) => {
        if (!this._holidayNotifOpen) return;
        const wrap = document.getElementById('holiday-notif-wrapper');
        if (wrap && !wrap.contains(evt.target)) {
          this.closeHolidayNotifPopover();
        }
      });
      document.addEventListener('keydown', (evt) => {
        if (evt.key === 'Escape' && this._holidayNotifOpen) {
          this.closeHolidayNotifPopover();
        }
      });
    },

    toggleHolidayNotifPopover: function (evt) {
      if (evt) evt.stopPropagation();
      this._initHolidayNotifGlobals();
      if (this._holidayNotifOpen) {
        this.closeHolidayNotifPopover();
      } else {
        this.openHolidayNotifPopover();
      }
    },

    openHolidayNotifPopover: async function () {
      if (typeof this.closeUserProfilePopover === 'function') {
        this.closeUserProfilePopover();
      }
      const pop = document.getElementById('holiday-notif-popover');
      const bell = document.getElementById('holiday-notif-bell-btn');
      if (!pop) return;
      pop.style.display = 'flex';
      this._holidayNotifOpen = true;
      if (bell) bell.setAttribute('aria-expanded', 'true');
      await this.loadActionCenter({ allowToast: false });
    },

    closeHolidayNotifPopover: function () {
      const pop = document.getElementById('holiday-notif-popover');
      const bell = document.getElementById('holiday-notif-bell-btn');
      if (pop) pop.style.display = 'none';
      this._holidayNotifOpen = false;
      if (bell) bell.setAttribute('aria-expanded', 'false');
    },

    setActionCenterCategory: function (category, evt) {
      if (evt) evt.stopPropagation();
      this._actionCenterCategory = category || 'All';
      document.querySelectorAll('#action-center-tabs .action-center-tab').forEach(btn => {
        btn.classList.toggle('active', btn.dataset.acCat === this._actionCenterCategory);
      });
      this._renderActionCenterPopover();
    },

    toggleActionCenterHorizon: async function (checked, evt) {
      if (evt) evt.stopPropagation();
      this._actionCenterExtendedHorizon = !!checked;
      await this.loadActionCenter({ allowToast: false });
    },

    loadHolidayNotifications: function (opts = {}) {
      return this.loadActionCenter(opts);
    },

    loadActionCenter: async function ({ allowToast = false } = {}) {
      const wrap = document.getElementById('holiday-notif-wrapper');
      const hasAnyScope = this.hasAnyPermission([
        'dashboard.view', 'Shifts.Holiday.View', 'Shifts.Holiday.ApproveDecision',
        'financial.reconcile', 'accounting.view', 'accounting.manage',
        'fleet.view', 'drivers.view'
      ]);
      if (!hasAnyScope) {
        if (wrap) wrap.style.display = 'none';
        return;
      }
      if (wrap) wrap.style.display = '';
      try {
        const res = await fetch(`/api/notifications/action-center?includeExtendedHorizon=${this._actionCenterExtendedHorizon ? 'true' : 'false'}`);
        if (!res.ok) return;
        const data = await this._parseApiResponseSafe(res, 'Failed to load Action Center').catch(() => null);
        if (!data) return;

        this._actionCenterData = data;
        this._actionCenterItems = Array.isArray(data.items) ? data.items : [];
        this._renderActionCenterPopover();

        if (allowToast && this._actionCenterItems.length > 0) {
          this._triggerActionCenterSessionToast(this._actionCenterItems);
        }
      } catch (_) {
        // Keep silent if offline or transient error
      }
    },

    _renderActionCenterPopover: function () {
      const data = this._actionCenterData || { totalActionableCount: 0, urgentTodayCount: 0, countsByCategory: {}, items: [] };
      const items = this._actionCenterItems || [];
      const totalCount = data.totalActionableCount ?? items.length;
      const urgentCount = data.urgentTodayCount ?? items.filter(i => i.urgency === 'UrgentToday').length;
      const counts = data.countsByCategory || {};

      const badge = document.getElementById('holiday-notif-badge');
      const dot = document.getElementById('holiday-notif-urgent-dot');
      const bell = document.getElementById('holiday-notif-bell-btn');
      const headerBadge = document.getElementById('holiday-popover-count-badge');
      const dismissAllBtn = document.getElementById('action-center-dismiss-info-btn');
      const listEl = document.getElementById('holiday-notif-list');

      if (badge) {
        badge.textContent = String(totalCount);
        badge.style.display = totalCount > 0 ? 'inline-block' : 'none';
        badge.classList.toggle('badge-urgent', urgentCount > 0);
        badge.classList.toggle('badge-upcoming', urgentCount === 0 && totalCount > 0);
      }
      if (dot) dot.style.display = urgentCount > 0 ? 'block' : 'none';
      if (bell) {
        bell.classList.toggle('has-urgent', urgentCount > 0);
        bell.classList.toggle('has-upcoming', urgentCount === 0 && totalCount > 0);
      }
      if (headerBadge) {
        headerBadge.textContent = String(totalCount);
        headerBadge.className = `badge ${urgentCount > 0 ? 'badge-danger' : (totalCount > 0 ? 'badge-success' : 'badge-secondary')}`;
      }

      const hasDismissibleInfo = items.some(i => i.isPersistent === false);
      if (dismissAllBtn) dismissAllBtn.style.display = hasDismissibleInfo ? 'inline-block' : 'none';

      const cAll = document.getElementById('ac-tab-count-all');
      const cHol = document.getElementById('ac-tab-count-holidays');
      const cAcc = document.getElementById('ac-tab-count-accounting');
      const cFlt = document.getElementById('ac-tab-count-fleet');
      if (cAll) cAll.textContent = String(totalCount);
      if (cHol) cHol.textContent = String(counts.HolidayTargets ?? counts.holidayTargets ?? 0);
      if (cAcc) cAcc.textContent = String(counts.Accounting ?? counts.accounting ?? 0);
      if (cFlt) cFlt.textContent = String(counts.FleetOps ?? counts.fleetOps ?? 0);

      if (!listEl) return;
      const activeCat = this._actionCenterCategory || 'All';
      const filtered = activeCat === 'All' ? items : items.filter(i => i.category === activeCat);

      if (filtered.length === 0) {
        listEl.innerHTML = '<div class="holiday-popover-empty">All caught up! No pending actions in this category.</div>';
        return;
      }

      const metaByCat = {
        HolidayTargets: { label: 'Holidays & Targets', icon: '📅' },
        Accounting: { label: 'Accounting & Reconciliations', icon: '🏦' },
        FleetOps: { label: 'Fleet & Driver Operations', icon: '🚗' },
        System: { label: 'System Notices', icon: 'ℹ️' }
      };

      const renderCard = (item) => {
        const meta = metaByCat[item.category] || metaByCat.System;
        const urgCls = item.urgency === 'UrgentToday' ? 'urgent' : (item.urgency === 'Upcoming' ? 'upcoming' : 'info');
        const pillCls = item.urgency === 'UrgentToday' ? 'today' : (item.urgency === 'Upcoming' ? 'urgent' : '');
        const btnCls = item.urgency === 'UrgentToday' ? 'btn btn-primary btn-sm' : 'btn btn-secondary btn-sm';
        const dismissBtn = item.isPersistent === false
          ? `<button type="button" class="btn-icon-subtle" title="Dismiss notice" style="padding:2px 6px; min-width:auto; min-height:auto; font-size:0.78rem;" onclick="FleetLedger.dismissActionCenterItem('${this.escapeHtml(item.id)}', event)">✕</button>`
          : '';
        return `
          <div class="holiday-popover-item ${urgCls}">
            <div style="display:flex; justify-content:space-between; align-items:flex-start; gap:8px;">
              <div style="font-weight:700; font-size:0.84rem; color:var(--text-primary); line-height:1.3;">
                ${meta.icon} ${this.escapeHtml(item.title)}
              </div>
              <div style="display:inline-flex; align-items:center; gap:4px; flex-shrink:0;">
                <span class="holiday-timing-pill ${pillCls}">${this.escapeHtml(item.timingLabel || '')}</span>
                ${dismissBtn}
              </div>
            </div>
            <div style="font-size:0.77rem; color:var(--text-secondary); line-height:1.35;">
              ${this.escapeHtml(item.subtitle || '')}
            </div>
            <div style="display:flex; justify-content:flex-end; align-items:center; margin-top:2px;">
              <button type="button" class="${btnCls}" style="padding:4px 10px; font-size:0.75rem; white-space:nowrap;" onclick="FleetLedger.handleActionCenterItem('${this.escapeHtml(item.id)}', event)">${this.escapeHtml(item.actionLabel || 'Open')}</button>
            </div>
          </div>
        `;
      };

      if (activeCat === 'All') {
        const groupOrder = ['HolidayTargets', 'Accounting', 'FleetOps', 'System'];
        const sections = [];
        for (const catKey of groupOrder) {
          const grp = filtered.filter(i => i.category === catKey);
          if (grp.length === 0) continue;
          const label = metaByCat[catKey]?.label || catKey;
          sections.push(`<div class="action-center-group-label">${this.escapeHtml(label)} (${grp.length})</div>`);
          sections.push(grp.map(renderCard).join(''));
        }
        listEl.innerHTML = sections.join('');
      } else {
        listEl.innerHTML = filtered.map(renderCard).join('');
      }
    },

    handleActionCenterItem: function (itemId, evt) {
      if (evt) evt.stopPropagation();
      const item = (this._actionCenterItems || []).find(i => i.id === itemId);
      if (!item) return;
      this.closeHolidayNotifPopover();

      if (item.actionType === 'OpenModal') {
        const parts = String(item.actionTarget || '').split(':');
        if (parts[0] === 'HolidayDecisionModal' && parts.length >= 3) {
          this.openHolidayDecisionModal(parseInt(parts[1], 10), parts[2]);
          return;
        }
        if (parts[0] === 'VehicleMileageModal' && parts.length >= 4) {
          this.openVehicleMileageModal(parseInt(parts[1], 10), parts[2], parseFloat(parts[3] || '0'));
          return;
        }
      }

      this.handleActionCenterNavigate(item.actionTarget || '/dashboard');
    },

    handleActionCenterNavigate: function (targetUrl) {
      const [rawPath, rawQuery] = String(targetUrl || '/dashboard').split('?');
      const params = new URLSearchParams(rawQuery || '');
      const cleanPath = rawPath.replace(/^\//, '').toLowerCase();

      if (cleanPath === 'bank-recon' || cleanPath === 'accounting/reconciliations') {
        this._initialHubTab = 'bank-transactions';
        this.navigateTo('bank-recon');
        return;
      }
      if (cleanPath === 'accounting-periods' || cleanPath === 'accounting/periods') {
        this.navigateTo('accounting-periods');
        const pid = parseInt(params.get('periodId') || '0', 10);
        if (pid > 0 && typeof this.openMonthEndChecklistModal === 'function') {
          setTimeout(() => this.openMonthEndChecklistModal(pid), 200);
        }
        return;
      }
      if (cleanPath === 'drivers') {
        this.navigateTo('drivers');
        const drvId = parseInt(params.get('driverId') || '0', 10);
        if (drvId > 0) {
          setTimeout(() => this.viewDriverDetails(drvId, 'incidents'), 150);
        }
        return;
      }
      if (cleanPath === 'vehicles') {
        this.navigateTo('vehicles');
        const vehId = parseInt(params.get('highlight') || '0', 10);
        if (vehId > 0) {
          setTimeout(() => this.viewVehicleDetails(vehId, 'overview'), 150);
        }
        return;
      }
      this.navigateTo(cleanPath || 'dashboard');
    },

    dismissActionCenterItem: async function (id, evt) {
      if (evt) evt.stopPropagation();
      try {
        const res = await fetch(`/api/notifications/${encodeURIComponent(id)}/dismiss`, { method: 'POST' });
        await this._parseApiResponseSafe(res, 'Unable to dismiss notification');
        await this.loadActionCenter({ allowToast: false });
      } catch (err) {
        this.showToast(err.message, 'error');
      }
    },

    dismissAllActionCenterInfo: async function (evt) {
      if (evt) evt.stopPropagation();
      try {
        const res = await fetch('/api/notifications/dismiss-info', { method: 'POST' });
        await this._parseApiResponseSafe(res, 'Unable to dismiss notices');
        await this.loadActionCenter({ allowToast: false });
      } catch (err) {
        this.showToast(err.message, 'error');
      }
    },

    _triggerActionCenterSessionToast: function (items) {
      let seen = [];
      try {
        seen = JSON.parse(sessionStorage.getItem('fl_seen_action_center_v1') || '[]');
        if (!Array.isArray(seen)) seen = [];
      } catch (_) { seen = []; }
      const seenSet = new Set(seen);

      const unseenUrgent = items.filter(item => item.urgency === 'UrgentToday' && item.id && !seenSet.has(item.id));
      if (unseenUrgent.length === 0) return;

      unseenUrgent.forEach(item => seenSet.add(item.id));
      try {
        sessionStorage.setItem('fl_seen_action_center_v1', JSON.stringify(Array.from(seenSet)));
      } catch (_) { }

      const first = unseenUrgent[0];
      const extraMsg = unseenUrgent.length > 1 ? ` (+${unseenUrgent.length - 1} more urgent)` : '';
      this.showActionToast({
        title: `${first.title}`,
        message: `${first.subtitle}${extraMsg}`,
        type: 'warning',
        durationMs: 6000,
        actionLabel: first.actionLabel || 'Open',
        onAction: () => this.handleActionCenterItem(first.id)
      });
    },

    loadHolidayDecisionBanner: async function (containerId) {
      const container = document.getElementById(containerId);
      if (!container) return;
      if (!this.hasPermission('Shifts.Holiday.View')) {
        container.style.display = 'none';
        container.innerHTML = '';
        return;
      }
      try {
        const res = await fetch('/api/shifts/holidays/pending-decisions?withinLeadWindowOnly=true');
        if (!res.ok) { container.style.display = 'none'; return; }
        const list = await this._parseApiResponseSafe(res, 'Failed to check pending holiday decisions').catch(() => []);
        if (!Array.isArray(list) || list.length === 0) {
          container.style.display = 'none';
          container.innerHTML = '';
          return;
        }
        const canDecide = this.hasPermission('Shifts.Holiday.ApproveDecision');
        container.style.display = 'block';
        container.innerHTML = list.map(item => `
          <div style="display:flex; justify-content:space-between; align-items:center; flex-wrap:wrap; gap:12px; padding:12px 16px; border-radius:10px; border:1px solid rgba(245,158,11,0.45); background:rgba(245,158,11,0.10); margin-bottom:8px;">
            <div style="display:flex; align-items:center; gap:10px;">
              <span style="font-size:1.25rem;">📅</span>
              <div>
                <div style="font-weight:700; font-size:0.92rem; color:var(--text-primary);">
                  Holiday Target Decision Needed: ${this.escapeHtml(item.holidayName)} (${this.escapeHtml(item.holidayDate)})
                </div>
                <div style="font-size:0.8rem; color:var(--text-muted);">
                  ${item.totalRemittancesCount} vehicle(s) &bull; ${item.totalShiftsCount} shift(s) &bull; Standard target ${this.fmtMoney(item.totalStandardExpectedTarget)} (currently held at KES 0 to protect arrears)
                </div>
              </div>
            </div>
            ${canDecide ? `<button type="button" class="btn btn-primary btn-sm" onclick="FleetLedger.openHolidayDecisionModal(${item.publicHolidayId}, '${this.escapeHtml(item.holidayDate)}')">Decide Targets</button>` : '<span class="badge badge-warning">Pending Owner Decision</span>'}
          </div>
        `).join('');
      } catch (_) {
        container.style.display = 'none';
      }
    },

    updateHolidayShiftOutcome: async function (shiftId, selectEl) {
      const nextOutcome = selectEl?.value;
      const prevOutcome = selectEl?.dataset?.prevOutcome || nextOutcome;
      if (!shiftId || !nextOutcome) return;
      try {
        const res = await fetch(`/api/shifts/${shiftId}/holiday-outcome`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ workOutcome: nextOutcome })
        });
        await this._parseApiResponseSafe(res, 'Failed to update holiday work outcome');
        if (selectEl) selectEl.dataset.prevOutcome = nextOutcome;
        this.showToast(`Driver holiday work outcome updated to '${nextOutcome}' (vehicle target unchanged).`, 'success');
      } catch (err) {
        if (selectEl) selectEl.value = prevOutcome;
        this.showToast(err.message, 'error');
      }
    },

    _setHolidayModalError: function (msg) {
      const errEl = document.getElementById('hd-inline-error');
      if (!errEl) return;
      if (msg) {
        errEl.textContent = msg;
        errEl.style.display = 'block';
      } else {
        errEl.textContent = '';
        errEl.style.display = 'none';
      }
    },

    openHolidayDecisionModal: async function (holidayId, holidayDate) {
      try {
        const qs = holidayDate ? `?date=${encodeURIComponent(holidayDate)}` : '';
        const res = await fetch(`/api/shifts/holidays/${holidayId}/decision${qs}`);
        const detail = await this._parseApiResponseSafe(res, 'Failed to load holiday decision details');
        if (!detail) return;
        this._activeHolidayDecision = detail;
        this._setHolidayModalError('');

        document.getElementById('hd-holiday-id').value = String(detail.publicHolidayId);
        document.getElementById('hd-holiday-date').value = detail.holidayDate;
        document.getElementById('hd-modal-title').textContent = `Holiday Decision — ${detail.holidayName}`;
        document.getElementById('hd-modal-subtitle').textContent = `${detail.isRecurringAnnual ? 'Recurring Annual Holiday' : 'One-Time Holiday'} • ${detail.holidayDate}`;
        document.getElementById('hd-sum-date').textContent = detail.holidayDate;
        document.getElementById('hd-sum-shifts').textContent = `${detail.totalShiftsCount} shift(s) (${detail.totalRemittancesCount} vehicles)`;
        document.getElementById('hd-sum-standard').textContent = this.fmtMoney(detail.totalStandardExpectedTarget);

        const stEl = document.getElementById('hd-sum-status');
        if (stEl) {
          stEl.textContent = detail.decisionStatus + (detail.fallbackApplied ? ' (Auto-Fallback)' : '');
          stEl.className = `badge ${detail.decisionStatus === 'Pending' ? 'badge-warning' : (detail.decisionStatus === 'Exempted' ? 'badge-secondary' : 'badge-success')}`;
        }

        const isOverride = !!(detail.decisionStatus && detail.decisionStatus !== 'Pending');
        const ovWrap = document.getElementById('hd-override-wrap');
        const ovReasonEl = document.getElementById('hd-override-reason');
        if (ovWrap) ovWrap.style.display = isOverride ? 'block' : 'none';
        if (ovReasonEl) {
          ovReasonEl.value = '';
          ovReasonEl.required = isOverride;
        }

        const pctEl = document.getElementById('hd-percentage');
        if (pctEl) pctEl.value = detail.targetPercentage != null && detail.decisionStatus === 'Reduced' ? String(detail.targetPercentage) : '50';
        const notesEl = document.getElementById('hd-notes');
        if (notesEl) notesEl.value = detail.notes || '';

        const initialMode = (detail.decisionStatus && detail.decisionStatus !== 'Pending') ? detail.decisionStatus : 'Exempted';
        document.querySelectorAll('input[name="hd-mode"]').forEach(r => { r.checked = (r.value === initialMode); });

        this._renderHolidayDriverRows(detail.shifts || []);
        this.onHolidayDecisionModeChange(initialMode);
        this.updateHolidayReducedPreview();

        const submitBtn = document.getElementById('hd-submit-btn');
        const canSubmit = isOverride
          ? this.hasPermission('Shifts.Holiday.OverrideDecision')
          : this.hasPermission('Shifts.Holiday.ApproveDecision');
        if (submitBtn) {
          submitBtn.textContent = isOverride ? 'Override Holiday Decision' : 'Apply Holiday Decision';
          submitBtn.disabled = !!detail.isPeriodLocked || !canSubmit;
        }
        if (detail.isPeriodLocked) {
          this._setHolidayModalError(detail.lockedPeriodMessage || 'Cannot modify holiday targets for a closed accounting period.');
        } else if (!canSubmit) {
          this._setHolidayModalError(`Permission required (${isOverride ? 'Shifts.Holiday.OverrideDecision' : 'Shifts.Holiday.ApproveDecision'}) to submit this change.`);
        }

        this.openModal('modal-holiday-decision');
      } catch (err) {
        this.showToast(err.message, 'error');
      }
    },

    _renderHolidayDriverRows: function (shifts) {
      const tbody = document.getElementById('hd-drivers-body');
      if (!tbody) return;
      if (!shifts || shifts.length === 0) {
        tbody.innerHTML = '<tr><td colspan="6" style="text-align:center; padding:14px; color:var(--text-muted);">No assigned driver shifts for this date.</td></tr>';
        return;
      }
      tbody.innerHTML = shifts.map((s, idx) => {
        const isWorking = !!s.isWorking;
        const tgtVal = isWorking ? (s.currentTarget > 0 ? s.currentTarget : s.standardTarget) : 0;
        const outcome = s.workOutcome && s.workOutcome !== 'NotApplicable' && s.workOutcome !== 'Pending'
          ? s.workOutcome
          : (isWorking ? 'Worked' : 'HolidayOff');
        return `
          <tr data-hd-idx="${idx}" data-driver-id="${s.driverId}" data-shift-id="${s.shiftId || ''}" data-std-target="${s.standardTarget || 0}">
            <td><strong>${this.escapeHtml(s.vehicleRegistration)}</strong></td>
            <td>${this.escapeHtml(s.driverName)}</td>
            <td><span class="badge badge-secondary">${this.escapeHtml(s.shiftType || 'FullDay')}</span></td>
            <td>
              <label style="display:inline-flex; align-items:center; gap:6px; cursor:pointer; font-size:0.8rem; font-weight:600;">
                <input type="checkbox" class="hd-drv-working" ${isWorking ? 'checked' : ''} onchange="FleetLedger.onHolidayDriverToggle(this)">
                <span class="hd-drv-status-lbl">${isWorking ? 'Working' : 'Exempt / Off'}</span>
              </label>
            </td>
            <td>
              <select class="form-control hd-drv-outcome" style="padding:3px 6px; font-size:0.78rem; min-width:115px;">
                <option value="Worked" ${outcome === 'Worked' ? 'selected' : ''}>Worked</option>
                <option value="PartialShift" ${outcome === 'PartialShift' ? 'selected' : ''}>Partial Shift</option>
                <option value="ReliefWorked" ${outcome === 'ReliefWorked' ? 'selected' : ''}>Relief Worked</option>
                <option value="HolidayOff" ${outcome === 'HolidayOff' ? 'selected' : ''}>Holiday Off</option>
              </select>
            </td>
            <td class="num">
              <input type="number" class="form-control hd-drv-target" min="0" step="50" value="${tgtVal}" ${isWorking ? '' : 'disabled'} style="width:110px; text-align:right; padding:4px 8px;">
            </td>
          </tr>
        `;
      }).join('');
    },

    onHolidayDriverToggle: function (cb) {
      const row = cb.closest('tr');
      if (!row) return;
      const working = !!cb.checked;
      const lbl = row.querySelector('.hd-drv-status-lbl');
      const sel = row.querySelector('.hd-drv-outcome');
      const tgt = row.querySelector('.hd-drv-target');
      const std = parseFloat(row.dataset.stdTarget || '0') || 0;
      if (lbl) lbl.textContent = working ? 'Working' : 'Exempt / Off';
      if (sel) sel.value = working ? 'Worked' : 'HolidayOff';
      if (tgt) {
        tgt.disabled = !working;
        tgt.value = working ? (parseFloat(tgt.value || '0') > 0 ? tgt.value : std) : 0;
      }
    },

    bulkToggleHolidayDrivers: function (makeWorking) {
      document.querySelectorAll('#hd-drivers-body .hd-drv-working').forEach(cb => {
        cb.checked = makeWorking;
        this.onHolidayDriverToggle(cb);
      });
    },

    onHolidayDecisionModeChange: function (mode) {
      const pctWrap = document.getElementById('hd-percentage-wrap');
      const perWrap = document.getElementById('hd-perdriver-wrap');
      if (pctWrap) pctWrap.style.display = mode === 'Reduced' ? 'block' : 'none';
      if (perWrap) perWrap.style.display = mode === 'PerDriver' ? 'block' : 'none';
    },

    updateHolidayReducedPreview: function () {
      const std = this._activeHolidayDecision?.totalStandardExpectedTarget || 0;
      const pct = Math.max(0, Math.min(100, parseFloat(document.getElementById('hd-percentage')?.value || '0') || 0));
      const prevEl = document.getElementById('hd-reduced-preview');
      if (prevEl) prevEl.textContent = this.fmtMoney(Math.round(std * pct) / 100);
    },

    submitHolidayDecision: async function (e) {
      e.preventDefault();
      this._setHolidayModalError('');
      const holidayId = parseInt(document.getElementById('hd-holiday-id')?.value || '0', 10);
      const holidayDate = document.getElementById('hd-holiday-date')?.value;
      const mode = document.querySelector('input[name="hd-mode"]:checked')?.value;
      if (!holidayId || !mode) {
        this._setHolidayModalError('Please select a holiday decision mode.');
        return;
      }
      const isOverride = !!(this._activeHolidayDecision?.decisionStatus && this._activeHolidayDecision.decisionStatus !== 'Pending');
      const overrideReason = document.getElementById('hd-override-reason')?.value?.trim() || '';
      if (isOverride && overrideReason.length < 10) {
        this._setHolidayModalError('Please enter a Reason for Override of at least 10 characters.');
        document.getElementById('hd-override-reason')?.focus();
        return;
      }
      const payload = {
        decisionStatus: mode,
        holidayDate,
        targetPercentage: mode === 'Reduced' ? parseFloat(document.getElementById('hd-percentage')?.value || '50') : null,
        notes: document.getElementById('hd-notes')?.value?.trim() || null,
        overrideReason: isOverride ? overrideReason : null,
        driverOverrides: null
      };
      if (mode === 'PerDriver') {
        const overrides = [];
        document.querySelectorAll('#hd-drivers-body tr[data-driver-id]').forEach(row => {
          const driverId = parseInt(row.dataset.driverId || '0', 10);
          const shiftIdRaw = row.dataset.shiftId;
          const shiftId = shiftIdRaw ? parseInt(shiftIdRaw, 10) : null;
          const isWorking = !!row.querySelector('.hd-drv-working')?.checked;
          const workOutcome = row.querySelector('.hd-drv-outcome')?.value || (isWorking ? 'Worked' : 'HolidayOff');
          const customTarget = isWorking ? (parseFloat(row.querySelector('.hd-drv-target')?.value || '0') || 0) : 0;
          if (driverId > 0) {
            overrides.push({ driverId, shiftId, isWorking, customTarget, workOutcome });
          }
        });
        payload.driverOverrides = overrides;
      }
      try {
        const res = await fetch(`/api/shifts/holidays/${holidayId}/decision`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload)
        });
        const updated = await this._parseApiResponseSafe(res, 'Failed to apply holiday decision');
        this.closeModals();
        this.showActionToast({
          title: `Targets updated for ${updated?.holidayName || 'holiday'}`,
          message: `Decision '${updated?.decisionStatus || mode}' applied across ${updated?.totalRemittancesCount ?? 0} vehicle(s).`,
          type: 'success',
          durationMs: 6000
        });
        await Promise.all([
          this.loadHolidayNotifications({ allowToast: false }),
          this.loadHolidayDecisionBanner('shifts-holiday-decision-banner')
        ]);
        if (this.activeSection === 'dashboard') await this.loadDashboard(this.currentDashboardPeriod, { force: true });
        if (this.activeSection === 'shifts') await this.loadShifts();
        if (this.activeSection === 'remittances' || this.activeSection === 'financial-hub') await this.loadRemittances();
      } catch (err) {
        this._setHolidayModalError(err.message);
        this.showToast(err.message, 'error');
      }
    },

    openPublicHolidaysModal: async function () {
      this.cancelEditPublicHoliday('modal');
      this.openModal('modal-public-holidays');
      await this.loadPublicHolidaysTable();
    },

    _parseApiResponseSafe: async function (res, fallbackMsg) {
      if (res.status === 401 || (res.redirected && res.url && res.url.includes('/login'))) {
        throw new Error('Your session has expired. Please log in again.');
      }
      const ct = (res.headers.get('content-type') || '').toLowerCase();
      if (ct.includes('application/json')) {
        const data = await res.json().catch(() => null);
        if (!res.ok) {
          const valErr = data?.errors ? Object.values(data.errors).flat()[0] : null;
          throw new Error(data?.message || data?.error || valErr || data?.title || `${fallbackMsg} (HTTP ${res.status})`);
        }
        return data;
      }
      if (!res.ok) {
        throw new Error(`${fallbackMsg} (HTTP ${res.status})`);
      }
      throw new Error(`${fallbackMsg}: server returned an unexpected HTML response instead of JSON.`);
    },

    loadPublicHolidaysTable: async function () {
      const pageDateEl = document.getElementById('page-ph-date');
      if (pageDateEl && !pageDateEl.value) pageDateEl.value = new Date().toISOString().substring(0, 10);
      const targets = [
        document.getElementById('ph-table-body'),
        document.getElementById('page-ph-table-body')
      ].filter(Boolean);
      if (targets.length === 0) return;
      try {
        const res = await fetch('/api/shifts/public-holidays');
        const list = res.ok ? (await this._parseApiResponseSafe(res, 'Failed to load public holidays') || []) : [];
        this._publicHolidaysList = list;
        const totalEl = document.getElementById('page-ph-kpi-total');
        const annualEl = document.getElementById('page-ph-kpi-annual');
        const oneTimeEl = document.getElementById('page-ph-kpi-onetime');
        const nextEl = document.getElementById('page-ph-kpi-next');
        const badgeEl = document.getElementById('page-ph-list-badge');
        const annualCount = list.filter(h => h.isRecurringAnnual).length;
        if (totalEl) totalEl.textContent = String(list.length);
        if (annualEl) annualEl.textContent = String(annualCount);
        if (oneTimeEl) oneTimeEl.textContent = String(list.length - annualCount);
        if (badgeEl) badgeEl.textContent = `${list.length} holiday${list.length === 1 ? '' : 's'}`;
        if (nextEl) {
          const todayStr = new Date().toISOString().substring(0, 10);
          const upcoming = list.filter(h => (h.date || '') >= todayStr).sort((a, b) => (a.date || '').localeCompare(b.date || ''))[0];
          nextEl.textContent = upcoming ? `${upcoming.name} (${upcoming.date})` : 'None';
        }
        const canEditHolidays = this.hasAnyPermission(['fleet.shifts', 'fleet.manage']);
        const html = list.length === 0
          ? '<tr><td colspan="4" style="text-align:center; color:var(--text-muted); padding:16px;">No public holidays configured.</td></tr>'
          : list.map(h => `
            <tr>
              <td><strong>${this.escapeHtml(h.date || '')}</strong></td>
              <td>${this.escapeHtml(h.name || '')}</td>
              <td>${h.isRecurringAnnual ? '<span class="badge badge-info">Annual</span>' : '<span class="badge badge-secondary">One-Time</span>'}</td>
              <td>${canEditHolidays
                ? `<div style="display:flex; gap:6px; flex-wrap:wrap;">
                    <button type="button" class="btn btn-secondary btn-sm" onclick="FleetLedger.editPublicHoliday(${h.id})">Edit</button>
                    <button type="button" class="btn btn-secondary btn-sm" style="color:#EF4444;" onclick="FleetLedger.deletePublicHoliday(${h.id})">Delete</button>
                   </div>`
                : '<span style="color:var(--text-muted); font-size:0.8rem;">View Only</span>'}</td>
            </tr>
          `).join('');
        targets.forEach(tbody => { tbody.innerHTML = html; });
      } catch (err) {
        targets.forEach(tbody => {
          tbody.innerHTML = `<tr><td colspan="4" style="text-align:center; color:#EF4444;">${this.escapeHtml(err.message)}</td></tr>`;
        });
      }
    },

    editPublicHoliday: function (id, source) {
      const holiday = (this._publicHolidaysList || []).find(h => h.id === id);
      if (!holiday) return;
      const modalOpen = document.getElementById('modal-public-holidays')?.classList.contains('open');
      const prefix = (source === 'page' || (!modalOpen && source !== 'modal')) ? 'page-ph' : 'ph';

      const idEl = document.getElementById(`${prefix}-id`);
      const dateEl = document.getElementById(`${prefix}-date`);
      const nameEl = document.getElementById(`${prefix}-name`);
      const recEl = document.getElementById(`${prefix}-recurring`);
      const notesEl = document.getElementById(`${prefix}-notes`);
      const titleEl = document.getElementById(`${prefix}-form-title`);
      const submitBtn = document.getElementById(`${prefix}-submit-btn`);
      const cancelBtn = document.getElementById(`${prefix}-cancel-btn`);

      if (idEl) idEl.value = String(holiday.id);
      if (dateEl) dateEl.value = (holiday.date || '').substring(0, 10);
      if (nameEl) { nameEl.value = holiday.name || ''; nameEl.focus(); }
      if (recEl) recEl.checked = !!holiday.isRecurringAnnual;
      if (notesEl) notesEl.value = holiday.notes || '';
      if (titleEl) titleEl.textContent = 'Edit Public Holiday';
      if (submitBtn) submitBtn.textContent = 'Save Changes';
      if (cancelBtn) cancelBtn.style.display = 'inline-flex';
    },

    cancelEditPublicHoliday: function (source) {
      const prefix = source === 'page' ? 'page-ph' : 'ph';
      const idEl = document.getElementById(`${prefix}-id`);
      const dateEl = document.getElementById(`${prefix}-date`);
      const nameEl = document.getElementById(`${prefix}-name`);
      const recEl = document.getElementById(`${prefix}-recurring`);
      const notesEl = document.getElementById(`${prefix}-notes`);
      const titleEl = document.getElementById(`${prefix}-form-title`);
      const submitBtn = document.getElementById(`${prefix}-submit-btn`);
      const cancelBtn = document.getElementById(`${prefix}-cancel-btn`);

      if (idEl) idEl.value = '';
      if (dateEl) dateEl.value = new Date().toISOString().substring(0, 10);
      if (nameEl) nameEl.value = '';
      if (recEl) recEl.checked = false;
      if (notesEl) notesEl.value = '';
      if (titleEl) titleEl.textContent = 'Add Public Holiday';
      if (submitBtn) submitBtn.textContent = prefix === 'page-ph' ? '+ Add Public Holiday' : '+ Add Holiday';
      if (cancelBtn) cancelBtn.style.display = 'none';
    },

    submitPublicHoliday: async function (e, source) {
      e.preventDefault();
      const prefix = source === 'page' ? 'page-ph' : 'ph';
      const editId = document.getElementById(`${prefix}-id`)?.value?.trim();
      const dateVal = document.getElementById(`${prefix}-date`)?.value?.trim();
      const nameVal = document.getElementById(`${prefix}-name`)?.value?.trim() || '';
      if (!dateVal) {
        this.showToast('Please select a holiday date.', 'warning');
        return;
      }
      if (!nameVal) {
        this.showToast('Holiday name is required.', 'warning');
        return;
      }
      const payload = {
        date: dateVal,
        name: nameVal,
        isRecurringAnnual: !!document.getElementById(`${prefix}-recurring`)?.checked,
        notes: document.getElementById(`${prefix}-notes`)?.value?.trim() || null
      };
      try {
        const isEdit = !!editId;
        const url = isEdit ? `/api/shifts/public-holidays/${editId}` : '/api/shifts/public-holidays';
        const res = await fetch(url, {
          method: isEdit ? 'PUT' : 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload)
        });
        const data = await this._parseApiResponseSafe(res, isEdit ? 'Failed to update public holiday' : 'Failed to add public holiday');
        this.showToast(`Public holiday '${data?.name || nameVal}' ${isEdit ? 'updated' : 'saved'}.`, 'success');
        this.cancelEditPublicHoliday(source === 'page' ? 'page' : 'modal');
        await this.loadPublicHolidaysTable();
        await this.loadHolidayNotifications({ allowToast: true });
        if (this.activeSection === 'shifts') await this.loadShifts();
        if (this.activeSection === 'remittances' || this.activeSection === 'financial-hub') await this.loadRemittances();
      } catch (err) {
        this.showToast(err.message, 'error');
      }
    },

    deletePublicHoliday: async function (id) {
      try {
        const res = await fetch(`/api/shifts/public-holidays/${id}`, { method: 'DELETE' });
        await this._parseApiResponseSafe(res, 'Failed to delete public holiday');
        if (String(document.getElementById('page-ph-id')?.value || '') === String(id)) {
          this.cancelEditPublicHoliday('page');
        }
        if (String(document.getElementById('ph-id')?.value || '') === String(id)) {
          this.cancelEditPublicHoliday('modal');
        }
        this.showToast('Public holiday removed.', 'success');
        await this.loadPublicHolidaysTable();
        await this.loadHolidayNotifications({ allowToast: false });
        if (this.activeSection === 'shifts') await this.loadShifts();
      } catch (err) {
        this.showToast(err.message, 'error');
      }
    },

    openEditOrAssignShift: function (shiftId, date, vehicleId, driverId) {
      if (shiftId) {
        this.openEditShiftModal(shiftId);
      } else {
        this.openAddShiftModal(date, vehicleId, driverId);
      }
    },

    openDriverShiftHistoryView: async function (driverId, driverName = '') {
      this._shiftsCurrentView = 'history';
      this._selectedHistoryDriverId = driverId;

      if (this.activeSection !== 'shifts') {
        this.navigateTo('shifts', false);
      }

      const datePickerWrap = document.getElementById('shifts-daily-date-picker-wrap');
      const vehFilter = document.getElementById('shifts-vehicle-filter');
      const driverSearch = document.getElementById('shifts-driver-search');
      const addShiftBtn = document.getElementById('shifts-add-btn');
      const historyControlsWrap = document.getElementById('shifts-history-controls-wrap');

      const kpiGrid = document.getElementById('shifts-schedule-kpi-grid');
      const dailyContainer = document.getElementById('shifts-daily-view-container');
      const weeklyContainer = document.getElementById('shifts-weekly-view-container');
      const historyContainer = document.getElementById('shifts-history-view-container');

      if (datePickerWrap) datePickerWrap.style.display = 'none';
      if (vehFilter) vehFilter.style.display = 'none';
      if (driverSearch) driverSearch.style.display = 'none';
      if (addShiftBtn) addShiftBtn.style.display = 'none';
      if (historyControlsWrap) historyControlsWrap.style.display = 'none';

      if (kpiGrid) kpiGrid.style.display = 'none';
      if (dailyContainer) dailyContainer.style.display = 'none';
      if (weeklyContainer) weeklyContainer.style.display = 'none';
      if (historyContainer) historyContainer.style.display = 'block';

      // Update page-title and headings
      const pageTitle = document.getElementById('page-title');
      if (pageTitle) pageTitle.textContent = driverName ? `Driver Shift History - ${driverName}` : 'Driver Shift History';

      const headingEl = document.getElementById('shifts-page-main-heading');
      const subheadingEl = document.getElementById('shifts-page-main-subheading');
      if (headingEl) headingEl.textContent = driverName ? `Driver Shift History: ${driverName}` : 'Driver Shift History';
      if (subheadingEl) subheadingEl.textContent = 'Individual driver working history, monthly calendar, and rest day management';

      // Ensure driver select in history controls has drivers
      if (this._cachedShiftDrivers && this._cachedShiftDrivers.length > 0) {
        const sel = document.getElementById('shifts-history-driver-select');
        if (sel && sel.options.length <= 1) {
          sel.innerHTML = '<option value="">Select Driver...</option>' +
            this._cachedShiftDrivers.map(d => `<option value="${d.id}">${this.escapeHtml(d.fullName || d.driverName)}</option>`).join('');
        }
      }

      // Load driver history data
      await this.loadSelectedDriverHistory(driverId);

      // Scroll smoothly to top
      window.scrollTo({ top: 0, behavior: 'smooth' });
    },

    backToShiftsSchedule: function () {
      this._shiftsCurrentView = 'daily';

      const datePickerWrap = document.getElementById('shifts-daily-date-picker-wrap');
      const vehFilter = document.getElementById('shifts-vehicle-filter');
      const driverSearch = document.getElementById('shifts-driver-search');
      const addShiftBtn = document.getElementById('shifts-add-btn');
      const historyControlsWrap = document.getElementById('shifts-history-controls-wrap');

      const kpiGrid = document.getElementById('shifts-schedule-kpi-grid');
      const dailyContainer = document.getElementById('shifts-daily-view-container');
      const weeklyContainer = document.getElementById('shifts-weekly-view-container');
      const historyContainer = document.getElementById('shifts-history-view-container');

      if (datePickerWrap) datePickerWrap.style.display = 'inline-flex';
      if (vehFilter) vehFilter.style.display = 'inline-block';
      if (driverSearch) driverSearch.style.display = 'inline-block';
      if (addShiftBtn) addShiftBtn.style.display = 'inline-flex';
      if (historyControlsWrap) historyControlsWrap.style.display = 'none';

      if (kpiGrid) kpiGrid.style.display = 'grid';
      if (dailyContainer) dailyContainer.style.display = 'block';
      if (weeklyContainer) weeklyContainer.style.display = 'none';
      if (historyContainer) historyContainer.style.display = 'none';

      // Restore page title and headings
      const pageTitle = document.getElementById('page-title');
      if (pageTitle) pageTitle.textContent = 'Shifts & Schedule';

      const headingEl = document.getElementById('shifts-page-main-heading');
      const subheadingEl = document.getElementById('shifts-page-main-subheading');
      if (headingEl) headingEl.textContent = 'Shifts & Schedule';
      if (subheadingEl) subheadingEl.textContent = 'Fleet Operations • Driver working shifts, rest day routines & vehicle downtime';

      this.loadDailyShifts();
    },

    openDriverShiftHistoryModal: async function (driverId, driverName = '') {
      return this.openDriverShiftHistoryView(driverId, driverName);
    },

    openGiveDayOffFromHistoryModal: function () {
      if (!this._selectedModalHistoryDriverId) return;
      this.openDriverAdHocDayOffModal(this._selectedModalHistoryDriverId);
    },

    openScheduleShiftFromHistoryModal: function () {
      if (!this._selectedModalHistoryDriverId) return;
      this.openAddShiftModal(null, null, this._selectedModalHistoryDriverId);
    },

    openRoutineDayFromHistoryModal: function () {
      if (!this._selectedModalHistoryDriverId) return;
      this.openSetRoutineDayOffModal(this._selectedModalHistoryDriverId);
    },

    navModalHistoryMonth: function (direction) {
      let m = (this._modalHistoryMonth || (new Date().getMonth() + 1)) + direction;
      let y = this._modalHistoryYear || new Date().getFullYear();
      if (m < 1) { m = 12; y -= 1; }
      else if (m > 12) { m = 1; y += 1; }
      this._modalHistoryMonth = m;
      this._modalHistoryYear = y;
      if (this._selectedModalHistoryDriverId) {
        this.openDriverShiftHistoryModal(this._selectedModalHistoryDriverId);
      }
    },

    onModalHistoryFilterChange: function () {
      const mSel = document.getElementById('modal-dsh-filter-month');
      const ySel = document.getElementById('modal-dsh-filter-year');
      if (mSel) this._modalHistoryMonth = parseInt(mSel.value) || (new Date().getMonth() + 1);
      if (ySel) this._modalHistoryYear = parseInt(ySel.value) || new Date().getFullYear();
      if (this._selectedModalHistoryDriverId) {
        this.openDriverShiftHistoryModal(this._selectedModalHistoryDriverId);
      }
    },

    openFullHistoryViewFromModal: function () {
      const drvId = this._selectedModalHistoryDriverId;
      this.closeModals();
      this.switchShiftView('history');
      if (drvId) {
        this.loadSelectedDriverHistory(drvId);
      }
    },

    refreshModalHistory: async function () {
      if (this._selectedModalHistoryDriverId) {
        await this.openDriverShiftHistoryModal(this._selectedModalHistoryDriverId);
      }
    },

    loadWeeklyShifts: async function () {
      const tbody = document.getElementById('shifts-weekly-tbody');
      const theadTr = document.getElementById('shifts-weekly-thead-tr');
      const label = document.getElementById('shifts-weekly-range-label');
      if (!tbody) return;

      const filterDate = document.getElementById('shifts-date-filter')?.value;
      const start = this._currentWeeklyStartDate || filterDate || new Date().toISOString().substring(0, 10);
      const vehicleId = document.getElementById('shifts-vehicle-filter')?.value || '';

      tbody.innerHTML = '<tr><td colspan="8" style="text-align:center; padding:30px; color:var(--text-muted);">Loading weekly schedule grid...</td></tr>';

      try {
        const res = await fetch(`/api/shifts/weekly?startDate=${start}&vehicleId=${vehicleId}`);
        if (!res.ok) throw new Error('Failed to load weekly schedule.');

        const data = await res.json();
        this._currentWeeklyStartDate = data.startDate ? data.startDate.substring(0, 10) : start;

        if (label) {
          const sStr = data.startDate ? data.startDate.substring(0, 10) : '';
          const eStr = data.endDate ? data.endDate.substring(0, 10) : '';
          label.textContent = `${sStr} – ${eStr} (${data.totalShiftsInWeek || 0} shifts scheduled)`;
        }

        // Generate date headers
        if (theadTr && data.startDate) {
          const startDt = new Date(data.startDate);
          const dayNames = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'];
          let headersHtml = '<th style="width:170px;">Driver</th>';
          for (let i = 0; i < 7; i++) {
            const cur = new Date(startDt);
            cur.setDate(startDt.getDate() + i);
            const dNum = cur.getDate();
            const mNum = cur.getMonth() + 1;
            headersHtml += `<th style="text-align:center;">${dayNames[i]} <small style="display:block; font-weight:400; color:var(--text-muted);">${dNum}/${mNum}</small></th>`;
          }
          theadTr.innerHTML = headersHtml;
        }

        if (!data.drivers || data.drivers.length === 0) {
          tbody.innerHTML = '<tr><td colspan="8" style="text-align:center; padding:30px; color:var(--text-muted);">No active drivers found for weekly schedule.</td></tr>';
          return;
        }

        tbody.innerHTML = data.drivers.map(drv => {
          const cellsHtml = (drv.days || []).map(cell => {
            const cellDateStr = cell.date ? cell.date.substring(0, 10) : '';
            if (cell.shiftId) {
              const conflictBadge = cell.hasConflict ? '<span title="Multiple vehicles assigned!" style="color:#EF4444; font-weight:700;">⚠️</span>' : '';
              const dayOff = cell.isDayOff || cell.shiftType === 'DayOff';
              const isHol = !!cell.isPublicHoliday;
              const bg = isHol ? 'rgba(245, 158, 11, 0.12)' : (dayOff ? 'rgba(156, 163, 175, 0.15)' : 'rgba(59, 130, 246, 0.08)');
              const border = isHol ? 'rgba(245, 158, 11, 0.45)' : (dayOff ? 'rgba(156, 163, 175, 0.4)' : 'rgba(59, 130, 246, 0.3)');

              return `
                <td style="text-align:center; padding:6px; vertical-align:middle;">
                  <div onclick="FleetLedger.openEditShiftModal(${cell.shiftId})" style="cursor:pointer; background:${bg}; border:1px solid ${border}; border-radius:6px; padding:6px 4px; transition:transform 0.15s ease;" title="${isHol ? this.escapeHtml(cell.publicHolidayName || 'Public Holiday') + ' — KES 0 Target' : 'Click to edit shift'}" onmouseover="this.style.transform='scale(1.02)'" onmouseout="this.style.transform='none'">
                    <div style="font-weight:700; font-size:0.8rem; color:var(--text-primary);">
                      ${this.escapeHtml(cell.vehicleRegistration || 'Vehicle')} ${conflictBadge}
                    </div>
                    <div style="font-size:0.72rem; color:${isHol ? '#D97706' : 'var(--color-primary)'}; font-weight:600;">
                      ${isHol ? `🟡 ${this.escapeHtml(cell.publicHolidayName || 'Holiday')} • KES 0 Target` : (cell.shiftType || 'FullDay')}
                    </div>
                  </div>
                </td>
              `;
            } else {
              const isHol = !!cell.isPublicHoliday;
              return `
                <td style="text-align:center; padding:6px; vertical-align:middle;">
                  <button type="button" class="btn-subtle ${isHol ? 'holiday-cell' : ''}" onclick="FleetLedger.openAddShiftModal('${cellDateStr}', null, ${drv.driverId})" title="${isHol ? this.escapeHtml(cell.publicHolidayName || 'Public Holiday') + ' — KES 0 Target' : 'Assign Shift'}" style="background:none; border:1px dashed var(--border-color); width:100%; height:38px; border-radius:6px; font-size:0.75rem; color:${isHol ? '#D97706' : 'var(--text-muted)'}; cursor:pointer;">
                    ${isHol ? '🟡 KES 0' : '+'}
                  </button>
                </td>
              `;
            }
          }).join('');

          return `
            <tr>
              <td style="font-weight:600; font-size:0.85rem;">
                <div>${this.escapeHtml(drv.driverName)}</div>
                ${drv.driverPhoneNumber ? `<small style="color:var(--text-muted); font-weight:400;">${this.escapeHtml(drv.driverPhoneNumber)}</small>` : ''}
              </td>
              ${cellsHtml}
            </tr>
          `;
        }).join('');
      } catch (err) {
        console.error('Error loading weekly shifts:', err);
        tbody.innerHTML = `<tr><td colspan="8" style="text-align:center; padding:30px; color:var(--color-danger);">Failed to load weekly schedule: ${err.message}</td></tr>`;
      }
    },

    applyTargetAdjustment: async function (e) {
      e.preventDefault();
      const remitId = parseInt(document.getElementById('adjust-remit-id').value);
      const amount = parseFloat(document.getElementById('adjust-amount').value);
      const reason = document.getElementById('adjust-reason').value.trim();

      try {
        const res = await fetch('/api/remittances/adjust-target', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            remittanceId: remitId,
            adjustmentAmount: amount,
            reason: reason,
            adjustedBy: 'Fleet Owner'
          })
        });
        if (!res.ok) {
          const err = await res.json();
          throw new Error(err.message || 'Failed to adjust target');
        }
        alert('Daily remittance target adjusted successfully.');
        this.closeModals();
        this.loadRemittances();
      } catch (err) {
        alert(err.message);
      }
    },

    openManualReceiptModal: function () {
      const dateEl = document.getElementById('mr-date');
      const amtEl = document.getElementById('mr-amount');
      const refEl = document.getElementById('mr-ref');
      const payerEl = document.getElementById('mr-payer');
      const notesEl = document.getElementById('mr-notes');
      if (dateEl) dateEl.value = new Date().toISOString().substring(0, 10);
      if (amtEl) amtEl.value = '';
      if (refEl) refEl.value = '';
      if (payerEl) payerEl.value = '';
      if (notesEl) notesEl.value = '';
      this.openModal('modal-manual-receipt');
    },

    submitManualReceipt: async function (e) {
      e.preventDefault();
      const payload = {
        paymentMethod: document.getElementById('mr-method')?.value || 'Cash',
        amount: parseFloat(document.getElementById('mr-amount')?.value || '0'),
        date: document.getElementById('mr-date')?.value || new Date().toISOString().substring(0, 10),
        payerName: document.getElementById('mr-payer')?.value?.trim() || '',
        reference: document.getElementById('mr-ref')?.value?.trim() || null,
        notes: document.getElementById('mr-notes')?.value?.trim() || null
      };
      try {
        const res = await fetch('/api/bank-recon/manual-receipt', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload)
        });
        const data = await res.json().catch(() => ({}));
        if (!res.ok) throw new Error(data.message || data.error || 'Failed to record receipt');
        this.closeModals();
        await this.loadBankRecon();
        if (data.bankTransactionId) {
          await this.openCandidateReview(data.bankTransactionId);
        }
      } catch (err) {
        this.showToast(err.message, 'error');
      }
    },

    // 9. Bank Reconciliation Review Handlers (Section 26 Exception Review Modal)
    openCandidateReview: async function (txId) {
      try {
        const [txRes, drvRes, vehRes] = await Promise.all([
          fetch('/api/bank-recon/transactions'),
          fetch('/api/drivers'),
          fetch('/api/vehicles')
        ]);
        const txList = await txRes.json();
        const drivers = await drvRes.json();
        const vehicles = await vehRes.json();
        const tx = (Array.isArray(txList) ? txList : []).find(t => t.id === txId);
        if (!tx) {
          alert('Bank transaction could not be found.');
          return;
        }
        const txIdEl = document.getElementById('recon-tx-id');
        if (txIdEl) txIdEl.value = String(tx.id);
        // Reason why automatic reconciliation stopped (Section 26)
        const reasonBanner = document.getElementById('recon-failure-banner');
        const reasonTitle = reasonBanner ? reasonBanner.firstElementChild : null;
        const reasonText = document.getElementById('recon-failure-reason');
        if (reasonText && reasonBanner) {
          if (tx.status === 'AutoReconciled' || tx.status === 'ManuallyReconciled' || tx.status === 'Confirmed' || tx.status === 'Allocated') {
            reasonBanner.style.background = 'rgba(16, 185, 129, 0.08)';
            reasonBanner.style.borderLeftColor = '#10B981';
            if (reasonTitle) {
              reasonTitle.style.color = '#10B981';
              reasonTitle.textContent = 'Status: Reconciled & Allocated';
            }
            reasonText.textContent = `Transaction was successfully reconciled and allocated to vehicle ${tx.matchedVehicleRegistration || '-'}.`;
          } else {
            reasonBanner.style.background = 'rgba(239, 68, 68, 0.08)';
            reasonBanner.style.borderLeftColor = 'var(--color-danger, #EF4444)';
            if (reasonTitle) {
              reasonTitle.style.color = 'var(--color-danger, #EF4444)';
              reasonTitle.textContent = 'Why Automatic Reconciliation Stopped';
            }
            reasonText.textContent = tx.reviewReasonExplanation || tx.reviewReason || 'Transaction requires owner manual resolution.';
          }
        }

        // 1. Transaction Details (Section 26)
        const detailsEl = document.getElementById('recon-tx-details');
        if (detailsEl) {
          detailsEl.innerHTML = `
            <div style="display:grid; grid-template-columns:repeat(auto-fit, minmax(130px, 1fr)); gap:10px;">
              <div><small style="color:var(--text-muted);">External Ref</small><div style="font-weight:700;"><code>${tx.externalTransactionReference || 'N/A'}</code></div></div>
              <div><small style="color:var(--text-muted);">Date &amp; Time</small><div style="font-weight:700;">${tx.transactionDate ? tx.transactionDate.substring(0, 10) : ''} ${tx.transactionTime || ''}</div></div>
              <div><small style="color:var(--text-muted);">Amount</small><div style="font-weight:700; color:#10B981;">${this.fmtMoney(tx.amount)}</div></div>
              <div><small style="color:var(--text-muted);">Bank Name</small><div style="font-weight:700;">${tx.bankName || 'Unknown Bank'}</div></div>
              <div><small style="color:var(--text-muted);">Depositor Name</small><div style="font-weight:700;">${tx.originalDepositorName || tx.normalizedDepositorName || 'Unknown'}</div></div>
              <div><small style="color:var(--text-muted);">Normalized Name</small><div style="font-weight:700;"><code>${tx.normalizedDepositorName || '-'}</code></div></div>
            </div>
            ${tx.rawNarration ? `<div style="margin-top:10px; padding:10px 12px; background:var(--bg-card); border-radius:4px; border:1px solid var(--border-color); font-size:0.82rem; word-break:break-word;">
              <span style="color:var(--text-muted); font-size:0.72rem; text-transform:uppercase; font-weight:700; display:block; margin-bottom:4px;">Original Statement / SMS Text:</span>
              <code style="display:block; white-space:pre-wrap; color:var(--text-main); font-size:0.82rem;">${tx.rawNarration}</code>
            </div>` : ''}
          `;
        }

        // 2. Matching Engine Analysis (Section 26)
        const analysisEl = document.getElementById('recon-match-analysis');
        if (analysisEl) {
          let aliasResult = 'No single exact alias found.';
          let fuzzyResult = 'Not matched or ambiguous.';
          let histResult = 'Historical assignment check not completed.';

          if (tx.matchingMethod && (tx.matchingMethod.includes('Exact') || tx.matchingMethod.includes('Alias') || tx.matchingMethod === 'Matched')) {
            aliasResult = `Found matching alias for driver: ${tx.matchedDriverName || 'Driver'}`;
          }
          if (tx.matchedDriverName) {
            fuzzyResult = `Driver identified: ${tx.matchedDriverName}`;
          }
          if (tx.matchedVehicleRegistration) {
            histResult = `Assigned to vehicle ${tx.matchedVehicleRegistration} on transaction date.`;
          } else if (tx.reviewReasonExplanation && tx.reviewReasonExplanation.includes('assignment')) {
            histResult = tx.reviewReasonExplanation;
          }

          analysisEl.innerHTML = `
            <div style="display:flex; flex-direction:column; gap:6px;">
              <div><strong>Exact Alias Match:</strong> <span style="color:var(--text-muted);">${aliasResult}</span></div>
              <div><strong>Fuzzy / Token Match:</strong> <span style="color:var(--text-muted);">${fuzzyResult}</span></div>
              <div><strong>Suggested Driver:</strong> <span style="color:${tx.matchedDriverName ? '#10B981' : 'var(--color-warning)'}; font-weight:700;">${tx.matchedDriverName || tx.suggestedDriverName || 'None identified'}</span></div>
              <div><strong>Suggested Vehicle:</strong> <span style="color:${tx.matchedVehicleRegistration ? '#10B981' : 'var(--color-warning)'}; font-weight:700;">${tx.matchedVehicleRegistration || tx.suggestedVehicleRegistration || 'None identified'}</span></div>
              <div><strong>Historical Assignment Result:</strong> <span style="color:var(--text-muted);">${histResult}</span></div>
            </div>
          `;
        }

        // 3. Populate Driver and Vehicle Dropdowns
        const dSel = document.getElementById('recon-driver-select');
        dSel.innerHTML = '<option value="">-- Select Driver --</option>' + drivers.map(d => `<option value="${d.id}" data-veh="${d.currentVehicleId || ''}">${d.fullName} (${d.phoneNumber})</option>`).join('');

        const vSel = document.getElementById('recon-vehicle-select');
        vSel.innerHTML = '<option value="">-- Select Vehicle --</option>' + vehicles.map(v => `<option value="${v.id}">${v.registrationNumber}</option>`).join('');

        if (tx.matchedDriverId || tx.suggestedDriverId) {
          dSel.value = tx.matchedDriverId || tx.suggestedDriverId;
        }
        if (tx.matchedVehicleId || tx.suggestedVehicleId) {
          vSel.value = tx.matchedVehicleId || tx.suggestedVehicleId;
        } else {
          this.handleReconDriverChange();
        }

        const reasonInput = document.getElementById('recon-reason');
        if (reasonInput) {
          reasonInput.value = `Manual routing for depositor "${tx.originalDepositorName || 'Unknown'}"`;
        }
        const amtEl = document.getElementById('recon-tx-amount');
        if (amtEl) amtEl.value = tx.amount || 0;
        const pSel = document.getElementById('recon-purpose-select');
        if (pSel) pSel.value = 'VehicleRemittance';
        this.handleReconPurposeChange();

        this.openModal('modal-recon-review');
      } catch (err) {
        alert(err.message);
      }
    },

    handleReconDriverChange: function () {
      const dSel = document.getElementById('recon-driver-select');
      const selected = dSel.options[dSel.selectedIndex];
      if (selected) {
        const vehId = selected.getAttribute('data-veh');
        if (vehId) {
          document.getElementById('recon-vehicle-select').value = vehId;
        }
      }
      if (document.getElementById('recon-purpose-select')?.value === 'DriverLoanRepayment' || document.getElementById('recon-split-toggle')?.checked) {
        this._loadReconDriverLoans();
      }
    },

    handleReconPurposeChange: function () {
      const purpose = document.getElementById('recon-purpose-select')?.value || 'VehicleRemittance';
      const drvGrp = document.getElementById('recon-driver-group');
      const vehGrp = document.getElementById('recon-vehicle-group');
      const loanGrp = document.getElementById('recon-loan-group');
      const bizLoanGrp = document.getElementById('recon-bizloan-group');
      const expGrp = document.getElementById('recon-expense-group');
      const aliasGrp = document.getElementById('recon-alias-group');
      const hint = document.getElementById('recon-purpose-hint');

      const hints = {
        VehicleRemittance: 'Applies to past vehicle arrears first, then today\'s target, and puts any extra into Vehicle Prepayments.',
        DriverSavings: 'Credits this money to the selected driver\'s personal savings balance (does NOT count as vehicle revenue).',
        DriverLoanRepayment: 'Pays down the selected driver\'s active loan balance without touching vehicle daily targets.',
        OwnerCapital: 'Records money the owner put into the business bank/M-Pesa account (Equity Capital Injection).',
        BankChargeOrFee: 'Records outgoing bank/M-Pesa charges or ledger fees as an administrative expense.',
        OwnerWithdrawal: 'Records outgoing owner drawings/withdrawal from the business bank/M-Pesa account.',
        BusinessLoanRepayment: 'Applies outgoing bank/M-Pesa payment to a business or vehicle loan.',
        SettleUnpaidExpense: 'Pays off an unpaid Credit expense bill (clears Accounts Payable 2140).',
        DriverLoanDisbursement: 'Records an outgoing loan transfer to a driver (Debits Driver Loans Receivable 1130).',
        DriverSavingsWithdrawal: 'Records an outgoing savings payout to a driver (Debits Driver Savings Liability 2130).'
      };
      if (hint) hint.textContent = hints[purpose] || '';

      const needsDriver = purpose === 'VehicleRemittance' || purpose === 'DriverSavings' || purpose === 'DriverLoanRepayment' || purpose === 'DriverLoanDisbursement' || purpose === 'DriverSavingsWithdrawal';
      if (drvGrp) drvGrp.style.display = needsDriver ? '' : 'none';
      if (vehGrp) vehGrp.style.display = purpose === 'VehicleRemittance' ? '' : 'none';
      if (loanGrp) loanGrp.style.display = purpose === 'DriverLoanRepayment' ? '' : 'none';
      if (bizLoanGrp) bizLoanGrp.style.display = purpose === 'BusinessLoanRepayment' ? '' : 'none';
      if (expGrp) expGrp.style.display = purpose === 'SettleUnpaidExpense' ? '' : 'none';
      if (aliasGrp) aliasGrp.style.display = purpose === 'VehicleRemittance' ? 'flex' : 'none';

      const txAmt = parseFloat(document.getElementById('recon-tx-amount')?.value || '0');
      if (purpose === 'DriverLoanRepayment') {
        const pIn = document.getElementById('recon-loan-principal');
        const iIn = document.getElementById('recon-loan-interest');
        if (pIn) pIn.value = txAmt.toFixed(2);
        if (iIn) iIn.value = '0.00';
        this._loadReconDriverLoans();
      } else if (purpose === 'BusinessLoanRepayment') {
        const pIn = document.getElementById('recon-bizloan-principal');
        const iIn = document.getElementById('recon-bizloan-interest');
        if (pIn) pIn.value = txAmt.toFixed(2);
        if (iIn) iIn.value = '0.00';
        this._loadReconBusinessLoans();
      } else if (purpose === 'SettleUnpaidExpense') {
        this._loadReconUnpaidExpenses();
      }
    },

    _loadReconBusinessLoans: async function () {
      const sel = document.getElementById('recon-bizloan-select');
      if (!sel) return;
      const res = await fetch('/api/accounting/business-loans');
      const loans = res.ok ? await res.json() : [];
      const active = loans.filter(l => (l.status === 'Active' || l.status === 1 || l.status === undefined) && Number(l.outstandingPrincipal ?? l.outstandingBalance ?? 0) > 0);
      sel.innerHTML = active.length
        ? active.map(l => `<option value="${l.id}">#${l.id} (${this.escapeHtml(l.lenderName)}${l.vehicleId ? ', Vehicle #' + l.vehicleId : ''}) — Bal: KES ${Number(l.outstandingPrincipal ?? l.outstandingBalance ?? 0).toLocaleString()}</option>`).join('')
        : '<option value="">No pending active business loans</option>';
    },

    _loadReconUnpaidExpenses: async function () {
      const sel = document.getElementById('recon-expense-select');
      if (!sel) return;
      const res = await fetch('/api/expenses');
      const rows = res.ok ? await res.json() : [];
      const unpaid = rows.filter(e => (e.paymentMethod || '').toLowerCase().includes('credit') && !e.isCreditSettled);
      sel.innerHTML = unpaid.length
        ? unpaid.map(e => `<option value="${e.id}">#${e.id} — ${this.escapeHtml(e.description)} (KES ${Number(e.amount).toLocaleString()})</option>`).join('')
        : '<option value="">No unpaid credit expenses</option>';
    },

    _loadReconDriverLoans: async function () {
      const drvId = document.getElementById('recon-driver-select')?.value || '';
      const lSel = document.getElementById('recon-loan-select');
      if (!lSel) return;
      if (!drvId) {
        lSel.innerHTML = '<option value="">-- Select a driver first --</option>';
        return;
      }
      const res = await fetch(`/api/accounting/driver-loans?driverId=${encodeURIComponent(drvId)}`);
      const loans = res.ok ? await res.json() : [];
      const active = loans.filter(l => (l.status === 'Active' || l.status === 1 || l.status === undefined) && Number(l.outstandingPrincipal ?? 0) > 0);
      lSel.innerHTML = active.length
        ? active.map(l => `<option value="${l.id}">#${l.id} (${this.escapeHtml(l.loanReference || '')}) — Bal: KES ${Number(l.outstandingPrincipal).toLocaleString()}</option>`).join('')
        : '<option value="">No pending active loan for selected driver</option>';
    },

    toggleReconSplitMode: function () {
      const isSplit = !!document.getElementById('recon-split-toggle')?.checked;
      const panel = document.getElementById('recon-split-panel');
      const purposeSel = document.getElementById('recon-purpose-select');
      if (panel) panel.style.display = isSplit ? 'block' : 'none';
      if (purposeSel) purposeSel.disabled = isSplit;
      if (isSplit) {
        const txAmt = parseFloat(document.getElementById('recon-tx-amount')?.value || '0') || 0;
        const rEl = document.getElementById('split-remit-amt');
        if (rEl && (!parseFloat(rEl.value))) rEl.value = txAmt.toFixed(2);
        this._loadReconDriverLoans();
        this.updateReconSplitRemaining();
      } else {
        this.handleReconPurposeChange();
      }
    },

    updateReconSplitRemaining: function () {
      const txAmt = parseFloat(document.getElementById('recon-tx-amount')?.value || '0') || 0;
      const r = parseFloat(document.getElementById('split-remit-amt')?.value || '0') || 0;
      const l = parseFloat(document.getElementById('split-loan-amt')?.value || '0') || 0;
      const s = parseFloat(document.getElementById('split-savings-amt')?.value || '0') || 0;
      const rem = txAmt - (r + l + s);
      const lbl = document.getElementById('recon-split-remaining');
      if (lbl) {
        lbl.textContent = `Remaining: ${this.fmtMoney(rem)}`;
        lbl.style.color = Math.abs(rem) < 0.01 ? '#10B981' : '#EF4444';
      }
      const isSplit = !!document.getElementById('recon-split-toggle')?.checked;
      const loanGrp = document.getElementById('recon-loan-group');
      if (loanGrp && isSplit) {
        loanGrp.style.display = l > 0 ? '' : 'none';
      }
    },

    applyReconCorrection: async function (e) {
      e.preventDefault();
      const txId = parseInt(document.getElementById('recon-tx-id').value);
      const isSplit = !!document.getElementById('recon-split-toggle')?.checked;
      const purpose = document.getElementById('recon-purpose-select')?.value || 'VehicleRemittance';
      const driverId = parseInt(document.getElementById('recon-driver-select').value) || null;
      const vehicleId = parseInt(document.getElementById('recon-vehicle-select').value) || null;
      const driverLoanId = parseInt(document.getElementById('recon-loan-select')?.value) || null;
      const businessLoanId = parseInt(document.getElementById('recon-bizloan-select')?.value) || null;
      const expenseId = parseInt(document.getElementById('recon-expense-select')?.value) || null;
      const principalPaid = purpose === 'BusinessLoanRepayment'
        ? (parseFloat(document.getElementById('recon-bizloan-principal')?.value || '0') || null)
        : (parseFloat(document.getElementById('recon-loan-principal')?.value || '0') || null);
      const interestPaid = purpose === 'BusinessLoanRepayment'
        ? (parseFloat(document.getElementById('recon-bizloan-interest')?.value || '0') || 0)
        : (parseFloat(document.getElementById('recon-loan-interest')?.value || '0') || 0);
      const reason = document.getElementById('recon-reason').value.trim();
      const saveAlias = document.getElementById('recon-save-alias').checked;

      let splitAllocations = null;
      if (isSplit) {
        const rAmt = parseFloat(document.getElementById('split-remit-amt')?.value || '0') || 0;
        const lAmt = parseFloat(document.getElementById('split-loan-amt')?.value || '0') || 0;
        const sAmt = parseFloat(document.getElementById('split-savings-amt')?.value || '0') || 0;
        if (lAmt > 0) {
          if (!driverId) {
            this.showToast('Please select the driver for the loan repayment split.', 'error');
            return;
          }
          if (!driverLoanId) {
            this.showToast('There is no pending active loan for the selected driver.', 'error');
            return;
          }
        }
        splitAllocations = [];
        if (rAmt > 0) splitAllocations.push({ purpose: 'VehicleRemittance', amount: rAmt, driverId, vehicleId });
        if (lAmt > 0) splitAllocations.push({ purpose: 'DriverLoanRepayment', amount: lAmt, driverId, driverLoanId, principalPaid: lAmt, interestPaid: 0 });
        if (sAmt > 0) splitAllocations.push({ purpose: 'DriverSavings', amount: sAmt, driverId });
      } else if (purpose === 'DriverLoanRepayment') {
        if (!driverId) {
          this.showToast('Please select the driver whose loan is being paid.', 'error');
          return;
        }
        if (!driverLoanId) {
          this.showToast('There is no pending active loan for the selected driver.', 'error');
          return;
        }
      } else if (purpose === 'BusinessLoanRepayment') {
        if (!businessLoanId) {
          this.showToast('There is no pending active business or vehicle loan selected to pay.', 'error');
          return;
        }
      }

      const payload = {
        bankTransactionId: txId,
        purpose,
        driverId: (isSplit || purpose === 'VehicleRemittance' || purpose === 'DriverSavings' || purpose === 'DriverLoanRepayment' || purpose === 'DriverLoanDisbursement' || purpose === 'DriverSavingsWithdrawal') ? driverId : null,
        vehicleId: (isSplit || purpose === 'VehicleRemittance') ? vehicleId : null,
        driverLoanId: (isSplit || purpose === 'DriverLoanRepayment') ? driverLoanId : null,
        businessLoanId: purpose === 'BusinessLoanRepayment' ? businessLoanId : null,
        expenseId: purpose === 'SettleUnpaidExpense' ? expenseId : null,
        principalPaid: (purpose === 'DriverLoanRepayment' || purpose === 'BusinessLoanRepayment') ? principalPaid : null,
        interestPaid: (purpose === 'DriverLoanRepayment' || purpose === 'BusinessLoanRepayment') ? interestPaid : null,
        reason,
        overriddenBy: this.currentUser?.fullName || this.currentUser?.username || 'Owner',
        saveAsRecognizedAlias: !isSplit && purpose === 'VehicleRemittance' && saveAlias,
        splitAllocations
      };

      try {
        const res = await fetch('/api/bank-recon/route-deposit', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload)
        });
        const data = await res.json().catch(() => ({}));
        if (!res.ok) {
          throw new Error(data.message || data.error || 'Failed to route bank transaction');
        }
        this.showToast(data.summary || 'Transaction routed and reconciled successfully.', 'success');
        this.closeModals();
        this.loadBankRecon();
        if (data.hasSurplus && data.surplusAmount > 0 && data.paymentId) {
          this.showSurplusPromptModal(data);
        }
      } catch (err) {
        this.showToast(err.message, 'error');
      }
    },

    _pendingSurplusContext: null,

    showSurplusPromptModal: function (data) {
      this._pendingSurplusContext = {
        paymentId: data.paymentId,
        amount: data.surplusAmount,
        nextOperatingDate: data.nextOperatingDate ? data.nextOperatingDate.substring(0, 10) : new Date(Date.now() + 86400000).toISOString().substring(0, 10)
      };
      const msgEl = document.getElementById('surplus-prompt-message');
      const listEl = document.getElementById('surplus-settled-list');
      if (msgEl) {
        msgEl.textContent = `${this.fmtMoney(data.surplusAmount)} exceeds today's target (after clearing arrears). Apply surplus toward tomorrow's target (${this._pendingSurplusContext.nextOperatingDate})?`;
      }
      if (listEl) {
        const items = data.settledArrears || [];
        if (items.length > 0) {
          listEl.style.display = 'block';
          listEl.innerHTML = '<strong>Settled:</strong><br>' + items.map(s =>
            `${(s.date || '').substring(0, 10)}: ${this.fmtMoney(s.amount)} ${s.isTargetDate ? '(Target Date)' : '(Arrears)'}`
          ).join('<br>');
        } else {
          listEl.style.display = 'none';
        }
      }
      this.openModal('modal-surplus-prompt');
    },

    confirmSurplusToTomorrow: async function () {
      const ctx = this._pendingSurplusContext;
      if (!ctx) { this.closeModals(); return; }
      try {
        const res = await fetch('/api/prepayments/confirm-surplus', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(ctx)
        });
        const d = await res.json().catch(() => ({}));
        if (!res.ok) throw new Error(d.error || d.message || 'Failed to apply surplus to tomorrow');
        this._pendingSurplusContext = null;
        this.closeModals();
        this.showToast(`Surplus ${this.fmtMoney(ctx.amount)} reserved as Prepayment (2120) for ${ctx.nextOperatingDate}.`, 'success');
        if (typeof this.loadPrepaymentsLedger === 'function') this.loadPrepaymentsLedger();
        this.loadRemittances();
      } catch (err) {
        this.showToast(err.message, 'error');
      }
    },

    declineSurplusToTomorrow: function () {
      this._pendingSurplusContext = null;
      this.closeModals();
      this.showToast('Surplus retained in Unallocated Payment Clearing (2110).', 'info');
    },

    handleCsvUpload: async function (input) {
      if (!input.files || input.files.length === 0) return;
      const file = input.files[0];
      const formData = new FormData();
      formData.append('file', file);
      formData.append('bankProfileKey', 'EquityBank');

      try {
        const res = await fetch('/api/bank-recon/import-csv', {
          method: 'POST',
          body: formData
        });
        if (!res.ok) {
          const err = await res.json();
          throw new Error(err.message || 'CSV Import failed');
        }
        const data = await res.json();
        alert(`Bank Statement Imported Successfully!\n\nTotal Records: ${data.totalRecords}\nMatched: ${data.successfulCount}\nDuplicates Ignored: ${data.duplicateCount}\nFailed: ${data.failedCount}`);
        input.value = '';
        this.loadBankRecon();
      } catch (err) {
        alert('Error uploading statement: ' + err.message);
        input.value = '';
      }
    },

    // 10. Reports Export CSV Handler
    exportReportCsv: function () {
      const table = document.querySelector('#view-reports table');
      if (!table) return;
      let csv = [];
      const rows = table.querySelectorAll('tr');
      for (let i = 0; i < rows.length; i++) {
        let row = [], cols = rows[i].querySelectorAll('td, th');
        for (let j = 0; j < cols.length; j++) {
          let text = cols[j].innerText.replace(/(\r\n|\n|\r)/gm, '').replace(/,/g, '');
          row.push(`"${text}"`);
        }
        csv.push(row.join(','));
      }
      const blob = new Blob([csv.join('\n')], { type: 'text/csv' });
      const url = window.URL.createObjectURL(blob);
      const a = document.createElement('a');
      a.setAttribute('hidden', '');
      a.setAttribute('href', url);
      a.setAttribute('download', `FleetLedger_PnL_Report_${new Date().toISOString().substring(0, 10)}.csv`);
      document.body.appendChild(a);
      a.click();
      document.body.removeChild(a);
    },

    // 11. Notifications Handlers
    markAllRead: async function () {
      try {
        const res = await fetch('/api/notifications/mark-all-read', { method: 'POST' });
        if (res.ok) {
          this.loadNotifications();
          this.loadNotificationBadge();
        }
      } catch (err) {
        console.error('Failed to mark notifications read:', err);
      }
    },

    // ==========================================
    // VEHICLE COMPREHENSIVE DETAILS (7 TABS)
    // ==========================================
    currentVehicleDetailId: null,

    viewVehicleDetails: async function (id, initialTab = 'overview') {
      this.currentVehicleDetailId = id;
      const targetRow = window.event?.target?.closest('tr') || document.querySelector(`tr[data-vehicle-id="${id}"]`);
      if (targetRow) this.highlightTableRow(targetRow);
      try {
        const [res, unifiedRes] = await Promise.all([
          fetch(`/api/vehicles/${id}/details-comprehensive`),
          fetch(`/api/maintenance/unified?vehicleId=${encodeURIComponent(id)}`).catch(() => null)
        ]);
        if (!res.ok) {
          const err = await res.json();
          alert(err.message || 'Could not load vehicle details');
          return;
        }
        const data = await res.json();
        const unifiedMaintItems = (unifiedRes && unifiedRes.ok) ? await unifiedRes.json() : null;
        const v = data.overview;

        // Header
        document.getElementById('vd-title-reg').textContent = v.registrationNumber;
        const badge = document.getElementById('vd-status-badge');
        badge.textContent = v.status;
        badge.className = 'badge ' + (v.status === 'Active' ? 'badge-success' : (v.status === 'Decommissioned' ? 'badge-secondary' : 'badge-warning'));
        document.getElementById('vd-subtitle').textContent = `${v.make} ${v.model} (${v.year}) • ${v.sacco || 'Independent'} • Route: ${v.routeName || 'Unassigned'}`;


        // Tab 1: Overview
        const todayPaid = (v.todayFinancials && v.todayFinancials.recognizedPayments) || 0;
        document.getElementById('vd-overview-stats').innerHTML = `
          <div class="stat-card-modal">
            <div class="stat-label-modal">Daily Target</div>
            <div class="stat-val-modal">${this.fmtMoney(v.expectedDailyRemittance)}</div>
          </div>
          <div class="stat-card-modal">
            <div class="stat-label-modal">Today Received</div>
            <div class="stat-val-modal" style="color:${todayPaid > 0 ? '#10B981' : 'var(--text-muted)'};">${this.fmtMoney(todayPaid)}</div>
          </div>
          <div class="stat-card-modal">
            <div class="stat-label-modal">Current Odometer</div>
            <div class="stat-val-modal">${this.fmtNum(v.currentMileage)} km</div>
          </div>
          <div class="stat-card-modal">
            <div class="stat-label-modal">Passenger Capacity</div>
            <div class="stat-val-modal">${v.capacity} Seater</div>
          </div>
          <div class="stat-card-modal">
            <div class="stat-label-modal">Active Driver</div>
            <div class="stat-val-modal">${v.currentDriverName || 'None'}</div>
          </div>
        `;

        document.getElementById('vd-overview-grid').innerHTML = `
          <div style="background:var(--bg-input); padding:16px; border-radius:6px; border:1px solid var(--border-color);">
            <h4 style="font-size:0.9rem; margin-bottom:10px; color:var(--text-muted); text-transform:uppercase;">Registration & SACCO</h4>
            <div style="display:flex; justify-content:space-between; margin-bottom:8px;"><span>Make / Model:</span> <strong>${v.make} ${v.model}</strong></div>
            <div style="display:flex; justify-content:space-between; margin-bottom:8px;"><span>Year of Mfr:</span> <strong>${v.year}</strong></div>
            <div style="display:flex; justify-content:space-between; margin-bottom:8px;"><span>Chassis Number:</span> <code>${v.chassisNumber || '-'}</code></div>
            <div style="display:flex; justify-content:space-between; margin-bottom:8px;"><span>Engine Number:</span> <code>${v.engineNumber || '-'}</code></div>
            <div style="display:flex; justify-content:space-between; margin-bottom:8px;"><span>SACCO:</span> <strong>${v.sacco || 'Independent'}</strong></div>
            <div style="display:flex; justify-content:space-between;"><span>Assigned Route:</span> <strong>${v.routeName || 'Unassigned'}</strong></div>
          </div>
          <div style="background:var(--bg-input); padding:16px; border-radius:6px; border:1px solid var(--border-color);">
            <h4 style="font-size:0.9rem; margin-bottom:10px; color:var(--text-muted); text-transform:uppercase;">Financial & Targets</h4>
            <div style="display:flex; justify-content:space-between; margin-bottom:8px;"><span>Weekly Target:</span> <strong>${this.fmtMoney(v.expectedWeeklyRemittance)}</strong></div>
            <div style="display:flex; justify-content:space-between; margin-bottom:8px;"><span>Purchase Date:</span> <strong>${v.purchaseDate ? v.purchaseDate.substring(0, 10) : '-'}</strong></div>
            <div style="display:flex; justify-content:space-between; margin-bottom:8px;"><span>Purchase Price:</span> <strong>${v.purchasePrice ? this.fmtMoney(v.purchasePrice) : '-'}</strong></div>
            <div style="display:flex; justify-content:space-between; margin-bottom:8px;"><span>Current Driver Phone:</span> <strong>${v.currentDriverPhone || '-'}</strong></div>
            <div style="display:flex; justify-content:space-between;"><span>Notes:</span> <span>${v.notes || '-'}</span></div>
          </div>
        `;

        // Tab 2: Drivers (Current & Historical)
        const curDriverEl = document.getElementById('vd-current-driver');
        const curDriverHeading = document.getElementById('vd-current-driver-heading');
        const toggleBtn = document.getElementById('btn-toggle-inline-assign');
        if (toggleBtn) {
          toggleBtn.textContent = data.currentAssignments && data.currentAssignments.length > 0 ? '+ Assign Co-Driver' : '+ Assign Driver';
        }
        this.toggleInlineAssignmentForm(false);
        if (data.currentAssignments && data.currentAssignments.length > 0) {
          if (curDriverHeading) {
            curDriverHeading.textContent = data.currentAssignments.length > 1
              ? `Current Active Drivers (${data.currentAssignments.length})`
              : 'Current Active Driver';
          }
          curDriverEl.innerHTML = data.currentAssignments.map((ca, idx) => `
            <div style="background:rgba(16, 185, 129, 0.08); border:1px solid rgba(16, 185, 129, 0.25); border-radius:6px; padding:14px; display:flex; justify-content:space-between; align-items:center; ${idx > 0 ? 'margin-top:10px;' : ''}">
              <div>
                <div style="display:flex; align-items:center; gap:8px;">
                  <span style="font-weight:700; font-size:1.05rem; color:var(--text-primary);">${ca.driverName}</span>
                  ${data.currentAssignments.length > 1 ? `<span class="badge ${idx === 0 ? 'badge-primary' : 'badge-secondary'}" style="font-size:0.75rem;">${idx === 0 ? 'Driver' : 'Co-Driver'}</span>` : ''}
                </div>
                <div style="font-size:0.85rem; color:var(--text-muted); margin-top:2px;">Assigned since: <strong>${ca.startDate.substring(0, 10)}</strong> • Daily Target: <strong>${this.fmtMoney(ca.dailyTarget)}</strong></div>
                ${ca.notes ? `<div style="font-size:0.8rem; color:var(--text-muted); margin-top:4px;">Notes: ${ca.notes}</div>` : ''}
              </div>
              <div style="display:flex; align-items:center; gap:8px;">
                <span class="badge badge-success">Active</span>
                <button class="btn btn-secondary" style="padding:4px 8px; font-size:0.8rem;" onclick="FleetLedger.openEditAssignmentModal(${ca.id})">Edit</button>
              </div>
            </div>
          `).join('');
        } else {
          if (curDriverHeading) curDriverHeading.textContent = 'Current Active Driver';
          curDriverEl.innerHTML = `<div style="padding:14px; background:var(--bg-input); border-radius:6px; color:var(--text-muted);">No driver currently assigned to this vehicle.</div>`;
        }

        // Populate inline driver assignment form
        try {
          const dRes = await fetch('/api/drivers');
          if (dRes.ok) {
            const drivers = await dRes.json();
            const unassignedDrivers = drivers.filter(d => !d.currentVehicleReg && d.status === 'Active');
            const drvSel = document.getElementById('inline-assign-drv');
            let helpEl = document.getElementById('inline-assign-drv-help');
            if (!helpEl && drvSel) {
              helpEl = document.createElement('div');
              helpEl.id = 'inline-assign-drv-help';
              helpEl.style.marginTop = '6px';
              helpEl.style.fontSize = '0.8rem';
              drvSel.parentNode.appendChild(helpEl);
            }
            const submitBtn = document.querySelector('#form-inline-assignment button[type="submit"]');

            if (drvSel) {
              let html = '';
              if (unassignedDrivers.length > 0) {
                html += `<option value="">-- Select an unassigned driver (${unassignedDrivers.length} available) --</option>`;
                html += unassignedDrivers.map(d => `<option value="${d.id}">${d.fullName} (${d.phoneNumber})</option>`).join('');
                if (helpEl) {
                  helpEl.style.display = 'none';
                  helpEl.innerHTML = '';
                }
                if (submitBtn) {
                  submitBtn.disabled = false;
                  submitBtn.title = '';
                }
              } else {
                html += '<option value="" disabled selected>-- No unassigned drivers available --</option>';
                if (helpEl) {
                  helpEl.style.display = 'block';
                  helpEl.innerHTML = '<span style="color:var(--text-muted);">All active drivers are currently assigned to vehicles. </span><a href="javascript:void(0)" onclick="FleetLedger.closeModals(); FleetLedger.openNewDriverModal();" style="color:var(--color-primary); font-weight:600; text-decoration:underline;">+ Add New Driver</a>';
                }
                if (submitBtn) {
                  submitBtn.disabled = true;
                  submitBtn.title = 'Please add a new driver or release an existing driver first';
                }
              }
              drvSel.innerHTML = html;
            }
          }
        } catch (e) {
          console.error("Could not load drivers for assignment", e);
        }
        document.getElementById('inline-assign-start').value = new Date().toISOString().substring(0, 10);
        document.getElementById('inline-assign-notes').value = '';

        const histTbody = document.getElementById('vd-historical-drivers');
        if (data.historicalAssignments && data.historicalAssignments.length > 0) {
          histTbody.innerHTML = data.historicalAssignments.map(a => `
            <tr>
              <td><strong>${a.driverName}</strong></td>
              <td>${a.startDate.substring(0, 10)}</td>
              <td>${a.endDate ? a.endDate.substring(0, 10) : '-'}</td>
              <td class="num">${this.fmtMoney(a.dailyTarget)}</td>
              <td><span class="badge ${a.status === 'Cancelled' ? 'badge-danger' : 'badge-secondary'}">${a.status}</span></td>
              <td>${a.notes || '-'}</td>
            </tr>
          `).join('');
        } else {
          histTbody.innerHTML = '<tr><td colspan="6" style="text-align:center; color:var(--text-muted);">No prior driver assignment history.</td></tr>';
        }

        // Tab 3: Remittances (Unified Single Table)
        const remTbody = document.getElementById('vd-remittances-table');
        if (data.remittances && data.remittances.length > 0) {
          remTbody.innerHTML = data.remittances.map(r => {
            const dateStr = r.remittanceDate.substring(0, 10);
            const matchingPayments = r.allocatedPayments || [];
            let payDetailHtml = '<span style="color:var(--text-muted); font-size:0.82rem;">-</span>';
            if (matchingPayments.length > 0) {
              payDetailHtml = matchingPayments.map(p => `
                <div style="font-size:0.78rem; line-height:1.35; margin-bottom:2px;">
                  <code style="font-weight:600; color:var(--text-primary);">${this.escapeHtml(p.referenceNumber || '')}</code>
                  <span style="color:var(--text-muted); margin-left:4px;">(${this.escapeHtml(p.depositorName || '')} &bull; ${this.fmtMoney(p.amount)})</span>
                </div>
              `).join('');
            }
            return `
            <tr>
              <td><strong>${dateStr}</strong></td>
              <td>${r.driverName || 'Unassigned'}</td>
              <td class="num">${this.fmtMoney(r.expectedTarget)}</td>
              <td class="num"><strong style="color:${r.allocatedAmount > 0 ? '#10B981' : 'var(--text-muted)'};">${this.fmtMoney(r.allocatedAmount)}</strong></td>
              <td class="num" style="color:${r.shortfall > 0 ? '#EF4444' : '#10B981'}; font-weight:${r.shortfall > 0 ? '600' : 'normal'};">${this.fmtMoney(r.shortfall)}</td>
              <td><span class="badge ${this.getRemittanceBadgeClass(r.status)}">${r.status}</span></td>
              <td>${payDetailHtml}</td>
              <td>
                <button type="button" class="btn btn-secondary btn-sm" style="font-size:0.75rem; padding:3px 8px; display:inline-flex; align-items:center; gap:4px;" onclick="FleetLedger.viewAllocationsModal(${r.id})" title="View Details / Move Payment">
                  ${UI_ICONS.view} Details
                </button>
              </td>
            </tr>
          `;
          }).join('');
        } else {
          remTbody.innerHTML = '<tr><td colspan="8" style="text-align:center; color:var(--text-muted); padding:20px;">No remittance records found for this vehicle.</td></tr>';
        }

        // Tab 4: Financials / Expenses
        const expTbody = document.getElementById('vd-expenses-table');
        if (data.expenses && data.expenses.length > 0) {
          expTbody.innerHTML = data.expenses.map(e => {
            const isGl5020 = e.category === 'Repairs' || e.category === 'Maintenance' || !!e.maintenanceRecordId;
            return `
            <tr>
              <td>${e.expenseDate.substring(0, 10)}</td>
              <td>
                <span class="badge badge-warning">${this.escapeHtml(e.category)}</span>
                ${isGl5020 ? '<span class="badge badge-secondary" style="font-size:0.68rem; margin-left:4px;">GL 5020</span>' : ''}
              </td>
              <td class="num"><strong>${this.fmtMoney(e.amount)}</strong></td>
              <td>${e.fuelLitres ? `${e.fuelLitres} L @ ${this.fmtMoney(e.pricePerLitre)}` : '-'}</td>
              <td>${this.escapeHtml(e.description || '-')}</td>
              <td>${this.escapeHtml(e.supplier || '-')}</td>
            </tr>
          `;
          }).join('');
        } else {
          expTbody.innerHTML = '<tr><td colspan="6" style="text-align:center; color:var(--text-muted);">No expense records recorded for this vehicle.</td></tr>';
        }

        // Tab 5: Maintenance & Downtime (Combined unified history + service due strip)
        const dueBox = document.getElementById('vd-maint-due-status');
        if (dueBox) {
          const maintList = Array.isArray(data.maintenance) ? data.maintenance : [];
          const latestWithNext = maintList.find(m => m.nextServiceDate || m.nextServiceMileage);
          const activeGroundings = (Array.isArray(unifiedMaintItems) ? unifiedMaintItems : []).filter(item =>
            (item.status === 'Active' || item.status === 'InProgress' || item.status === 'Scheduled') &&
            (item.shiftImpactMode === 'FullShiftExempt' || item.shiftImpactMode === 'PartialShiftReducedTarget' || String(item.recordType || '').toLowerCase() === 'downtime')
          );
          let servicePill = '<span class="badge badge-success">Service Schedule: Up to Date</span>';
          if (latestWithNext) {
            const today = new Date();
            const dueDate = latestWithNext.nextServiceDate ? new Date(latestWithNext.nextServiceDate) : null;
            const dueKm = latestWithNext.nextServiceMileage || null;
            const isDateOverdue = dueDate && dueDate < today;
            const isKmOverdue = dueKm && v.currentMileage >= dueKm;
            const dateStr = latestWithNext.nextServiceDate ? latestWithNext.nextServiceDate.substring(0, 10) : '';
            const kmStr = dueKm ? `${this.fmtNum(dueKm)} km` : '';
            const dueLabel = [dateStr, kmStr].filter(Boolean).join(' / ');
            if (isDateOverdue || isKmOverdue) {
              servicePill = `<span class="badge badge-danger">Service Overdue (${this.escapeHtml(dueLabel)})</span>`;
            } else {
              servicePill = `<span class="badge badge-info">Next Service Due: ${this.escapeHtml(dueLabel)}</span>`;
            }
          }
          const groundingPill = (v.status === 'UnderMaintenance' || activeGroundings.length > 0)
            ? `<span class="badge badge-warning">Vehicle Grounded / ${activeGroundings.length || 1} Active Impact(s)</span>`
            : `<span class="badge badge-secondary">Operational (${this.escapeHtml(v.status)})</span>`;
          dueBox.innerHTML = `<div style="display:flex; gap:8px; flex-wrap:wrap; align-items:center; padding:8px 12px; border-radius:var(--radius-sm); background:var(--bg-body); border:1px solid var(--border-color); font-size:0.8rem;">${servicePill}${groundingPill}<span style="margin-left:auto; color:var(--text-muted);">Current Odometer: <strong>${this.fmtNum(v.currentMileage || 0)} km</strong></span></div>`;
        }

        const mainTbody = document.getElementById('vd-maintenance-table');
        const canEditMaint = this.hasPermission('financial.maintenance') || this.hasPermission('fleet.shifts') || this.hasPermission('fleet.manage');
        if (Array.isArray(unifiedMaintItems) && unifiedMaintItems.length > 0) {
          mainTbody.innerHTML = unifiedMaintItems.map(item => {
            const isDt = String(item.recordType || '').toLowerCase() === 'downtime';
            const typeBadge = isDt
              ? `<span class="badge badge-warning">Downtime</span>`
              : `<span class="badge badge-info">Maintenance</span>`;
            const dateStr = (item.date || '').substring(0, 10);
            const endStr = item.endDate && item.endDate.substring(0, 10) !== dateStr ? ` &rarr; ${item.endDate.substring(0, 10)}` : '';
            const costCell = item.costAmount != null && item.costAmount > 0
              ? `<strong>${this.fmtMoney(item.costAmount)}</strong>${item.expensePosted ? ' <span class="badge badge-secondary" style="font-size:0.66rem;">GL 5020</span>' : ''}`
              : '-';
            const editBtn = canEditMaint
              ? `<button type="button" class="btn btn-secondary btn-sm" style="padding:3px 8px; font-size:0.74rem;" onclick="FleetLedger.openServiceDowntimeModal({ vehicleId: ${id}, mode: '${isDt ? 'Downtime' : 'Maintenance'}', editRecordId: ${item.id}, lockVehicle: true })">Edit</button>`
              : '-';
            return `
              <tr>
                <td>${dateStr}${endStr}</td>
                <td>${typeBadge} <strong style="margin-left:4px;">${this.escapeHtml(item.categoryLabel || item.rawCategory || '-')}</strong></td>
                <td class="num">${item.mileage ? `${this.fmtNum(item.mileage)} km` : '-'}</td>
                <td class="num">${costCell}</td>
                <td>${this.escapeHtml(item.garage || item.description || '-')}</td>
                <td>${item.nextServiceDate ? item.nextServiceDate.substring(0, 10) : (item.nextServiceMileage ? `${this.fmtNum(item.nextServiceMileage)} km` : '-')}</td>
                <td>${this._formatMaintenanceImpactBadge(item)}</td>
                <td>${this._formatMaintenanceStatusBadge(item.status)}</td>
                <td>${editBtn}</td>
              </tr>
            `;
          }).join('');
        } else if (data.maintenance && data.maintenance.length > 0) {
          mainTbody.innerHTML = data.maintenance.map(m => `
            <tr>
              <td>${m.serviceDate.substring(0, 10)}</td>
              <td><span class="badge badge-info">Maintenance</span> <strong style="margin-left:4px;">${this.escapeHtml(m.maintenanceType)}</strong></td>
              <td class="num">${this.fmtNum(m.mileage)} km</td>
              <td class="num"><strong>${this.fmtMoney(m.cost)}</strong></td>
              <td>${this.escapeHtml(m.garage || '-')}</td>
              <td>${m.nextServiceDate ? m.nextServiceDate.substring(0, 10) : '-'}</td>
              <td>${this._formatMaintenanceImpactBadge(m)}</td>
              <td>${this._formatMaintenanceStatusBadge(m.status)}</td>
              <td>${canEditMaint ? `<button type="button" class="btn btn-secondary btn-sm" style="padding:3px 8px; font-size:0.74rem;" onclick="FleetLedger.openServiceDowntimeModal({ vehicleId: ${id}, mode: 'Maintenance', editRecordId: ${m.id}, lockVehicle: true })">Edit</button>` : '-'}</td>
            </tr>
          `).join('');
        } else {
          mainTbody.innerHTML = '<tr><td colspan="9" style="text-align:center; color:var(--text-muted);">No maintenance or downtime records found for this vehicle.</td></tr>';
        }

        // Tab 6: Documents
        this.currentVehicleDocumentsData = data.documents || [];
        this.currentVehicleData = v;
        this.currentVehicleDocFilter = 'all';
        this.currentVehicleDocSearch = '';
        this.renderVehicleDocumentsTab();

        // Tab 7: Activity / Audit Trail
        const actTbody = document.getElementById('vd-activity-table');
        if (data.activities && data.activities.length > 0) {
          actTbody.innerHTML = data.activities.map(a => `
            <tr>
              <td>${a.timestamp.substring(0, 19).replace('T', ' ')}</td>
              <td><span class="badge badge-info">${a.action}</span></td>
              <td><strong>${a.performedBy || 'System'}</strong></td>
              <td>${a.description || '-'}</td>
            </tr>
          `).join('');
        } else {
          actTbody.innerHTML = '<tr><td colspan="4" style="text-align:center; color:var(--text-muted);">No audit log records for this vehicle.</td></tr>';
        }

        // Switch to requested tab (persist current tab if reloading the same vehicle)
        const isSameVehicle = (this.currentVehicleDetailId === id);
        const targetTab = initialTab || (isSameVehicle && this.currentVehicleActiveTab ? this.currentVehicleActiveTab : 'overview');
        this.currentVehicleActiveTab = targetTab;
        const targetTabBtn = document.querySelector(`#view-vehicle-details .tab-bar .tab-btn[onclick*="'${targetTab}'"]`) ||
          document.querySelector('#view-vehicle-details .tab-bar .tab-btn');
        if (targetTabBtn) this.switchVehicleTab(targetTab, targetTabBtn);

        this.navigateTo('vehicle-details');
        window.scrollTo({ top: 0, behavior: 'smooth' });
      } catch (err) {
        alert('Error viewing vehicle details: ' + err.message);
      }
    },

    currentVehicleActiveTab: 'overview',

    switchVehicleTab: function (tab, btn) {
      this.currentVehicleActiveTab = tab;
      document.querySelectorAll('#view-vehicle-details .tab-btn').forEach(b => b.classList.remove('active'));
      document.querySelectorAll('#view-vehicle-details .tab-content').forEach(c => c.classList.remove('active'));
      if (btn) btn.classList.add('active');
      const target = document.getElementById('vd-tab-' + tab);
      if (target) target.classList.add('active');
    },

    // ==========================================
    // DRIVER COMPREHENSIVE DETAILS (6 TABS)
    // ==========================================
    currentDriverDetailId: null,

    viewDriverDetails: async function (id, initialTab) {
      this.currentDriverDetailId = id;
      const targetRow = window.event?.target?.closest('tr') || document.querySelector(`tr[data-driver-id="${id}"]`);
      if (targetRow) this.highlightTableRow(targetRow);
      try {
        const res = await fetch(`/api/drivers/${id}/details-comprehensive`);
        if (!res.ok) {
          const err = await res.json();
          alert(err.message || 'Could not load driver details');
          return;
        }
        const data = await res.json();
        const d = data.overview;
        this.currentDriverDetailName = d.fullName;
        this._currentDriverAliases = d.aliases || [];
        this.loadDriverPerformanceScorecard(id);

        // Header
        document.getElementById('dd-title-name').textContent = d.fullName;
        const badge = document.getElementById('dd-status-badge');
        badge.textContent = d.status;
        badge.className = 'badge ' + (d.status === 'Active' ? 'badge-success' : (d.status === 'Inactive' ? 'badge-secondary' : 'badge-warning'));
        document.getElementById('dd-subtitle').textContent = `ID: ${d.nationalId} • Phone: ${d.phoneNumber} • License: ${d.drivingLicenseNumber || 'On file'} • Current: ${d.currentVehicleReg || 'Unassigned'}`;

        const headerAvatarWrap = document.getElementById('dd-header-avatar-wrap');
        if (headerAvatarWrap) {
          if (d.photoUrl) {
            headerAvatarWrap.innerHTML = `<img src="${d.photoUrl}" alt="${d.fullName}" style="width:100%; height:100%; object-fit:cover; display:block; cursor:pointer;" onclick="FleetLedger.previewDriverPhoto('${d.photoUrl}', '${d.fullName}')" title="Click to enlarge photo">`;
          } else {
            headerAvatarWrap.innerHTML = `<div style="width:100%; height:100%; display:flex; align-items:center; justify-content:center; font-weight:700; font-size:1.1rem; color:var(--color-primary);">${d.fullName.substring(0, 2).toUpperCase()}</div>`;
          }
        }

        // Tab 1: Overview
        document.getElementById('dd-overview-stats').innerHTML = `
          <div class="stat-card-modal">
            <div class="stat-label-modal">Status</div>
            <div class="stat-val-modal">${d.status}</div>
          </div>
          <div class="stat-card-modal">
            <div class="stat-label-modal">Current Matatu</div>
            <div class="stat-val-modal">${d.currentVehicleReg || 'Unassigned'}</div>
          </div>
          <div class="stat-card-modal" style="cursor:pointer;" onclick="FleetLedger.switchDriverTab('aliases', document.querySelector('#view-driver-details .tab-bar .tab-btn[onclick*=\\'aliases\\']'))" title="Click to view this driver's recognized depositor aliases">
            <div class="stat-label-modal">Depositor Aliases</div>
            <div class="stat-val-modal" style="color:var(--color-primary);">${(d.aliases ? d.aliases.length : d.aliasesCount) || 0} Registered</div>
          </div>
          <div class="stat-card-modal">
            <div class="stat-label-modal">Total Remittances</div>
            <div class="stat-val-modal">${data.remittances ? data.remittances.length : 0}</div>
          </div>
        `;

        const detailAvatar = d.photoUrl
          ? `<div style="position:relative; width:88px; height:88px; border-radius:50%; overflow:hidden; border:3px solid var(--color-primary, #10B981); box-shadow:0 4px 18px rgba(16, 185, 129, 0.35); flex-shrink:0; cursor:pointer;" onclick="FleetLedger.previewDriverPhoto('${d.photoUrl}', '${d.fullName}')" title="Click to view full photo">
               <img src="${d.photoUrl}" alt="${d.fullName}" style="width:100%; height:100%; object-fit:cover; display:block; transition:transform 0.25s ease;" onmouseover="this.style.transform='scale(1.08)'" onmouseout="this.style.transform='scale(1)'">
               <div style="position:absolute; bottom:0; left:0; right:0; background:rgba(0,0,0,0.65); color:#fff; font-size:0.62rem; text-align:center; padding:2px 0; font-weight:700; letter-spacing:0.04em;">ENLARGE</div>
             </div>`
          : `<div style="width:88px; height:88px; border-radius:50%; background:linear-gradient(135deg, rgba(16, 185, 129, 0.2) 0%, rgba(5, 150, 105, 0.4) 100%); display:flex; align-items:center; justify-content:center; color:var(--color-primary, #10B981); font-size:1.85rem; font-weight:800; border:3px solid var(--color-primary, #10B981); box-shadow:0 4px 14px rgba(16, 185, 129, 0.25); flex-shrink:0;">${d.fullName.substring(0, 2).toUpperCase()}</div>`;

        document.getElementById('dd-overview-grid').innerHTML = `
          <div style="background:var(--bg-card); padding:20px; border-radius:12px; border:1px solid var(--border-color); box-shadow:0 2px 10px rgba(0,0,0,0.06);">
            <div style="display:flex; align-items:center; gap:18px; margin-bottom:18px; padding-bottom:16px; border-bottom:1px solid var(--border-color);">
              ${detailAvatar}
              <div>
                <h3 style="font-size:1.3rem; font-weight:700; margin:0 0 4px 0; color:var(--text-primary);">${d.fullName}</h3>
                <div style="font-size:0.88rem; color:var(--text-muted); margin-bottom:8px;">Phone: <strong style="color:var(--text-primary); font-variant-numeric:tabular-nums;">${d.phoneNumber}</strong></div>
                <button type="button" class="btn btn-secondary btn-sm" style="padding:4px 10px; font-size:0.8rem; font-weight:600; display:inline-flex; align-items:center; gap:6px; min-height:30px;" onclick="FleetLedger.editDriver(${d.id})">
                  <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M12 20h9"></path><path d="M16.5 3.5a2.121 2.121 0 0 1 3 3L7 19l-4 1 1-4L16.5 3.5z"></path></svg> Update Photo & Profile
                </button>
              </div>
            </div>
            <h4 style="font-size:0.85rem; margin-bottom:12px; color:var(--text-muted); text-transform:uppercase; letter-spacing:0.05em; font-weight:700;">Personal Profile</h4>
            <div style="display:flex; justify-content:space-between; margin-bottom:8px;"><span>Full Name:</span> <strong>${d.fullName}</strong></div>
            <div style="display:flex; justify-content:space-between; margin-bottom:8px;"><span>Phone Number:</span> <strong>${d.phoneNumber}</strong></div>
            <div style="display:flex; justify-content:space-between; margin-bottom:8px;"><span>National ID:</span> <strong>${d.nationalId}</strong></div>
            <div style="display:flex; justify-content:space-between; margin-bottom:8px;"><span>Alternative Phone:</span> <strong>${d.alternativePhone || '-'}</strong></div>
            <div style="display:flex; justify-content:space-between; margin-bottom:8px;"><span>Address:</span> <strong>${d.address || '-'}</strong></div>
            <div style="display:flex; justify-content:space-between;"><span>Date Onboarded:</span> <strong>${d.employmentStartDate ? d.employmentStartDate.substring(0, 10) : '-'}</strong></div>
          </div>
          <div style="background:var(--bg-input); padding:16px; border-radius:6px; border:1px solid var(--border-color);">
            <h4 style="font-size:0.9rem; margin-bottom:10px; color:var(--text-muted); text-transform:uppercase;">Operations & Notes</h4>
            <div style="display:flex; justify-content:space-between; margin-bottom:8px;"><span>Current Vehicle:</span> <strong>${d.currentVehicleReg || 'None'}</strong></div>
            <div style="display:flex; justify-content:space-between; margin-bottom:8px;"><span>Total Remitted:</span> <strong>${this.fmtMoney((data.remittances || []).reduce((acc, r) => acc + (r.amount || 0), 0))}</strong></div>
            <div style="display:flex; justify-content:space-between;"><span>Notes:</span> <span>${d.notes || 'No administrative notes.'}</span></div>
          </div>
        `;

        // Tab 2: Vehicle History
        const vhTbody = document.getElementById('dd-vehicle-history-table');
        if (data.vehicleHistory && data.vehicleHistory.length > 0) {
          vhTbody.innerHTML = data.vehicleHistory.map(a => `
            <tr>
              <td><strong>${a.vehicleRegistration || 'N/A'}</strong></td>
              <td>${a.startDate.substring(0, 10)}</td>
              <td>${a.endDate ? a.endDate.substring(0, 10) : 'Current Active'}</td>
              <td class="num">${this.fmtMoney(a.dailyTarget)}</td>
              <td><span class="badge ${a.status === 'Active' ? 'badge-success' : 'badge-secondary'}">${a.status}</span></td>
              <td>${a.notes || '-'}</td>
            </tr>
          `).join('');
        } else {
          vhTbody.innerHTML = '<tr><td colspan="6" style="text-align:center; color:var(--text-muted);">No vehicle assignment history for this driver.</td></tr>';
        }

        // Tab 3: Remittances with Payment Attribution
        const remTbody = document.getElementById('dd-remittances-table');
        if (data.remittances && data.remittances.length > 0) {
          remTbody.innerHTML = data.remittances.map(r => `
            <tr>
              <td>${r.date.substring(0, 10)}</td>
              <td><strong>${r.depositorName}</strong></td>
              <td class="num"><strong>${this.fmtMoney(r.amount)}</strong></td>
              <td><code>${r.referenceNumber}</code></td>
              <td>${r.vehicleRegistration || '-'}</td>
              <td><span class="badge badge-info">${r.matchType}</span></td>
              <td><span class="badge badge-success">${r.status}</span></td>
            </tr>
          `).join('');
        } else {
          remTbody.innerHTML = '<tr><td colspan="7" style="text-align:center; color:var(--text-muted);">No payment records found for this driver.</td></tr>';
        }

        // Tab 4: Recognized Depositor Aliases (Scoped to this driver)
        const aliasTbody = document.getElementById('dd-aliases-table');
        if (aliasTbody) {
          if (d.aliases && d.aliases.length > 0) {
            aliasTbody.innerHTML = d.aliases.map(a => `
              <tr>
                <td><code>${a.recognizedName}</code></td>
                <td><span style="color:var(--text-muted); font-family:monospace; font-size:0.85rem;">${a.normalizedName || a.recognizedName}</span></td>
                <td><span class="badge ${a.isPrimary ? 'badge-success' : 'badge-secondary'}">${a.isPrimary ? 'Primary' : 'Alternative'}</span></td>
                <td style="text-align:right;">
                  <div class="table-actions" style="display:inline-flex; gap:6px; flex-wrap:nowrap; align-items:center; justify-content:flex-end; white-space:nowrap;">
                    <button type="button" class="btn btn-secondary" style="padding:4px 8px; font-size:1rem; min-height:30px; display:inline-flex; align-items:center; justify-content:center;" onclick="FleetLedger.openEditAliasModal(${a.id})" title="Edit Alias">${UI_ICONS.edit}</button>
                    <button type="button" class="btn btn-secondary" style="padding:4px 8px; font-size:1rem; min-height:30px; display:inline-flex; align-items:center; justify-content:center; color:var(--color-danger, #EF4444);" onclick="FleetLedger.deleteAlias(${a.id}, '${(a.recognizedName || '').replace(/'/g, "\\'")}')" title="Delete Alias">${UI_ICONS.delete}</button>
                  </div>
                </td>
              </tr>
            `).join('');
          } else {
            aliasTbody.innerHTML = '<tr><td colspan="4" style="text-align:center; padding:24px; color:var(--text-muted);">No recognized depositor aliases registered for this driver yet. Click "+ Add Alias" to register a statement name variation.</td></tr>';
          }
        }

        // Tab 4b: Arrears / Deficits (Historical, vehicle-level only)
        const arrTbody = document.getElementById('dd-arrears-table');
        if (arrTbody) {
          arrTbody.innerHTML = '<tr><td colspan="6" style="text-align:center; color:var(--color-success); padding:16px;">All daily remittances are managed at vehicle level. Drivers hold no personal remittance arrears.</td></tr>';
        }

        // Tab 5: Compliance
        this._currentDriverCompliance = data.compliance || [];
        const compTbody = document.getElementById('dd-compliance-table');
        const driverName = (d.fullName || 'Driver').trim();
        if (data.compliance && data.compliance.length > 0) {
          compTbody.innerHTML = data.compliance.map(c => {
            let docLink = '<span style="color:var(--text-muted); font-size:0.85rem;">None</span>';
            if (c.documentUrl) {
              const rawName = c.documentUrl.substring(c.documentUrl.lastIndexOf('/') + 1);
              const ext = rawName.includes('.') ? rawName.substring(rawName.lastIndexOf('.') + 1).toUpperCase() : 'FILE';
              docLink = `
                <button type="button" class="btn btn-secondary" style="padding:4px 9px; font-size:0.78rem; display:inline-flex; align-items:center; gap:6px; line-height:1.2; text-align:left;" onclick="FleetLedger.previewDocument('${c.documentUrl}', '${c.documentType.replace(/'/g, "\\'")}', '${driverName.replace(/'/g, "\\'")}')" title="Preview / View ${c.documentType}">
                  <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" style="color:var(--color-primary); flex-shrink:0;">
                    <path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"></path>
                    <polyline points="14 2 14 8 20 8"></polyline>
                  </svg>
                  <span>View Scan (${ext})</span>
                </button>
              `;
            }
            return `
            <tr>
              <td><strong>${c.documentType}</strong></td>
              <td><code>${c.referenceNumber || '-'}</code></td>
              <td>${c.expiryDate ? c.expiryDate.substring(0, 10) : 'Permanent / N/A'}</td>
              <td><span class="badge badge-${c.status === 'Active' ? 'success' : (c.status === 'Expired' ? 'danger' : 'warning')}">${c.status}</span></td>
              <td>${c.notes || '-'}</td>
              <td>${docLink}</td>
              <td style="text-align:right;">
                <div class="table-actions" style="display:inline-flex; gap:6px; flex-wrap:nowrap; align-items:center; justify-content:flex-end; white-space:nowrap;">
                  <button type="button" class="btn btn-secondary" style="padding:4px 8px; font-size:1rem; min-height:30px; display:inline-flex; align-items:center; justify-content:center;" onclick="FleetLedger.openEditComplianceModal(${c.id})" title="Edit Document">${UI_ICONS.edit}</button>
                  <button type="button" class="btn btn-secondary" style="padding:4px 8px; font-size:1rem; min-height:30px; display:inline-flex; align-items:center; justify-content:center; color:var(--color-danger, #EF4444);" onclick="FleetLedger.deleteCompliance(${c.id})" title="Delete Document">${UI_ICONS.delete}</button>
                </div>
              </td>
            </tr>
          `;
          }).join('');
        } else {
          compTbody.innerHTML = `<tr>
            <td colspan="7" style="text-align:center; padding: 40px 20px;">
              <div style="color:var(--text-muted); display:flex; flex-direction:column; align-items:center; gap:12px;">
                <svg width="48" height="48" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1" stroke-linecap="round" stroke-linejoin="round" style="opacity: 0.5;"><path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"></path><polyline points="14 2 14 8 20 8"></polyline><line x1="16" y1="13" x2="8" y2="13"></line><line x1="16" y1="17" x2="8" y2="17"></line><polyline points="10 9 9 9 8 9"></polyline></svg>
                <div style="font-size: 1.1rem; font-weight: 500; color:var(--text-main);">No Documents Found</div>
                <div style="font-size: 0.95rem;">This driver does not have any active or expired documents on file.</div>
              </div>
            </td>
          </tr>`;
        }

        // Tab 6: Activity / Audit Trail
        const actTbody = document.getElementById('dd-activity-table');
        if (data.activities && data.activities.length > 0) {
          actTbody.innerHTML = data.activities.map(a => `
            <tr>
              <td>${a.timestamp.substring(0, 19).replace('T', ' ')}</td>
              <td><span class="badge badge-info">${a.action}</span></td>
              <td><strong>${a.performedBy || 'System'}</strong></td>
              <td>${a.description || '-'}</td>
            </tr>
          `).join('');
        } else {
          actTbody.innerHTML = '<tr><td colspan="4" style="text-align:center; color:var(--text-muted);">No audit log events found for this driver.</td></tr>';
        }

        // Set active tab (default overview or specified initialTab)
        const targetTab = initialTab || 'overview';
        const targetTabBtn = document.querySelector(`#view-driver-details .tab-bar .tab-btn[onclick*="'${targetTab}'"]`) ||
          document.querySelector('#view-driver-details .tab-bar .tab-btn');
        if (targetTabBtn) this.switchDriverTab(targetTab, targetTabBtn);

        this.navigateTo('driver-details');
        window.scrollTo({ top: 0, behavior: 'smooth' });
      } catch (err) {
        alert('Error viewing driver details: ' + err.message);
      }
    },

    switchDriverTab: function (tab, btn) {
      document.querySelectorAll('#view-driver-details .tab-btn').forEach(b => b.classList.remove('active'));
      document.querySelectorAll('#view-driver-details .tab-content').forEach(c => c.classList.remove('active'));
      if (btn) btn.classList.add('active');
      const target = document.getElementById('dd-tab-' + tab);
      if (target) target.classList.add('active');
      if (tab === 'statement') {
        this.openDriverStatementModal(this.currentDriverDetailId);
      } else if (tab === 'vehicles') {
        this.loadDriverRouteHistory(this.currentDriverDetailId);
      } else if (tab === 'incidents') {
        this.loadDriverIncidents(this.currentDriverDetailId);
      } else if (tab === 'overview') {
        this.loadDriverPerformanceScorecard(this.currentDriverDetailId);
      }
    },

    loadDriverPerformanceScorecard: async function (driverId) {
      const el = document.getElementById('dd-performance-scorecard');
      if (!el || !driverId) return;
      try {
        const res = await fetch(`/api/drivers/${driverId}/performance`);
        if (!res.ok) return;
        const p = await res.json();
        if (p.ratingTier === 'Not Rated') {
          el.innerHTML = `
            <div style="background:var(--bg-input); border:1px solid var(--border-color); border-radius:10px; padding:14px 16px; display:flex; justify-content:space-between; align-items:center; flex-wrap:wrap; gap:8px;">
              <div>
                <strong style="font-size:1rem;">Performance Scorecard (30d)</strong>
                <span class="badge badge-info" style="margin-left:8px;">${this.escapeHtml(p.driverType)}</span>
                <div style="font-size:0.82rem; color:var(--text-muted); margin-top:4px;">New or inactive driver — score will appear once shifts, remittances, mileage, or incidents are logged.</div>
              </div>
              <span class="badge badge-secondary">Not Rated</span>
            </div>`;
          return;
        }
        const tierColor = p.overallScore >= 85 ? '#10B981' : (p.overallScore >= 70 ? '#3B82F6' : (p.overallScore >= 55 ? '#F59E0B' : '#EF4444'));
        el.innerHTML = `
          <div style="background:var(--bg-input); border:1px solid var(--border-color); border-radius:10px; padding:14px 16px;">
            <div style="display:flex; justify-content:space-between; align-items:center; flex-wrap:wrap; gap:8px; margin-bottom:10px;">
              <div>
                <strong style="font-size:1rem;">Performance Scorecard (30d)</strong>
                <span class="badge badge-info" style="margin-left:8px;">${this.escapeHtml(p.driverType)}</span>
                <span style="font-size:0.8rem; color:var(--text-muted); margin-left:8px;">Rank #${p.rank} of ${p.totalDriversRanked}</span>
              </div>
              <div style="display:flex; align-items:center; gap:10px;">
                <span style="font-size:1.25rem; font-weight:800; color:${tierColor};">${Number(p.overallScore).toFixed(1)} / 100</span>
                <span class="badge" style="background:${tierColor}20; color:${tierColor};">★ ${Number(p.starRating).toFixed(1)} • ${this.escapeHtml(p.ratingTier)}</span>
              </div>
            </div>
            <div style="display:grid; grid-template-columns:repeat(auto-fit, minmax(160px, 1fr)); gap:10px; font-size:0.82rem;">
              <div><strong>Target (${p.targetWeightPct}%):</strong> ${Number(p.targetScore).toFixed(1)}</div>
              <div><strong>Attendance (${p.attendanceWeightPct}%):</strong> ${Number(p.attendanceScore).toFixed(1)} (${p.workedShifts}/${p.scheduledShifts})</div>
              <div><strong>Conduct (${p.conductWeightPct}%):</strong> ${Number(p.conductScore).toFixed(1)} (-${p.totalDeductionPoints} pts)</div>
              <div><strong>Vehicle Care (${p.vehicleCareWeightPct}%):</strong> ${Number(p.vehicleCareScore).toFixed(1)}</div>
            </div>
          </div>`;
      } catch (err) {
        console.error('loadDriverPerformanceScorecard error:', err);
      }
    },

    loadDriverRouteHistory: async function (driverId) {
      const tbody = document.getElementById('dd-route-history-table');
      if (!tbody || !driverId) return;
      try {
        const res = await fetch(`/api/drivers/${driverId}/routes`);
        if (!res.ok) return;
        const rows = await res.json();
        tbody.innerHTML = rows.length === 0
          ? '<tr><td colspan="6" style="text-align:center; color:var(--text-muted); padding:14px;">No route assignments recorded.</td></tr>'
          : rows.map(r => `
            <tr>
              <td><strong>${this.escapeHtml(r.routeName)}</strong></td>
              <td>${this.escapeHtml(r.vehicleReg || '-')}</td>
              <td>${(r.startDate || '').substring(0, 10)}</td>
              <td>${r.endDate ? r.endDate.substring(0, 10) : '-'}</td>
              <td>${r.isActive ? '<span class="badge badge-success">Active</span>' : '<span class="badge badge-secondary">Ended</span>'}</td>
              <td>${this.escapeHtml(r.notes || '-')}</td>
            </tr>`).join('');
      } catch (err) {
        console.error('loadDriverRouteHistory error:', err);
      }
    },

    openAssignDriverRouteModal: async function () {
      const routeSel = document.getElementById('drv-route-select');
      const vehSel = document.getElementById('drv-route-vehicle');
      const startEl = document.getElementById('drv-route-start');
      if (startEl) startEl.value = new Date().toISOString().substring(0, 10);
      try {
        const [rRes, vRes] = await Promise.all([fetch('/api/routes'), fetch('/api/vehicles')]);
        if (rRes.ok && routeSel) {
          const routes = await rRes.json();
          routeSel.innerHTML = routes.map(r => `<option value="${r.id}">${this.escapeHtml(r.routeName || r.name)}</option>`).join('');
        }
        if (vRes.ok && vehSel) {
          const vehs = await vRes.json();
          vehSel.innerHTML = '<option value="">-- Any --</option>' + vehs.map(v => `<option value="${v.id}">${this.escapeHtml(v.registrationNumber)}</option>`).join('');
        }
      } catch { /* ignore */ }
      this.openModal('modal-driver-route');
    },

    saveDriverRouteAssignment: async function (e) {
      e.preventDefault();
      const id = this.currentDriverDetailId;
      if (!id) return;
      const payload = {
        routeId: parseInt(document.getElementById('drv-route-select')?.value || '0', 10),
        vehicleId: document.getElementById('drv-route-vehicle')?.value ? parseInt(document.getElementById('drv-route-vehicle').value, 10) : null,
        startDate: document.getElementById('drv-route-start')?.value || null,
        notes: document.getElementById('drv-route-notes')?.value.trim() || null
      };
      try {
        const res = await fetch(`/api/drivers/${id}/assign-route`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload)
        });
        const data = await res.json().catch(() => ({}));
        if (!res.ok) throw new Error(data.message || 'Failed to assign route');
        this.closeModals();
        this.showToast('Route assigned successfully.', 'success');
        await this.loadDriverRouteHistory(id);
        await this.loadDrivers();
      } catch (err) {
        this.showToast(err.message, 'error');
      }
    },

    loadDriverIncidents: async function (driverId) {
      const tbody = document.getElementById('dd-incidents-table');
      if (!tbody || !driverId) return;
      try {
        const res = await fetch(`/api/drivers/${driverId}/incidents`);
        if (!res.ok) return;
        const rows = await res.json();
        const totalEl = document.getElementById('dd-inc-total');
        const unresEl = document.getElementById('dd-inc-unresolved');
        const ptsEl = document.getElementById('dd-inc-points');
        if (totalEl) totalEl.textContent = `Total: ${rows.length}`;
        if (unresEl) unresEl.textContent = `Unresolved: ${rows.filter(r => !r.isResolved).length}`;
        if (ptsEl) ptsEl.textContent = `Points Deducted: ${rows.reduce((s, r) => s + (r.deductionPoints || 0), 0)}`;
        tbody.innerHTML = rows.length === 0
          ? '<tr><td colspan="9" style="text-align:center; color:var(--text-muted); padding:16px;">No incidents logged for this driver.</td></tr>'
          : rows.map(i => {
            const sevClass = i.severity === 'Critical' || i.severity === 'Severe' ? 'badge-danger' : (i.severity === 'Moderate' ? 'badge-warning' : 'badge-secondary');
            return `
              <tr>
                <td>${i.incidentDate}</td>
                <td>${this.escapeHtml(i.category)}</td>
                <td><span class="badge ${sevClass}">${this.escapeHtml(i.severity)}</span></td>
                <td>${this.escapeHtml(i.description)}</td>
                <td>${this.escapeHtml(i.actionTaken)}</td>
                <td class="num">${i.deductionPoints}</td>
                <td class="num">${this.fmtMoney(i.fineOrDamageAmount)}${i.chargeToDriverRecoverable ? ' <span class="badge badge-warning">1130</span>' : ''}</td>
                <td>${i.isResolved ? '<span class="badge badge-success">Resolved</span>' : '<span class="badge badge-danger">Open</span>'}</td>
                <td>${!i.isResolved ? `<button type="button" class="btn btn-sm btn-secondary" onclick="FleetLedger.resolveDriverIncident(${i.id})">Resolve</button>` : '-'}</td>
              </tr>`;
          }).join('');
      } catch (err) {
        console.error('loadDriverIncidents error:', err);
      }
    },

    openLogDriverIncidentModal: async function () {
      const form = document.getElementById('form-driver-incident');
      if (form) form.reset();
      const dateEl = document.getElementById('inc-date');
      if (dateEl) dateEl.value = new Date().toISOString().substring(0, 10);
      const vehSel = document.getElementById('inc-vehicle');
      if (vehSel) {
        try {
          const res = await fetch('/api/vehicles');
          if (res.ok) {
            const vehs = await res.json();
            vehSel.innerHTML = '<option value="">-- None --</option>' + vehs.map(v => `<option value="${v.id}">${this.escapeHtml(v.registrationNumber)}</option>`).join('');
          }
        } catch { /* ignore */ }
      }
      this.openModal('modal-driver-incident');
    },

    saveDriverIncident: async function (e) {
      e.preventDefault();
      const id = this.currentDriverDetailId;
      if (!id) return;
      const payload = {
        vehicleId: document.getElementById('inc-vehicle')?.value ? parseInt(document.getElementById('inc-vehicle').value, 10) : null,
        incidentDate: document.getElementById('inc-date')?.value,
        category: document.getElementById('inc-category')?.value,
        severity: document.getElementById('inc-severity')?.value,
        description: document.getElementById('inc-desc')?.value.trim() || '',
        actionTaken: document.getElementById('inc-action')?.value,
        deductionPoints: parseInt(document.getElementById('inc-points')?.value || '0', 10) || 0,
        fineOrDamageAmount: parseFloat(document.getElementById('inc-amount')?.value || '0') || 0,
        chargeToDriverRecoverable: !!document.getElementById('inc-recoverable')?.checked
      };
      try {
        const res = await fetch(`/api/drivers/${id}/incidents`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload)
        });
      } catch (err) {
        this.showToast(err.message, 'error');
      }
    },

    resolveDriverIncident: async function (incidentId) {
      const id = this.currentDriverDetailId;
      if (!id) return;
      const notes = prompt('Resolution notes (optional):') || '';
      try {
        const res = await fetch(`/api/drivers/${id}/incidents/${incidentId}/resolve`, {
          method: 'PATCH',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ resolutionNotes: notes })
        });
        if (!res.ok) throw new Error('Failed to resolve incident');
        this.showToast('Incident marked resolved.', 'success');
        await this.loadDriverIncidents(id);
      } catch (err) {
        this.showToast(err.message, 'error');
      }
    },

    openVehicleMileageModal: async function (vehicleId, reg, currentOdometer) {
      const form = document.getElementById('form-vehicle-mileage');
      if (form) form.reset();
      document.getElementById('vm-vehicle-id').value = String(vehicleId);
      document.getElementById('vm-modal-title').textContent = `Log Weekly Mileage — ${reg || ''}`;
      const today = new Date();
      const weekAgo = new Date(today);
      weekAgo.setDate(today.getDate() - 6);
      document.getElementById('vm-start').value = weekAgo.toISOString().substring(0, 10);
      document.getElementById('vm-end').value = today.toISOString().substring(0, 10);
      document.getElementById('vm-open').value = String(currentOdometer || 0);
      document.getElementById('vm-close').value = String(currentOdometer || 0);
      const drvSel = document.getElementById('vm-driver');
      if (drvSel) {
        try {
          const res = await fetch('/api/drivers');
          if (res.ok) {
            const drvs = await res.json();
            drvSel.innerHTML = '<option value="">-- Unspecified --</option>' + drvs.map(d => `<option value="${d.id}">${this.escapeHtml(d.fullName)}</option>`).join('');
          }
        } catch { /* ignore */ }
      }
      this.openModal('modal-vehicle-mileage');
    },

    saveVehicleMileageLog: async function (e) {
      e.preventDefault();
      const vehicleId = document.getElementById('vm-vehicle-id')?.value;
      if (!vehicleId) return;
      const payload = {
        weekStartDate: document.getElementById('vm-start')?.value,
        weekEndDate: document.getElementById('vm-end')?.value,
        openingOdometerKm: parseFloat(document.getElementById('vm-open')?.value || '0'),
        closingOdometerKm: parseFloat(document.getElementById('vm-close')?.value || '0'),
        primaryDriverId: document.getElementById('vm-driver')?.value ? parseInt(document.getElementById('vm-driver').value, 10) : null,
        notes: document.getElementById('vm-notes')?.value.trim() || null
      };
      try {
        const res = await fetch(`/api/vehicles/${vehicleId}/mileage-logs`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload)
        });
        const data = await res.json().catch(() => ({}));
        if (!res.ok) throw new Error(data.message || 'Failed to save mileage log');
        this.closeModals();
        this.showToast(`Logged ${Number(data.distanceCoveredKm).toFixed(1)} km. Next service in ${Number(data.kmUntilNextService).toFixed(0)} km.`, data.serviceAlert ? 'warning' : 'success');
        await this.loadActionCenter({ allowToast: false });
        await this.loadVehicles();
      } catch (err) {
        this.showToast(err.message, 'error');
      }
    },

    openVehicleOverviewModal: async function (vehicleId) {
      const body = document.getElementById('vo-modal-body');
      const title = document.getElementById('vo-modal-title');
      if (body) body.innerHTML = 'Loading 360° vehicle overview...';
      this.openModal('modal-vehicle-overview');
      try {
        const res = await fetch(`/api/vehicles/${vehicleId}/overview`);
        if (!res.ok) throw new Error('Failed to load vehicle overview');
        const ov = await res.json();
        if (title) title.textContent = `Vehicle 360° Overview — ${ov.registrationNumber} (${ov.makeModel})`;
        const f = ov.financials || {};
        const c = ov.compliance || {};
        const crewHtml = (ov.crew || []).length === 0
          ? '<span style="color:var(--text-muted);">No active drivers assigned.</span>'
          : ov.crew.map(m => `
            <div style="display:flex; justify-content:space-between; align-items:center; padding:8px 10px; background:var(--bg-input); border-radius:6px;">
              <div><strong>${this.escapeHtml(m.fullName)}</strong> <span class="badge badge-info">${this.escapeHtml(m.driverType)}</span> <span style="font-size:0.78rem; color:var(--text-muted);">${m.totalExperienceYears} yrs exp • ${this.escapeHtml(m.routeName || 'No route')}</span></div>
              <span class="badge badge-success">${Number(m.performanceScore).toFixed(1)} (${this.escapeHtml(m.performanceTier)})</span>
            </div>`).join('');
        body.innerHTML = `
          <div class="kpi-grid" style="grid-template-columns:repeat(auto-fit, minmax(170px, 1fr)); gap:10px; margin:0;">
            <div class="kpi-card" style="padding:10px 14px;"><span class="kpi-title">Odometer / Total Km</span><div class="kpi-value" style="font-size:1.05rem;">${Number(ov.currentOdometerKm).toLocaleString()} km</div><div class="kpi-subtext">Next Service: ${Number(ov.kmUntilNextService).toLocaleString()} km</div></div>
            <div class="kpi-card" style="padding:10px 14px;"><span class="kpi-title">Revenue (4010)</span><div class="kpi-value" style="font-size:1.05rem; color:#10B981;">${this.fmtMoney(f.revenue4010)}</div><div class="kpi-subtext">${Number(f.revenuePerKm || 0).toFixed(2)} KES/km</div></div>
            <div class="kpi-card" style="padding:10px 14px;"><span class="kpi-title">Ops Cost (5010/5020)</span><div class="kpi-value" style="font-size:1.05rem; color:#EF4444;">${this.fmtMoney(f.totalExpenses)}</div><div class="kpi-subtext">${Number(f.costPerKm || 0).toFixed(2)} KES/km</div></div>
            <div class="table-responsive"><table class="data-table"><thead><tr><th>Week</th><th class="num">Distance (km)</th><th class="num">Closing Odometer</th></tr></thead><tbody>
              ${(ov.weeklyTrend || []).length === 0 ? '<tr><td colspan="3" style="text-align:center; color:var(--text-muted);">No weekly mileage logs yet.</td></tr>' : ov.weeklyTrend.map(w => `<tr><td>${w.week}</td><td class="num">${Number(w.distanceKm).toFixed(1)} km</td><td class="num">${Number(w.closingOdometerKm).toFixed(1)} km</td></tr>`).join('')}
            </tbody></table></div>
          </div>`;
      } catch (err) {
        if (body) body.innerHTML = `<div style="color:#EF4444;">${this.escapeHtml(err.message)}</div>`;
      }
    },

    // ==========================================
    // VEHICLE STATUS CHANGE & DECOMMISSIONING
    // ==========================================
    openVehicleStatusModal: function (id, currentStatus) {
      document.getElementById('veh-status-id').value = id;
      document.getElementById('veh-new-status').value = currentStatus || 'Active';
      document.getElementById('veh-status-effective-date').value = new Date().toISOString().substring(0, 10);
      document.getElementById('veh-status-reason').value = '';
      document.getElementById('veh-status-info').textContent = `Updating status for Vehicle ID #${id}. Changing status will be recorded in the audit trail.`;
      this.handleVehicleStatusSelectChange();
      this.openModal('modal-vehicle-status');
    },

    handleVehicleStatusSelectChange: function () {
      const status = document.getElementById('veh-new-status').value;
      const warning = document.getElementById('veh-decom-warning');
      const btn = document.getElementById('btn-save-veh-status');
      if (status === 'Decommissioned') {
        warning.style.display = 'block';
        btn.textContent = 'Decommission Vehicle';
        btn.className = 'btn btn-danger';
      } else {
        warning.style.display = 'none';
        btn.textContent = 'Update Status';
        btn.className = 'btn btn-primary';
      }
    },

    saveVehicleStatusChange: async function (e) {
      e.preventDefault();
      const id = parseInt(document.getElementById('veh-status-id').value);
      const newStatus = document.getElementById('veh-new-status').value;
      const effectiveDate = document.getElementById('veh-status-effective-date').value;
      const reason = document.getElementById('veh-status-reason').value.trim();

      if (!effectiveDate) {
        alert('Please specify an effective date.');
        return;
      }

      try {
        const res = await fetch(`/api/vehicles/${id}/status`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            vehicleId: id,
            newStatus: newStatus,
            effectiveDate: effectiveDate,
            reason: reason,
            changedBy: 'Owner'
          })
        });

        const data = await res.json();
        if (!res.ok || !data.success) {
          throw new Error(data.message || 'Failed to update vehicle status');
        }

        alert(`Vehicle status successfully changed to ${newStatus}.`);
        this.closeModals();
        this.loadVehicles();
        if (this.currentVehicleDetailId === id) {
          this.viewVehicleDetails(id);
        }
      } catch (err) {
        alert(err.message);
      }
    },

    decommissionVehicle: function (id) {
      document.getElementById('veh-status-id').value = id;
      document.getElementById('veh-new-status').value = 'Decommissioned';
      document.getElementById('veh-status-effective-date').value = new Date().toISOString().substring(0, 10);
      document.getElementById('veh-status-reason').value = 'Decommissioned by fleet owner';
      document.getElementById('veh-status-info').textContent = `Decommissioning Vehicle ID #${id}. Historical records will remain completely intact. Active driver assignments will end automatically on the prior day.`;
      this.handleVehicleStatusSelectChange();
      this.openModal('modal-vehicle-status');
    },

    recommissionVehicle: function (id) {
      document.getElementById('veh-status-id').value = id;
      document.getElementById('veh-new-status').value = 'Active';
      document.getElementById('veh-status-effective-date').value = new Date().toISOString().substring(0, 10);
      document.getElementById('veh-status-reason').value = 'Recommissioned back into fleet operations';
      document.getElementById('veh-status-info').textContent = `Recommissioning Vehicle ID #${id} to Active. Note that previous driver assignments will NOT be automatically restored.`;
      this.handleVehicleStatusSelectChange();
      this.openModal('modal-vehicle-status');
    },

    // ==========================================
    // DRIVER STATUS CHANGE
    // ==========================================
    openDriverStatusModal: function (id, currentStatus, defaultReason) {
      document.getElementById('drv-status-id').value = id;
      document.getElementById('drv-new-status').value = currentStatus || 'Active';
      document.getElementById('drv-status-effective-date').value = new Date().toISOString().substring(0, 10);
      document.getElementById('drv-status-reason').value = defaultReason || '';
      document.getElementById('drv-status-info').textContent = `Changing status for Driver ID #${id}. If setting to Inactive/Suspended, any current vehicle assignment will end automatically on the prior day.`;
      this.openModal('modal-driver-status');
    },

    saveDriverStatusChange: async function (e) {
      e.preventDefault();
      const id = parseInt(document.getElementById('drv-status-id').value);
      const newStatus = document.getElementById('drv-new-status').value;
      const effectiveDate = document.getElementById('drv-status-effective-date').value;
      const reason = document.getElementById('drv-status-reason').value.trim();

      if (!effectiveDate) {
        this.showToast('Validation Error', 'Please specify an effective date.', 'warning');
        return;
      }

      try {
        const res = await fetch(`/api/drivers/${id}/status`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            driverId: id,
            newStatus: newStatus,
            effectiveDate: effectiveDate,
            reason: reason,
            changedBy: 'Owner'
          })
        });

        const data = await res.json();
        if (!res.ok || !data.success) {
          throw new Error(data.message || 'Failed to update driver status');
        }

        this.showToast('Driver Status Updated', `Driver status updated to ${newStatus}.`, 'success');
        this.closeModals();
        this.loadDrivers();
        if (this.currentDriverDetailId === id) {
          this.viewDriverDetails(id);
        }
      } catch (err) {
        this.showToast('Update Failed', err.message, 'danger');
      }
    },

    deleteDriver: function (id, name) {
      this.promptDeleteDriver(id, name);
    },

    promptDeleteDriver: function (id, name) {
      const confirmText = name
        ? `Are you sure you want to delete driver <strong>${name}</strong>? This action cannot be undone.`
        : 'Are you sure you want to delete this driver? This action cannot be undone.';

      const textEl = document.getElementById('driver-delete-confirm-text');
      if (textEl) textEl.innerHTML = confirmText;

      const confirmBtn = document.getElementById('btn-confirm-delete-driver');
      if (confirmBtn) {
        confirmBtn.disabled = false;
        confirmBtn.textContent = 'Delete Driver';
        confirmBtn.onclick = () => this.executeDeleteDriver(id, name);
      }

      this.openModal('modal-driver-delete-confirm');
    },

    executeDeleteDriver: async function (id, name) {
      const confirmBtn = document.getElementById('btn-confirm-delete-driver');
      if (confirmBtn) {
        confirmBtn.disabled = true;
        confirmBtn.textContent = 'Deleting...';
      }

      try {
        const res = await fetch(`/api/drivers/${id}`, {
          method: 'DELETE'
        });

        const data = await res.json();
        if (!res.ok) {
          throw new Error(data.message || 'Failed to delete driver');
        }

        this.closeModals();
        this.showToast('Driver Deleted', `Driver '${name || id}' was deleted successfully.`, 'success');
        this.loadDrivers();
        if (this.currentDriverDetailId === id) {
          this.closeModals();
        }
      } catch (err) {
        this.closeModal('modal-driver-delete-confirm');

        // Show dedicated in-app modal explaining why deletion was blocked and offering quick deactivation
        const msgEl = document.getElementById('driver-delete-blocked-message');
        if (msgEl) msgEl.textContent = err.message;

        const setInactiveBtn = document.getElementById('btn-driver-set-inactive-instead');
        if (setInactiveBtn) {
          setInactiveBtn.onclick = () => {
            this.closeModals();
            this.openDriverStatusModal(id, 'Inactive', 'Deactivated to preserve historical operational records');
          };
        }

        this.openModal('modal-driver-delete-blocked');
        this.showToast('Cannot Delete Driver', err.message, 'warning', 9000);
      } finally {
        if (confirmBtn) {
          confirmBtn.disabled = false;
          confirmBtn.textContent = 'Delete Driver';
        }
      }
    },

    // ==========================================
    // DRIVER REGISTRY TABS & ASSIGNMENTS
    // ==========================================
    switchDriverRegistryTab: function (tabName, btn) {
      document.querySelectorAll('#view-drivers .modal-tabs .tab-btn').forEach(b => b.classList.remove('active'));
      if (btn) {
        btn.classList.add('active');
      } else {
        const targetBtn = document.getElementById(tabName === 'history' ? 'driver-tab-btn-history' : 'driver-tab-btn-active');
        if (targetBtn) targetBtn.classList.add('active');
      }

      document.querySelectorAll('#view-drivers .tab-content').forEach(c => c.classList.remove('active'));
      const activePane = document.getElementById(tabName === 'history' ? 'tab-driver-registry-history' : 'tab-driver-registry-active');
      if (activePane) activePane.classList.add('active');
    },

    openNewAssignmentModal: async function (preselectDriverId = null, preselectVehicleId = null) {
      try {
        const [drvRes, vehRes] = await Promise.all([
          fetch('/api/drivers'),
          fetch('/api/vehicles')
        ]);
        if (!drvRes.ok || !vehRes.ok) return;
        const drivers = await drvRes.json();
        const vehicles = await vehRes.json();

        const unassignedDrivers = drivers.filter(d => (!d.currentVehicleReg && d.status === 'Active') || (preselectDriverId && d.id === preselectDriverId));
        const drvSelect = document.getElementById('new-assign-driver-id');
        if (unassignedDrivers.length > 0) {
          drvSelect.innerHTML = '<option value="">Select an unassigned driver...</option>' +
            unassignedDrivers.map(d => `<option value="${d.id}" ${preselectDriverId === d.id ? 'selected' : ''}>${d.fullName} (${d.phoneNumber})</option>`).join('');
        } else {
          drvSelect.innerHTML = '<option value="" disabled selected>No unassigned drivers available</option>';
        }

        const vehSelect = document.getElementById('new-assign-vehicle-id');
        vehSelect.innerHTML = '<option value="">Select a vehicle...</option>' +
          vehicles.map(v => `<option value="${v.id}" data-target="${v.dailyTarget || 0}" ${preselectVehicleId === v.id ? 'selected' : ''}>${v.registrationNumber} - ${v.make} ${v.model} (${v.status})</option>`).join('');

        const todayStr = new Date().toISOString().substring(0, 10);
        document.getElementById('new-assign-start').value = todayStr;
        document.getElementById('new-assign-end').value = '';
        document.getElementById('new-assign-notes').value = '';
        const codriverChk = document.getElementById('new-assign-codriver');
        if (codriverChk) codriverChk.checked = false;

        this.openModal('modal-new-assignment');
      } catch (err) {
        alert('Failed to load assignment form: ' + err.message);
      }
    },

    handleNewAssignVehicleChange: function () {
    },

    saveNewAssignment: async function (e) {
      e.preventDefault();
      const driverId = parseInt(document.getElementById('new-assign-driver-id').value);
      const vehicleId = parseInt(document.getElementById('new-assign-vehicle-id').value);
      const start = document.getElementById('new-assign-start').value;
      const end = document.getElementById('new-assign-end').value || null;
      const isCoDriver = document.getElementById('new-assign-codriver')?.checked ?? false;
      const notes = document.getElementById('new-assign-notes').value.trim();

      if (!driverId || !vehicleId || !start) {
        alert('Please select both a driver, vehicle, and start date.');
        return;
      }

      const vehOption = document.getElementById('new-assign-vehicle-id')?.selectedOptions[0];
      const target = vehOption ? parseFloat(vehOption.dataset.target || 0) : 0;

      try {
        const res = await fetch('/api/assignments', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            driverId: driverId,
            vehicleId: vehicleId,
            startDate: start,
            endDate: end,
            dailyTarget: target,
            isCoDriver: isCoDriver,
            notes: notes
          })
        });

        const data = await res.json();
        if (!res.ok) {
          throw new Error(data.message || 'Failed to create assignment');
        }

        alert('Assignment successfully created.');
        this.closeModal('modal-new-assignment');
        this.loadVehicles();
        this.loadDrivers();
        this.loadAssignments();
        if (this.currentVehicleDetailId) {
          await this.viewVehicleDetails(this.currentVehicleDetailId, 'drivers');
        } else {
          this.closeModals();
        }
        if (this.currentDriverDetailId) {
          await this.viewDriverDetails(this.currentDriverDetailId);
        }
      } catch (err) {
        alert(err.message);
      }
    },

    // ==========================================
    // ASSIGNMENT EDIT & CANCEL
    // ==========================================
    openEditAssignmentModal: async function (id) {
      try {
        const res = await fetch('/api/assignments');
        if (!res.ok) return;
        const list = await res.json();
        const a = list.find(x => x.id === id);
        if (!a) {
          alert('Assignment record not found');
          return;
        }

        document.getElementById('edit-assign-id').value = a.id;
        document.getElementById('edit-assign-veh').value = a.vehicleRegistration || `Vehicle #${a.vehicleId}`;
        document.getElementById('edit-assign-drv').value = a.driverName || `Driver #${a.driverId}`;
        document.getElementById('edit-assign-start').value = a.startDate ? a.startDate.substring(0, 10) : '';
        document.getElementById('edit-assign-end').value = a.endDate ? a.endDate.substring(0, 10) : '';
        document.getElementById('edit-assign-status').value = a.status || (a.isActive ? 'Active' : 'Ended');
        document.getElementById('edit-assign-notes').value = a.notes || '';

        const m = document.getElementById('modal-edit-assignment');
        if (m) {
          m.style.zIndex = '1100';
          m.classList.add('active');
        }
      } catch (err) {
        alert('Error loading assignment: ' + err.message);
      }
    },

    saveAssignmentEdit: async function (e) {
      e.preventDefault();
      const id = parseInt(document.getElementById('edit-assign-id').value);
      const start = document.getElementById('edit-assign-start').value;
      let end = document.getElementById('edit-assign-end').value || null;
      const status = document.getElementById('edit-assign-status').value;
      const notes = document.getElementById('edit-assign-notes').value.trim();

      if (status === 'Ended' && !end) {
        end = new Date().toISOString().substring(0, 10);
      }

      try {
        const res = await fetch(`/api/assignments/${id}`, {
          method: 'PUT',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            assignmentId: id,
            startDate: start,
            endDate: end,
            dailyTarget: 0,
            status: status,
            notes: notes,
            updatedBy: 'Owner'
          })
        });

        const data = await res.json();
        if (!res.ok) {
          throw new Error(data.message || 'Failed to update assignment');
        }

        alert('Assignment successfully updated.');
        this.closeModal('modal-edit-assignment');
        this.loadVehicles();
        this.loadDrivers();
        this.loadAssignments();
        if (this.currentVehicleDetailId) {
          await this.viewVehicleDetails(this.currentVehicleDetailId, 'drivers');
        }
        if (this.currentDriverDetailId) {
          await this.viewDriverDetails(this.currentDriverDetailId);
        }
      } catch (err) {
        alert(err.message);
      }
    },

    cancelAssignment: async function (id) {
      const reason = prompt('Please enter the reason for cancelling this assignment:');
      if (!reason || !reason.trim()) return;

      try {
        const res = await fetch(`/api/assignments/${id}/cancel`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            assignmentId: id,
            reason: reason.trim(),
            cancelledBy: 'Owner'
          })
        });

        const data = await res.json();
        if (!res.ok || !data.success) {
          throw new Error(data.message || 'Failed to cancel assignment');
        }

        alert('Assignment cancelled successfully. Historical payments remain preserved.');
        this.loadVehicles();
        this.loadDrivers();
        this.loadAssignments();
        if (this.currentVehicleDetailId) {
          await this.viewVehicleDetails(this.currentVehicleDetailId, 'drivers');
        }
        if (this.currentDriverDetailId) {
          await this.viewDriverDetails(this.currentDriverDetailId);
        }
      } catch (err) {
        alert(err.message);
      }
    },

    // Placeholders for Route and Document actions
    saveInlineAssignment: async function (e) {
      e.preventDefault();
      const drvVal = document.getElementById('inline-assign-drv')?.value;
      if (!drvVal) {
        alert('Please select an available driver to assign.');
        return;
      }
      const isCoDriver = document.getElementById('inline-assign-codriver')?.checked ?? false;
      const payload = {
        vehicleId: this.currentVehicleDetailId,
        driverId: parseInt(drvVal),
        startDate: new Date(document.getElementById('inline-assign-start').value).toISOString(),
        dailyTarget: 0,
        notes: document.getElementById('inline-assign-notes').value.trim() || null,
        isCoDriver: isCoDriver
      };

      try {
        const res = await fetch('/api/assignments', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload)
        });
        if (!res.ok) {
          const err = await res.json();
          throw new Error(err.message || 'Failed to assign driver');
        }
        // Refresh everything
        this.toggleInlineAssignmentForm(false);
        this.loadVehicles();
        this.loadDrivers();
        this.loadAssignments();
        await this.viewVehicleDetails(this.currentVehicleDetailId, 'drivers');
      } catch (err) {
        alert(err.message);
      }
    },
    toggleInlineAssignmentForm: function (show) {
      const container = document.getElementById('vd-inline-assign-container');
      const btn = document.getElementById('btn-toggle-inline-assign');
      if (!container) return;
      const isVisible = container.style.display !== 'none';
      const targetShow = (typeof show === 'boolean') ? show : !isVisible;
      container.style.display = targetShow ? 'block' : 'none';
      if (btn) {
        btn.style.display = targetShow ? 'none' : 'inline-flex';
      }
      if (targetShow) {
        container.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
      }
    },
    openEditRouteModal: function (id) {
      alert('Edit Route feature is coming soon!');
    },
    deleteRoute: function (id) {
      if (confirm('Are you sure you want to delete this route?')) {
        alert('Route deletion feature is coming soon!');
      }
    },
    openEditDocumentModal: async function (id) {
      const errEl = document.getElementById('doc-edit-error');
      if (errEl) errEl.style.display = 'none';

      try {
        const res = await fetch(`/api/documents/${id}`);
        if (!res.ok) throw new Error('Document not found');
        const doc = await res.json();

        document.getElementById('doc-edit-id').value = doc.id;
        document.getElementById('doc-edit-vehicle').value = `${doc.registrationNumber} (ID: ${doc.vehicleId})`;

        try {
          const typeRes = await fetch('/api/lookups/VehicleDocumentType?activeOnly=true');
          if (typeRes.ok) {
            const docTypes = await typeRes.json();
            const editTypeEl = document.getElementById('doc-edit-type');
            if (editTypeEl && docTypes && docTypes.length > 0) {
              editTypeEl.innerHTML = docTypes.map(d => `<option value="${d.code}">${d.displayName}</option>`).join('');
            }
          }
        } catch (_) { }

        document.getElementById('doc-edit-type').value = doc.documentType;
        document.getElementById('doc-edit-number').value = doc.documentNumber || '';
        document.getElementById('doc-edit-issue-date').value = doc.issueDate ? doc.issueDate.substring(0, 10) : '';
        document.getElementById('doc-edit-expiry-date').value = doc.expiryDate ? doc.expiryDate.substring(0, 10) : '';
        document.getElementById('doc-edit-notes').value = doc.notes || '';

        const fileContainer = document.getElementById('doc-edit-file-current');
        if (fileContainer) {
          if (doc.filePath) {
            fileContainer.innerHTML = `
              <div style="display:inline-flex; align-items:center; gap:8px; padding:6px 10px; background:rgba(99,102,241,0.1); border-radius:6px; border:1px solid rgba(99,102,241,0.25);">
                <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"></path><polyline points="14 2 14 8 20 8"></polyline></svg>
                <span>Certificate scan attached</span>
                <button type="button" class="btn btn-secondary" style="padding:2px 8px; font-size:0.75rem;" onclick="FleetLedger.previewDocument('${doc.filePath}', '${doc.documentType}', '${doc.registrationNumber}')">View</button>
              </div>
            `;
          } else {
            fileContainer.innerHTML = '<span style="color:var(--text-muted);">No scan currently attached.</span>';
          }
        }

        const fileInput = document.getElementById('doc-edit-file');
        if (fileInput) fileInput.value = '';

        this.openModal('modal-edit-document');
      } catch (err) {
        alert(err.message || 'Failed to load document for editing.');
      }
    },

    saveEditDocument: async function (e) {
      e.preventDefault();
      const errEl = document.getElementById('doc-edit-error');
      if (errEl) errEl.style.display = 'none';

      const id = parseInt(document.getElementById('doc-edit-id')?.value);
      const docType = document.getElementById('doc-edit-type')?.value;
      const docNum = document.getElementById('doc-edit-number')?.value.trim();
      const issueDate = document.getElementById('doc-edit-issue-date')?.value;
      const expiryDate = document.getElementById('doc-edit-expiry-date')?.value;
      const notes = document.getElementById('doc-edit-notes')?.value.trim();
      const fileInput = document.getElementById('doc-edit-file');

      if (new Date(expiryDate) <= new Date(issueDate)) {
        if (errEl) { errEl.textContent = 'Expiry date must be after issue date.'; errEl.style.display = 'block'; }
        return;
      }

      const btn = document.getElementById('btn-save-edit-doc');
      const originalText = btn ? btn.innerHTML : 'Update Document';
      if (btn) { btn.disabled = true; btn.innerHTML = 'Updating...'; }

      try {
        const payload = {
          id: id,
          documentType: docType,
          documentNumber: docNum,
          issueDate: new Date(issueDate).toISOString(),
          expiryDate: new Date(expiryDate).toISOString(),
          cost: null,
          notes: notes || null
        };

        const res = await fetch(`/api/documents/${id}`, {
          method: 'PUT',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload)
        });

        if (!res.ok) {
          const errData = await res.json().catch(() => ({}));
          throw new Error(errData.message || 'Failed to update document.');
        }

        // If a new file is uploaded, upload it
        if (fileInput && fileInput.files && fileInput.files[0]) {
          const formData = new FormData();
          formData.append('file', fileInput.files[0]);
          await fetch(`/api/documents/${id}/file`, {
            method: 'POST',
            body: formData
          });
        }

        this.closeModals();
        this.showToast('Document Updated', 'Compliance document details updated successfully.', 'success');
        if (this.currentVehicleDetailId) {
          await this.viewVehicleDetails(this.currentVehicleDetailId, 'documents');
        }
        this.loadDashboard(null, { silent: true, force: true });
      } catch (err) {
        if (errEl) {
          errEl.textContent = err.message;
          errEl.style.display = 'block';
        } else {
          alert(err.message);
        }
      } finally {
        if (btn) { btn.disabled = false; btn.innerHTML = originalText; }
      }
    },

    currentVehicleDocumentsData: [],
    currentVehicleDocFilter: 'all',
    currentVehicleDocSearch: '',

    filterVehicleDocuments: function (filter, btn) {
      this.currentVehicleDocFilter = filter || 'all';
      const container = document.querySelector('.doc-filter-chips');
      if (container) {
        container.querySelectorAll('.btn-filter-chip').forEach(b => {
          b.classList.toggle('active', b.getAttribute('data-doc-filter') === this.currentVehicleDocFilter);
        });
      }
      this.renderVehicleDocumentsTable();
    },

    searchVehicleDocuments: function (query) {
      this.currentVehicleDocSearch = (query || '').toLowerCase().trim();
      this.renderVehicleDocumentsTable();
    },

    renderVehicleDocumentsTab: function () {
      const docs = this.currentVehicleDocumentsData || [];
      const totalDocs = docs.length;
      const expiredDocs = docs.filter(d => d.daysRemaining < 0).length;
      const criticalDocs = docs.filter(d => d.daysRemaining >= 0 && d.daysRemaining <= 30).length;
      const validDocs = docs.filter(d => d.daysRemaining > 30).length;

      // Update filter chip counters
      const chipAll = document.getElementById('vd-chip-all-count');
      if (chipAll) chipAll.textContent = totalDocs;
      const chipExp = document.getElementById('vd-chip-expired-count');
      if (chipExp) chipExp.textContent = expiredDocs;
      const chipCrit = document.getElementById('vd-chip-critical-count');
      if (chipCrit) chipCrit.textContent = criticalDocs;
      const chipVal = document.getElementById('vd-chip-valid-count');
      if (chipVal) chipVal.textContent = validDocs;

      // Slim Single Status Pill
      const pillEl = document.getElementById('vd-doc-status-pill');
      if (pillEl) {
        if (expiredDocs > 0) {
          pillEl.className = 'badge badge-danger';
          pillEl.innerHTML = `⚠️ ${expiredDocs} Expired`;
        } else if (criticalDocs > 0) {
          pillEl.className = 'badge badge-warning';
          pillEl.innerHTML = `⏳ ${criticalDocs} Due Soon`;
        } else if (totalDocs > 0) {
          pillEl.className = 'badge badge-success';
          pillEl.innerHTML = `✓ All Compliant`;
        } else {
          pillEl.className = 'badge badge-secondary';
          pillEl.innerHTML = `No Documents`;
        }
      }

      this.renderVehicleDocumentsTable();
    },

    renderVehicleDocumentsTable: function () {
      const docTbody = document.getElementById('vd-documents-table');
      if (!docTbody) return;

      const docs = this.currentVehicleDocumentsData || [];
      const filter = this.currentVehicleDocFilter || 'all';
      const search = this.currentVehicleDocSearch || '';
      const v = this.currentVehicleData || {};

      let filtered = docs.filter(d => {
        if (filter === 'expired' && d.daysRemaining >= 0) return false;
        if (filter === 'critical' && (d.daysRemaining < 0 || d.daysRemaining > 30)) return false;
        if (filter === 'valid' && d.daysRemaining <= 30) return false;

        if (search) {
          const target = `${d.documentType || ''} ${d.documentNumber || ''} ${d.notes || ''}`.toLowerCase();
          if (!target.includes(search)) return false;
        }

        return true;
      });

      if (filtered.length > 0) {
        docTbody.innerHTML = filtered.map(d => {
          const days = d.daysRemaining;
          let statusBadge = '';

          if (days < 0) {
            statusBadge = `<span class="badge badge-danger">Expired (${Math.abs(days)}d ago)</span>`;
          } else if (days === 0) {
            statusBadge = `<span class="badge badge-danger">Expires Today</span>`;
          } else if (days <= 2) {
            statusBadge = `<span class="badge badge-warning" style="background:#ea580c; color:white;">${days}d left</span>`;
          } else if (days <= 7) {
            statusBadge = `<span class="badge badge-warning">${days}d left</span>`;
          } else if (days <= 30) {
            statusBadge = `<span class="badge badge-info">${days}d left</span>`;
          } else {
            statusBadge = `<span class="badge badge-success">Valid (${days}d left)</span>`;
          }

          const scanLink = d.filePath ?
            `<a href="javascript:void(0)" onclick="FleetLedger.previewDocument('${d.filePath}', '${d.documentType}', '${v.registrationNumber || 'Vehicle'}')" style="display:inline-flex; align-items:center; gap:3px; font-size:0.75rem; color:var(--color-primary); background:rgba(99,102,241,0.1); padding:2px 7px; border-radius:4px; text-decoration:none; margin-left:6px;" title="View scan copy">
              <svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8z"></path><circle cx="12" cy="12" r="3"></circle></svg> View Scan
            </a>` : '';

          const actionButtons = `
              <button type="button" class="btn btn-primary" style="padding:3px 8px; font-size:0.75rem; font-weight:600;" title="Renew Certificate" onclick="FleetLedger.renewDocument(${d.id})">Renew</button>
              <button type="button" class="btn btn-secondary" style="padding:4px 8px; font-size:0.75rem;" title="View Document Details" onclick="FleetLedger.viewDocumentDetails(${d.id})">
                <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8z"></path><circle cx="12" cy="12" r="3"></circle></svg>
              </button>
              <button type="button" class="btn btn-secondary" style="padding:4px 8px; font-size:0.75rem;" title="Edit Certificate" onclick="FleetLedger.openEditDocumentModal(${d.id})">
                <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M11 4H4a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-7"></path><path d="M18.5 2.5a2.121 2.121 0 0 1 3 3L12 15l-4 1 1-4 9.5-9.5z"></path></svg>
              </button>
              <button type="button" class="btn btn-secondary" style="padding:4px 8px; font-size:0.75rem; color:var(--color-danger);" title="Delete" onclick="FleetLedger.deleteDocument(${d.id})">
                <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><polyline points="3 6 5 6 21 6"></polyline><path d="M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6m3 0V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2"></path></svg>
              </button>
            </div>
          `;

          return `
          <tr>
            <td>
              <div style="display:flex; align-items:center; gap:8px; flex-wrap:wrap;">
                <a href="javascript:void(0)" onclick="FleetLedger.viewDocumentDetails(${d.id})" style="font-weight:600; color:var(--text-primary); text-decoration:none;" title="View document details" onmouseover="this.style.textDecoration='underline'" onmouseout="this.style.textDecoration='none'">${d.documentType}</a>
                ${scanLink}
              </div>
              ${d.notes ? `<div style="font-size:0.75rem; color:var(--text-muted); margin-top:2px; max-width:260px; white-space:nowrap; overflow:hidden; text-overflow:ellipsis;">${d.notes}</div>` : ''}
            </td>
            <td><code>${d.documentNumber || '—'}</code></td>
            <td>
              <div style="display:flex; align-items:center; gap:8px; flex-wrap:wrap;">
                <strong style="color:var(--text-primary); font-size:0.85rem;">${d.expiryDate ? d.expiryDate.substring(0, 10) : '—'}</strong>
                ${statusBadge}
              </div>
            </td>
            <td style="text-align:right;">${actionButtons}</td>
          </tr>
        `}).join('');
      } else {
        docTbody.innerHTML = `<tr><td colspan="4" style="text-align:center; padding:24px; color:var(--text-muted);">
          No documents match your filter "${filter}" ${search ? `and query "${search}"` : ''}.
          <div style="margin-top:8px;">
            <button type="button" class="btn btn-secondary" style="font-size:0.8rem; padding:4px 10px;" onclick="FleetLedger.filterVehicleDocuments('all'); document.getElementById('vd-doc-search-input').value='';">Reset Filters</button>
          </div>
        </td></tr>`;
      }
    },

    openAddDocumentForCurrentVehicleWithPreset: function (docType, presetNotes = '') {
      if (this.currentVehicleDetailId) {
        this.openAddDocumentModal(this.currentVehicleDetailId, docType, presetNotes);
      } else {
        this.openAddDocumentModal(null, docType, presetNotes);
      }
    },

    renewDocument: function (docId) {
      const docs = this.currentVehicleDocumentsData || [];
      const doc = docs.find(d => d.id === docId);
      if (doc) {
        const renewalNotes = `Renewal of certificate ${doc.documentNumber || doc.documentType} (Exp: ${doc.expiryDate ? doc.expiryDate.substring(0, 10) : '-'})`;
        this.openAddDocumentModal(doc.vehicleId || this.currentVehicleDetailId, doc.documentType, renewalNotes);
      } else {
        this.openAddDocumentForCurrentVehicle();
      }
    },

    openAddDocumentForCurrentVehicle: function () {
      if (this.currentVehicleDetailId) {
        this.openAddDocumentModal(this.currentVehicleDetailId);
      } else {
        this.openAddDocumentModal();
      }
    },

    closeAddDocumentModal: function () {
      this.closeModal('modal-add-document');
      this._lockedVehicleId = null;
      const vSelect = document.getElementById('doc-add-vehicle');
      if (vSelect) {
        vSelect.disabled = false;
        vSelect.style.cursor = '';
        vSelect.style.backgroundColor = '';
        vSelect.style.opacity = '';
      }
      const badge = document.getElementById('doc-add-vehicle-locked-badge');
      if (badge) badge.style.display = 'none';
      const hint = document.getElementById('doc-add-vehicle-locked-hint');
      if (hint) hint.style.display = 'none';
      const lockedInput = document.getElementById('doc-add-vehicle-locked-id');
      if (lockedInput) lockedInput.value = '';
    },

    _lockedVehicleId: null,

    openAddDocumentModal: async function (preselectedVehicleId = null, presetType = null, presetNotes = null) {
      const errEl = document.getElementById('doc-add-error');
      if (errEl) errEl.style.display = 'none';

      this._lockedVehicleId = preselectedVehicleId ? parseInt(preselectedVehicleId) : null;

      const vSelect = document.getElementById('doc-add-vehicle');
      const lockedBadge = document.getElementById('doc-add-vehicle-locked-badge');
      const lockedHint = document.getElementById('doc-add-vehicle-locked-hint');
      const lockedInput = document.getElementById('doc-add-vehicle-locked-id');

      if (lockedInput) {
        lockedInput.value = this._lockedVehicleId || '';
      }

      if (vSelect) {
        if (this._lockedVehicleId) {
          vSelect.disabled = true;
          vSelect.style.cursor = 'not-allowed';
          vSelect.style.backgroundColor = 'var(--bg-hover)';
          vSelect.style.opacity = '0.9';
          if (lockedBadge) lockedBadge.style.display = 'inline-block';
          if (lockedHint) lockedHint.style.display = 'block';
        } else {
          vSelect.disabled = false;
          vSelect.style.cursor = '';
          vSelect.style.backgroundColor = '';
          vSelect.style.opacity = '';
          if (lockedBadge) lockedBadge.style.display = 'none';
          if (lockedHint) lockedHint.style.display = 'none';
        }

        vSelect.innerHTML = '<option value="">Select vehicle...</option>';
        try {
          const res = await fetch('/api/vehicles');
          if (res.ok) {
            const vehicles = await res.json();
            vehicles.forEach(v => {
              const opt = document.createElement('option');
              opt.value = v.id;
              opt.textContent = `${v.registrationNumber} - ${v.make} ${v.model || ''}`;
              vSelect.appendChild(opt);
            });
            if (this._lockedVehicleId) {
              vSelect.value = this._lockedVehicleId;
              vSelect.disabled = true;
            }
          }
        } catch (e) {
          console.error('Failed to load vehicles for document modal:', e);
        }
      }

      // Populate document types dynamically from lookup items
      try {
        const typeRes = await fetch('/api/lookups/VehicleDocumentType?activeOnly=true');
        if (typeRes.ok) {
          const docTypes = await typeRes.json();
          const typeEl = document.getElementById('doc-add-type');
          if (typeEl && docTypes && docTypes.length > 0) {
            typeEl.innerHTML = '<option value="" disabled selected>-- Select Document Category --</option>' +
              docTypes.map(d => `<option value="${d.code}">${d.displayName}</option>`).join('');
          }
        }
      } catch (e) {
        console.error('Failed to load vehicle document types:', e);
      }

      // Preset type or default to empty placeholder
      const typeEl = document.getElementById('doc-add-type');
      if (typeEl) {
        typeEl.value = presetType || '';
      }

      // Default dates: today and 1 year ahead
      const today = new Date().toISOString().substring(0, 10);
      const nextYear = new Date();
      nextYear.setFullYear(nextYear.getFullYear() + 1);
      const nextYearStr = nextYear.toISOString().substring(0, 10);

      const issueEl = document.getElementById('doc-add-issue-date');
      if (issueEl) issueEl.value = today;
      const expEl = document.getElementById('doc-add-expiry-date');
      if (expEl) expEl.value = nextYearStr;

      const numEl = document.getElementById('doc-add-number');
      if (numEl) numEl.value = '';
      const notesEl = document.getElementById('doc-add-notes');
      if (notesEl) notesEl.value = presetNotes || '';
      const fileEl = document.getElementById('doc-add-file');
      if (fileEl) fileEl.value = '';

      this.openModal('modal-add-document');
    },

    saveNewDocument: async function (e) {
      e.preventDefault();
      const errEl = document.getElementById('doc-add-error');
      if (errEl) errEl.style.display = 'none';

      const lockedVal = this._lockedVehicleId || parseInt(document.getElementById('doc-add-vehicle-locked-id')?.value);
      const selectedVal = parseInt(document.getElementById('doc-add-vehicle')?.value);
      const vehId = lockedVal || selectedVal;

      const docType = document.getElementById('doc-add-type')?.value;
      const docNum = document.getElementById('doc-add-number')?.value.trim();
      const issueDate = document.getElementById('doc-add-issue-date')?.value;
      const expiryDate = document.getElementById('doc-add-expiry-date')?.value;
      const notes = document.getElementById('doc-add-notes')?.value.trim();
      const fileInput = document.getElementById('doc-add-file');

      if (!vehId) {
        if (errEl) { errEl.textContent = 'Please select a vehicle.'; errEl.style.display = 'block'; }
        return;
      }
      if (!docType) {
        if (errEl) { errEl.textContent = 'Please select a document category.'; errEl.style.display = 'block'; }
        document.getElementById('doc-add-type')?.focus();
        return;
      }
      if (new Date(expiryDate) <= new Date(issueDate)) {
        if (errEl) { errEl.textContent = 'Expiry date must be after issue date.'; errEl.style.display = 'block'; }
        return;
      }

      const btn = document.getElementById('btn-save-add-doc');
      const originalText = btn ? btn.innerHTML : 'Save Document';
      if (btn) { btn.disabled = true; btn.innerHTML = 'Saving...'; }

      try {
        const payload = {
          vehicleId: vehId,
          documentType: docType,
          documentNumber: docNum,
          issueDate: new Date(issueDate).toISOString(),
          expiryDate: new Date(expiryDate).toISOString(),
          cost: null,
          notes: notes || null
        };

        const res = await fetch('/api/documents', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload)
        });

        if (!res.ok) {
          const errData = await res.json().catch(() => ({}));
          throw new Error(errData.message || 'Failed to save document.');
        }

        const newDoc = await res.json();

        // If file selected, upload attachment
        if (fileInput && fileInput.files && fileInput.files[0] && newDoc && newDoc.id) {
          const formData = new FormData();
          formData.append('file', fileInput.files[0]);
          await fetch(`/api/documents/${newDoc.id}/file`, {
            method: 'POST',
            body: formData
          });
        }

        this.closeModals();
        this._lockedVehicleId = null;
        const vSelect = document.getElementById('doc-add-vehicle');
        if (vSelect) {
          vSelect.disabled = false;
          vSelect.style.cursor = '';
          vSelect.style.backgroundColor = '';
          vSelect.style.opacity = '';
        }
        if (this.currentVehicleDetailId && this.currentVehicleDetailId === vehId) {
          await this.viewVehicleDetails(this.currentVehicleDetailId, 'documents');
        }
        this.loadDashboard(null, { silent: true, force: true });
      } catch (err) {
        if (errEl) {
          errEl.textContent = err.message;
          errEl.style.display = 'block';
        } else {
          alert(err.message);
        }
      } finally {
        if (btn) { btn.disabled = false; btn.innerHTML = originalText; }
      }
    },

    openDeleteDocumentModal: function (id) {
      const doc = (this._cachedDocuments || []).find(d => d.id === id);
      const textEl = document.getElementById('doc-delete-confirm-text');
      if (textEl) {
        if (doc) {
          textEl.innerHTML = `Are you sure you want to delete <strong>${doc.documentType}</strong> (Cert: <code>${doc.documentNumber || 'N/A'}</code>) for vehicle <strong>${doc.registrationNumber || 'N/A'}</strong>?`;
        } else {
          textEl.textContent = 'Are you sure you want to delete this compliance certificate?';
        }
      }

      const confirmBtn = document.getElementById('btn-confirm-delete-doc');
      if (confirmBtn) {
        confirmBtn.onclick = () => this.confirmDeleteDocument(id);
      }

      this.openModal('modal-document-delete-confirm');
    },

    confirmDeleteDocument: async function (id) {
      const btn = document.getElementById('btn-confirm-delete-doc');
      if (btn) { btn.disabled = true; btn.textContent = 'Deleting...'; }

      try {
        const res = await fetch(`/api/documents/${id}`, { method: 'DELETE' });
        if (!res.ok) {
          const errData = await res.json().catch(() => ({}));
          throw new Error(errData.message || 'Failed to delete document.');
        }

        this.closeModals();
        this.showToast('Document Deleted', 'Compliance document was deleted successfully.', 'warning');
        if (this.currentVehicleDetailId) {
          await this.viewVehicleDetails(this.currentVehicleDetailId, 'documents');
        }
        this.loadDashboard(null, { silent: true, force: true });
      } catch (err) {
        alert(err.message || 'Failed to delete document.');
      } finally {
        if (btn) { btn.disabled = false; btn.textContent = 'Delete Document'; }
      }
    },

    deleteDocument: function (id) {
      this.openDeleteDocumentModal(id);
    },

    previewDocument: function (filePath, docType, vehicleReg) {
      const titleEl = document.getElementById('doc-preview-title');
      const subEl = document.getElementById('doc-preview-subtitle');
      const dlLink = document.getElementById('doc-preview-download-link');
      const bodyEl = document.getElementById('doc-preview-body');

      if (titleEl) titleEl.textContent = `${docType} Attachment`;
      if (subEl) subEl.textContent = `Vehicle: ${vehicleReg}`;
      if (dlLink) {
        dlLink.href = filePath;
      }

      if (bodyEl) {
        const isPdf = filePath.toLowerCase().endsWith('.pdf');
        if (isPdf) {
          bodyEl.innerHTML = `<iframe src="${filePath}" style="width:100%; height:550px; border:none; border-radius:6px; background:#fff;"></iframe>`;
        } else {
          bodyEl.innerHTML = `<img src="${filePath}" alt="Document scan" style="max-width:100%; max-height:550px; object-fit:contain; border-radius:6px; box-shadow:0 4px 16px rgba(0,0,0,0.4);">`;
        }
      }

      this.openModal('modal-document-preview');
    },

    viewDocumentDetails: async function (id) {
      try {
        const res = await fetch(`/api/documents/${id}`);
        if (!res.ok) throw new Error('Document not found');
        const doc = await res.json();

        const reg = doc.registrationNumber || 'N/A';
        const docType = doc.documentType || 'General';
        const docNum = doc.documentNumber || '-';
        const issue = doc.issueDate ? doc.issueDate.substring(0, 10) : '-';
        const expiry = doc.expiryDate ? doc.expiryDate.substring(0, 10) : '-';
        const days = doc.daysRemaining !== undefined ? doc.daysRemaining : 0;

        let badgeClass = 'badge-success';
        let badgeText = `${days} Days Left`;
        let urgencyText = '<span style="color:var(--color-success); font-weight:600;">Compliant (Valid)</span>';
        if (days < 0) {
          badgeClass = 'badge-danger';
          badgeText = `Expired (${Math.abs(days)}d ago)`;
          urgencyText = '<span style="color:var(--color-danger); font-weight:600;">Immediate Action: Expired</span>';
        } else if (days <= 7) {
          badgeClass = 'badge-danger';
          badgeText = `Critical: ${days}d left`;
          urgencyText = '<span style="color:var(--color-danger); font-weight:600;">Urgent: Expires in less than 7 days</span>';
        } else if (days <= 30) {
          badgeClass = 'badge-warning';
          badgeText = `Expiring Soon: ${days}d left`;
          urgencyText = '<span style="color:var(--color-warning); font-weight:600;">Warning: Renewal recommended within 30 days</span>';
        }

        const titleEl = document.getElementById('doc-view-title');
        if (titleEl) titleEl.textContent = `${docType} Details`;

        const badgeEl = document.getElementById('doc-view-status-badge');
        if (badgeEl) {
          badgeEl.className = `badge ${badgeClass}`;
          badgeEl.textContent = badgeText;
        }

        const subEl = document.getElementById('doc-view-subtitle');
        if (subEl) subEl.textContent = `Certificate #${docNum} • Registered to ${reg}`;

        const vEl = document.getElementById('doc-view-vehicle');
        if (vEl) vEl.textContent = reg;

        const catEl = document.getElementById('doc-view-category');
        if (catEl) catEl.textContent = docType;

        const numEl = document.getElementById('doc-view-cert-num');
        if (numEl) numEl.textContent = docNum;

        const daysEl = document.getElementById('doc-view-days-left');
        if (daysEl) {
          daysEl.textContent = `${days} Days`;
          daysEl.style.color = days < 0 ? 'var(--color-danger)' : (days <= 30 ? 'var(--color-warning)' : 'var(--color-success)');
        }

        const issEl = document.getElementById('doc-view-issue-date');
        if (issEl) issEl.textContent = issue;

        const expEl = document.getElementById('doc-view-expiry-date');
        if (expEl) expEl.textContent = expiry;

        const statEl = document.getElementById('doc-view-validity-status');
        if (statEl) statEl.innerHTML = urgencyText;

        const linkEl = document.getElementById('doc-view-veh-link');
        if (linkEl) {
          linkEl.innerHTML = `<button type="button" class="btn btn-secondary" style="padding:4px 10px; font-size:0.78rem;" onclick="FleetLedger.viewVehicleDetails(${doc.vehicleId}, 'documents')">View Vehicle Documents &rarr;</button>`;
        }

        const notesEl = document.getElementById('doc-view-notes');
        if (notesEl) {
          notesEl.textContent = doc.notes || 'No additional notes or terms recorded.';
        }

        // Render attachment preview box
        const attachArea = document.getElementById('doc-view-attachment-area');
        if (attachArea) {
          if (doc.filePath) {
            const isPdf = doc.filePath.toLowerCase().endsWith('.pdf');
            attachArea.innerHTML = `
              <div style="width:100%; display:flex; flex-direction:column; align-items:center; gap:10px;">
                <div style="width:54px; height:54px; border-radius:12px; background:rgba(99,102,241,0.15); color:var(--color-primary); display:flex; align-items:center; justify-content:center;">
                  ${isPdf ?
                '<svg width="28" height="28" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"></path><polyline points="14 2 14 8 20 8"></polyline><line x1="16" y1="13" x2="8" y2="13"></line><line x1="16" y1="17" x2="8" y2="17"></line><polyline points="10 9 9 9 8 9"></polyline></svg>' :
                '<svg width="28" height="28" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><rect x="3" y="3" width="18" height="18" rx="2" ry="2"></rect><circle cx="8.5" cy="8.5" r="1.5"></circle><polyline points="21 15 16 10 5 21"></polyline></svg>'
              }
                </div>
                <div>
                  <strong style="display:block; font-size:0.9rem; color:var(--text-primary); margin-bottom:2px;">Scan Attached</strong>
                  <span style="font-size:0.8rem; color:var(--text-muted);">${isPdf ? 'Portable Document Format (PDF)' : 'Image Scan (JPG/PNG)'}</span>
                </div>
                <div style="display:flex; gap:8px; margin-top:6px;">
                  <button type="button" class="btn btn-primary" style="padding:5px 12px; font-size:0.85rem;" onclick="FleetLedger.previewDocument('${doc.filePath}', '${docType}', '${reg}')">
                    Preview Scan
                  </button>
                  <a href="${doc.filePath}" target="_blank" download class="btn btn-secondary" style="padding:5px 12px; font-size:0.85rem;">
                    Download
                  </a>
                </div>
              </div>
            `;
          } else {
            attachArea.innerHTML = `
              <div style="color:var(--text-muted); font-size:0.9rem;">
                <svg width="32" height="32" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5" style="margin-bottom:8px; opacity:0.6;"><rect x="3" y="3" width="18" height="18" rx="2" ry="2"></rect><line x1="9" y1="9" x2="15" y2="15"></line><line x1="15" y1="9" x2="9" y2="15"></line></svg>
                <p style="margin:0 0 10px 0;">No physical certificate scan attached.</p>
                <button type="button" class="btn btn-secondary" style="padding:4px 10px; font-size:0.8rem;" onclick="FleetLedger.openEditDocumentModal(${doc.id})">
                  + Attach File Scan
                </button>
              </div>
            `;
          }
        }

        // Hook up footer action buttons
        const editBtn = document.getElementById('btn-doc-view-edit');
        if (editBtn) {
          editBtn.onclick = () => {
            this.openEditDocumentModal(doc.id);
          };
        }

        const delBtn = document.getElementById('btn-doc-view-delete');
        if (delBtn) {
          delBtn.onclick = () => {
            this.openDeleteDocumentModal(doc.id);
          };
        }

        this.openModal('modal-document-details');
      } catch (err) {
        alert(err.message || 'Failed to open document details.');
      }
    },

    // ==========================================
    // 25. Universal Reversal & Void Engine
    // ==========================================
    _reversalDebounceTimer: null,

    openReversalModal: function (entityType, entityId, meta) {
      meta = meta || {};
      const typeEl = document.getElementById('reversal-entity-type');
      const idEl = document.getElementById('reversal-entity-id');
      const actionEl = document.getElementById('reversal-action-type');
      const keyEl = document.getElementById('reversal-idempotency-key');
      const opTitleEl = document.getElementById('reversal-op-title');
      const opSubEl = document.getElementById('reversal-op-subtitle');
      const bannerHeadingEl = document.getElementById('reversal-banner-heading');
      const bannerTextEl = document.getElementById('reversal-banner-text');
      const amountLabelEl = document.getElementById('reversal-amount-label');
      const amountHintEl = document.getElementById('reversal-amount-hint');
      const amountInput = document.getElementById('reversal-amount');
      const reasonCategoryEl = document.getElementById('reversal-reason-category');
      const reasonDescEl = document.getElementById('reversal-reason-desc');
      const submitBtnText = document.getElementById('btn-submit-reversal-text');

      if (!typeEl || !idEl) return;

      typeEl.value = entityType;
      idEl.value = entityId;
      keyEl.value = 'rev_' + Date.now() + '_' + Math.random().toString(36).substring(2, 9);
      if (reasonDescEl) reasonDescEl.value = '';

      document.getElementById('reversal-display-ref').textContent = meta.ref || `#${entityId}`;
      document.getElementById('reversal-display-entity').textContent = meta.entity || '-';
      document.getElementById('reversal-display-orig-amount').textContent = this.fmtMoney(meta.amount || 0);
      document.getElementById('reversal-display-eligible-amount').textContent = this.fmtMoney(meta.eligibleAmount != null ? meta.eligibleAmount : meta.amount || 0);

      const defaultAmount = meta.eligibleAmount != null ? meta.eligibleAmount : (meta.amount || 0);
      if (amountInput) {
        amountInput.value = defaultAmount > 0 ? defaultAmount : '';
        amountInput.max = defaultAmount > 0 ? defaultAmount : '';
      }

      // Configure contextual copy and guidance based on operation type
      if (entityType === 'PaymentAllocation') {
        actionEl.value = 'Reversal';
        opTitleEl.textContent = 'Reverse Payment Allocation';
        opSubEl.textContent = 'Release payment funds from this vehicle shift without canceling the bank receipt';
        bannerHeadingEl.textContent = 'Rule A: Allocation Reversal (Preserves Bank Receipt)';
        bannerTextEl.textContent = 'Reversing an allocation restores payment funds to unallocated balance and recalculates vehicle remittance arrears, but NEVER reverses the underlying cash or bank receipt.';
        amountLabelEl.textContent = 'Amount to Reverse (KES)';
        amountHintEl.textContent = 'Full or partial allocation amount';
        amountInput.readOnly = false;
        if (reasonCategoryEl) reasonCategoryEl.value = 'EnteredInError';
        if (submitBtnText) submitBtnText.textContent = 'Confirm Allocation Reversal';
      } else if (entityType === 'Payment') {
        actionEl.value = 'Reversal';
        opTitleEl.textContent = 'Reverse Payment Receipt';
        opSubEl.textContent = 'Neutralize payment receipt and cascade reversals to dependent allocations';
        bannerHeadingEl.textContent = 'Rule B: Payment Reversal (Cascades to Allocations)';
        bannerTextEl.textContent = 'Reversing a payment neutralizes the payment receipt, cascades reversals to active allocations, recalculates vehicle deficits, and creates a compensating debit.';
        amountLabelEl.textContent = 'Payment Amount to Reverse (KES)';
        amountHintEl.textContent = 'Full or partial amount';
        amountInput.readOnly = false;
        if (reasonCategoryEl) reasonCategoryEl.value = 'BankReversalOrRecall';
        if (submitBtnText) submitBtnText.textContent = 'Confirm Payment Reversal';
      } else if (entityType === 'BankTransaction') {
        actionEl.value = 'Reversal';
        opTitleEl.textContent = 'Reverse Bank Transaction';
        opSubEl.textContent = 'Neutralize incoming bank credit via a compensating debit transaction';
        bannerHeadingEl.textContent = 'Bank Statement Reversal Notice';
        bannerTextEl.textContent = 'A compensating debit bank transaction will be created to balance the ledger. Reversal audit history is preserved.';
        amountLabelEl.textContent = 'Transaction Amount (KES)';
        amountHintEl.textContent = 'Full amount';
        amountInput.readOnly = true;
        if (reasonCategoryEl) reasonCategoryEl.value = 'BankReversalOrRecall';
        if (submitBtnText) submitBtnText.textContent = 'Confirm Bank Reversal';
      } else if (entityType === 'Expense' || entityType === 'SupplierRefund') {
        typeEl.value = 'Expense';
        actionEl.value = 'Reversal';
        opTitleEl.textContent = 'Reverse Operating Expense';
        opSubEl.textContent = 'Reverse full or partial expense amount while safely preserving maintenance records';
        bannerHeadingEl.textContent = 'Expense Reversal (Full or Partial)';
        bannerTextEl.textContent = 'Leave the full amount to completely reverse an expense entered in error, or enter a smaller amount for a partial vendor return. Maintenance history is always preserved.';
        amountLabelEl.textContent = 'Expense Amount to Reverse (KES)';
        amountHintEl.textContent = 'Full or partial amount';
        amountInput.readOnly = false;
        if (reasonCategoryEl) reasonCategoryEl.value = 'EnteredInError';
        if (submitBtnText) submitBtnText.textContent = 'Confirm Expense Reversal';
      }

      this.openModal('modal-reversal-confirm');
      this.fetchReversalPreview();
    },

    onReversalAmountChange: function () {
      clearTimeout(this._reversalDebounceTimer);
      this._reversalDebounceTimer = setTimeout(() => {
        this.fetchReversalPreview();
      }, 350);
    },

    fetchReversalPreview: async function () {
      const type = document.getElementById('reversal-entity-type')?.value;
      const idStr = document.getElementById('reversal-entity-id')?.value;
      const amountStr = document.getElementById('reversal-amount')?.value;
      const statusBadge = document.getElementById('reversal-preview-status');
      const summaryEl = document.getElementById('reversal-preview-summary');
      const detailsEl = document.getElementById('reversal-preview-details');
      const errorsEl = document.getElementById('reversal-preview-errors');
      const submitBtn = document.getElementById('btn-submit-reversal');

      if (!type || !idStr) return;

      const entityId = parseInt(idStr, 10);
      const amount = amountStr ? parseFloat(amountStr) : null;

      if (statusBadge) {
        statusBadge.className = 'badge badge-secondary';
        statusBadge.textContent = 'Calculating...';
      }
      if (summaryEl) summaryEl.textContent = 'Projecting financial impact on ledger...';
      if (detailsEl) detailsEl.textContent = '';
      if (errorsEl) {
        errorsEl.style.display = 'none';
        errorsEl.textContent = '';
      }

      try {
        const res = await fetch('/api/reversals/preview', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ entityType: type, entityId: entityId, amount: amount })
        });

        if (!res.ok) {
          const errData = await res.json().catch(() => ({}));
          const errMsg = errData.message || 'Validation error calculating preview.';
          if (statusBadge) {
            statusBadge.className = 'badge badge-warning';
            statusBadge.textContent = 'Cannot Execute';
          }
          if (summaryEl) summaryEl.textContent = 'Operation cannot be performed.';
          if (errorsEl) {
            errorsEl.style.display = 'block';
            errorsEl.textContent = '⚠️ ' + errMsg;
          }
          if (submitBtn) submitBtn.disabled = true;
          return;
        }

        const data = await res.json();

        if (data.canExecute) {
          if (statusBadge) {
            statusBadge.className = 'badge badge-success';
            statusBadge.textContent = 'Ready to Execute';
          }
          if (summaryEl) summaryEl.textContent = data.impactSummary || 'Ready to commit non-destructive reversal.';

          let metaHtml = '';
          if (data.affectedVehicleRegistrations && data.affectedVehicleRegistrations.length > 0) {
            metaHtml += `<div><strong>Affected Vehicles:</strong> ${data.affectedVehicleRegistrations.join(', ')}</div>`;
          }
          if (data.affectedRemittanceDates && data.affectedRemittanceDates.length > 0) {
            const dateStrs = data.affectedRemittanceDates.map(d => d.substring(0, 10));
            metaHtml += `<div><strong>Affected Dates:</strong> ${dateStrs.join(', ')}</div>`;
          }
          if (detailsEl) detailsEl.innerHTML = metaHtml;

          if (submitBtn) submitBtn.disabled = false;
        } else {
          if (statusBadge) {
            statusBadge.className = 'badge badge-warning';
            statusBadge.textContent = 'Validation Failed';
          }
          if (summaryEl) summaryEl.textContent = data.impactSummary || 'Reversal cannot proceed.';
          if (data.validationErrors && data.validationErrors.length > 0) {
            if (errorsEl) {
              errorsEl.style.display = 'block';
              errorsEl.innerHTML = data.validationErrors.map(e => `<div>⚠️ ${this.escapeHtml(e)}</div>`).join('');
            }
          }
          if (submitBtn) submitBtn.disabled = true;
        }
      } catch (err) {
        console.error('Reversal preview error:', err);
        if (statusBadge) {
          statusBadge.className = 'badge badge-warning';
          statusBadge.textContent = 'Network Error';
        }
        if (summaryEl) summaryEl.textContent = 'Could not calculate impact preview.';
        if (submitBtn) submitBtn.disabled = true;
      }
    },

    submitReversal: async function (e) {
      e.preventDefault();
      const entityType = document.getElementById('reversal-entity-type')?.value;
      const entityId = parseInt(document.getElementById('reversal-entity-id')?.value, 10);
      const actionType = document.getElementById('reversal-action-type')?.value || 'Reversal';
      const amountStr = document.getElementById('reversal-amount')?.value;
      const amount = amountStr ? parseFloat(amountStr) : null;
      const reasonCategory = document.getElementById('reversal-reason-category')?.value;
      const reasonDescription = document.getElementById('reversal-reason-desc')?.value?.trim();
      const idempotencyKey = document.getElementById('reversal-idempotency-key')?.value;
      const submitBtn = document.getElementById('btn-submit-reversal');
      const submitBtnText = document.getElementById('btn-submit-reversal-text');
      const errorsEl = document.getElementById('reversal-preview-errors');

      if (!reasonDescription) {
        alert('Please provide a mandatory reason description.');
        return;
      }

      if (submitBtn) {
        submitBtn.disabled = true;
        if (submitBtnText) submitBtnText.textContent = 'Processing Reversal...';
      }
      if (errorsEl) {
        errorsEl.style.display = 'none';
        errorsEl.textContent = '';
      }

      try {
        const payload = {
          entityType: entityType,
          entityId: entityId,
          actionType: actionType,
          amount: amount,
          reasonCategory: reasonCategory,
          reasonDescription: reasonDescription,
          idempotencyKey: idempotencyKey,
          initiatedBy: 'Owner'
        };

        const res = await fetch('/api/reversals/execute', {
          method: 'POST',
          headers: {
            'Content-Type': 'application/json',
            'Idempotency-Key': idempotencyKey
          },
          body: JSON.stringify(payload)
        });

        if (!res.ok) {
          const errData = await res.json().catch(() => ({}));
          const errMsg = errData.message || 'Failed to execute reversal.';
          if (errorsEl) {
            errorsEl.style.display = 'block';
            errorsEl.textContent = '⚠️ ' + errMsg;
          }
          alert('Reversal failed: ' + errMsg);
          return;
        }

        const result = await res.json();
        this.closeModals();
        alert(`Success! Reversal reference ${result.reversalReferenceNumber || ''} has been executed.\n\n${result.financialImpactSummary || ''}`);

        // Refresh views
        if (entityType === 'PaymentAllocation') {
          if (typeof this.loadAllocations === 'function') this.loadAllocations();
          if (typeof this.loadRemittances === 'function') this.loadRemittances();
          if (this._currentRemittanceDetail && typeof this.openRemittanceDetail === 'function') {
            this.openRemittanceDetail(this._currentRemittanceDetail.id);
          }
        } else if (entityType === 'Payment' || entityType === 'BankTransaction') {
          if (typeof this.loadBankRecon === 'function') this.loadBankRecon();
          if (typeof this.loadAllocations === 'function') this.loadAllocations();
          if (typeof this.loadRemittances === 'function') this.loadRemittances();
        } else if (entityType === 'Expense' || entityType === 'SupplierRefund') {
          if (typeof this.loadExpenses === 'function') this.loadExpenses();
          if (typeof this.loadMaintenance === 'function') this.loadMaintenance();
          const vdView = document.getElementById('view-vehicle-details');
          if (this.currentVehicleDetailId && vdView && vdView.style.display !== 'none') {
            this.viewVehicleDetails(this.currentVehicleDetailId, this.currentVehicleActiveTab || 'expenses');
          }
        }
      } catch (err) {
        console.error('Error executing reversal:', err);
        alert('An unexpected network error occurred while executing the reversal.');
      } finally {
        if (submitBtn) {
          submitBtn.disabled = false;
          if (submitBtnText) submitBtnText.textContent = 'Confirm Reversal';
        }
      }
    },

    // Supplier Refunds Module Handlers
    _refundsPage: 1,
    _refundsPageSize: 20,
    _refundsDebounceTimer: null,

    debounceRefundsSearch: function () {
      clearTimeout(this._refundsDebounceTimer);
      this._refundsDebounceTimer = setTimeout(() => {
        this._refundsPage = 1;
        this.loadRefunds();
      }, 300);
    },

    clearRefundsFilters: function () {
      const sInput = document.getElementById('refunds-search-input');
      const dFrom = document.getElementById('refunds-date-from');
      const dTo = document.getElementById('refunds-date-to');
      if (sInput) sInput.value = '';
      if (dFrom) dFrom.value = '';
      if (dTo) dTo.value = '';
      this._refundsPage = 1;
      this.loadRefunds();
    },

    prevRefundsPage: function () {
      if (this._refundsPage > 1) {
        this._refundsPage--;
        this.loadRefunds();
      }
    },

    nextRefundsPage: function () {
      this._refundsPage++;
      this.loadRefunds();
    },

    loadRefunds: async function () {
      const tbody = document.getElementById('refunds-table-body');
      if (!tbody) return;

      const searchTerm = document.getElementById('refunds-search-input')?.value?.trim() || '';
      const fromDate = document.getElementById('refunds-date-from')?.value || '';
      const toDate = document.getElementById('refunds-date-to')?.value || '';

      const queryParams = new URLSearchParams({
        page: this._refundsPage.toString(),
        pageSize: this._refundsPageSize.toString(),
        includeAll: 'true'
      });
      if (searchTerm) queryParams.set('searchTerm', searchTerm);
      if (fromDate) queryParams.set('fromDate', fromDate);
      if (toDate) queryParams.set('toDate', toDate);

      tbody.innerHTML = '<tr><td colspan="11" style="text-align:center;">Loading financial reversals...</td></tr>';

      try {
        const [res, summaryRes] = await Promise.all([
          fetch(`/api/refunds?${queryParams.toString()}`),
          fetch(`/api/refunds/summary?fromDate=${encodeURIComponent(fromDate)}&toDate=${encodeURIComponent(toDate)}`)
        ]);

        if (summaryRes.ok) {
          const s = await summaryRes.json();
          const amtEl = document.getElementById('refunds-kpi-total-amount');
          const countEl = document.getElementById('refunds-kpi-count');
          const catEl = document.getElementById('refunds-kpi-top-category');
          if (amtEl) amtEl.textContent = this.fmtMoney(s.totalRefundedAmount || 0);
          if (countEl) countEl.textContent = (s.totalRefundCount || 0).toLocaleString();
          if (catEl) catEl.textContent = s.topRefundedCategory || '-';
        }

        if (!res.ok) {
          tbody.innerHTML = '<tr><td colspan="11" style="text-align:center; color:var(--color-danger);">Failed to load financial reversals.</td></tr>';
          return;
        }

        const data = await res.json();
        const items = data.items || [];

        // Update pagination bar
        const infoEl = document.getElementById('refunds-pagination-info');
        const prevBtn = document.getElementById('refunds-prev-btn');
        const nextBtn = document.getElementById('refunds-next-btn');
        if (infoEl) {
          const start = items.length > 0 ? (data.page - 1) * data.pageSize + 1 : 0;
          const end = Math.min(data.page * data.pageSize, data.totalCount);
          infoEl.textContent = `Showing ${start}–${end} of ${data.totalCount} records`;
        }
        if (prevBtn) prevBtn.disabled = data.page <= 1;
        if (nextBtn) nextBtn.disabled = data.page >= data.totalPages;

        if (items.length === 0) {
          tbody.innerHTML = '<tr><td colspan="11" style="text-align:center; color:var(--text-muted); padding:24px;">No financial reversals recorded for the selected criteria.</td></tr>';
          return;
        }

        tbody.innerHTML = items.map(item => {
          const dt = item.refundDate ? item.refundDate.substring(0, 10) : item.recordedAt.substring(0, 10);
          const statusBadge = item.status === 'Completed'
            ? '<span class="badge badge-success">Completed</span>'
            : (item.status === 'Pending' ? '<span class="badge badge-warning">Pending Approval</span>' : `<span class="badge badge-secondary">${item.status}</span>`);

          return `
            <tr>
              <td><strong>${dt}</strong></td>
              <td><code>${item.reversalReferenceNumber}</code></td>
              <td>
                <span style="font-weight:600; color:var(--text-primary);">
                  #${item.expenseId} - ${this.escapeHtml(item.expenseDescription || '')}
                </span>
              </td>
              <td><span class="badge badge-secondary">${this.escapeHtml(item.expenseCategory || 'Reversal')}</span></td>
              <td><strong>${this.escapeHtml(item.supplierName || '-')}</strong></td>
              <td class="num">${this.fmtMoney(item.originalExpenseAmount)}</td>
              <td class="num" style="color:#EF4444; font-weight:700;">-${this.fmtMoney(item.refundAmount)}</td>
              <td class="num">${this.fmtMoney(item.remainingEffectiveAmount)}</td>
              <td>${statusBadge}</td>
              <td style="max-width:220px; word-break:break-word;">${this.escapeHtml(item.reasonDescription || '-')}</td>
              <td><small>${this.escapeHtml(item.initiatedBy || 'Owner')}</small></td>
            </tr>
          `;
        }).join('');
      } catch (err) {
        console.error('Error loading reversals:', err);
        tbody.innerHTML = '<tr><td colspan="11" style="text-align:center; color:var(--color-danger);">Network error loading financial reversals.</td></tr>';
      }
    },

    // 24. Dynamic Fleet Lookups Management (Driver Docs, Shifts, Vehicle Docs, Expenses, Maintenance & Occurrences)
    _cachedLookups: {},
    _maintLookupFilter: 'all',

    setMaintenanceLookupFilter: function (filter) {
      this._maintLookupFilter = filter || 'all';
      document.querySelectorAll('#config-maint-filter-pills button[data-filter]').forEach(btn => {
        const active = btn.getAttribute('data-filter') === this._maintLookupFilter;
        btn.className = active ? 'btn btn-sm btn-primary' : 'btn btn-sm btn-secondary';
      });
      this._renderMergedMaintenanceOccurrenceRows();
    },

    loadMergedMaintenanceOccurrenceLookups: async function () {
      const tbody = document.getElementById('lookup-table-maintenance');
      if (!tbody) return;
      tbody.innerHTML = '<tr><td colspan="7" style="text-align:center; padding:18px; color:var(--text-muted);">Loading maintenance &amp; downtime types...</td></tr>';

      try {
        const [mRes, oRes] = await Promise.all([
          fetch('/api/lookups/MaintenanceType?activeOnly=false'),
          fetch('/api/lookups/VehicleOccurrenceType?activeOnly=false')
        ]);
        if (!mRes.ok || !oRes.ok) throw new Error('Failed to load maintenance & downtime lookup types');
        const [mItems, oItems] = await Promise.all([mRes.json(), oRes.json()]);
        this._cachedLookups.MaintenanceType = mItems || [];
        this._cachedLookups.VehicleOccurrenceType = oItems || [];
        this._renderMergedMaintenanceOccurrenceRows();
      } catch (err) {
        console.error('loadMergedMaintenanceOccurrenceLookups error:', err);
        tbody.innerHTML = `<tr><td colspan="7" style="text-align:center; padding:18px; color:var(--danger);">${this.escapeHtml(err.message)}</td></tr>`;
      }
    },

    _renderMergedMaintenanceOccurrenceRows: function () {
      const tbody = document.getElementById('lookup-table-maintenance');
      if (!tbody) return;

      const filter = this._maintLookupFilter || 'all';
      const maintRows = (this._cachedLookups.MaintenanceType || []).map(item => ({ ...item, _category: 'MaintenanceType' }));
      const occRows = (this._cachedLookups.VehicleOccurrenceType || []).map(item => ({ ...item, _category: 'VehicleOccurrenceType' }));

      let combined = [];
      if (filter === 'maintenance') combined = maintRows;
      else if (filter === 'occurrence') combined = occRows;
      else combined = [...maintRows, ...occRows];

      if (combined.length === 0) {
        tbody.innerHTML = '<tr><td colspan="7" style="text-align:center; padding:24px; color:var(--text-muted);">No types configured for this filter yet. Click "+ Add" above to create one.</td></tr>';
        return;
      }

      const canManage = this.hasAnyPermission(['fleet.manage', 'admin.settings']);
      tbody.innerHTML = combined.map(item => {
        const cat = item._category;
        const isOcc = cat === 'VehicleOccurrenceType';
        const catBadge = isOcc
          ? '<span class="badge" style="background:rgba(245,158,11,0.14); color:#b45309; border:1px solid rgba(245,158,11,0.35);">Off-Road / Occurrence</span>'
          : '<span class="badge" style="background:rgba(37,99,235,0.12); color:#1d4ed8; border:1px solid rgba(37,99,235,0.3);">Repair / Service</span>';

        let metaDisplay = '<span style="color:var(--text-muted);">-</span>';
        if (item.metadataJson) {
          try {
            const meta = JSON.parse(item.metadataJson);
            if (isOcc && (meta.exemptTarget !== undefined || meta.vehicleStatus)) {
              const statusTxt = meta.vehicleStatus || 'UnderMaintenance';
              const targetTxt = meta.exemptTarget ? 'Waives Daily Target' : 'Standard Target';
              metaDisplay = `<span class="badge">${this.escapeHtml(statusTxt)} · ${this.escapeHtml(targetTxt)}</span>`;
            } else if (!isOcc && meta.serviceIntervalKm !== undefined) {
              metaDisplay = Number(meta.serviceIntervalKm) > 0
                ? `<span class="badge">${Number(meta.serviceIntervalKm).toLocaleString()} km</span>`
                : '<span class="badge">On Demand</span>';
            }
          } catch { /* ignore malformed metadataJson */ }
        }
        const statusBadge = item.isActive
          ? '<span class="badge badge-success">Active</span>'
          : '<span class="badge badge-danger">Inactive</span>';

        return `
          <tr>
            <td><strong>${this.escapeHtml(item.displayName || '')}</strong></td>
            <td>${catBadge}</td>
            <td><code>${this.escapeHtml(item.code || '')}</code></td>
            <td>${this.escapeHtml(item.description || '-')}</td>
            <td>${metaDisplay}</td>
            <td>${statusBadge}</td>
            <td class="actions-cell">
              ${canManage ? `<button type="button" class="btn btn-sm btn-secondary" onclick="FleetLedger.openEditLookupModal('${cat}', ${item.id}, 'lookup-table-maintenance')">Edit</button>
              <button type="button" class="btn btn-sm btn-secondary" onclick="FleetLedger.toggleLookupStatus('${cat}', 'lookup-table-maintenance', ${item.id})">${item.isActive ? 'Disable' : 'Enable'}</button>
              <button type="button" class="btn btn-sm btn-danger" onclick="FleetLedger.deleteLookupItem('${cat}', 'lookup-table-maintenance', ${item.id})">Delete</button>` : '<span style="color:var(--text-muted); font-size:0.8rem;">View Only</span>'}
            </td>
          </tr>`;
      }).join('');
    },

    loadLookupsTable: async function (category, tbodyId) {
      const tbody = document.getElementById(tbodyId);
      if (!tbody) return;
      tbody.innerHTML = '<tr><td colspan="6" style="text-align:center; padding:18px; color:var(--text-muted);">Loading items...</td></tr>';

      try {
        const res = await fetch(`/api/lookups/${category}?activeOnly=false`);
        if (!res.ok) throw new Error('Failed to load lookup items');
        const items = await res.json();
        this._cachedLookups[category] = items;

        if (!items || items.length === 0) {
          tbody.innerHTML = '<tr><td colspan="6" style="text-align:center; padding:24px; color:var(--text-muted);">No items configured yet. Click "+ Add" above to create one.</td></tr>';
          return;
        }

        tbody.innerHTML = items.map(item => {
          let metaDisplay = '<span style="color:var(--text-muted);">-</span>';
          if (item.metadataJson) {
            try {
              const meta = JSON.parse(item.metadataJson);
              if (meta.exemptTarget !== undefined || meta.vehicleStatus) {
                const statusTxt = meta.vehicleStatus || 'UnderMaintenance';
                const targetTxt = meta.exemptTarget ? 'Waives Daily Target' : 'Standard Target';
                metaDisplay = `<span class="badge">${this.escapeHtml(statusTxt)} · ${this.escapeHtml(targetTxt)}</span>`;
              } else if (meta.targetRatioPercent !== undefined) {
                metaDisplay = `<span class="badge">${Number(meta.targetRatioPercent)}% Target</span>`;
              } else if (meta.tracksExpiry !== undefined || meta.alertLeadDays !== undefined) {
                metaDisplay = meta.tracksExpiry === false
                  ? '<span class="badge">No Expiry</span>'
                  : `<span class="badge">Alert ${Number(meta.alertLeadDays ?? 30)}d before</span>`;
              } else if (meta.costScope) {
                metaDisplay = `<span class="badge">${this.escapeHtml(meta.costScope)}</span>`;
              } else if (meta.serviceIntervalKm !== undefined) {
                metaDisplay = Number(meta.serviceIntervalKm) > 0
                  ? `<span class="badge">${Number(meta.serviceIntervalKm).toLocaleString()} km</span>`
                  : '<span class="badge">On Demand</span>';
              }
            } catch { /* ignore malformed metadataJson */ }
          }
          const statusBadge = item.isActive
            ? '<span class="badge badge-success">Active</span>'
            : '<span class="badge badge-danger">Inactive</span>';
          return `
            <tr>
              <td><strong>${this.escapeHtml(item.displayName || '')}</strong></td>
              <td><code>${this.escapeHtml(item.code || '')}</code></td>
              <td>${this.escapeHtml(item.description || '-')}</td>
              <td>${metaDisplay}</td>
              <td>${statusBadge}</td>
              <td class="actions-cell">
                ${this.hasAnyPermission(['fleet.manage', 'admin.settings']) ? `<button type="button" class="btn btn-sm btn-secondary" onclick="FleetLedger.openEditLookupModal('${this.escapeHtml(category)}', ${item.id}, '${this.escapeHtml(tbodyId)}')">Edit</button>
                <button type="button" class="btn btn-sm btn-secondary" onclick="FleetLedger.toggleLookupStatus('${this.escapeHtml(category)}', '${this.escapeHtml(tbodyId)}', ${item.id})">${item.isActive ? 'Disable' : 'Enable'}</button>
                <button type="button" class="btn btn-sm btn-danger" onclick="FleetLedger.deleteLookupItem('${this.escapeHtml(category)}', '${this.escapeHtml(tbodyId)}', ${item.id})">Delete</button>` : '<span style="color:var(--text-muted); font-size:0.8rem;">View Only</span>'}
              </td>
            </tr>`;
        }).join('');
      } catch (err) {
        console.error('loadLookupsTable error:', err);
        tbody.innerHTML = `<tr><td colspan="6" style="text-align:center; padding:18px; color:var(--danger);">${this.escapeHtml(err.message)}</td></tr>`;
      }
    },

    _toggleLookupMetaSection: function (category) {
      const map = {
        ShiftType: 'lookup-meta-shift',
        DriverDocumentType: 'lookup-meta-driver-doc',
        VehicleDocumentType: 'lookup-meta-vehicle-doc',
        VehicleOccurrenceType: 'lookup-meta-occurrence',
        ExpenseCategory: 'lookup-meta-expense',
        MaintenanceType: 'lookup-meta-maintenance'
      };
      Object.values(map).forEach(id => {
        const el = document.getElementById(id);
        if (el) el.style.display = 'none';
      });
      const target = map[category];
      if (target) {
        const el = document.getElementById(target);
        if (el) el.style.display = '';
      }
    },

    openAddLookupModal: function (category, title) {
      const form = document.getElementById('form-lookup-item');
      if (form) form.reset();
      const idEl = document.getElementById('lookup-item-id');
      const catEl = document.getElementById('lookup-item-category');
      const titleEl = document.getElementById('modal-lookup-title');
      const activeEl = document.getElementById('lookup-item-active');
      if (idEl) idEl.value = '';
      if (catEl) catEl.value = category;
      if (titleEl) titleEl.textContent = `Add ${title || category}`;
      if (activeEl) activeEl.checked = true;
      this._toggleLookupMetaSection(category);
      this.openModal('modal-lookup-item');
    },

    openEditLookupModal: function (category, id) {
      const items = this._cachedLookups[category] || [];
      const item = items.find(x => x.id === id);
      if (!item) return;

      const idEl = document.getElementById('lookup-item-id');
      const catEl = document.getElementById('lookup-item-category');
      const titleEl = document.getElementById('modal-lookup-title');
      const nameEl = document.getElementById('lookup-item-name');
      const codeEl = document.getElementById('lookup-item-code');
      const descEl = document.getElementById('lookup-item-desc');
      const sortEl = document.getElementById('lookup-item-sort');
      const activeEl = document.getElementById('lookup-item-active');

      if (idEl) idEl.value = String(item.id);
      if (catEl) catEl.value = category;
      if (titleEl) titleEl.textContent = `Edit ${item.displayName || category}`;
      if (nameEl) nameEl.value = item.displayName || '';
      if (codeEl) codeEl.value = item.code || '';
      if (descEl) descEl.value = item.description || '';
      if (sortEl) sortEl.value = String(item.sortOrder ?? 0);
      if (activeEl) activeEl.checked = item.isActive !== false;

      this._toggleLookupMetaSection(category);
      try {
        const meta = item.metadataJson ? JSON.parse(item.metadataJson) : {};
        if (category === 'ShiftType') {
          const el = document.getElementById('lookup-shift-target-pct');
          if (el && meta.targetRatioPercent !== undefined) el.value = String(meta.targetRatioPercent);
        } else if (category === 'DriverDocumentType') {
          const expEl = document.getElementById('lookup-driver-doc-expiry');
          const leadEl = document.getElementById('lookup-driver-doc-lead');
          if (expEl) expEl.checked = meta.tracksExpiry !== false;
          if (leadEl && meta.alertLeadDays !== undefined) leadEl.value = String(meta.alertLeadDays);
        } else if (category === 'VehicleDocumentType') {
          const leadEl = document.getElementById('lookup-vehicle-doc-lead');
          if (leadEl && meta.alertLeadDays !== undefined) leadEl.value = String(meta.alertLeadDays);
        } else if (category === 'VehicleOccurrenceType') {
          const stEl = document.getElementById('lookup-occurrence-status');
          const exEl = document.getElementById('lookup-occurrence-exempt');
          if (stEl && meta.vehicleStatus) stEl.value = meta.vehicleStatus;
          if (exEl && meta.exemptTarget !== undefined) exEl.value = String(!!meta.exemptTarget);
        } else if (category === 'ExpenseCategory') {
          const scEl = document.getElementById('lookup-expense-scope');
          if (scEl && meta.costScope) scEl.value = meta.costScope;
        } else if (category === 'MaintenanceType') {
          const kmEl = document.getElementById('lookup-maintenance-km');
          if (kmEl && meta.serviceIntervalKm !== undefined) kmEl.value = String(meta.serviceIntervalKm);
        }
      } catch { /* ignore malformed metadataJson */ }

      this.openModal('modal-lookup-item');
    },

    _lookupTbodyForCategory: function (category) {
      const map = {
        DriverDocumentType: 'lookup-table-driver-docs',
        ShiftType: 'lookup-table-shifts',
        VehicleDocumentType: 'lookup-table-vehicle-docs',
        VehicleOccurrenceType: 'lookup-table-vehicle-occurrences',
        ExpenseCategory: 'lookup-table-expenses',
        MaintenanceType: 'lookup-table-maintenance'
      };
      return map[category];
    },

    saveLookupItem: async function (e) {
      e.preventDefault();
      const id = Number(document.getElementById('lookup-item-id')?.value || 0);
      const category = document.getElementById('lookup-item-category')?.value || '';
      const displayName = document.getElementById('lookup-item-name')?.value.trim() || '';
      const code = document.getElementById('lookup-item-code')?.value.trim() || null;
      const description = document.getElementById('lookup-item-desc')?.value.trim() || null;
      const sortOrder = Number(document.getElementById('lookup-item-sort')?.value || 0);
      const isActive = !!document.getElementById('lookup-item-active')?.checked;

      let meta = null;
      if (category === 'ShiftType') {
        meta = { targetRatioPercent: Number(document.getElementById('lookup-shift-target-pct')?.value || 100) };
      } else if (category === 'DriverDocumentType') {
        meta = {
          tracksExpiry: !!document.getElementById('lookup-driver-doc-expiry')?.checked,
          alertLeadDays: Number(document.getElementById('lookup-driver-doc-lead')?.value || 30)
        };
      } else if (category === 'VehicleDocumentType') {
        meta = { alertLeadDays: Number(document.getElementById('lookup-vehicle-doc-lead')?.value || 30) };
      } else if (category === 'VehicleOccurrenceType') {
        meta = {
          vehicleStatus: document.getElementById('lookup-occurrence-status')?.value || 'UnderMaintenance',
          exemptTarget: document.getElementById('lookup-occurrence-exempt')?.value === 'true'
        };
      } else if (category === 'ExpenseCategory') {
        meta = { costScope: document.getElementById('lookup-expense-scope')?.value || 'Direct Vehicle Cost' };
      } else if (category === 'MaintenanceType') {
        meta = { serviceIntervalKm: Number(document.getElementById('lookup-maintenance-km')?.value || 0) };
      }
      const metadataJson = meta ? JSON.stringify(meta) : null;

      try {
        const res = id > 0
          ? await fetch(`/api/lookups/${id}`, {
            method: 'PUT',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ id, displayName, description, metadataJson, sortOrder, isActive })
          })
          : await fetch('/api/lookups', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ category, displayName, code, description, metadataJson, sortOrder })
          });
        const data = await res.json();
        if (!res.ok || data.success === false) throw new Error(data.message || 'Failed to save lookup item');
        this.closeModal('modal-lookup-item');
        this.showToast('Lookup item saved.', 'success');
        const tbodyId = this._lookupTbodyForCategory(category);
        if (category === 'MaintenanceType' || category === 'VehicleOccurrenceType') {
          this.loadMergedMaintenanceOccurrenceLookups();
        } else if (tbodyId) {
          this.loadLookupsTable(category, tbodyId);
        }
      } catch (err) {
        this.showToast(err.message, 'error');
      }
    },

    toggleLookupStatus: async function (category, tbodyId, id) {
      try {
        const res = await fetch(`/api/lookups/${id}/toggle-status`, { method: 'POST' });
        const data = await res.json();
        if (!res.ok || data.success === false) throw new Error(data.message || 'Failed to toggle status');
        if (category === 'MaintenanceType' || category === 'VehicleOccurrenceType') {
          this.loadMergedMaintenanceOccurrenceLookups();
        } else if (tbodyId) {
          this.loadLookupsTable(category, tbodyId);
        }
      } catch (err) {
        this.showToast(err.message, 'error');
      }
    },

    deleteLookupItem: async function (category, tbodyId, id) {
      if (!confirm('Delete this lookup item?')) return;
      try {
        const res = await fetch(`/api/lookups/${id}`, { method: 'DELETE' });
        const data = await res.json();
        if (!res.ok || data.success === false) throw new Error(data.message || 'Failed to delete lookup item');
        this.showToast('Lookup item deleted.', 'success');
        if (category === 'MaintenanceType' || category === 'VehicleOccurrenceType') {
          this.loadMergedMaintenanceOccurrenceLookups();
        } else if (tbodyId) {
          this.loadLookupsTable(category, tbodyId);
        }
      } catch (err) {
        this.showToast(err.message, 'error');
      }
    },

    switchPrepaymentTab: function (tab) {
      const bal = document.getElementById('prep-tab-balances');
      const mov = document.getElementById('prep-tab-movements');
      const btnBal = document.getElementById('prep-tab-btn-balances');
      const btnMov = document.getElementById('prep-tab-btn-movements');
      const showMov = tab === 'movements';
      if (bal) bal.style.display = showMov ? 'none' : '';
      if (mov) mov.style.display = showMov ? '' : 'none';
      if (btnBal) btnBal.className = showMov ? 'btn btn-secondary' : 'btn btn-primary';
      if (btnMov) btnMov.className = showMov ? 'btn btn-primary' : 'btn btn-secondary';
    },

    resetPrepaymentFilters: function () {
      const v = document.getElementById('prep-filter-vehicle');
      const f = document.getElementById('prep-filter-from');
      const t = document.getElementById('prep-filter-to');
      const s = document.getElementById('prep-filter-status');
      if (v) v.value = '';
      if (f) f.value = '';
      if (t) t.value = '';
      if (s) s.value = '';
      this.loadPrepaymentsLedger();
    },

    loadPrepaymentsLedger: async function () {
      try {
        const vehSel = document.getElementById('prep-filter-vehicle');
        if (vehSel && vehSel.options.length <= 1) {
          const vRes = await fetch('/api/vehicles');
          if (vRes.ok) {
            const vList = await vRes.json();
            vList.forEach(v => {
              const opt = document.createElement('option');
              opt.value = v.id;
              opt.textContent = v.registrationNumber;
              vehSel.appendChild(opt);
            });
          }
        }
        const params = new URLSearchParams();
        const vehId = vehSel?.value;
        const from = document.getElementById('prep-filter-from')?.value;
        const to = document.getElementById('prep-filter-to')?.value;
        const status = document.getElementById('prep-filter-status')?.value;
        if (vehId) params.set('vehicleId', vehId);
        if (from) params.set('fromDate', from);
        if (to) params.set('toDate', to);
        if (status) params.set('status', status);

        const res = await fetch(`/api/prepayments?${params.toString()}`);
        if (!res.ok) return;
        const data = await res.json();
        const sum = data.summary || {};
        const setTxt = (id, v) => { const el = document.getElementById(id); if (el) el.textContent = this.fmtMoney(v || 0); };
        setTxt('prep-kpi-liability', sum.totalLiabilityBalance2120);
        setTxt('prep-kpi-available', sum.totalAvailableBalance);
        setTxt('prep-kpi-applied', sum.totalAppliedToFutureBalance);
        setTxt('prep-kpi-recognized', sum.totalRecognizedRevenue);
        setTxt('prep-kpi-refunded', sum.totalRefundedOrReversed);

        const tbody = document.getElementById('prep-table-body');
        if (tbody) {
          const list = data.prepayments || [];
          tbody.innerHTML = list.length === 0
            ? '<tr><td colspan="10" style="text-align:center; padding:24px; color:var(--text-muted);">No vehicle prepayments found.</td></tr>'
            : list.map(p => `
              <tr>
                <td><code>${this.escapeHtml(p.prepaymentReference || '')}</code></td>
                <td><strong>${this.escapeHtml(p.vehicleRegistration || '')}</strong></td>
                <td>${p.sourcePaymentId ? `#${p.sourcePaymentId}` : '-'}</td>
                <td class="num">${this.fmtMoney(p.originalAmount)}</td>
                <td class="num">${this.fmtMoney(p.availableAmount)}</td>
                <td class="num">${this.fmtMoney(p.appliedAmount)}</td>
                <td class="num">${this.fmtMoney(p.recognizedAmount)}</td>
                <td class="num">${this.fmtMoney((p.refundedAmount || 0) + (p.reversedAmount || 0))}</td>
                <td class="num"><strong>${this.fmtMoney(p.liabilityBalance)}</strong></td>
                <td><span class="badge badge-info">${this.escapeHtml(p.status || '')}</span></td>
              </tr>`).join('');
        }

        const mBody = document.getElementById('prep-movements-body');
        if (mBody) {
          const movs = data.movements || [];
          mBody.innerHTML = movs.length === 0
            ? '<tr><td colspan="10" style="text-align:center; padding:24px; color:var(--text-muted);">No prepayment activity found.</td></tr>'
            : movs.map(m => `
              <tr>
                <td>${(m.movementDate || '').substring(0, 10)}</td>
                <td><code>${this.escapeHtml(m.prepaymentReference || '')}</code></td>
                <td>${m.movementSequence || ''}</td>
                <td>${this.escapeHtml(m.movementType || '')}</td>
                <td class="num">${this.fmtMoney(m.amount)}</td>
                <td>${this.escapeHtml(m.debitAccountCode || '')} &rarr; ${this.escapeHtml(m.creditAccountCode || '')}</td>
                <td>${m.effectiveOperatingDate ? m.effectiveOperatingDate.substring(0, 10) : '-'}</td>
                <td>${m.relatedDailyRemittanceId ? `Remit #${m.relatedDailyRemittanceId}` : '-'}</td>
                <td>${this.escapeHtml(m.explanation || '')}</td>
                <td>${this.escapeHtml(m.actor || 'System')}</td>
              </tr>`).join('');
        }
      } catch (err) {
        console.error('Failed to load prepayments:', err);
      }
    },

    async matureEligiblePrepayments() {
      const vehId = document.getElementById('prep-filter-vehicle')?.value;
      const url = vehId ? `/api/prepayments/mature?vehicleId=${encodeURIComponent(vehId)}` : '/api/prepayments/mature';
      const res = await fetch(url, { method: 'POST' });
      if (res.ok) {
        await this.loadPrepaymentsLedger();
      }
    },

    _initDateRange(fromId, toId) {
      const today = new Date().toISOString().slice(0, 10);
      const monthStart = today.slice(0, 8) + '01';
      const f = fromId ? document.getElementById(fromId) : null;
      const t = toId ? document.getElementById(toId) : null;
      if (f && !f.value) f.value = monthStart;
      if (t && !t.value) t.value = today;
      return { fromDate: f?.value || monthStart, toDate: t?.value || today };
    },

    async loadAccountingPage(section) {
      const fmt = v => `KES ${Number(v || 0).toLocaleString('en-KE', { minimumFractionDigits: 2, maximumFractionDigits: 2 })}`;
      const setTxt = (id, t) => { const el = document.getElementById(id); if (el) el.textContent = t; };
      this._lastAccountingSection = section;

      if (section === 'accounting-coa') {
        const coa = await fetch('/api/accounting/accounts').then(r => r.json());
        const body = document.getElementById('acct-coa-body');
        if (body) body.innerHTML = (coa || []).map(a => `<tr><td>${a.code}</td><td>${a.name}</td><td>${a.category}</td><td>${a.normalBalance}</td><td class="num">${fmt(a.currentBalance)}</td></tr>`).join('');
      } else if (section === 'accounting-journals') {
        const { fromDate, toDate } = this._initDateRange('acct-jrn-from', 'acct-jrn-to');
        const [coa, journals] = await Promise.all([
          fetch('/api/accounting/accounts').then(r => r.json()),
          fetch(`/api/accounting/journals?fromDate=${fromDate}&toDate=${toDate}`).then(r => r.json())
        ]);
        const opts = (coa || []).map(a => `<option value="${a.code}">${a.code} - ${a.name}</option>`).join('');
        ['mj-dr-acct', 'mj-cr-acct'].forEach(id => { const s = document.getElementById(id); if (s && !s.options.length) s.innerHTML = opts; });
        const body = document.getElementById('acct-journals-body');
        if (body) body.innerHTML = (journals || []).map(j => `<tr><td><div>${this.escapeHtml(j.journalReference || '')}</div>${j.sourceRecordId ? `<div style="font-size:0.75rem;color:var(--text-muted);">Ref: ${this.escapeHtml(j.sourceRecordId)}</div>` : ''}</td><td>${(j.accountingDate || '').slice(0, 10)}</td><td>${this.escapeHtml(j.sourceType)}</td><td>${this.escapeHtml(j.description)}</td><td class="num">${fmt(j.totalDebits)}</td><td class="num">${fmt(j.totalCredits)}</td><td>${this.escapeHtml(j.status)}</td><td>${j.status === 'Posted' ? `<button class="btn btn-sm btn-secondary" onclick="FleetLedger.reverseJournalEntry(${j.id})">Reverse</button>` : '-'}</td></tr>`).join('') || '<tr><td colspan="8" style="text-align:center;">No journals in range.</td></tr>';
      } else if (section === 'accounting-gl') {
        this._initDateRange('acct-gl-from', 'acct-gl-to');
        const coa = await fetch('/api/accounting/accounts').then(r => r.json());
        const sel = document.getElementById('acct-gl-select');
        if (sel && !sel.options.length) sel.innerHTML = (coa || []).map(a => `<option value="${a.code}">${a.code} - ${a.name}</option>`).join('');
        await this.loadGeneralLedgerDrilldown();
      } else if (section === 'accounting-tb') {
        const { toDate } = this._initDateRange(null, 'acct-tb-date');
        const tb = await fetch(`/api/accounting/trial-balance?asOfDate=${toDate}`).then(r => r.json());
        setTxt('acct-tb-badge', tb.isBalanced ? `(Balanced: ${fmt(tb.totalDebits)})` : '(OUT OF BALANCE)');
        const body = document.getElementById('acct-tb-body');
        if (body) body.innerHTML = (tb.rows || []).map(r => `<tr><td>${r.accountCode}</td><td>${r.accountName}</td><td>${r.category}</td><td class="num">${fmt(r.debitBalance)}</td><td class="num">${fmt(r.creditBalance)}</td></tr>`).join('') || '<tr><td colspan="5" style="text-align:center;">No posted balances.</td></tr>';
      } else if (section === 'accounting-pl') {
        const { fromDate, toDate } = this._initDateRange('acct-pl-from', 'acct-pl-to');
        const pl = await fetch(`/api/accounting/income-statement?fromDate=${fromDate}&toDate=${toDate}`).then(r => r.json());
        const body = document.getElementById('acct-pl-body');
        if (body) body.innerHTML = [
          `<tr><td>Operating Revenue (4010)</td><td class="num">${fmt(pl.operatingRevenue)}</td></tr>`,
          `<tr><td>Other Operating Income</td><td class="num">${fmt(pl.otherRevenue)}</td></tr>`,
          `<tr><td><strong>Total Revenue</strong></td><td class="num"><strong>${fmt(pl.totalRevenue)}</strong></td></tr>`,
          `<tr><td>Direct Vehicle Costs (Operating)</td><td class="num">${fmt(pl.directOperatingExpenses)}</td></tr>`,
          `<tr><td>General &amp; Admin Overhead</td><td class="num">${fmt(pl.administrativeExpenses)}</td></tr>`,
          `<tr><td>Depreciation Expenses</td><td class="num">${fmt(pl.depreciationExpenses)}</td></tr>`,
          `<tr><td>Loan Interest Expenses</td><td class="num">${fmt(pl.interestExpenses)}</td></tr>`,
          `<tr><td><strong>Net Profit / Loss</strong></td><td class="num"><strong>${fmt(pl.netProfitLoss)}</strong></td></tr>`
        ].join('');
      } else if (section === 'accounting-bs') {
        const { toDate } = this._initDateRange(null, 'acct-bs-date');
        const bs = await fetch(`/api/accounting/balance-sheet?asOfDate=${toDate}`).then(r => r.json());
        setTxt('acct-bs-eq-badge', bs.isBalanced ? '(Assets = Liab + Equity)' : '(OUT OF BALANCE)');
        const body = document.getElementById('acct-bs-body');
        if (body) {
          const rows = [];
          (bs.assetLines || []).forEach(a => rows.push(`<tr><td>Asset: ${a.accountCode} ${a.accountName}</td><td class="num">${fmt(a.amount)}</td></tr>`));
          rows.push(`<tr><td><strong>Total Assets</strong></td><td class="num"><strong>${fmt(bs.totalAssets)}</strong></td></tr>`);
          (bs.liabilityLines || []).forEach(l => rows.push(`<tr><td>Liability: ${l.accountCode} ${l.accountName}</td><td class="num">${fmt(l.amount)}</td></tr>`));
          (bs.equityLines || []).forEach(e => rows.push(`<tr><td>Equity: ${e.accountCode} ${e.accountName}</td><td class="num">${fmt(e.amount)}</td></tr>`));
          rows.push(`<tr><td><strong>Total Liabilities + Equity</strong></td><td class="num"><strong>${fmt((bs.totalLiabilities || 0) + (bs.totalEquity || 0))}</strong></td></tr>`);
          body.innerHTML = rows.join('');
        }
      } else if (section === 'accounting-cf') {
        const { fromDate, toDate } = this._initDateRange('acct-cf-from', 'acct-cf-to');
        const cf = await fetch(`/api/accounting/cash-flow?fromDate=${fromDate}&toDate=${toDate}`).then(r => r.json());
        const body = document.getElementById('acct-cf-body');
        if (body) body.innerHTML = [
          `<tr><td>Net Operating Cash Flow</td><td class="num">${fmt(cf.netOperatingCashFlow)}</td></tr>`,
          `<tr><td>Net Investing Cash Flow</td><td class="num">${fmt(cf.netInvestingCashFlow)}</td></tr>`,
          `<tr><td>Net Financing Cash Flow</td><td class="num">${fmt(cf.netFinancingCashFlow)}</td></tr>`,
          `<tr><td>Opening Cash Balance</td><td class="num">${fmt(cf.openingCashBalance)}</td></tr>`,
          `<tr><td>Net Cash Change</td><td class="num">${fmt(cf.netCashChange)}</td></tr>`,
          `<tr><td><strong>Closing Cash Balance</strong></td><td class="num"><strong>${fmt(cf.closingCashBalance)}</strong></td></tr>`,
          `<tr><td>GL Cash &amp; Bank Change (${cf.isReconciled ? 'Reconciled' : 'Mismatch'})</td><td class="num">${fmt(cf.glCashAndBankChange)}</td></tr>`
        ].join('');
      } else if (section === 'accounting-recon') {
        const { toDate } = this._initDateRange(null, 'acct-recon-date');
        const recon = await fetch(`/api/accounting/reconciliation?asOfDate=${toDate}`).then(r => r.json());
        const body = document.getElementById('acct-recon-body');
        if (body) body.innerHTML = (recon.items || []).map(i => `<tr><td>${i.subledgerName}</td><td>${i.accountCode}</td><td class="num">${fmt(i.expectedSubledgerBalance)}</td><td class="num">${fmt(i.generalLedgerBalance)}</td><td class="num">${fmt(i.difference)}</td><td>${i.isReconciled ? 'Reconciled' : `Mismatch (${(i.affectedReferences || []).join(', ') || i.notes})`}</td></tr>`).join('');
      } else if (section === 'accounting-periods') {
        const periods = await fetch('/api/accounting/periods').then(r => r.json());
        const body = document.getElementById('acct-periods-body');
        if (body) body.innerHTML = (periods || []).map(p => `<tr><td>${p.periodCode}</td><td>${p.startDate.slice(0, 10)}..${p.endDate.slice(0, 10)}</td><td>${p.status}</td><td>${p.status === 'Open' ? `<button class="btn btn-sm btn-secondary" onclick="FleetLedger.closeAccountingPeriod(${p.id})">Close</button>` : `<button class="btn btn-sm btn-secondary" onclick="FleetLedger.reopenAccountingPeriod(${p.id})">Reopen</button>`}</td></tr>`).join('') || '<tr><td colspan="4">No periods yet.</td></tr>';
      }
    },

    async loadGeneralLedgerDrilldown() {
      const code = document.getElementById('acct-gl-select')?.value;
      if (!code) return;
      const fromDate = document.getElementById('acct-gl-from')?.value || '';
      const toDate = document.getElementById('acct-gl-to')?.value || '';
      const res = await fetch(`/api/accounting/general-ledger?accountCode=${encodeURIComponent(code)}&fromDate=${fromDate}&toDate=${toDate}`);
      const data = await res.json();
      const fmt = v => `KES ${Number(v || 0).toLocaleString('en-KE', { minimumFractionDigits: 2, maximumFractionDigits: 2 })}`;
      const sumEl = document.getElementById('acct-gl-summary');
      if (sumEl) sumEl.textContent = `${data.accountCode} ${data.accountName} | Opening: ${fmt(data.openingBalance)} | Debits: ${fmt(data.totalDebits)} | Credits: ${fmt(data.totalCredits)} | Closing: ${fmt(data.closingBalance)}`;
      const body = document.getElementById('acct-gl-body');
      if (body) body.innerHTML = (data.transactions || []).map(t => `<tr><td>${t.accountingDate.slice(0, 10)}</td><td>${t.journalReference}</td><td>${t.sourceType}</td><td>${t.description}</td><td class="num">${fmt(t.debitAmount)}</td><td class="num">${fmt(t.creditAmount)}</td><td class="num">${fmt(t.runningBalance)}</td></tr>`).join('') || '<tr><td colspan="7" style="text-align:center;">No movements in selected range.</td></tr>';
    },

    async submitOwnerEquity(e) {
      e.preventDefault();
      const today = new Date().toISOString().slice(0, 10);
      const res = await fetch('/api/accounting/equity', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          movementType: document.getElementById('eq-type').value,
          amount: Number(document.getElementById('eq-amount').value),
          transactionDate: today,
          paymentMethod: document.getElementById('eq-method').value,
          description: document.getElementById('eq-desc').value || null
        })
      });
      if (!res.ok) { const err = await res.json().catch(() => ({})); alert(err.error || 'Failed to post equity.'); return; }
      e.target.reset();
      await this.loadAccountingPage('accounting-journals');
    },

    async reverseJournalEntry(id) {
      const reason = prompt('Enter mandatory reversal reason:');
      if (!reason) return;
      const res = await fetch(`/api/accounting/journals/${id}/reverse`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ reason })
      });
      if (!res.ok) { const err = await res.json().catch(() => ({})); alert(err.error || 'Reversal failed.'); return; }
      await this.loadAccountingPage('accounting-journals');
    },

    async closeAccountingPeriod(id, triggerEl = null, allowOverride = false, overrideReasonArg = null) {
      if (!id) return;
      let overrideReason = overrideReasonArg;
      if (allowOverride) {
        const reasonEl = document.getElementById('acct-monthend-override-reason');
        overrideReason = (overrideReason ?? reasonEl?.value ?? '').trim();
        if (!overrideReason) {
          this.showToast('Please enter a documented Owner override reason before closing.', 'warning');
          reasonEl?.focus();
          return;
        }
      }

      await this.withIdempotentSubmit(triggerEl, async (idempKey) => {
        const res = await fetch(`/api/accounting/periods/${id}/close`, {
          method: 'POST',
          headers: {
            'Content-Type': 'application/json',
            'X-Idempotency-Key': idempKey
          },
          body: JSON.stringify({
            allowOverride: !!allowOverride,
            overrideReason: allowOverride ? overrideReason : null,
            idempotencyKey: idempKey
          })
        });
        if (!res.ok) {
          const err = await res.json().catch(() => ({}));
          this.showToast(err.error || 'Failed to close period.', 'error');
          await this.loadMonthEndWorkflow(id);
          return;
        }
        this.showToast(allowOverride ? 'Accounting period closed with Owner override.' : 'Accounting period closed and locked.', 'success');
        await this.loadAccountingPage('accounting-periods', 1, id);
      });
    },

    async reopenAccountingPeriod(id) {
      const reason = prompt('Enter reason to reopen closed period:');
      if (!reason) return;
      const res = await fetch(`/api/accounting/periods/${id}/reopen`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ reason })
      });
      if (!res.ok) { const err = await res.json().catch(() => ({})); alert(err.error || 'Reopen failed.'); return; }
      await this.loadAccountingPage('accounting-periods');
    },

    async runHistoricalInit() {
      const today = new Date().toISOString().slice(0, 10);
      const res = await fetch('/api/accounting/historical-init', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ openingBalanceDate: today, includeUnpostedOperationalHistory: true })
      });
      const data = await res.json().catch(() => ({}));
      if (!res.ok) {
        alert(data.error || 'Historical initialization failed.');
        return;
      }
      alert(`Historical GL initialized: ${data.newlyPostedJournalsCount} newly posted, ${data.alreadyPostedCount} already posted.`);
      await this.loadAccountingPage('accounting-recon');
    }
  };

  // Phase 3: Financial Management UI Completion & Workflow Integration
  Object.assign(window.FleetLedger, {
    _tablePages: {},

    _initDailyOpsPagination() {
      const targetIds = [
        'remittances-table-body',
        'prep-table-body',
        'prep-movements-body',
        'recon-table-body',
        'expenses-table-body',
        'maintenance-table-body',
        'pnl-breakdown-body'
      ];
      targetIds.forEach(id => {
        const tbody = document.getElementById(id);
        if (!tbody || tbody._hasPagerObserver) return;
        tbody._hasPagerObserver = true;
        const obs = new MutationObserver(() => {
          this.paginateTable(id, 1);
        });
        obs.observe(tbody, { childList: true });
        this.paginateTable(id, 1);
      });
    },

    paginateTable(tbodyId, page, pageSize) {
      const tbody = document.getElementById(tbodyId);
      if (!tbody) return;
      const state = this._tablePages[tbodyId] || { page: 1, pageSize: 15 };
      if (typeof pageSize === 'number' && pageSize > 0) state.pageSize = pageSize;
      if (typeof page === 'number' && page > 0) state.page = page;
      this._tablePages[tbodyId] = state;

      const rows = Array.from(tbody.querySelectorAll('tr'));
      const isPlaceholder = rows.length === 1 && !!rows[0].querySelector('td[colspan]');
      const pagerId = `${tbodyId}-pager`;
      let pager = document.getElementById(pagerId);

      if (isPlaceholder || rows.length === 0) {
        if (pager) pager.style.display = 'none';
        return;
      }

      const total = rows.length;
      const totalPages = Math.max(1, Math.ceil(total / state.pageSize));
      if (state.page > totalPages) state.page = totalPages;
      const start = (state.page - 1) * state.pageSize;
      const end = start + state.pageSize;

      rows.forEach((tr, idx) => {
        tr.style.display = (idx >= start && idx < end) ? '' : 'none';
      });

      const host = tbody.closest('.table-responsive') || tbody.closest('table');
      if (!host) return;
      if (!pager) {
        pager = document.createElement('div');
        pager.id = pagerId;
        pager.style.cssText = 'display:flex; justify-content:space-between; align-items:center; flex-wrap:wrap; gap:10px; margin-top:12px; padding-top:10px; border-top:1px solid var(--border-color); font-size:0.85rem;';
        host.insertAdjacentElement('afterend', pager);
      }
      pager.style.display = 'flex';
      const showingFrom = start + 1;
      const showingTo = Math.min(end, total);
      pager.innerHTML = `
        <span style="color:var(--text-secondary);">Showing <strong>${showingFrom}–${showingTo}</strong> of <strong>${total}</strong></span>
        <div style="display:flex; align-items:center; gap:8px; flex-wrap:wrap;">
          <label style="color:var(--text-secondary); margin:0;">Rows:</label>
          <select class="form-control" style="width:74px; padding:4px 8px;" onchange="FleetLedger.paginateTable('${tbodyId}', 1, parseInt(this.value, 10))">
            <option value="15" ${state.pageSize === 15 ? 'selected' : ''}>15</option>
            <option value="25" ${state.pageSize === 25 ? 'selected' : ''}>25</option>
            <option value="50" ${state.pageSize === 50 ? 'selected' : ''}>50</option>
          </select>
          <button type="button" class="btn btn-secondary" style="padding:4px 10px;" ${state.page <= 1 ? 'disabled' : ''} onclick="FleetLedger.paginateTable('${tbodyId}', ${state.page - 1})">Previous</button>
          <span style="color:var(--text-secondary);">Page ${state.page} of ${totalPages}</span>
          <button type="button" class="btn btn-secondary" style="padding:4px 10px;" ${state.page >= totalPages ? 'disabled' : ''} onclick="FleetLedger.paginateTable('${tbodyId}', ${state.page + 1})">Next</button>
        </div>
      `;
    },

    showToast(messageOrTitle, typeOrMessage = 'success', optionalSeverity = null) {
      let title = null;
      let message = messageOrTitle;
      let type = typeOrMessage;
      if (optionalSeverity !== null) {
        title = messageOrTitle;
        message = typeOrMessage;
        type = optionalSeverity;
      }
      this.showActionToast({ title, message, type, durationMs: 4200 });
    },

    showActionToast({ title = null, message = '', type = 'success', durationMs = 6000, actionLabel = null, onAction = null } = {}) {
      let box = document.getElementById('fl-toast-box');
      if (!box) {
        box = document.createElement('div');
        box.id = 'fl-toast-box';
        box.style.cssText = 'position:fixed; top:18px; right:18px; z-index:99999; display:flex; flex-direction:column; gap:8px; max-width:380px;';
        document.body.appendChild(box);
      }
      const palette = {
        error: { bg: '#7F1D1D', border: '#EF4444' },
        danger: { bg: '#7F1D1D', border: '#EF4444' },
        warning: { bg: '#78350F', border: '#F59E0B' },
        info: { bg: '#1E293B', border: '#3B82F6' },
        success: { bg: '#065F46', border: '#10B981' }
      }[type] || { bg: '#065F46', border: '#10B981' };

      const el = document.createElement('div');
      el.className = 'fl-action-toast';
      el.style.cssText = `background:${palette.bg}; border-left:4px solid ${palette.border};`;

      if (title) {
        const tEl = document.createElement('strong');
        tEl.style.fontSize = '0.88rem';
        tEl.textContent = title;
        el.appendChild(tEl);
      }
      if (message) {
        const mEl = document.createElement('div');
        mEl.style.cssText = 'font-size:0.82rem; color:rgba(248,250,252,0.92); line-height:1.35;';
        mEl.textContent = message;
        el.appendChild(mEl);
      }
      if (actionLabel && typeof onAction === 'function') {
        const actionsRow = document.createElement('div');
        actionsRow.style.cssText = 'display:flex; align-items:center; justify-content:flex-end; gap:8px; margin-top:2px;';
        const btn = document.createElement('button');
        btn.type = 'button';
        btn.textContent = actionLabel;
        btn.style.cssText = 'background:rgba(255,255,255,0.18); color:#FFFFFF; border:1px solid rgba(255,255,255,0.3); border-radius:6px; padding:3px 10px; font-size:0.76rem; font-weight:700; cursor:pointer;';
        btn.addEventListener('click', () => {
          el.remove();
          onAction();
        });
        actionsRow.appendChild(btn);
        el.appendChild(actionsRow);
      }

      box.appendChild(el);
      setTimeout(() => {
        if (el.isConnected) el.remove();
      }, durationMs);
    },

    openSettleExpenseModal(id, amount, description) {
      document.getElementById('expset-id').value = id;
      document.getElementById('expset-summary').textContent = `Expense #${id}: ${description} — KES ${this.fmtKes(amount)}`;
      document.getElementById('expset-date').value = new Date().toISOString().slice(0, 10);
      document.getElementById('expset-ref').value = '';
      this.openModal('modal-expense-settle');
    },

    async submitSettleExpense(e) {
      e.preventDefault();
      const id = document.getElementById('expset-id').value;
      const payload = {
        paymentMethod: document.getElementById('expset-method').value,
        paymentDate: document.getElementById('expset-date').value,
        reference: document.getElementById('expset-ref').value.trim() || null
      };
      const res = await fetch(`/api/expenses/${id}/settle`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(payload)
      });
      const data = await res.json().catch(() => ({}));
      if (!res.ok) {
        this.showToast(data.message || data.error || 'Failed to settle bill.', 'error');
        return;
      }
      this.showToast(`Expense #${id} settled and cleared from Accounts Payable (2140).`, 'success');
      this.closeModals();
      await this.loadExpenses();
    },
    _mjLines: [
      { accountCode: '1010', debit: '', credit: '', description: '' },
      { accountCode: '4010', debit: '', credit: '', description: '' }
    ],
    _acctOptionsHtml: '',
    _journalPage: 1,

    isAccountingEditor() {
      return this.hasPermission('accounting.manage');
    },

    isAccountingOwner() {
      return (this.currentUser?.role || '') === 'Owner';
    },

    applyAccountingPermissions() {
      const canEdit = this.hasPermission('accounting.manage');
      document.querySelectorAll('.acct-editor-only').forEach(el => {
        el.style.display = canEdit ? '' : 'none';
      });
    },

    fmtKes(v) {
      return Number(v || 0).toLocaleString('en-KE', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
    },

    async _ensureAccountingDropdowns() {
      if (!this._acctOptionsHtml) {
        const res = await fetch('/api/accounting/accounts');
        if (res.ok) {
          const accts = await res.json();
          this._acctOptionsHtml = accts.map(a => `<option value="${a.code}">${a.code} — ${this.escapeHtml(a.name)}</option>`).join('');
          const glSel = document.getElementById('acct-gl-select');
          if (glSel && !glSel.options.length) glSel.innerHTML = this._acctOptionsHtml;
          const jrnAcct = document.getElementById('acct-jrn-account');
          if (jrnAcct && jrnAcct.options.length <= 1) jrnAcct.innerHTML = '<option value="">All Accounts</option>' + this._acctOptionsHtml;
        }
      }
      if (!this._mjInitialized) {
        this._mjInitialized = true;
        this.renderManualJournalLines();
      }
    },

    async _populateDriversAndVehicles() {
      const [drvRes, vehRes] = await Promise.all([fetch('/api/drivers'), fetch('/api/vehicles')]);
      if (drvRes.ok) {
        const drivers = await drvRes.json();
        const opts = drivers.map(d => `<option value="${d.id}">${this.escapeHtml(d.fullName || d.name || ('Driver #' + d.id))}</option>`).join('');
        ['sav-driver', 'dloan-driver'].forEach(id => {
          const el = document.getElementById(id);
          if (el) el.innerHTML = opts;
        });
        ['sav-filter-driver', 'dloan-filter-driver'].forEach(id => {
          const el = document.getElementById(id);
          if (el) {
            const cur = el.value;
            el.innerHTML = '<option value="">All Drivers</option>' + opts;
            el.value = cur;
          }
        });
      }
      if (vehRes.ok) {
        const vehicles = await vehRes.json();
        const opts = vehicles.map(v => `<option value="${v.id}">${this.escapeHtml(v.registrationNumber || ('Vehicle #' + v.id))}</option>`).join('');
        const bv = document.getElementById('bloan-vehicle');
        if (bv) bv.innerHTML = '<option value="">General Fleet (No Vehicle)</option>' + opts;
        const av = document.getElementById('asset-vehicle');
        if (av) av.innerHTML = '<option value="">No Linked Vehicle</option>' + opts;
      }
      const today = new Date().toISOString().slice(0, 10);
      ['sav-date', 'dloan-date', 'dloan-repay-date', 'bloan-date', 'bloan-repay-date', 'asset-date', 'asset-depr-date'].forEach(id => {
        const el = document.getElementById(id);
        if (el && !el.value) el.value = today;
      });
    },

    drillDownToGl(accountCode) {
      if (!accountCode) return;
      this.navigateTo('accounting-gl');
      setTimeout(async () => {
        await this._ensureAccountingDropdowns();
        const sel = document.getElementById('acct-gl-select');
        if (sel) {
          sel.value = accountCode;
          await this.loadGeneralLedgerDrilldown();
        }
      }, 60);
    },

    // Workstream B: Guided 4-Scenario Expense Reversal Modal
    openExpenseReversalModeModal(expenseId, amount, category, entityLabel) {
      document.getElementById('exp-rev-id').value = expenseId;
      document.getElementById('exp-rev-summary').textContent = `Expense #${expenseId} (${category}) — ${entityLabel} — KES ${this.fmtKes(amount)}`;
      document.getElementById('exp-rev-mode').value = 'CancelUnpaidAccrual';
      document.getElementById('exp-rev-amount').value = Number(amount || 0).toFixed(2);
      document.getElementById('exp-rev-reason').value = '';
      this.onExpenseReversalModeChange();
      document.getElementById('modal-expense-reverse').style.display = 'flex';
    },

    onExpenseReversalModeChange() {
      const mode = document.getElementById('exp-rev-mode').value;
      const refundGroup = document.getElementById('exp-rev-refund-method-group');
      const amtInput = document.getElementById('exp-rev-amount');
      const showMethod = mode === 'ReversePaidWithCashRefund' || mode === 'ActualSupplierCashRefund';
      if (refundGroup) refundGroup.style.display = showMethod ? '' : 'none';
      if (amtInput) amtInput.disabled = mode === 'CancelUnpaidAccrual';
    },

    async submitExpenseReversalMode(e) {
      e.preventDefault();
      const id = document.getElementById('exp-rev-id').value;
      const mode = document.getElementById('exp-rev-mode').value;
      const reason = document.getElementById('exp-rev-reason').value.trim();
      const amountVal = parseFloat(document.getElementById('exp-rev-amount').value);
      const refundMethod = document.getElementById('exp-rev-refund-method').value;
      const payload = {
        mode,
        reason,
        amount: mode === 'CancelUnpaidAccrual' ? null : (isNaN(amountVal) ? null : amountVal),
        refundPaymentMethod: (mode === 'ReversePaidWithCashRefund' || mode === 'ActualSupplierCashRefund') ? refundMethod : null
      };
      const res = await fetch(`/api/expenses/${id}/reverse-mode`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(payload)
      });
      const data = await res.json().catch(() => ({}));
      if (!res.ok) {
        alert(data.error || 'Expense reversal failed.');
        return;
      }
      document.getElementById('modal-expense-reverse').style.display = 'none';
      await this.loadExpenses();
    },

    // Workstream C: Multi-line Journal Builder & Paged Journal Filters
    onManualJournalAmountInput(idx, side, rawVal) {
      const ln = this._mjLines[idx];
      if (!ln) return;
      ln[side] = rawVal;
      if ((parseFloat(rawVal) || 0) > 0) {
        const other = side === 'debit' ? 'credit' : 'debit';
        if ((parseFloat(ln[other]) || 0) > 0) {
          ln[other] = '';
          const tbody = document.getElementById('mj-lines-body');
          const row = tbody?.querySelectorAll('tr')[idx];
          const otherInput = row?.querySelector(`input[data-mj-side="${other}"]`);
          if (otherInput) otherInput.value = '';
        }
      }
      this.updateManualJournalTotals();
    },

    applyManualJournalTemplate(preset) {
      const descEl = document.getElementById('mj-desc');
      if (preset === 'cash_to_bank') {
        this._mjLines = [
          { accountCode: '1020', debit: '', credit: '', description: 'Cash deposited into bank' },
          { accountCode: '1010', debit: '', credit: '', description: 'Cash withdrawn from cash drawer' }
        ];
        if (descEl) descEl.value = 'Transfer cash collections to bank account';
      } else if (preset === 'bank_fee') {
        this._mjLines = [
          { accountCode: '5120', debit: '', credit: '', description: 'Bank / M-Pesa transaction fee' },
          { accountCode: '1020', debit: '', credit: '', description: 'Deducted from bank account' }
        ];
        if (descEl) descEl.value = 'Record bank / M-Pesa statement charge';
      } else {
        this._mjLines = [
          { accountCode: '1010', debit: '', credit: '', description: '' },
          { accountCode: '4010', debit: '', credit: '', description: '' }
        ];
        if (descEl) descEl.value = '';
      }
      this.renderManualJournalLines();
    },

    renderManualJournalLines() {
      const tbody = document.getElementById('mj-lines-body');
      if (!tbody) return;
      tbody.innerHTML = this._mjLines.map((ln, idx) => `
        <tr>
          <td><select class="form-control" style="min-width:190px;" onchange="FleetLedger._mjLines[${idx}].accountCode=this.value">${this._acctOptionsHtml || ''}</select></td>
          <td><input type="number" data-mj-side="debit" class="form-control" step="0.01" min="0" value="${ln.debit}" placeholder="0.00" oninput="FleetLedger.onManualJournalAmountInput(${idx}, 'debit', this.value)" style="width:110px;"></td>
          <td><input type="number" data-mj-side="credit" class="form-control" step="0.01" min="0" value="${ln.credit}" placeholder="0.00" oninput="FleetLedger.onManualJournalAmountInput(${idx}, 'credit', this.value)" style="width:110px;"></td>
          <td><input type="text" class="form-control" value="${this.escapeHtml(ln.description || '')}" placeholder="Optional line memo" oninput="FleetLedger._mjLines[${idx}].description=this.value"></td>
          <td>${this._mjLines.length > 2 ? `<button type="button" class="btn btn-secondary" style="padding:2px 8px;" onclick="FleetLedger.removeManualJournalLine(${idx})">✕</button>` : ''}</td>
        </tr>
      `).join('');
      const selects = tbody.querySelectorAll('select');
      this._mjLines.forEach((ln, idx) => { if (selects[idx] && ln.accountCode) selects[idx].value = ln.accountCode; });
      this.updateManualJournalTotals();
    },

    addManualJournalLine() {
      this._mjLines.push({ accountCode: '1010', debit: '', credit: '', description: '' });
      this.renderManualJournalLines();
    },

    removeManualJournalLine(idx) {
      if (this._mjLines.length <= 2) return;
      this._mjLines.splice(idx, 1);
      this.renderManualJournalLines();
    },

    updateManualJournalTotals() {
      let dr = 0, cr = 0;
      this._mjLines.forEach(l => {
        dr += Math.round((parseFloat(l.debit) || 0) * 100);
        cr += Math.round((parseFloat(l.credit) || 0) * 100);
      });
      const diff = (dr - cr) / 100;
      const isBalanced = dr > 0 && dr === cr;
      const summary = document.getElementById('mj-balance-summary');
      const btn = document.getElementById('mj-submit-btn');
      if (summary) {
        summary.innerHTML = `Debits: ${this.fmtKes(dr / 100)} | Credits: ${this.fmtKes(cr / 100)} | Difference: <span style="color:${isBalanced ? '#10B981' : '#EF4444'}">${this.fmtKes(diff)} ${isBalanced ? '(Balanced ✓)' : '(Must equal 0.00)'}</span>`;
      }
      if (btn) btn.disabled = !isBalanced;
    },

    async submitManualJournal(e) {
      e.preventDefault();
      const desc = document.getElementById('mj-desc').value.trim();
      const acctDate = document.getElementById('mj-date')?.value || new Date().toISOString().slice(0, 10);
      const refVal = (document.getElementById('mj-ref')?.value || '').trim();
      if (!refVal) {
        this.showToast('Reference / Voucher # is required.', 'warning');
        document.getElementById('mj-ref')?.focus();
        return;
      }
      const sourceRecordId = refVal;
      const lines = this._mjLines
        .filter(l => (parseFloat(l.debit) || 0) > 0 || (parseFloat(l.credit) || 0) > 0)
        .map(l => ({
          accountCode: l.accountCode,
          debitAmount: parseFloat(l.debit) || 0,
          creditAmount: parseFloat(l.credit) || 0,
          description: (l.description || '').trim() || desc
        }));

      if (lines.length < 2) {
        this.showToast('Please enter at least one Debit line and one Credit line.', 'warning');
        return;
      }

      const submitBtn = document.getElementById('mj-submit-btn');
      await this.withIdempotentSubmit(submitBtn, async (idempKey) => {
        const res = await fetch('/api/accounting/journals', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json', 'X-Idempotency-Key': idempKey },
          body: JSON.stringify({
            accountingDate: acctDate,
            description: desc,
            sourceType: 'Manual',
            sourceRecordId,
            lines,
            idempotencyKey: idempKey
          })
        });
        const data = await res.json().catch(() => ({}));
        if (!res.ok) {
          this.showToast(data.error || data.message || 'Failed to post manual journal.', 'error');
          return;
        }
        document.getElementById('mj-desc').value = '';
        if (document.getElementById('mj-ref')) document.getElementById('mj-ref').value = '';
        this._mjLines = [
          { accountCode: '1010', debit: '', credit: '', description: '' },
          { accountCode: '4010', debit: '', credit: '', description: '' }
        ];
        this.renderManualJournalLines();
        this.closeModals();
        this.showToast(`Journal ${data.journalReference || ''} posted cleanly.`, 'success');
        await this.loadAccountingPage('accounting-journals', 1);
      });
    },

    resetJournalFilters() {
      ['acct-jrn-from', 'acct-jrn-to', 'acct-jrn-source', 'acct-jrn-status', 'acct-jrn-account', 'acct-jrn-ref'].forEach(id => {
        const el = document.getElementById(id);
        if (el) el.value = '';
      });
      this.loadAccountingPage('accounting-journals', 1);
    },

    // Workstream D: Historical Preview
    async previewHistoricalInit() {
      const panel = document.getElementById('acct-hist-preview-panel');
      if (!panel) return;
      panel.style.display = '';
      panel.innerHTML = 'Loading historical unposted preview...';
      const res = await fetch('/api/accounting/historical-init/preview');
      const data = await res.json().catch(() => ({}));
      if (!res.ok) { panel.innerHTML = `<span style="color:#EF4444;">${this.escapeHtml(data.error || 'Failed to load preview.')}</span>`; return; }
      const cats = (data.categories || []).map(c =>
        `<tr><td>${this.escapeHtml(c.category)}</td><td class="num">${c.pendingCount}</td><td class="num">${c.alreadyPostedCount}</td><td class="num">KES ${this.fmtKes(c.pendingAmount)}</td></tr>`
      ).join('');
      panel.innerHTML = `
        <div style="display:flex; justify-content:space-between; align-items:center; flex-wrap:wrap; gap:8px; margin-bottom:10px;">
          <strong>Historical GL Initialization Preview (Read-Only)</strong>
          <span>Pending: <strong>${data.pendingOperationalItemsCount}</strong> items (KES ${this.fmtKes(data.totalEligibleAmount)}) | Already Posted: <strong>${data.alreadyPostedItemsCount}</strong></span>
        </div>
        <div class="table-responsive"><table class="data-table"><thead><tr><th>Category</th><th class="num">Pending</th><th class="num">Already Posted</th><th class="num">Pending Amount</th></tr></thead><tbody>${cats || '<tr><td colspan="4">All historical categories reconciled.</td></tr>'}</tbody></table></div>
      `;
    },

    // Workstream E: Guided Month-End Close Checklist & Period Controls
    jumpToMonthEndBankRecon() {
      this.navigateTo('financial-hub');
      this.switchFinancialHubTab('bank-transactions');
    },

    async runMonthlyDepreciationForMonthEnd(periodMonth, periodId = null, triggerEl = null) {
      if (!periodMonth) return;
      await this.withIdempotentSubmit(triggerEl, async (idempKey) => {
        const res = await fetch('/api/accounting/run-depreciation', {
          method: 'POST',
          headers: {
            'Content-Type': 'application/json',
            'X-Idempotency-Key': idempKey
          },
          body: JSON.stringify({ periodMonth })
        });
        const data = await res.json().catch(() => ({}));
        if (!res.ok) {
          this.showToast(data.error || 'Monthly depreciation run failed.', 'error');
          return;
        }
        this.showToast(
          `Depreciation for ${periodMonth}: ${data.assetsDepreciated ?? 0} asset(s) posted (KES ${this.fmtKes(data.totalDepreciationPosted ?? 0)}).`,
          'success'
        );
        await this.loadAccountingPage('accounting-periods', 1, periodId || null);
      });
    },

    async loadMonthEndWorkflow(periodId = null, preloadedPeriods = null) {
      const box = document.getElementById('acct-monthend-steps');
      if (!box) return;
      if (!this.isAccountingEditor()) {
        box.innerHTML = '<div style="color:var(--text-muted,#64748b);">Month-End Close checklist requires Accounting Manage permission.</div>';
        return;
      }

      const selectEl = document.getElementById('acct-monthend-period-select');
      const readinessEl = document.getElementById('acct-monthend-readiness');
      const requestedId = (periodId !== null && periodId !== undefined && periodId !== '')
        ? String(periodId)
        : (selectEl?.value || '');

      const periodsPromise = preloadedPeriods
        ? Promise.resolve(preloadedPeriods)
        : fetch('/api/accounting/periods').then(r => (r.ok ? r.json() : [])).catch(() => []);
      const checklistUrl = requestedId
        ? `/api/accounting/month-end-checklist?periodId=${encodeURIComponent(requestedId)}`
        : '/api/accounting/month-end-checklist';

      const [periods, res] = await Promise.all([periodsPromise, fetch(checklistUrl)]);
      if (!res.ok) {
        const err = await res.json().catch(() => ({}));
        box.innerHTML = `<div style="color:#b91c1c;">${this.escapeHtml(err.error || 'Unable to load month-end checklist.')}</div>`;
        if (readinessEl) {
          readinessEl.className = 'badge badge-danger';
          readinessEl.textContent = 'Unavailable';
        }
        return;
      }

      const checklist = await res.json();
      if (selectEl && Array.isArray(periods) && periods.length > 0) {
        const activePid = checklist.periodId != null ? String(checklist.periodId) : '';
        selectEl.innerHTML = periods.map(p => {
          const isClosed = p.status === 'Closed' || p.status === 2;
          const sel = String(p.id) === activePid ? ' selected' : '';
          return `<option value="${p.id}"${sel}>${this.escapeHtml(p.name)} (${this.escapeHtml(p.periodCode)}) — ${isClosed ? 'Closed' : 'Open'}</option>`;
        }).join('');
      }

      const isPeriodClosed = checklist.periodStatus === 'Closed' || checklist.periodStatus === 2;
      if (readinessEl) {
        if (isPeriodClosed) {
          readinessEl.className = 'badge badge-secondary';
          readinessEl.textContent = `${checklist.periodCode} Closed`;
        } else if (checklist.canCloseSafely) {
          readinessEl.className = 'badge badge-success';
          readinessEl.textContent = 'Ready to Close';
        } else if (checklist.canOwnerOverride) {
          readinessEl.className = 'badge badge-warning';
          readinessEl.textContent = 'Checks Incomplete';
        } else {
          readinessEl.className = 'badge badge-danger';
          readinessEl.textContent = 'Close Blocked';
        }
      }

      const isOwner = this.isAccountingOwner();
      const periodMonth = (checklist.endDate || '').slice(0, 7);
      const steps = Array.isArray(checklist.steps) ? checklist.steps : [];

      box.innerHTML = steps.map(step => {
        const passed = !!step.passed;
        const statusBadge = passed
          ? '<span class="badge badge-success">Passed</span>'
          : (step.status === 'action_required'
            ? '<span class="badge" style="background:#dbeafe; color:#1d4ed8;">Action Ready</span>'
            : '<span class="badge badge-warning">Action Needed</span>');

        const details = Array.isArray(step.details) && step.details.length > 0
          ? `<ul style="margin:8px 0 0 16px; padding:0; font-size:0.78rem; color:var(--text-muted,#64748b);">${step.details.map(d => `<li>${this.escapeHtml(d)}</li>`).join('')}</ul>`
          : '';

        let actionHtml = '';
        if (step.actionKey === 'open-bank-recon') {
          actionHtml = `<button type="button" class="btn btn-secondary" style="padding:5px 10px; font-size:0.8rem;" onclick="FleetLedger.jumpToMonthEndBankRecon()">${this.escapeHtml(step.actionLabel || 'Open Bank Reconciliation')}</button>`;
        } else if (step.actionKey === 'run-depreciation') {
          actionHtml = `<button type="button" class="btn btn-primary" style="padding:5px 10px; font-size:0.8rem;" onclick="FleetLedger.runMonthlyDepreciationForMonthEnd('${this.escapeHtml(periodMonth)}', ${checklist.periodId || 'null'}, this)">${this.escapeHtml(step.actionLabel || 'Run Depreciation')}</button>`;
        } else if (step.actionKey === 'open-reconciliation') {
          actionHtml = `<button type="button" class="btn btn-secondary" style="padding:5px 10px; font-size:0.8rem;" onclick="FleetLedger.navigateTo('accounting-recon')">${this.escapeHtml(step.actionLabel || 'Inspect Reconciliations')}</button>`;
        } else if (step.actionKey === 'open-operational-locks') {
          actionHtml = `<div style="display:flex; gap:6px; flex-wrap:wrap;"><button type="button" class="btn btn-secondary" style="padding:5px 10px; font-size:0.8rem;" onclick="FleetLedger.navigateTo('maintenance')">Maintenance &amp; Downtime</button><button type="button" class="btn btn-secondary" style="padding:5px 10px; font-size:0.8rem;" onclick="FleetLedger.navigateTo('config-public-holidays')">Public Holidays</button></div>`;
        } else if (step.actionKey === 'close-period' && checklist.periodId) {
          actionHtml = `<button type="button" class="btn btn-primary" style="padding:5px 10px; font-size:0.8rem;" onclick="FleetLedger.closeAccountingPeriod(${checklist.periodId}, this)">${this.escapeHtml(step.actionLabel || 'Close Period')}</button>`;
        } else if (step.actionKey === 'override-close-period' && checklist.periodId) {
          actionHtml = isOwner
            ? `<div style="display:flex; flex-direction:column; gap:6px; width:100%;">
                         <input type="text" id="acct-monthend-override-reason" class="form-control" style="font-size:0.78rem; padding:4px 8px;" placeholder="Owner override reason (required)">
                         <button type="button" class="btn btn-warning" style="padding:5px 10px; font-size:0.8rem;" onclick="FleetLedger.closeAccountingPeriod(${checklist.periodId}, this, true)">${this.escapeHtml(step.actionLabel || 'Owner Override Close')}</button>
                       </div>`
            : `<span style="font-size:0.78rem; color:var(--text-muted,#64748b);">Complete Steps 1-3 or ask an Owner to override.</span>`;
        }

        return `
                  <div class="card" style="padding:14px; border:1px solid var(--border-color); display:flex; flex-direction:column; justify-content:space-between; gap:10px;">
                    <div>
                      <div style="display:flex; justify-content:space-between; align-items:flex-start; gap:8px;">
                        <div style="font-weight:600;">Step ${step.stepNumber} — ${this.escapeHtml(step.title)}</div>
                        ${statusBadge}
                      </div>
                      <div style="font-size:0.82rem; color:var(--text-muted,#64748b); margin-top:4px;">${this.escapeHtml(step.description)}</div>
                      <div style="font-size:0.85rem; font-weight:600; margin-top:8px;">${this.escapeHtml(step.summaryMetric || '')}</div>
                      ${details}
                    </div>
                    ${actionHtml ? `<div style="margin-top:4px; display:flex; flex-wrap:wrap; gap:6px;">${actionHtml}</div>` : ''}
                  </div>`;
      }).join('');
    },

    async runHistoricalInitFromMonthEnd() {
      const today = new Date().toISOString().slice(0, 10);
      const res = await fetch('/api/accounting/historical-init', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ openingBalanceDate: today, includeUnpostedOperationalHistory: true })
      });
      const data = await res.json().catch(() => ({}));
      if (!res.ok) { alert(data.error || 'Historical sync failed.'); return; }
      alert(`Synced ${data.newlyPostedJournalsCount} unposted item(s) to the General Ledger.`);
      await this.loadMonthEndWorkflow();
    },

    async maturePrepaymentsForMonthEnd() {
      const res = await fetch('/api/prepayments/mature', { method: 'POST' });
      const data = await res.json().catch(() => ({}));
      if (!res.ok) { alert(data.error || 'Failed to mature prepayments.'); return; }
      alert(`Matured ${data.maturedCount ?? 0} prepayment(s).`);
      await this.loadMonthEndWorkflow();
    },

    async createAccountingPeriod(e) {
      e.preventDefault();
      const name = document.getElementById('acct-per-name').value.trim();
      const startDate = document.getElementById('acct-per-start').value;
      const endDate = document.getElementById('acct-per-end').value;
      const periodCode = startDate ? startDate.slice(0, 7) : name;
      const res = await fetch('/api/accounting/periods', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ periodCode, name, startDate, endDate })
      });
      const data = await res.json().catch(() => ({}));
      if (!res.ok) { alert(data.error || 'Failed to create period.'); return; }
      document.getElementById('acct-per-name').value = '';
      await this.loadAccountingPage('accounting-periods');
    },

    // Workstream A: Subledger Mutations
    async submitDriverSavings(e) {
      e.preventDefault();
      const action = document.getElementById('sav-action').value;
      const payload = {
        driverId: parseInt(document.getElementById('sav-driver').value),
        amount: parseFloat(document.getElementById('sav-amount').value),
        transactionDate: document.getElementById('sav-date').value,
        paymentMethod: document.getElementById('sav-method').value,
        notes: document.getElementById('sav-notes').value.trim() || null
      };
      const res = await fetch(`/api/accounting/driver-savings/${action}`, {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload)
      });
      const data = await res.json().catch(() => ({}));
      if (!res.ok) { this.showToast(data.error || 'Savings transaction failed.', 'error'); return; }
      document.getElementById('sav-amount').value = '';
      document.getElementById('sav-notes').value = '';
      this.closeModals();
      this.showToast('Savings entry recorded.', 'success');
      await this.loadAccountingPage('accounting-savings');
    },

    _fundingBalances: {},

    async refreshLoanFundingBalances(asOfDate) {
      try {
        const qs = asOfDate ? `?asOfDate=${encodeURIComponent(asOfDate)}` : '';
        const res = await fetch(`/api/accounting/funding-balances${qs}`);
        if (!res.ok) return;
        const rows = await res.json();
        const map = {};
        (rows || []).forEach(r => { map[r.accountCode] = r; });
        this._fundingBalances = map;

        const labels = { '1010': 'Cash - 1010', '1020': 'Bank - 1020', '1030': 'M-Pesa - 1030' };
        const methods = { '1010': 'Cash', '1020': 'Bank', '1030': 'M-Pesa' };

        ['dloan-source-account', 'bloan-repay-method'].forEach(selId => {
          const sel = document.getElementById(selId);
          if (!sel) return;
          const prev = sel.value || '';
          const order = selId === 'bloan-repay-method' ? ['1020', '1010', '1030'] : ['1010', '1020', '1030'];
          const placeholder = '<option value="">-- Select Account (1010 / 1020 / 1030) --</option>';
          sel.innerHTML = placeholder + order.map(code => {
            const bal = Number(map[code]?.availableBalance ?? 0);
            return `<option value="${code}" data-method="${methods[code]}">${labels[code]} (Avail: ${this.fmtKes(bal)})</option>`;
          }).join('');
          sel.value = prev;
        });

        const bCreateSel = document.getElementById('bloan-method');
        if (bCreateSel) {
          const prevCreate = bCreateSel.value || '';
          bCreateSel.innerHTML =
            '<option value="">-- Select Account (1010 / 1020 / 1030 / 1510) --</option>' +
            ['1020', '1010', '1030'].map(code => {
              const bal = Number(map[code]?.availableBalance ?? 0);
              return `<option value="${code}" data-method="${methods[code]}">${labels[code]} (Avail: ${this.fmtKes(bal)})</option>`;
            }).join('') +
            '<option value="1510" data-method="DirectVehiclePurchase">Vehicles - 1510 (Direct Vehicle Purchase)</option>';
          bCreateSel.value = prevCreate;
        }

        this.updateDriverLoanFundingWarning();
        this.updateBusinessLoanFundingWarning();
      } catch (_) { /* ignore transient funding fetch failure */ }
    },

    _evaluateFundingShortfall(selectId, amount, warningBoxId, warningTextId, checkboxId, verb) {
      const sel = document.getElementById(selectId);
      const box = document.getElementById(warningBoxId);
      const txt = document.getElementById(warningTextId);
      const chk = document.getElementById(checkboxId);
      const code = sel?.value || '';
      const info = this._fundingBalances?.[code];
      if (!box || !txt || !info || !(amount > 0)) {
        if (box) box.style.display = 'none';
        if (chk) chk.checked = false;
        return { insufficient: false, available: Number(info?.availableBalance ?? 0), code, name: info?.accountName || code };
      }
      const avail = Number(info.availableBalance ?? 0);
      const insufficient = avail < amount;
      if (insufficient) {
        box.style.display = 'block';
        txt.textContent = `Insufficient balance in ${info.accountName} (${code}) (${this.fmtKes(avail)}) to ${verb} ${this.fmtKes(amount)}.`;
      } else {
        box.style.display = 'none';
        if (chk) chk.checked = false;
      }
      return { insufficient, available: avail, code, name: `${info.accountName} (${code})` };
    },

    updateDriverLoanFundingWarning() {
      const amt = parseFloat(document.getElementById('dloan-principal')?.value || '0') || 0;
      return this._evaluateFundingShortfall('dloan-source-account', amt, 'dloan-balance-warning', 'dloan-balance-warning-text', 'dloan-allow-overdraft', 'disburse');
    },

    updateBusinessLoanFundingWarning() {
      const p = parseFloat(document.getElementById('bloan-repay-principal')?.value || '0') || 0;
      const i = parseFloat(document.getElementById('bloan-repay-interest')?.value || '0') || 0;
      return this._evaluateFundingShortfall('bloan-repay-method', p + i, 'bloan-balance-warning', 'bloan-balance-warning-text', 'bloan-allow-overdraft', 'pay');
    },

    async submitDriverLoanDisburse(e) {
      e.preventDefault();
      const form = e.target;
      const sel = document.getElementById('dloan-source-account');
      const sourceAccountCode = sel?.value || '';
      if (!sourceAccountCode) {
        this.showToast('Validation', 'Please select a Paid From account (Cash - 1010, Bank - 1020, or M-Pesa - 1030).', 'danger');
        return;
      }
      const paymentMethod = sel.options[sel.selectedIndex]?.getAttribute('data-method') || 'Cash';
      const principalAmount = parseFloat(document.getElementById('dloan-principal').value);
      const check = this.updateDriverLoanFundingWarning();
      let allowOverdraft = !!document.getElementById('dloan-allow-overdraft')?.checked;

      if (check.insufficient && !allowOverdraft) {
        const confirmed = confirm(`Insufficient balance in ${check.name} (${this.fmtKes(check.available)}) to disburse ${this.fmtKes(principalAmount)}.\n\nDo you want to proceed and allow an overdraft/shortfall from this account?`);
        if (!confirmed) return;
        allowOverdraft = true;
        const chk = document.getElementById('dloan-allow-overdraft');
        if (chk) chk.checked = true;
      }

      const payload = {
        driverId: parseInt(document.getElementById('dloan-driver').value),
        principalAmount,
        interestRatePercent: parseFloat(document.getElementById('dloan-rate').value) || 0,
        disbursementDate: document.getElementById('dloan-date').value,
        paymentMethod,
        sourceAccountCode,
        allowOverdraft,
        notes: document.getElementById('dloan-desc').value.trim() || null
      };

      await this.withIdempotentSubmit(form, async () => {
        const res = await fetch('/api/accounting/driver-loans/disburse', {
          method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload)
        });
        const data = await res.json().catch(() => ({}));
        if (!res.ok) {
          this.showToast('Disbursement Blocked', data.error || 'Loan disbursement failed.', 'danger');
          return;
        }
        document.getElementById('dloan-principal').value = '';
        if (document.getElementById('dloan-allow-overdraft')) document.getElementById('dloan-allow-overdraft').checked = false;
        this.closeModals();
        this.showToast('Driver loan disbursed.', 'success');
        await this.loadAccountingPage('accounting-dloans');
      });
    },

    async submitDriverLoanRepay(e) {
      e.preventDefault();
      const driverLoanId = parseInt(document.getElementById('dloan-repay-id').value);
      if (!driverLoanId) {
        this.showToast('There is no pending active driver loan selected to repay.', 'error');
        return;
      }
      const payload = {
        driverLoanId,
        principalPaid: parseFloat(document.getElementById('dloan-repay-principal').value),
        interestPaid: parseFloat(document.getElementById('dloan-repay-interest').value) || 0,
        paymentDate: document.getElementById('dloan-repay-date').value,
        paymentMethod: document.getElementById('dloan-repay-method').value,
        reference: document.getElementById('dloan-repay-notes').value.trim() || null
      };
      await this.withIdempotentSubmit(e.target, async () => {
        const res = await fetch('/api/accounting/driver-loans/repay', {
          method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload)
        });
        const data = await res.json().catch(() => ({}));
        if (!res.ok) { this.showToast(data.error || data.message || 'Loan repayment failed.', 'error'); return; }
        document.getElementById('dloan-repay-principal').value = '';
        this.closeModals();
        this.showToast('Driver loan repayment recorded.', 'success');
        await this.loadAccountingPage('accounting-dloans');
      });
    },

    async submitBusinessLoan(e) {
      e.preventDefault();
      const vehVal = document.getElementById('bloan-vehicle').value;
      const sel = document.getElementById('bloan-method');
      const debitAccountCode = sel?.value || '';
      if (!debitAccountCode) {
        this.showToast('Validation', 'Please select a Destination / Asset Account (1010, 1020, 1030, or 1510 Vehicles).', 'danger');
        return;
      }
      const methodVal = sel?.options?.[sel.selectedIndex]?.getAttribute('data-method') || debitAccountCode;
      const paidDirectlyToVehicleAsset = debitAccountCode === '1510' || methodVal === 'DirectVehiclePurchase';
      if (paidDirectlyToVehicleAsset && !vehVal) {
        this.showToast('Validation', 'Please select the Linked Vehicle when loan proceeds are applied directly to a vehicle asset purchase (1510).', 'danger');
        return;
      }
      const payload = {
        lenderName: document.getElementById('bloan-lender').value.trim(),
        principalAmount: parseFloat(document.getElementById('bloan-principal').value),
        interestRatePercent: parseFloat(document.getElementById('bloan-rate').value) || 0,
        startDate: document.getElementById('bloan-date').value,
        vehicleId: vehVal ? parseInt(vehVal) : null,
        paymentMethod: methodVal,
        paidDirectlyToVehicleAsset,
        debitAccountCode,
        notes: document.getElementById('bloan-notes').value.trim() || null
      };
      await this.withIdempotentSubmit(e.target, async () => {
        const res = await fetch('/api/accounting/business-loans', {
          method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload)
        });
        const data = await res.json().catch(() => ({}));
        if (!res.ok) { this.showToast('Loan Creation Blocked', data.error || 'Business loan creation failed.', 'danger'); return; }
        document.getElementById('bloan-lender').value = '';
        document.getElementById('bloan-principal').value = '';
        this.closeModals();
        this.showToast('Business loan created.', 'success');
        await this.loadAccountingPage('accounting-bloans');
      });
    },

    async submitBusinessLoanRepay(e) {
      e.preventDefault();
      const businessLoanId = parseInt(document.getElementById('bloan-repay-id').value);
      if (!businessLoanId) {
        this.showToast('There is no pending active business or vehicle loan selected to repay.', 'error');
        return;
      }
      const sel = document.getElementById('bloan-repay-method');
      const sourceAccountCode = sel?.value || '';
      if (!sourceAccountCode) {
        this.showToast('Validation', 'Please select a Paid From account (Cash - 1010, Bank - 1020, or M-Pesa - 1030).', 'danger');
        return;
      }
      const paymentMethod = sel?.options?.[sel.selectedIndex]?.getAttribute('data-method') || 'Bank';
      const principalPaid = parseFloat(document.getElementById('bloan-repay-principal').value) || 0;
      const interestPaid = parseFloat(document.getElementById('bloan-repay-interest').value) || 0;
      const check = this.updateBusinessLoanFundingWarning();
      let allowOverdraft = !!document.getElementById('bloan-allow-overdraft')?.checked;

      if (check.insufficient && !allowOverdraft) {
        const confirmed = confirm(`Insufficient balance in ${check.name} (${this.fmtKes(check.available)}) to pay ${this.fmtKes(principalPaid + interestPaid)}.\n\nDo you want to proceed and allow an overdraft/shortfall from this account?`);
        if (!confirmed) return;
        allowOverdraft = true;
      }

      const payload = {
        businessLoanId,
        principalPaid,
        interestPaid,
        paymentDate: document.getElementById('bloan-repay-date').value,
        paymentMethod,
        sourceAccountCode,
        allowOverdraft,
        reference: document.getElementById('bloan-repay-notes').value.trim() || null
      };
      await this.withIdempotentSubmit(e.target, async () => {
        const res = await fetch('/api/accounting/business-loans/repay', {
          method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload)
        });
        const data = await res.json().catch(() => ({}));
        if (!res.ok) { this.showToast(data.error || data.message || 'Business loan repayment failed.', 'error'); return; }
        document.getElementById('bloan-repay-principal').value = '';
        if (document.getElementById('bloan-allow-overdraft')) document.getElementById('bloan-allow-overdraft').checked = false;
        this.closeModals();
        this.showToast('Business loan repayment recorded.', 'success');
        await this.loadAccountingPage('accounting-bloans');
      });
    },

    async submitFixedAsset(e) {
      e.preventDefault();
      const vehVal = document.getElementById('asset-vehicle').value;
      const payload = {
        name: document.getElementById('asset-name').value.trim(),
        acquisitionCost: parseFloat(document.getElementById('asset-cost').value),
        salvageValue: parseFloat(document.getElementById('asset-salvage').value) || 0,
        usefulLifeMonths: parseInt(document.getElementById('asset-life').value) || 60,
        acquisitionDate: document.getElementById('asset-date').value,
        vehicleId: vehVal ? parseInt(vehVal) : null,
        paymentMethod: document.getElementById('asset-method').value
      };
      const res = await fetch('/api/accounting/fixed-assets', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload)
      });
      const data = await res.json().catch(() => ({}));
      if (!res.ok) { this.showToast(data.error || 'Fixed asset acquisition failed.', 'error'); return; }
      document.getElementById('asset-name').value = '';
      document.getElementById('asset-cost').value = '';
      this.closeModals();
      this.showToast('Fixed asset saved.', 'success');
      await this.loadAccountingPage('accounting-assets');
    },

    async submitAssetDepreciation(e) {
      e.preventDefault();
      const payload = {
        fixedAssetId: parseInt(document.getElementById('asset-depr-id').value),
        amount: parseFloat(document.getElementById('asset-depr-amount').value),
        depreciationDate: document.getElementById('asset-depr-date').value
      };
      const res = await fetch('/api/accounting/fixed-assets/depreciate', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload)
      });
      const data = await res.json().catch(() => ({}));
      if (!res.ok) { this.showToast(data.error || 'Depreciation failed.', 'error'); return; }
      document.getElementById('asset-depr-amount').value = '';
      this.closeModals();
      this.showToast('Depreciation posted.', 'success');
      await this.loadAccountingPage('accounting-assets');
    },

    async disposeFixedAssetPrompt(assetId, name) {
      const proceedsStr = prompt(`Enter disposal proceeds (KES) for ${name}:`, '0');
      if (proceedsStr === null) return;
      const proceeds = parseFloat(proceedsStr) || 0;
      const res = await fetch('/api/accounting/fixed-assets/dispose', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          fixedAssetId: assetId,
          disposalDate: new Date().toISOString().slice(0, 10),
          disposalProceeds: proceeds,
          paymentMethod: 'Bank'
        })
      });
      const data = await res.json().catch(() => ({}));
      if (!res.ok) { alert(data.error || 'Asset disposal failed.'); return; }
      await this.loadAccountingPage('accounting-assets');
    },

    toggleSubledgerPanel(panelId, forceState) {
      const el = document.getElementById(panelId);
      if (!el) return;
      const show = typeof forceState === 'boolean' ? forceState : el.style.display === 'none';
      el.style.display = show ? '' : 'none';
    },

    switchSavingsTab(tab) {
      const bal = document.getElementById('sav-tab-balances');
      const tx = document.getElementById('sav-tab-tx');
      const btnBal = document.getElementById('sav-tab-btn-balances');
      const btnTx = document.getElementById('sav-tab-btn-tx');
      const showBal = tab !== 'tx';
      if (bal) bal.style.display = showBal ? '' : 'none';
      if (tx) tx.style.display = showBal ? 'none' : '';
      if (btnBal) btnBal.className = showBal ? 'btn btn-primary' : 'btn btn-secondary';
      if (btnTx) btnTx.className = showBal ? 'btn btn-secondary' : 'btn btn-primary';
    },

    resetPrepaymentFilters() {
      ['prep-filter-vehicle', 'prep-filter-from', 'prep-filter-to', 'prep-filter-status'].forEach(id => {
        const el = document.getElementById(id);
        if (el) el.value = '';
      });
      this.loadPrepaymentsLedger();
    },

    switchPrepaymentTab(tab) {
      const bal = document.getElementById('prep-tab-balances');
      const mov = document.getElementById('prep-tab-movements');
      const btnBal = document.getElementById('prep-tab-btn-balances');
      const btnMov = document.getElementById('prep-tab-btn-movements');
      const showBal = tab !== 'movements';
      if (bal) bal.style.display = showBal ? '' : 'none';
      if (mov) mov.style.display = showBal ? 'none' : '';
      if (btnBal) btnBal.className = showBal ? 'btn btn-primary' : 'btn btn-secondary';
      if (btnMov) btnMov.className = showBal ? 'btn btn-secondary' : 'btn btn-primary';
    },

    // Workstream F: Report Exports
    exportAccountingReport(reportType, format) {
      const params = new URLSearchParams({ format: format || 'xlsx' });
      if (reportType === 'trial-balance') {
        const d = document.getElementById('acct-tb-date')?.value;
        if (d) params.set('asOfDate', d);
      } else if (reportType === 'balance-sheet') {
        const d = document.getElementById('acct-bs-date')?.value;
        if (d) params.set('asOfDate', d);
      } else if (reportType === 'income-statement') {
        const f = document.getElementById('acct-pl-from')?.value, t = document.getElementById('acct-pl-to')?.value;
        if (f) params.set('fromDate', f);
        if (t) params.set('toDate', t);
      } else if (reportType === 'cash-flow') {
        const f = document.getElementById('acct-cf-from')?.value, t = document.getElementById('acct-cf-to')?.value;
        if (f) params.set('fromDate', f);
        if (t) params.set('toDate', t);
      } else if (reportType === 'general-ledger') {
        const a = document.getElementById('acct-gl-select')?.value;
        const f = document.getElementById('acct-gl-from')?.value, t = document.getElementById('acct-gl-to')?.value;
        if (a) params.set('accountCode', a);
        if (f) params.set('fromDate', f);
        if (t) params.set('toDate', t);
      }
      window.location.href = `/api/accounting/export/${reportType}?${params.toString()}`;
    },

    // Unified Phase 3 Accounting Page Loader
    async loadAccountingPage(section, page = 1, periodId = null) {
      this._initDateRange();
      this.applyAccountingPermissions();
      await this._ensureAccountingDropdowns();
      const canEdit = this.isAccountingEditor();

      if (section === 'accounting-savings') {
        await this._populateDriversAndVehicles();
        const drvId = document.getElementById('sav-filter-driver')?.value || '';
        const res = await fetch(`/api/accounting/driver-savings${drvId ? '?driverId=' + drvId : ''}`);
        const rows = res.ok ? await res.json() : [];
        const byDriver = new Map();
        let totalContrib = 0, totalWithdraw = 0;
        rows.forEach(r => {
          const isContrib = r.movementType === 'Contribution' || r.movementType === 1;
          const amt = Number(r.amount || 0);
          if (isContrib) totalContrib += amt; else totalWithdraw += amt;
          const cur = byDriver.get(r.driverId) || { name: r.driverName, contrib: 0, withdraw: 0 };
          if (isContrib) cur.contrib += amt; else cur.withdraw += amt;
          byDriver.set(r.driverId, cur);
        });
        document.getElementById('sav-kpis').innerHTML = `
          <div class="kpi-card" style="border-top:3px solid #10B981;"><span class="kpi-title">Total Contributed</span><div class="kpi-value" style="color:#10B981;">KES ${this.fmtKes(totalContrib)}</div><small style="color:var(--text-muted);">All driver deposits</small></div>
          <div class="kpi-card" style="border-top:3px solid #EF4444;"><span class="kpi-title">Total Withdrawn</span><div class="kpi-value" style="color:#EF4444;">KES ${this.fmtKes(totalWithdraw)}</div><small style="color:var(--text-muted);">Paid out to drivers</small></div>
          <div class="kpi-card" style="border-top:3px solid #3B82F6;"><span class="kpi-title">Net Savings Held (2130)</span><div class="kpi-value" style="color:#3B82F6;">KES ${this.fmtKes(totalContrib - totalWithdraw)}</div><small style="color:var(--text-muted);">Current driver savings balance</small></div>
        `;
        const balBody = document.getElementById('acct-sav-balances-body');
        balBody.innerHTML = byDriver.size ? Array.from(byDriver.values()).map(d =>
          `<tr><td>${this.escapeHtml(d.name)}</td><td class="num">${this.fmtKes(d.contrib)}</td><td class="num">${this.fmtKes(d.withdraw)}</td><td class="num"><strong>${this.fmtKes(d.contrib - d.withdraw)}</strong></td></tr>`
        ).join('') : '<tr><td colspan="4" style="text-align:center;">No driver savings records.</td></tr>';
        const txBody = document.getElementById('acct-sav-tx-body');
        txBody.innerHTML = rows.length ? rows.map(r =>
          `<tr><td>${(r.transactionDate || '').slice(0, 10)}</td><td>${this.escapeHtml(r.driverName)}</td><td>${r.movementType === 1 || r.movementType === 'Contribution' ? 'Contribution' : 'Withdrawal'}</td><td>${this.escapeHtml(r.paymentMethod)}</td><td class="num">${this.fmtKes(r.amount)}</td><td>${this.escapeHtml(r.reference || '')}</td><td>${r.journalEntryId ? 'JE #' + r.journalEntryId : '-'}</td></tr>`
        ).join('') : '<tr><td colspan="7" style="text-align:center;">No savings transactions.</td></tr>';
      } else if (section === 'accounting-dloans') {
        await this._populateDriversAndVehicles();
        const drvId = document.getElementById('dloan-filter-driver')?.value || '';
        const res = await fetch(`/api/accounting/driver-loans${drvId ? '?driverId=' + drvId : ''}`);
        const loans = res.ok ? await res.json() : [];
        let totP = 0, totR = 0, totBal = 0;
        loans.forEach(l => { const p = Number(l.principalAmount || 0); const out = Number(l.outstandingPrincipal ?? l.outstandingBalance ?? 0); totP += p; totR += (p - out); totBal += out; });
        document.getElementById('dloan-kpis').innerHTML = `
          <div class="kpi-card" style="border-top:3px solid #3B82F6;"><span class="kpi-title">Total Disbursed</span><div class="kpi-value" style="color:#3B82F6;">KES ${this.fmtKes(totP)}</div><small style="color:var(--text-muted);">All driver loans issued</small></div>
          <div class="kpi-card" style="border-top:3px solid #10B981;"><span class="kpi-title">Principal Repaid</span><div class="kpi-value" style="color:#10B981;">KES ${this.fmtKes(totR)}</div><small style="color:var(--text-muted);">Collected back from drivers</small></div>
          <div class="kpi-card" style="border-top:3px solid #F59E0B;"><span class="kpi-title">Still Owed (1130)</span><div class="kpi-value" style="color:#F59E0B;">KES ${this.fmtKes(totBal)}</div><small style="color:var(--text-muted);">Outstanding driver loans</small></div>
        `;
        const repaySel = document.getElementById('dloan-repay-id');
        if (repaySel) repaySel.innerHTML = loans.filter(l => (l.status === 'Active' || l.status === 1 || l.status === undefined) && Number(l.outstandingPrincipal ?? l.outstandingBalance ?? 0) > 0).map(l => `<option value="${l.id}">#${l.id} — ${this.escapeHtml(l.driverName)} (Bal: ${this.fmtKes(l.outstandingPrincipal ?? l.outstandingBalance ?? 0)})</option>`).join('') || '<option value="">No pending active loans</option>';
        document.getElementById('acct-dloans-body').innerHTML = loans.length ? loans.map(l => {
          const p = Number(l.principalAmount || 0), out = Number(l.outstandingPrincipal ?? l.outstandingBalance ?? 0);
          return `<tr><td>#${l.id}</td><td>${this.escapeHtml(l.driverName)}</td><td>${(l.disbursementDate || '').slice(0, 10)}</td><td class="num">${this.fmtKes(p)}</td><td class="num">${this.fmtKes(p - out)}</td><td class="num"><strong>${this.fmtKes(out)}</strong></td><td>${this.escapeHtml(String(l.status))}</td><td>${canEdit && out > 0 ? `<button class="btn btn-secondary" style="padding:2px 8px;font-size:0.75rem;" onclick="FleetLedger.openModal('modal-subledger-dloan-repay');document.getElementById('dloan-repay-id').value='${l.id}';">Repay</button>` : '-'}</td></tr>`;
        }).join('') : '<tr><td colspan="8" style="text-align:center; padding:24px;">No driver loans recorded.</td></tr>';
      } else if (section === 'accounting-bloans') {
        await this._populateDriversAndVehicles();
        const res = await fetch('/api/accounting/business-loans');
        const loans = res.ok ? await res.json() : [];
        let totP = 0, totR = 0, totBal = 0;
        loans.forEach(l => { const p = Number(l.principalAmount || 0); const out = Number(l.outstandingPrincipal ?? l.outstandingBalance ?? 0); totP += p; totR += (p - out); totBal += out; });
        document.getElementById('bloan-kpis').innerHTML = `
          <div class="kpi-card" style="border-top:3px solid #3B82F6;"><span class="kpi-title">Total Borrowed</span><div class="kpi-value" style="color:#3B82F6;">KES ${this.fmtKes(totP)}</div><small style="color:var(--text-muted);">Total loan principal</small></div>
          <div class="kpi-card" style="border-top:3px solid #10B981;"><span class="kpi-title">Principal Repaid</span><div class="kpi-value" style="color:#10B981;">KES ${this.fmtKes(totR)}</div><small style="color:var(--text-muted);">Paid back to lenders</small></div>
          <div class="kpi-card" style="border-top:3px solid #EF4444;"><span class="kpi-title">Outstanding Debt (2210)</span><div class="kpi-value" style="color:#EF4444;">KES ${this.fmtKes(totBal)}</div><small style="color:var(--text-muted);">Remaining business loans</small></div>
        `;
        const repaySel = document.getElementById('bloan-repay-id');
        if (repaySel) repaySel.innerHTML = loans.filter(l => (l.status === 'Active' || l.status === 1 || l.status === undefined) && Number(l.outstandingPrincipal ?? l.outstandingBalance ?? 0) > 0).map(l => `<option value="${l.id}">#${l.id} — ${this.escapeHtml(l.lenderName)} (Bal: ${this.fmtKes(l.outstandingPrincipal ?? l.outstandingBalance ?? 0)})</option>`).join('') || '<option value="">No pending active loans</option>';
        document.getElementById('acct-bloans-body').innerHTML = loans.length ? loans.map(l => {
          const p = Number(l.principalAmount || 0), out = Number(l.outstandingPrincipal ?? l.outstandingBalance ?? 0);
          return `<tr><td>#${l.id}</td><td>${this.escapeHtml(l.lenderName)}</td><td>${l.vehicleId ? ('Vehicle #' + l.vehicleId) : 'General Fleet'}</td><td>${(l.startDate || '').slice(0, 10)}</td><td class="num">${this.fmtKes(p)}</td><td class="num">${this.fmtKes(p - out)}</td><td class="num"><strong>${this.fmtKes(out)}</strong></td><td>${this.escapeHtml(String(l.status))}</td><td>${canEdit && out > 0 ? `<button class="btn btn-secondary" style="padding:2px 8px;font-size:0.75rem;" onclick="FleetLedger.openModal('modal-subledger-bloan-repay');document.getElementById('bloan-repay-id').value='${l.id}';">Repay</button>` : '-'}</td></tr>`;
        }).join('') : '<tr><td colspan="9" style="text-align:center; padding:24px;">No business loans recorded.</td></tr>';
      } else if (section === 'accounting-assets') {
        await this._populateDriversAndVehicles();
        const res = await fetch('/api/accounting/fixed-assets');
        const assets = res.ok ? await res.json() : [];
        let cost = 0, depr = 0, nbv = 0;
        assets.forEach(a => { cost += Number(a.acquisitionCost || 0); depr += Number(a.accumulatedDepreciation || 0); nbv += Number(a.netBookValue || 0); });
        document.getElementById('asset-kpis').innerHTML = `
          <div class="kpi-card" style="border-top:3px solid #3B82F6;"><span class="kpi-title">Purchase Cost</span><div class="kpi-value" style="color:#3B82F6;">KES ${this.fmtKes(cost)}</div><small style="color:var(--text-muted);">Gross asset value</small></div>
          <div class="kpi-card" style="border-top:3px solid #F59E0B;"><span class="kpi-title">Depreciation (1590)</span><div class="kpi-value" style="color:#F59E0B;">KES ${this.fmtKes(depr)}</div><small style="color:var(--text-muted);">Wear &amp; tear recorded</small></div>
          <div class="kpi-card" style="border-top:3px solid #10B981;"><span class="kpi-title">Current Book Value</span><div class="kpi-value" style="color:#10B981;">KES ${this.fmtKes(nbv)}</div><small style="color:var(--text-muted);">Net asset value</small></div>
        `;
        const deprSel = document.getElementById('asset-depr-id');
        if (deprSel) deprSel.innerHTML = assets.filter(a => String(a.status) === 'Active' || a.status === 1).map(a => `<option value="${a.id}">${this.escapeHtml(a.assetCode)} — ${this.escapeHtml(a.name)}</option>`).join('') || '<option value="">No active assets</option>';
        document.getElementById('acct-assets-body').innerHTML = assets.length ? assets.map(a => {
          const isActive = String(a.status) === 'Active' || a.status === 1;
          return `<tr><td>${this.escapeHtml(a.name)}</td><td>${this.escapeHtml(a.assetCode || '')}</td><td>${this.escapeHtml(a.vehicleRegistration || '-')}</td><td>${(a.acquisitionDate || '').slice(0, 10)}</td><td class="num">${this.fmtKes(a.acquisitionCost)}</td><td class="num">${this.fmtKes(a.accumulatedDepreciation)}</td><td class="num"><strong>${this.fmtKes(a.netBookValue)}</strong></td><td>${this.escapeHtml(String(a.status))}</td><td>${canEdit && isActive ? `<button class="btn btn-secondary" style="padding:2px 8px;font-size:0.75rem;" onclick="FleetLedger.disposeFixedAssetPrompt(${a.id}, '${this.escapeHtml(a.name)}')">Dispose</button>` : '-'}</td></tr>`;
        }).join('') : '<tr><td colspan="9" style="text-align:center;">No fixed assets recorded.</td></tr>';
        const depPerEl = document.getElementById('acct-depr-period');
        if (depPerEl && !depPerEl.value) depPerEl.value = new Date().toISOString().slice(0, 7);
        await this.loadVehicleRoiScorecard();
      } else if (section === 'accounting-coa') {
        const res = await fetch('/api/accounting/accounts');
        const rows = res.ok ? await res.json() : [];
        document.getElementById('acct-coa-body').innerHTML = rows.map(a =>
          `<tr><td><a href="#" onclick="event.preventDefault();FleetLedger.drillDownToGl('${a.code}')"><strong>${a.code}</strong></a></td><td><a href="#" onclick="event.preventDefault();FleetLedger.drillDownToGl('${a.code}')">${this.escapeHtml(a.name)}</a></td><td>${this.escapeHtml(a.category)}</td><td>${this.escapeHtml(a.normalBalance)}</td><td class="num">${this.fmtKes(a.currentBalance ?? a.balance ?? 0)}</td></tr>`
        ).join('');
      } else if (section === 'accounting-journals') {
        this._journalPage = page || 1;
        const params = new URLSearchParams({ page: this._journalPage, pageSize: 25 });
        const f = document.getElementById('acct-jrn-from')?.value, t = document.getElementById('acct-jrn-to')?.value;
        const src = document.getElementById('acct-jrn-source')?.value.trim(), st = document.getElementById('acct-jrn-status')?.value;
        const acct = document.getElementById('acct-jrn-account')?.value, rf = document.getElementById('acct-jrn-ref')?.value.trim();
        if (f) params.set('fromDate', f);
        if (t) params.set('toDate', t);
        if (src) params.set('sourceType', src);
        if (st) params.set('status', st);
        if (acct) params.set('accountCode', acct);
        if (rf) params.set('reference', rf);
        const res = await fetch(`/api/accounting/journals/paged?${params.toString()}`);
        const data = res.ok ? await res.json() : { items: [], totalCount: 0, page: 1, totalPages: 1 };
        const items = data.items || [];
        document.getElementById('acct-journals-body').innerHTML = items.length ? items.map(j =>
          `<tr><td><div>${this.escapeHtml(j.journalReference || '')}</div>${j.sourceRecordId ? `<div style="font-size:0.75rem;color:var(--text-muted);">Ref: ${this.escapeHtml(j.sourceRecordId)}</div>` : ''}</td><td>${(j.accountingDate || '').slice(0, 10)}</td><td>${this.escapeHtml(j.sourceType)}</td><td>${this.escapeHtml(j.description)}</td><td class="num">${this.fmtKes(j.totalDebits)}</td><td class="num">${this.fmtKes(j.totalCredits)}</td><td>${this.escapeHtml(j.status)}</td><td>${canEdit && j.status === 'Posted' ? `<button class="btn btn-secondary" style="padding:2px 8px;font-size:0.75rem;" onclick="FleetLedger.reverseJournalEntry(${j.id})">Reverse</button>` : '-'}</td></tr>`
        ).join('') : '<tr><td colspan="8" style="text-align:center;">No matching journal entries.</td></tr>';
        const pag = document.getElementById('acct-jrn-pagination');
        if (pag) {
          const totalPages = Math.max(1, Math.ceil((data.totalCount || 0) / (data.pageSize || 25)));
          pag.innerHTML = `
            <span style="font-size:0.85rem;color:var(--text-muted);">Showing page ${data.page} of ${totalPages} (${data.totalCount} total)</span>
            <div style="display:flex;gap:8px;">
              <button class="btn btn-secondary" ${data.page <= 1 ? 'disabled' : ''} onclick="FleetLedger.loadAccountingPage('accounting-journals', ${data.page - 1})">Previous</button>
              <button class="btn btn-secondary" ${data.page >= totalPages ? 'disabled' : ''} onclick="FleetLedger.loadAccountingPage('accounting-journals', ${data.page + 1})">Next</button>
            </div>
          `;
        }
      } else if (section === 'accounting-gl') {
        this._initDateRange('acct-gl-from', 'acct-gl-to');
        await this.loadGeneralLedgerDrilldown();
      } else if (section === 'accounting-tb') {
        const { toDate } = this._initDateRange(null, 'acct-tb-date');
        const res = await fetch(`/api/accounting/trial-balance?asOfDate=${toDate}`);
        const tb = res.ok ? await res.json() : { rows: [] };
        document.getElementById('acct-tb-badge').innerHTML = tb.isBalanced ? '<span class="badge badge-success">Balanced</span>' : '<span class="badge badge-danger">Unbalanced</span>';
        const tbMeta = document.getElementById('acct-tb-meta');
        if (tbMeta) tbMeta.textContent = `As of ${toDate}  |  Reporting Currency: KES`;
        const rows = (tb.rows || []).map(r =>
          `<tr class="stmt-indent" style="cursor:pointer;" onclick="FleetLedger.drillDownToGl('${r.accountCode}')"><td><strong>${r.accountCode}</strong></td><td>${this.escapeHtml(r.accountName)}</td><td>${this.escapeHtml(r.category)}</td><td class="num">${this.fmtKes(r.debitBalance)}</td><td class="num">${this.fmtKes(r.creditBalance)}</td></tr>`
        ).join('');
        const totalRow = `<tr class="stmt-grand-total"><td colspan="3">TOTALS</td><td class="num">${this.fmtKes(tb.totalDebits)}</td><td class="num">${this.fmtKes(tb.totalCredits)}</td></tr>`;
        document.getElementById('acct-tb-body').innerHTML = rows + totalRow;
      } else if (section === 'accounting-pl') {
        const { fromDate, toDate } = this._initDateRange('acct-pl-from', 'acct-pl-to');
        const res = await fetch(`/api/accounting/income-statement?fromDate=${fromDate}&toDate=${toDate}`);
        const pl = res.ok ? await res.json() : {};
        const plMeta = document.getElementById('acct-pl-meta');
        if (plMeta) plMeta.textContent = `For the Period ${fromDate} to ${toDate}  |  Reporting Currency: KES`;
        document.getElementById('acct-pl-body').innerHTML = [
          '<tr class="stmt-section-hdr"><td colspan="2">Revenue</td></tr>',
          `<tr class="stmt-indent"><td>Operating Remittance Revenue (4010)</td><td class="num">${this.fmtKes(pl.operatingRevenue)}</td></tr>`,
          `<tr class="stmt-indent"><td>Other Operating Income</td><td class="num">${this.fmtKes(pl.otherRevenue)}</td></tr>`,
          `<tr class="stmt-subtotal"><td>Total Revenue</td><td class="num">${this.fmtKes(pl.totalRevenue)}</td></tr>`,
          '<tr class="stmt-section-hdr"><td colspan="2">Expenses</td></tr>',
          `<tr class="stmt-indent"><td>Direct Vehicle Costs (Operating)</td><td class="num">${this.fmtKes(pl.directOperatingExpenses)}</td></tr>`,
          `<tr class="stmt-indent"><td>General &amp; Admin Overhead</td><td class="num">${this.fmtKes(pl.administrativeExpenses)}</td></tr>`,
          `<tr class="stmt-indent"><td>Depreciation Expenses</td><td class="num">${this.fmtKes(pl.depreciationExpenses)}</td></tr>`,
          `<tr class="stmt-indent"><td>Loan Interest Expenses</td><td class="num">${this.fmtKes(pl.interestExpenses)}</td></tr>`,
          `<tr class="stmt-subtotal"><td>Total Expenses</td><td class="num">${this.fmtKes((pl.directOperatingExpenses || 0) + (pl.administrativeExpenses || 0) + (pl.depreciationExpenses || 0) + (pl.interestExpenses || 0))}</td></tr>`,
          `<tr class="stmt-grand-total"><td>Net Profit / (Loss) for the Period</td><td class="num">${this.fmtKes(pl.netProfitLoss)}</td></tr>`
        ].join('');
      } else if (section === 'accounting-bs') {
        const { toDate } = this._initDateRange(null, 'acct-bs-date');
        const bsVeh = document.getElementById('acct-bs-vehicle')?.value || '';
        const res = await fetch(`/api/accounting/balance-sheet?asOfDate=${toDate}${bsVeh ? '&vehicleId=' + bsVeh : ''}`);
        const bs = res.ok ? await res.json() : {};
        document.getElementById('acct-bs-eq-badge').innerHTML = bs.isBalanced ? '<span class="badge badge-success">Assets = L + E</span>' : '<span class="badge badge-danger">Out of Balance</span>';
        const bsMeta = document.getElementById('acct-bs-meta');
        if (bsMeta) bsMeta.textContent = `As at ${toDate}  |  Reporting Currency: KES`;
        const rowFn = l => `<tr class="stmt-indent" style="cursor:pointer;" onclick="FleetLedger.drillDownToGl('${l.accountCode}')"><td>${l.accountCode} — ${this.escapeHtml(l.accountName)}</td><td class="num">${this.fmtKes(l.amount)}</td></tr>`;
        document.getElementById('acct-bs-body').innerHTML = [
          '<tr class="stmt-section-hdr"><td colspan="2">Assets</td></tr>',
          ...(bs.assetLines || []).map(rowFn),
          `<tr class="stmt-grand-total"><td>Total Assets</td><td class="num">${this.fmtKes(bs.totalAssets)}</td></tr>`,
          '<tr class="stmt-section-hdr"><td colspan="2">Liabilities</td></tr>',
          ...(bs.liabilityLines || []).map(rowFn),
          `<tr class="stmt-subtotal"><td>Total Liabilities</td><td class="num">${this.fmtKes(bs.totalLiabilities)}</td></tr>`,
          '<tr class="stmt-section-hdr"><td colspan="2">Owner Equity</td></tr>',
          ...(bs.equityLines || []).map(rowFn),
          `<tr class="stmt-subtotal"><td>Total Equity (incl. Earnings)</td><td class="num">${this.fmtKes(bs.totalEquity)}</td></tr>`,
          `<tr class="stmt-grand-total"><td>Total Liabilities &amp; Equity</td><td class="num">${this.fmtKes((bs.totalLiabilities || 0) + (bs.totalEquity || 0))}</td></tr>`
        ].join('');
      } else if (section === 'accounting-cf') {
        const { fromDate, toDate } = this._initDateRange('acct-cf-from', 'acct-cf-to');
        const cfVeh = document.getElementById('acct-cf-vehicle')?.value || '';
        const res = await fetch(`/api/accounting/cash-flow?fromDate=${fromDate}&toDate=${toDate}${cfVeh ? '&vehicleId=' + cfVeh : ''}`);
        const cf = res.ok ? await res.json() : {};
        const cfMeta = document.getElementById('acct-cf-meta');
        if (cfMeta) cfMeta.textContent = `For the Period ${fromDate} to ${toDate}  |  Reporting Currency: KES`;
        document.getElementById('acct-cf-body').innerHTML = [
          '<tr class="stmt-section-hdr"><td colspan="2">Cash Flows by Activity</td></tr>',
          `<tr class="stmt-indent"><td>Net Cash from Operating Activities</td><td class="num">${this.fmtKes(cf.netOperatingCashFlow)}</td></tr>`,
          `<tr class="stmt-indent"><td>Net Cash from Investing Activities</td><td class="num">${this.fmtKes(cf.netInvestingCashFlow)}</td></tr>`,
          `<tr class="stmt-indent"><td>Net Cash from Financing Activities</td><td class="num">${this.fmtKes(cf.netFinancingCashFlow)}</td></tr>`,
          `<tr class="stmt-subtotal"><td>Net Increase / (Decrease) in Cash</td><td class="num">${this.fmtKes(cf.netCashChange)}</td></tr>`,
          '<tr class="stmt-section-hdr"><td colspan="2">Cash &amp; Bank Reconciliation</td></tr>',
          `<tr class="stmt-indent"><td>Opening Cash &amp; Bank Balance</td><td class="num">${this.fmtKes(cf.openingCashBalance)}</td></tr>`,
          `<tr class="stmt-grand-total"><td>Closing Cash &amp; Bank Balance</td><td class="num">${this.fmtKes(cf.closingCashBalance)}</td></tr>`,
          `<tr class="stmt-indent"><td>GL Cash &amp; Bank Change (${cf.isReconciled ? 'Reconciled' : 'Mismatch'})</td><td class="num">${this.fmtKes(cf.glCashAndBankChange)}</td></tr>`
        ].join('');
      } else if (section === 'accounting-recon') {
        const { toDate } = this._initDateRange(null, 'acct-recon-date');
        const res = await fetch(`/api/accounting/reconciliation?asOfDate=${toDate}`);
        const recon = res.ok ? await res.json() : { items: [] };
        document.getElementById('acct-recon-body').innerHTML = (recon.items || []).map(r =>
          `<tr><td>${this.escapeHtml(r.subledgerName)}</td><td><a href="#" onclick="event.preventDefault();FleetLedger.drillDownToGl('${r.accountCode}')">${this.escapeHtml(r.accountCode)}</a></td><td class="num">${this.fmtKes(r.expectedSubledgerBalance)}</td><td class="num">${this.fmtKes(r.generalLedgerBalance)}</td><td class="num">${this.fmtKes(r.difference)}</td><td><span class="badge ${r.isReconciled ? 'badge-success' : 'badge-danger'}">${r.isReconciled ? 'Matched' : 'Mismatch'}</span></td></tr>`
        ).join('');
      } else if (section === 'accounting-periods') {
        const res = await fetch('/api/accounting/periods');
        const rows = res.ok ? await res.json() : [];
        await this.loadMonthEndWorkflow(periodId || null, rows);
        document.getElementById('acct-periods-body').innerHTML = rows.map(p => {
          const isClosed = p.status === 'Closed' || p.status === 2;
          const act = !canEdit ? '-' : (isClosed
            ? `<button class="btn btn-secondary" style="padding:2px 8px;font-size:0.75rem;" onclick="FleetLedger.reopenAccountingPeriod(${p.id})">Reopen</button>`
            : `<div style="display:inline-flex; gap:6px; flex-wrap:wrap;">
                         <button class="btn btn-secondary" style="padding:2px 8px;font-size:0.75rem;" onclick="FleetLedger.loadMonthEndWorkflow(${p.id})">Checklist</button>
                         <button class="btn btn-primary" style="padding:2px 8px;font-size:0.75rem;" onclick="FleetLedger.closeAccountingPeriod(${p.id}, this)">Close Period</button>
                       </div>`);
          return `<tr><td><strong>${this.escapeHtml(p.name)}</strong> (${this.escapeHtml(p.periodCode)})</td><td>${(p.startDate || '').slice(0, 10)} to ${(p.endDate || '').slice(0, 10)}</td><td><span class="badge ${isClosed ? 'badge-secondary' : 'badge-success'}">${isClosed ? 'Closed' : 'Open'}</span></td><td>${act}</td></tr>`;
        }).join('');
      }
    }
  });

  // Global Administration & Shared Modal convenience aliases
  window.loadRolesMatrix = () => window.FleetLedger.loadRolesMatrix();
  window.saveRolesMatrix = () => window.FleetLedger.saveRolesMatrix();
  window.resetRolesMatrix = () => window.FleetLedger.resetRolesMatrix();
  window.openExpenseModal = (opts) => window.FleetLedger.openExpenseModal(opts);
  window.openServiceDowntimeModal = (opts) => window.FleetLedger.openServiceDowntimeModal(opts);

  // Launch on DOM ready
  document.addEventListener('DOMContentLoaded', () => {
    window.FleetLedger.init();
  });
})();
