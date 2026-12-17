// FleetLedger Module: Accounting, Subledgers, Financial Statements & Pagination
(function () {
  'use strict';
  if (!window.FleetLedger) return;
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

      const autoDeductRaw = document.getElementById('dloan-auto-deduct')?.value;
      const autoDeductLoanOnSurplusKes = autoDeductRaw !== '' && autoDeductRaw != null ? parseFloat(autoDeductRaw) : null;
      const payload = {
        driverId: parseInt(document.getElementById('dloan-driver').value),
        principalAmount,
        interestRatePercent: parseFloat(document.getElementById('dloan-rate').value) || 0,
        disbursementDate: document.getElementById('dloan-date').value,
        paymentMethod,
        sourceAccountCode,
        allowOverdraft,
        autoDeductLoanOnSurplusKes: (autoDeductLoanOnSurplusKes != null && !isNaN(autoDeductLoanOnSurplusKes)) ? autoDeductLoanOnSurplusKes : null,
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
          `<tr><td><div>${this.escapeHtml(j.journalReference || '')}</div>${j.sourceRecordId ? `<div style="font-size:0.75rem;color:var(--text-muted);">Ref: ${this.escapeHtml(j.sourceRecordId)}</div>` : ''}</td><td>${(j.accountingDate || '').slice(0, 10)}</td><td>${this.escapeHtml(j.sourceType)}</td><td>${this.escapeHtml(j.description)}</td><td class="num">${this.fmtKes(j.totalDebits)}</td><td class="num">${this.fmtKes(j.totalCredits)}</td><td>${this.escapeHtml(j.status)}</td><td>${canEdit && j.status === 'Posted' ? `<button class="btn btn-secondary" style="padding:2px 8px;font-size:0.75rem;color:#D97706;border-color:rgba(217,119,6,0.45);" onclick="FleetLedger.openReverseEntryModal('JournalEntry', ${j.id}, '${this.escapeHtml(j.journalReference || `Journal #${j.id}`)}')">↺ Reverse</button>` : '-'}</td></tr>`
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

})();
