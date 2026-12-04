
    let _cachedUsers = [];

    const ROLE_BADGE_MAP = {
      Owner: { label: '👑 Owner', cls: 'badge-success', desc: 'Superuser. Full access across all modules, sole role delegator, and final approver for ≥ KES 50,000 reversals and server backups.' },
      FinanceOfficer: { label: '💼 Finance Officer', cls: 'badge-info', desc: 'Full financial management: remittances, bank reconciliation, expenses, accounting, and < KES 50,000 reversals. Reversals ≥ 50k queue for Owner approval.' },
      FleetManager: { label: '🚗 Fleet Manager', cls: 'badge-primary', desc: 'Full control of Drivers, Vehicles, Shifts, Routes, Maintenance & Expenses. Read-only for remittances and zero access to Admin/Backups.' },
      OperationsOfficer: { label: '📋 Operations Officer', cls: 'badge-warning', desc: 'Day-to-day fleet operations: log shifts, driver handovers, driver edits, and daily remittance receipts. Zero reversal or Admin access.' },
      Auditor: { label: '🔍 Auditor', cls: 'badge-secondary', desc: 'Strictly read-only inspection across fleet, financial, accounting, users & audit trail with CSV export. All write/edit actions return 403.' },
      Admin: { label: '🛡️ Admin (Legacy)', cls: 'badge-secondary', desc: 'Legacy operational admin across fleet, settings & non-Owner users. Cannot modify role permissions or restore backups (Owner only).' },
      Viewer: { label: '👁️ Viewer (Legacy)', cls: 'badge-secondary', desc: 'Legacy read-only observer across dashboards, vehicles, drivers & financial summaries.' }
    };

    function formatLastLogin(dt) {
      if (!dt) return '<span style="color:var(--text-muted); font-size:0.78rem;">Never signed in</span>';
      try {
        const d = new Date(dt);
        if (Number.isNaN(d.getTime())) return '-';
        return `<span style="font-size:0.8rem;">${d.toLocaleDateString()} ${d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}</span>`;
      } catch (_) {
        return '-';
      }
    }

    function renderUsersTable() {
      const tbody = document.getElementById('users-tbody');
      if (!tbody) return;
      const esc = window.FleetLedger?.escapeHtml ? (v => window.FleetLedger.escapeHtml(v)) : (v => String(v ?? ''));
      const canManageUsers = !window.FleetLedger?.hasPermission || window.FleetLedger.hasPermission('admin.users');
      const canDelegateRoles = !window.FleetLedger?.hasPermission || window.FleetLedger.hasPermission('admin.roles');
      const currentRole = String(window.FleetLedger?.currentUser?.role || '').toLowerCase();
      const isCallerOwner = currentRole === 'owner';

      const search = (document.getElementById('users-search-input')?.value || '').trim().toLowerCase();
      const roleFilter = document.getElementById('users-role-filter')?.value || '';

      const filtered = _cachedUsers.filter(u => {
        if (roleFilter && String(u.role) !== roleFilter) return false;
        if (search) {
          const hay = `${u.username || ''} ${u.fullName || ''} ${u.email || ''} ${u.phoneNumber || ''} ${u.role || ''}`.toLowerCase();
          if (!hay.includes(search)) return false;
        }
        return true;
      });

      const countEl = document.getElementById('users-showing-count');
      if (countEl) {
        countEl.textContent = filtered.length === _cachedUsers.length
          ? `${_cachedUsers.length} user(s)`
          : `Showing ${filtered.length} of ${_cachedUsers.length}`;
      }

      if (filtered.length === 0) {
        tbody.innerHTML = '<tr><td colspan="5" style="text-align:center; padding:22px; color:var(--text-muted);">No system users match the current filter.</td></tr>';
        return;
      }

      tbody.innerHTML = '';
      filtered.forEach(u => {
        const tr = document.createElement('tr');
        const roleMeta = ROLE_BADGE_MAP[u.role] || { label: u.role, cls: 'badge-secondary' };
        const roleCell = canDelegateRoles
          ? `<select onchange="changeUserRole(${u.id}, this.value)" class="form-control" style="width: auto; min-width: 175px; display: inline-block; padding:5px 8px; font-size:0.82rem;">
              <option value="Owner" ${u.role === 'Owner' ? 'selected' : ''} ${!isCallerOwner ? 'disabled' : ''}>👑 Owner</option>
              <option value="FinanceOfficer" ${u.role === 'FinanceOfficer' ? 'selected' : ''}>💼 Finance Officer</option>
              <option value="FleetManager" ${u.role === 'FleetManager' ? 'selected' : ''}>🚗 Fleet Manager</option>
              <option value="OperationsOfficer" ${u.role === 'OperationsOfficer' ? 'selected' : ''}>📋 Operations Officer</option>
              <option value="Auditor" ${u.role === 'Auditor' ? 'selected' : ''}>🔍 Auditor</option>
              <option value="Admin" ${u.role === 'Admin' ? 'selected' : ''}>Admin (Legacy)</option>
              <option value="Viewer" ${u.role === 'Viewer' ? 'selected' : ''}>Viewer (Legacy)</option>
            </select>`
          : `<span class="badge ${roleMeta.cls}">${esc(roleMeta.label)}</span>`;

        const isSelf = String(window.FleetLedger?.currentUser?.username || '').toLowerCase() === String(u.username || '').toLowerCase();
        const actionsCell = `<div style="display:inline-flex; gap:6px; flex-wrap:nowrap; justify-content:flex-end;">
             <button type="button" class="btn btn-secondary" style="font-size:0.78rem; padding:5px 9px;" onclick="viewUser(${u.id})" title="View user details &amp; permissions">👁️ View</button>
             ${canManageUsers ? `
               <button type="button" class="btn btn-secondary" style="font-size:0.78rem; padding:5px 9px;" onclick="editUser(${u.id})" title="Edit user details">✏️ Edit</button>
               <button type="button" class="btn btn-secondary" style="font-size:0.78rem; padding:5px 9px;" data-username="${esc(u.username)}" onclick="resetUserPassword(${u.id}, this.dataset.username)" title="Reset password">🔑 Reset</button>
               <button type="button" class="btn btn-secondary" style="font-size:0.78rem; padding:5px 9px; color:var(--color-danger); border-color:var(--color-danger);" ${isSelf ? 'disabled title="Cannot delete active signed-in user"' : 'title="Delete user"'} onclick="deleteUser(${u.id})">🗑️ Delete</button>
             ` : ''}
           </div>`;

        const contactLines = [];
        if (u.email) contactLines.push(`<div>${esc(u.email)}</div>`);
        if (u.phoneNumber) contactLines.push(`<div style="font-size:0.76rem; color:var(--text-muted);">📞 ${esc(u.phoneNumber)}</div>`);
        if (contactLines.length === 0) contactLines.push('<span style="color:var(--text-muted);">-</span>');

        tr.innerHTML = `
          <td>
            <div style="font-weight:600; color:var(--text-primary);">${esc(u.fullName)}</div>
            <div style="font-size:0.76rem; color:var(--text-muted);">@${esc(u.username)}${isSelf ? ' <span class="badge badge-info" style="font-size:0.65rem;">You</span>' : ''}</div>
          </td>
          <td>${contactLines.join('')}</td>
          <td>${roleCell}</td>
          <td>${formatLastLogin(u.lastLoginAt)}</td>
          <td>${actionsCell}</td>
        `;
        tbody.appendChild(tr);
      });
    }
    window.renderUsersTable = renderUsersTable;

    async function loadUsers() {
      try {
        const res = await fetch('/api/users');
        if (!res.ok) return;
        const users = await res.json().catch(() => []);
        if (!Array.isArray(users)) return;
        _cachedUsers = users;

        const totalEl = document.getElementById('users-stat-total');
        const privEl = document.getElementById('users-stat-privileged');
        const opsEl = document.getElementById('users-stat-ops');
        if (totalEl) totalEl.textContent = String(users.length);
        if (privEl) privEl.textContent = String(users.filter(u => u.role === 'Owner' || u.role === 'FinanceOfficer' || u.role === 'Admin').length);
        if (opsEl) opsEl.textContent = String(users.filter(u => u.role === 'FleetManager' || u.role === 'OperationsOfficer' || u.role === 'Auditor' || u.role === 'Viewer').length);

        renderUsersTable();
      } catch (ex) {
        console.error('Error loading users:', ex);
      }
    }

    function checkPasswordComplexity(pwd) {
      if (!pwd || pwd.length < 8) return { valid: false, message: 'Password must be at least 8 characters.' };
      if (!/[A-Z]/.test(pwd) || !/[a-z]/.test(pwd) || !/[0-9]/.test(pwd) || !/[^A-Za-z0-9\s]/.test(pwd)) {
        return { valid: false, message: 'Include uppercase, lowercase, digit, and special character.' };
      }
      return { valid: true, message: 'Strong password policy satisfied.' };
    }

    function updateAddUserPasswordUI(p, c) {
      const checks = {
        len: p.length >= 8,
        upper: /[A-Z]/.test(p),
        lower: /[a-z]/.test(p),
        digit: /[0-9]/.test(p),
        sym: /[^A-Za-z0-9\s]/.test(p),
        match: p.length > 0 && c.length > 0 && p === c
      };

      const pillsContainer = document.getElementById('add-user-pwd-pills');
      if (pillsContainer) {
        Object.entries(checks).forEach(([key, ok]) => {
          const pill = pillsContainer.querySelector(`[data-policy-pill="${key}"]`);
          if (!pill) return;
          pill.className = `badge ${ok ? 'badge-success' : 'badge-secondary'}`;
        });
      }

      const bar = document.getElementById('add-user-pwd-strength-bar');
      if (bar) {
        const passed = [checks.len, checks.upper, checks.lower, checks.digit, checks.sym].filter(Boolean).length;
        const pct = p.length === 0 ? 0 : Math.min(100, Math.round((passed / 5) * 100));
        bar.style.width = `${pct}%`;
        bar.style.background = passed <= 2 ? '#EF4444' : passed <= 4 ? '#F59E0B' : '#10B981';
      }

      const copyBtn = document.getElementById('add-user-copy-pwd-btn');
      if (copyBtn) {
        copyBtn.style.display = p.length >= 8 ? 'inline-block' : 'none';
      }
    }

    function validateUserPasswordInputs(prefix) {
      const pEl = document.getElementById(prefix === 'add-user' ? 'add-user-password' : 'reset-user-new-password');
      const cEl = document.getElementById(`${prefix}-confirm-password`);
      const fb = document.getElementById(`${prefix}-pwd-feedback`);
      if (!pEl || !cEl || !fb) return true;
      const p = pEl.value;
      const c = cEl.value;
      if (prefix === 'add-user') updateAddUserPasswordUI(p, c);

      if (!p && !c) {
        fb.textContent = 'Min 8 chars with uppercase, lowercase, digit & symbol.';
        fb.style.color = 'var(--text-muted)';
        return false;
      }
      const policy = checkPasswordComplexity(p);
      if (!policy.valid) {
        fb.textContent = policy.message;
        fb.style.color = '#EF4444';
        return false;
      }
      if (c && p !== c) {
        fb.textContent = 'Passwords do not match.';
        fb.style.color = '#EF4444';
        return false;
      }
      if (p === c && c.length > 0) {
        fb.textContent = 'Strong password matches confirmation.';
        fb.style.color = '#10B981';
        return true;
      }
      fb.textContent = 'Strong password — enter confirmation to proceed.';
      fb.style.color = '#3B82F6';
      return false;
    }
    window.validateUserPasswordInputs = validateUserPasswordInputs;

    function generateStrongUserPassword(prefix) {
      const upper = 'ABCDEFGHJKLMNPQRSTUVWXYZ';
      const lower = 'abcdefghijkmnopqrstuvwxyz';
      const digits = '23456789';
      const syms = '!@#$%&*?_-';
      const all = upper + lower + digits + syms;
      const pick = (pool) => {
        if (window.crypto?.getRandomValues) {
          const buf = new Uint32Array(1);
          window.crypto.getRandomValues(buf);
          return pool[buf[0] % pool.length];
        }
        return pool[Math.floor(Math.random() * pool.length)];
      };
      const chars = [pick(upper), pick(lower), pick(digits), pick(syms)];
      for (let i = 0; i < 8; i++) chars.push(pick(all));
      for (let i = chars.length - 1; i > 0; i--) {
        const j = Math.floor(Math.random() * (i + 1));
        [chars[i], chars[j]] = [chars[j], chars[i]];
      }
      const pwd = chars.join('');
      const pEl = document.getElementById(prefix === 'add-user' ? 'add-user-password' : 'reset-user-new-password');
      const cEl = document.getElementById(`${prefix}-confirm-password`);
      if (pEl) { pEl.value = pwd; pEl.type = 'text'; }
      if (cEl) { cEl.value = pwd; cEl.type = 'text'; }
      validateUserPasswordInputs(prefix);
    }
    window.generateStrongUserPassword = generateStrongUserPassword;

    async function copyAddUserPassword() {
      const pwd = document.getElementById('add-user-password')?.value || '';
      if (!pwd) return;
      try {
        await navigator.clipboard.writeText(pwd);
        if (window.FleetLedger?.showToast) {
          window.FleetLedger.showToast('Password copied to clipboard.', 'success');
        }
      } catch (_) {
        if (window.FleetLedger?.showToast) {
          window.FleetLedger.showToast('Unable to access clipboard automatically.', 'warning');
        }
      }
    }
    window.copyAddUserPassword = copyAddUserPassword;

    function checkAddUsernameAvailability() {
      const u = (document.getElementById('add-user-username')?.value || '').trim().toLowerCase();
      const hint = document.getElementById('add-user-username-hint');
      if (!hint) return;
      if (!u) {
        hint.textContent = 'Type a unique login handle (used to sign in).';
        hint.style.color = 'var(--text-muted)';
        return;
      }
      const exists = _cachedUsers.some(x => String(x.username || '').toLowerCase() === u);
      if (exists) {
        hint.textContent = `⚠️ Username '@${u}' already exists.`;
        hint.style.color = '#EF4444';
      } else {
        hint.textContent = `✓ '@${u}' is available.`;
        hint.style.color = '#10B981';
      }
    }
    window.checkAddUsernameAvailability = checkAddUsernameAvailability;

    function updateAddUserRolePreview() {
      const roleSelect = document.getElementById('add-user-role');
      const preview = document.getElementById('add-user-role-preview');
      if (!roleSelect || !preview) return;
      const currentRole = String(window.FleetLedger?.currentUser?.role || '').toLowerCase();
      const isCallerOwner = currentRole === 'owner';
      const ownerOpt = roleSelect.querySelector('option[value="Owner"]');
      if (ownerOpt) {
        ownerOpt.disabled = !isCallerOwner;
        if (!isCallerOwner && roleSelect.value === 'Owner') {
          roleSelect.value = 'FinanceOfficer';
        }
      }
      const role = roleSelect.value;
      const meta = ROLE_BADGE_MAP[role] || { label: role, desc: '' };
      preview.innerHTML = `<strong>${meta.label}:</strong> ${meta.desc}`;
    }
    window.updateAddUserRolePreview = updateAddUserRolePreview;

    function showAddUserModal() {
      document.getElementById('add-user-error').style.display = 'none';
      document.getElementById('add-user-form').reset();
      const pEl = document.getElementById('add-user-password');
      const cEl = document.getElementById('add-user-confirm-password');
      if (pEl) pEl.type = 'password';
      if (cEl) cEl.type = 'password';
      updateAddUserRolePreview();
      checkAddUsernameAvailability();
      validateUserPasswordInputs('add-user');
      document.getElementById('add-user-modal').style.display = 'flex';
      setTimeout(() => document.getElementById('add-user-fullname')?.focus(), 40);
    }

    async function handleUserAdd(e) {
      e.preventDefault();
      const errEl = document.getElementById('add-user-error');
      const submitBtn = document.getElementById('add-user-submit-btn');
      errEl.style.display = 'none';

      const username = document.getElementById('add-user-username').value.trim();
      const fullName = document.getElementById('add-user-fullname').value.trim();
      const email = document.getElementById('add-user-email').value.trim();
      const phoneNumber = (document.getElementById('add-user-phone')?.value || '').trim();
      const role = document.getElementById('add-user-role').value;
      const password = document.getElementById('add-user-password').value;
      const confirmPassword = document.getElementById('add-user-confirm-password').value;

      if (_cachedUsers.some(u => String(u.username || '').toLowerCase() === username.toLowerCase())) {
        errEl.textContent = `Username '${username}' already exists. Please choose another username.`;
        errEl.style.display = 'block';
        return;
      }

      const policy = checkPasswordComplexity(password);
      if (!policy.valid) {
        errEl.textContent = policy.message;
        errEl.style.display = 'block';
        return;
      }
      if (password !== confirmPassword) {
        errEl.textContent = 'Password and Confirm Password do not match.';
        errEl.style.display = 'block';
        return;
      }

      const payload = { username, fullName, email, role, phoneNumber, password, confirmPassword };
      if (submitBtn) { submitBtn.disabled = true; submitBtn.textContent = 'Creating User...'; }

      try {
        const res = await fetch('/api/users', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload)
        });
        const d = await res.json().catch(() => ({}));
        if (res.ok && d.success) {
          document.getElementById('add-user-modal').style.display = 'none';
          await loadUsers();
          if (window.FleetLedger && typeof window.FleetLedger.showToast === 'function') {
            window.FleetLedger.showToast(d.message || `User '${username}' created successfully.`, 'success');
          } else {
            alert(d.message);
          }
        } else {
          errEl.textContent = d.message || `Error (${res.status}): Unable to create user.`;
          errEl.style.display = 'block';
        }
      } catch (ex) {
        console.error(ex);
        if (errEl) {
          errEl.textContent = 'Connection error: Please ensure the server is running and try again.';
          errEl.style.display = 'block';
        }
      } finally {
        if (submitBtn) { submitBtn.disabled = false; submitBtn.textContent = 'Create System User'; }
      }
    }

    async function changeUserRole(id, role) {
      try {
        const res = await fetch('/api/users/' + id + '/role', {
          method: 'PUT',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ role })
        });
        const d = await res.json().catch(() => ({}));
        if (!res.ok || !d.success) {
          if (window.FleetLedger?.showToast) {
            window.FleetLedger.showToast(d.message || 'Unable to update user role.', 'error');
          } else {
            alert(d.message || 'Unable to update user role.');
          }
          loadUsers(); // reload to revert select
        } else if (window.FleetLedger && typeof window.FleetLedger.showToast === 'function') {
          window.FleetLedger.showToast(d.message || 'User role updated successfully.', 'success');
          await loadUsers();
        }
      } catch (ex) {
        console.error(ex);
        loadUsers();
      }
    }
    window.loadUsers = loadUsers;

    async function viewUser(id) {
      const modal = document.getElementById('view-user-modal');
      if (!modal) return;
      const esc = window.FleetLedger?.escapeHtml ? (v => window.FleetLedger.escapeHtml(v)) : (v => String(v ?? ''));
      const cached = _cachedUsers.find(x => x.id === id);

      const populate = (u, perms) => {
        const meta = ROLE_BADGE_MAP[u.role] || { label: u.role, cls: 'badge-secondary', desc: '' };
        document.getElementById('view-user-avatar').textContent = (u.fullName || u.username || 'U')[0].toUpperCase();
        document.getElementById('view-user-fullname').textContent = u.fullName || u.username || 'User';
        document.getElementById('view-user-handle-role').innerHTML = `@${esc(u.username)} &bull; <span class="badge ${meta.cls}">${esc(meta.label)}</span>`;
        document.getElementById('view-user-username').textContent = `@${u.username || '-'}`;
        document.getElementById('view-user-email').textContent = u.email || 'Not set';
        document.getElementById('view-user-phone').textContent = u.phoneNumber || 'Not set';
        document.getElementById('view-user-lastlogin').innerHTML = formatLastLogin(u.lastLoginAt);
        document.getElementById('view-user-role-desc').textContent = meta.desc || '';

        const permListEl = document.getElementById('view-user-permissions-list');
        const permCountEl = document.getElementById('view-user-perm-count');
        if (perms && typeof perms === 'object') {
          const entries = Object.entries(perms);
          const granted = entries.filter(([, ok]) => !!ok);
          permCountEl.textContent = `${granted.length} / ${entries.length} permissions`;
          permListEl.innerHTML = granted.length > 0
            ? granted.map(([k]) => `<span class="badge badge-success" style="font-size:0.7rem;">✓ ${esc(k)}</span>`).join('')
            : '<span style="color:var(--text-muted); font-size:0.8rem;">No permissions granted.</span>';
        } else {
          permCountEl.textContent = 'Loading...';
          permListEl.innerHTML = '<span style="color:var(--text-muted); font-size:0.8rem;">Loading role permissions...</span>';
        }

        const canManage = !window.FleetLedger?.hasPermission || window.FleetLedger.hasPermission('admin.users');
        const qa = document.getElementById('view-user-quick-actions');
        if (qa) {
          qa.innerHTML = canManage
            ? `<button type="button" class="btn btn-primary" style="font-size:0.8rem; padding:6px 12px;" onclick="document.getElementById('view-user-modal').style.display='none'; editUser(${u.id})">✏️ Edit User</button>
               <button type="button" class="btn btn-secondary" style="font-size:0.8rem; padding:6px 12px;" data-username="${esc(u.username)}" onclick="document.getElementById('view-user-modal').style.display='none'; resetUserPassword(${u.id}, this.dataset.username)">🔑 Reset Password</button>`
            : '';
        }
      };

      if (cached) populate(cached, null);
      modal.style.display = 'flex';

      try {
        const res = await fetch('/api/users/' + id);
        const d = await res.json().catch(() => ({}));
        if (res.ok && d.success && d.user) {
          populate(d.user, d.user.permissions || null);
        }
      } catch (ex) {
        console.error('Error loading user details:', ex);
      }
    }
    window.viewUser = viewUser;

    async function editUser(id) {
      const modal = document.getElementById('edit-user-modal');
      if (!modal) return;
      document.getElementById('edit-user-error').style.display = 'none';
      const u = _cachedUsers.find(x => x.id === id);
      if (!u) return;

      document.getElementById('edit-user-id').value = String(u.id);
      document.getElementById('edit-user-subtitle').textContent = `Editing account @${u.username}`;
      document.getElementById('edit-user-fullname').value = u.fullName || '';
      document.getElementById('edit-user-username').value = u.username || '';
      document.getElementById('edit-user-email').value = u.email || '';
      document.getElementById('edit-user-phone').value = u.phoneNumber || '';

      const roleSel = document.getElementById('edit-user-role');
      const roleNote = document.getElementById('edit-user-role-note');
      const canDelegateRoles = !window.FleetLedger?.hasPermission || window.FleetLedger.hasPermission('admin.roles');
      const isCallerOwner = String(window.FleetLedger?.currentUser?.role || '').toLowerCase() === 'owner';
      if (roleSel) {
        roleSel.value = u.role || 'Viewer';
        roleSel.disabled = !canDelegateRoles;
        const ownerOpt = roleSel.querySelector('option[value="Owner"]');
        if (ownerOpt) ownerOpt.disabled = !isCallerOwner;
      }
      if (roleNote) {
        roleNote.textContent = canDelegateRoles
          ? 'Changing role updates all permission boundaries immediately.'
          : 'Only the Owner can reassign roles.';
      }

      modal.style.display = 'flex';
      setTimeout(() => document.getElementById('edit-user-fullname')?.focus(), 40);
    }
    window.editUser = editUser;

    async function handleUserEdit(e) {
      e.preventDefault();
      const id = document.getElementById('edit-user-id').value;
      const errEl = document.getElementById('edit-user-error');
      const submitBtn = document.getElementById('edit-user-submit-btn');
      errEl.style.display = 'none';

      const payload = {
        fullName: document.getElementById('edit-user-fullname').value.trim(),
        username: document.getElementById('edit-user-username').value.trim(),
        email: document.getElementById('edit-user-email').value.trim(),
        phoneNumber: document.getElementById('edit-user-phone').value.trim(),
        role: document.getElementById('edit-user-role')?.disabled ? null : document.getElementById('edit-user-role')?.value
      };

      if (submitBtn) { submitBtn.disabled = true; submitBtn.textContent = 'Saving...'; }
      try {
        const res = await fetch('/api/users/' + id, {
          method: 'PUT',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload)
        });
        const d = await res.json().catch(() => ({}));
        if (res.ok && d.success) {
          document.getElementById('edit-user-modal').style.display = 'none';
          await loadUsers();
          if (window.FleetLedger?.showToast) {
            window.FleetLedger.showToast(d.message || 'User updated successfully.', 'success');
          }
        } else {
          errEl.textContent = d.message || `Error (${res.status}): Unable to update user.`;
          errEl.style.display = 'block';
        }
      } catch (ex) {
        console.error(ex);
        errEl.textContent = 'Connection error: Unable to update user.';
        errEl.style.display = 'block';
      } finally {
        if (submitBtn) { submitBtn.disabled = false; submitBtn.textContent = 'Save Changes'; }
      }
    }
    window.handleUserEdit = handleUserEdit;

    async function deleteUser(id) {
      const u = _cachedUsers.find(x => x.id === id);
      const label = u ? `'${u.fullName}' (@${u.username})` : `user #${id}`;
      if (!confirm(`Are you sure you want to delete ${label}? This action cannot be undone.`)) return;
      try {
        const res = await fetch('/api/users/' + id, { method: 'DELETE' });
        const d = await res.json().catch(() => ({}));
        if (res.ok && d.success) {
          await loadUsers();
          if (window.FleetLedger?.showToast) {
            window.FleetLedger.showToast(d.message || 'User deleted successfully.', 'success');
          }
        } else {
          if (window.FleetLedger?.showToast) {
            window.FleetLedger.showToast(d.message || 'Unable to delete user.', 'error');
          } else {
            alert(d.message || 'Unable to delete user.');
          }
        }
      } catch (ex) {
        console.error(ex);
        if (window.FleetLedger?.showToast) {
          window.FleetLedger.showToast('Connection error deleting user.', 'error');
        }
      }
    }
    window.deleteUser = deleteUser;

    function resetUserPassword(id, username = '') {
      const modal = document.getElementById('reset-user-password-modal');
      if (!modal) return;
      document.getElementById('reset-user-id').value = String(id);
      document.getElementById('reset-user-label').textContent = username
        ? `Set a new password for account '${username}'.`
        : `Set a new password for user #${id}.`;
      document.getElementById('reset-user-error').style.display = 'none';
      document.getElementById('reset-user-password-form').reset();
      document.getElementById('reset-user-id').value = String(id);
      validateUserPasswordInputs('reset-user');
      modal.style.display = 'flex';
    }
    window.resetUserPassword = resetUserPassword;

    async function handleResetUserPassword(e) {
      e.preventDefault();
      const id = document.getElementById('reset-user-id').value;
      const errEl = document.getElementById('reset-user-error');
      const newPassword = document.getElementById('reset-user-new-password').value;
      const confirmNewPassword = document.getElementById('reset-user-confirm-password').value;

      const policy = checkPasswordComplexity(newPassword);
      if (!policy.valid) {
        errEl.textContent = policy.message;
        errEl.style.display = 'block';
        return;
      }
      if (newPassword !== confirmNewPassword) {
        errEl.textContent = 'New password and confirmation do not match.';
        errEl.style.display = 'block';
        return;
      }

      try {
        const res = await fetch('/api/users/' + id + '/reset-password', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ newPassword, confirmNewPassword })
        });
        const d = await res.json().catch(() => ({}));
        if (!res.ok || !d.success) {
          errEl.textContent = d.message || `Password reset failed (HTTP ${res.status}).`;
          errEl.style.display = 'block';
          return;
        }
        document.getElementById('reset-user-password-modal').style.display = 'none';
        if (window.FleetLedger && typeof window.FleetLedger.showToast === 'function') {
          window.FleetLedger.showToast('Password Updated', d.message || 'Password updated successfully.', 'success');
        } else {
          alert(d.message);
        }
      } catch (ex) {
        console.error(ex);
        errEl.textContent = 'Connection error during password reset.';
        errEl.style.display = 'block';
      }
    }
    window.handleResetUserPassword = handleResetUserPassword;

    // Users loading is handled by FleetLedger.loadSectionData('users') via window.loadUsers

    function populateRememberedUser() {
      const savedUser = localStorage.getItem('fl_remembered_username');
      const uInput = document.getElementById('login-username');
      const rInput = document.getElementById('login-remember');
      const pInput = document.getElementById('login-password');
      if (savedUser && uInput) {
        uInput.value = savedUser;
        if (rInput) rInput.checked = true;
        if (pInput) setTimeout(() => pInput.focus(), 60);
      }
    }
    window.populateRememberedUser = populateRememberedUser;
    if (document.readyState === 'loading') {
      document.addEventListener('DOMContentLoaded', populateRememberedUser);
    } else {
      populateRememberedUser();
    }

    async function handleLogin(e) {
      e.preventDefault();
      const u = document.getElementById('login-username').value.trim();
      const p = document.getElementById('login-password').value;
      const remember = document.getElementById('login-remember').checked;
      const err = document.getElementById('login-error');

      try {
        const res = await fetch('/api/auth/login', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ username: u, password: p, rememberMe: remember })
        });

        if (res.status === 429) {
          err.textContent = 'Too many failed login attempts. Please wait 1 minute before trying again.';
          err.style.display = 'block';
          return;
        }

        let d = {};
        try {
          d = await res.json();
        } catch (_) {}

        if (d.success) {
          if (remember) {
            localStorage.setItem('fl_remembered_username', u);
          } else {
            localStorage.removeItem('fl_remembered_username');
          }
          if (window.PasswordCredential && navigator.credentials) {
            try {
              const cred = new PasswordCredential({ id: u, password: p, name: u });
              navigator.credentials.store(cred).catch(() => {});
            } catch { }
          }
          // Ensure active section is set to dashboard on login
          localStorage.setItem('fl_active_section', 'dashboard');
          if (window.history && window.history.pushState) {
            window.history.pushState(null, '', '/dashboard');
          }
          FleetLedger.checkAuthStatus('dashboard');
        } else {
          err.textContent = d.message || 'Invalid username or password.';
          err.style.display = 'block';
        }
      } catch (ex) {
        err.textContent = 'Connection error: ' + ex.message;
        err.style.display = 'block';
      }
    }

    async function handleInitialSetup(e) {
      e.preventDefault();
      const payload = {
        fullName: document.getElementById('setup-fullname').value,
        username: document.getElementById('setup-username').value,
        email: document.getElementById('setup-email').value,
        password: document.getElementById('setup-password').value,
        phoneNumber: document.getElementById('setup-phone').value
      };

      try {
        const res = await fetch('/api/auth/setup', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload)
        });
        const d = await res.json();
        if (d.success) {
          localStorage.setItem('fl_active_section', 'dashboard');
          if (window.history && window.history.pushState) {
            window.history.pushState(null, '', '/dashboard');
          }
          FleetLedger.checkAuthStatus('dashboard');
        } else {
          alert(d.message || 'Setup error');
        }
      } catch (ex) {
        alert(ex.message);
      }
    }

    function togglePasswordVisibility(inputId, btn) {
      const input = document.getElementById(inputId);
      const icon = btn.querySelector('svg');
      if (input.type === 'password') {
        input.type = 'text';
        icon.innerHTML = '<path d="M17.94 17.94A10.07 10.07 0 0 1 12 20c-7 0-11-8-11-8a18.45 18.45 0 0 1 5.06-5.94M9.9 4.24A9.12 9.12 0 0 1 12 4c7 0 11 8 11 8a18.5 18.5 0 0 1-2.16 3.19m-6.72-1.07a3 3 0 1 1-4.24-4.24"></path><line x1="1" y1="1" x2="23" y2="23"></line>';
      } else {
        input.type = 'password';
        icon.innerHTML = '<path d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8-11-8z"></path><circle cx="12" cy="12" r="3"></circle>';
      }
    }

    function hideAllAuthViews() {
      ['view-login', 'view-setup', 'view-forgot-password', 'view-verify-code', 'view-reset-password'].forEach(id => {
        const el = document.getElementById(id);
        if (el) el.style.display = 'none';
      });
    }

    function showLoginView(e) {
      if (e) e.preventDefault();
      hideAllAuthViews();
      document.getElementById('view-login').style.display = 'block';
    }

    function showForgotPasswordView(e) {
      if (e) e.preventDefault();
      hideAllAuthViews();
      document.getElementById('view-forgot-password').style.display = 'block';
    }

    async function handleForgotPassword(e) {
      e.preventDefault();
      const email = document.getElementById('forgot-email').value;
      const err = document.getElementById('forgot-error');
      err.style.display = 'none';

      try {
        const res = await fetch('/api/auth/forgot-password', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ email })
        });
        const d = await res.json();
        if (d.success) {
          hideAllAuthViews();
          document.getElementById('view-verify-code').style.display = 'block';
        } else {
          err.textContent = d.message || 'Error sending reset code.';
          err.style.display = 'block';
        }
      } catch (ex) {
        err.textContent = 'Connection error.';
        err.style.display = 'block';
      }
    }

    async function handleVerifyCode(e) {
      e.preventDefault();
      const code = document.getElementById('verify-code-input').value;
      const email = document.getElementById('forgot-email').value;
      const err = document.getElementById('verify-error');
      err.style.display = 'none';

      try {
        const res = await fetch('/api/auth/verify-code', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ email, code })
        });
        const d = await res.json();
        if (d.success) {
          hideAllAuthViews();
          document.getElementById('view-reset-password').style.display = 'block';
        } else {
          err.textContent = d.message || 'Invalid code.';
          err.style.display = 'block';
        }
      } catch (ex) {
        err.textContent = 'Connection error.';
        err.style.display = 'block';
      }
    }

    function checkPasswordStrength() {
      const pwd = document.getElementById('reset-password-input').value;
      const el = document.getElementById('password-strength');
      const btn = document.getElementById('reset-submit-btn');
      
      let strength = 0;
      if (pwd.length >= 8) strength++;
      if (pwd.match(/[A-Z]/)) strength++;
      if (pwd.match(/[0-9]/)) strength++;
      if (pwd.match(/[^A-Za-z0-9]/)) strength++;

      const messages = ['Weak', 'Fair', 'Good', 'Strong'];
      const colors = ['#EF4444', '#F59E0B', '#3B82F6', '#10B981'];

      if (pwd.length > 0) {
        let index = strength === 0 ? 0 : strength - 1;
        el.textContent = `Strength: ${messages[index]}`;
        el.style.color = colors[index];
        btn.disabled = strength < 3; // require at least "Good"
      } else {
        el.textContent = '';
        btn.disabled = true;
      }
    }

    async function handleResetPassword(e) {
      e.preventDefault();
      const pwd = document.getElementById('reset-password-input').value;
      const confirm = document.getElementById('reset-password-confirm').value;
      const err = document.getElementById('reset-error');
      err.style.display = 'none';

      if (pwd !== confirm) {
        err.textContent = 'Passwords do not match.';
        err.style.display = 'block';
        return;
      }

      const code = document.getElementById('verify-code-input').value;
      const email = document.getElementById('forgot-email').value;

      try {
        const res = await fetch('/api/auth/reset-password', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ email, code, newPassword: pwd })
        });
        const d = await res.json();
        if (d.success) {
          showLoginView();
        } else {
          err.textContent = d.message || 'Error resetting password.';
          err.style.display = 'block';
        }
      } catch (ex) {
        err.textContent = 'Connection error.';
        err.style.display = 'block';
      }
    }

    window.toggleAuthTheme = function () {
      const current = document.documentElement.getAttribute('data-theme') || 'dark';
      const next = current === 'dark' ? 'light' : 'dark';
      document.documentElement.setAttribute('data-theme', next);
      localStorage.setItem('fl_theme', next);
    };

