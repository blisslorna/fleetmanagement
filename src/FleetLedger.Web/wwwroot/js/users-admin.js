
    async function loadUsers() {
      try {
        const res = await fetch('/api/users');
        if (!res.ok) return;
        const users = await res.json().catch(() => []);
        if (!Array.isArray(users)) return;
        const tbody = document.getElementById('users-tbody');
        if (!tbody) return;
        const canManageUsers = !window.FleetLedger?.hasPermission || window.FleetLedger.hasPermission('admin.users');
        const canDelegateRoles = !window.FleetLedger?.hasPermission || window.FleetLedger.hasPermission('admin.roles');
        const esc = window.FleetLedger?.escapeHtml ? (v => window.FleetLedger.escapeHtml(v)) : (v => String(v ?? ''));
        tbody.innerHTML = '';
        users.forEach(u => {
          const tr = document.createElement('tr');
          const roleCell = canDelegateRoles
            ? `<select onchange="changeUserRole(${u.id}, this.value)" class="form-control" style="width: auto; display: inline-block;">
                <option value="Owner" ${u.role === 'Owner' ? 'selected' : ''}>👑 Owner</option>
                <option value="FinanceOfficer" ${u.role === 'FinanceOfficer' ? 'selected' : ''}>💼 Finance Officer</option>
                <option value="FleetManager" ${u.role === 'FleetManager' ? 'selected' : ''}>🚗 Fleet Manager</option>
                <option value="OperationsOfficer" ${u.role === 'OperationsOfficer' ? 'selected' : ''}>📋 Operations Officer</option>
                <option value="Auditor" ${u.role === 'Auditor' ? 'selected' : ''}>🔍 Auditor</option>
                <option value="Admin" ${u.role === 'Admin' ? 'selected' : ''}>Admin (Legacy)</option>
                <option value="Viewer" ${u.role === 'Viewer' ? 'selected' : ''}>Viewer (Legacy)</option>
              </select>`
            : `<span class="badge badge-secondary">${esc(u.role)}</span>`;

          const actionsCell = canManageUsers
            ? `<button class="btn btn-secondary" data-username="${esc(u.username)}" onclick="resetUserPassword(${u.id}, this.dataset.username)">Reset Password</button>
               <button class="btn btn-secondary" style="color:var(--color-danger); border-color:var(--color-danger);" onclick="deleteUser(${u.id})">Delete</button>`
            : '<span style="color:var(--text-muted); font-size:0.8rem;">View Only</span>';

          tr.innerHTML = `
            <td>${esc(u.username)}</td>
            <td>${esc(u.fullName)}</td>
            <td>${esc(u.email || '-')}</td>
            <td>${roleCell}</td>
            <td>${actionsCell}</td>
          `;
          tbody.appendChild(tr);
        });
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

    function validateUserPasswordInputs(prefix) {
      const pEl = document.getElementById(prefix === 'add-user' ? 'add-user-password' : 'reset-user-new-password');
      const cEl = document.getElementById(`${prefix}-confirm-password`);
      const fb = document.getElementById(`${prefix}-pwd-feedback`);
      if (!pEl || !cEl || !fb) return true;
      const p = pEl.value;
      const c = cEl.value;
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

    function showAddUserModal() {
      document.getElementById('add-user-error').style.display = 'none';
      document.getElementById('add-user-form').reset();
      validateUserPasswordInputs('add-user');
      document.getElementById('add-user-modal').style.display = 'flex';
    }

    async function handleUserAdd(e) {
      e.preventDefault();
      const errEl = document.getElementById('add-user-error');
      const password = document.getElementById('add-user-password').value;
      const confirmPassword = document.getElementById('add-user-confirm-password').value;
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

      const payload = {
        username: document.getElementById('add-user-username').value.trim(),
        fullName: document.getElementById('add-user-fullname').value.trim(),
        email: document.getElementById('add-user-email').value.trim(),
        role: document.getElementById('add-user-role').value,
        phoneNumber: "",
        password,
        confirmPassword
      };

      try {
        const res = await fetch('/api/users', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload)
        });
        const d = await res.json().catch(() => ({}));
        if (res.ok && d.success) {
          document.getElementById('add-user-modal').style.display = 'none';
          loadUsers();
          if (window.FleetLedger && typeof window.FleetLedger.showToast === 'function') {
            window.FleetLedger.showToast('User Created', d.message || 'User created successfully.', 'success');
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
          alert(d.message || 'Unable to update user role.');
          loadUsers(); // reload to revert select
        } else if (window.FleetLedger && typeof window.FleetLedger.showToast === 'function') {
          window.FleetLedger.showToast('Role Updated', d.message || 'User role updated successfully.', 'success');
        }
      } catch (ex) {
        console.error(ex);
        loadUsers();
      }
    }
    window.loadUsers = loadUsers;

    async function deleteUser(id) {
      if (!confirm('Are you sure you want to delete this user?')) return;
      try {
        const res = await fetch('/api/users/' + id, { method: 'DELETE' });
        const d = await res.json();
        if (d.success) {
          loadUsers();
        } else {
          alert(d.message);
        }
      } catch (ex) {
        console.error(ex);
      }
    }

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

