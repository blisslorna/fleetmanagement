/* FleetLedger Bank Statement Import & Daily/Monthly Reconciliation Module */
(function () {
  const reconModule = {
    _stmtReconMode: 'daily',
    _stmtFilterPill: 'all',
    _stmtExpandedIds: {},
    _stmtReconCache: null,
    _stmtPreviewCache: null,

    setStatementFilterPill: function (pill) {
      this._stmtFilterPill = pill || 'all';
      document.querySelectorAll('[data-stmt-pill]').forEach(btn => {
        const active = btn.getAttribute('data-stmt-pill') === this._stmtFilterPill;
        btn.className = active ? 'btn btn-sm btn-primary' : 'btn btn-sm btn-secondary';
      });
      this.renderStatementLinesTable();
    },

    toggleStatementLineDetails: function (lineId) {
      this._stmtExpandedIds[lineId] = !this._stmtExpandedIds[lineId];
      this.renderStatementLinesTable();
    },

    setStatementReconMode: function (mode) {
      this._stmtReconMode = mode || 'daily';
      document.querySelectorAll('[data-stmt-mode]').forEach(btn => {
        const active = btn.getAttribute('data-stmt-mode') === this._stmtReconMode;
        btn.className = active ? 'btn btn-sm btn-primary' : 'btn btn-sm btn-secondary';
      });
      const dateEl = document.getElementById('stmt-recon-date');
      const monthEl = document.getElementById('stmt-recon-month');
      const customWrap = document.getElementById('stmt-recon-custom-wrap');
      if (dateEl) dateEl.style.display = this._stmtReconMode === 'daily' ? '' : 'none';
      if (monthEl) monthEl.style.display = this._stmtReconMode === 'monthly' ? '' : 'none';
      if (customWrap) customWrap.style.display = this._stmtReconMode === 'custom' ? 'inline-flex' : 'none';

      const nowEat = new Date(Date.now() + 3 * 3600 * 1000);
      const todayStr = nowEat.toISOString().slice(0, 10);
      if (dateEl && !dateEl.value) dateEl.value = todayStr;
      if (monthEl && !monthEl.value) monthEl.value = todayStr.slice(0, 7);
      if (this._stmtReconMode === 'custom') {
        const s = document.getElementById('stmt-recon-start');
        const e = document.getElementById('stmt-recon-end');
        if (s && !s.value) s.value = todayStr.slice(0, 8) + '01';
        if (e && !e.value) e.value = todayStr;
      }
      this.loadStatementReconciliation();
    },

    loadStatementReconciliation: async function () {
      const tbody = document.getElementById('stmt-recon-lines-body');
      if (!tbody) return;

      const nowEat = new Date(Date.now() + 3 * 3600 * 1000);
      const todayStr = nowEat.toISOString().slice(0, 10);
      const dateEl = document.getElementById('stmt-recon-date');
      const monthEl = document.getElementById('stmt-recon-month');
      if (dateEl && !dateEl.value) dateEl.value = todayStr;
      if (monthEl && !monthEl.value) monthEl.value = todayStr.slice(0, 7);

      const acctId = document.getElementById('stmt-recon-account')?.value || '';
      const params = new URLSearchParams();
      if (acctId) params.append('bankAccountId', acctId);
      params.append('mode', this._stmtReconMode || 'daily');
      if (this._stmtReconMode === 'monthly') {
        params.append('month', monthEl?.value || todayStr.slice(0, 7));
      } else if (this._stmtReconMode === 'custom') {
        const s = document.getElementById('stmt-recon-start')?.value || todayStr;
        const e = document.getElementById('stmt-recon-end')?.value || todayStr;
        params.append('startDate', s);
        params.append('endDate', e);
      } else {
        params.append('date', dateEl?.value || todayStr);
      }

      try {
        const res = await fetch(`/api/reconciliation/summary?${params.toString()}`);
        if (!res.ok) return;
        const data = await res.json();
        this._stmtReconCache = data;

        // Populate bank account dropdowns
        if (Array.isArray(data.bankAccounts) && data.bankAccounts.length > 0) {
          ['stmt-recon-account', 'imp-stmt-account'].forEach(selId => {
            const sel = document.getElementById(selId);
            if (!sel) return;
            const prev = sel.value || String(data.bankAccountId);
            sel.innerHTML = data.bankAccounts.map(a =>
              `<option value="${a.id}">${this.escapeHtml(a.name)}</option>`
            ).join('');
            sel.value = prev;
          });
        }

        // Render Monthly Balance Check Strip
        const strip = document.getElementById('stmt-monthly-strip');
        if (strip) {
          if (data.monthlySummary) {
            const m = data.monthlySummary;
            strip.style.display = 'block';
            document.getElementById('stmt-m-opening').textContent = this.fmtMoney(m.statementOpeningBalanceKes);
            document.getElementById('stmt-m-credits').textContent = this.fmtMoney(m.totalMatchedCreditsKes);
            document.getElementById('stmt-m-debits').textContent = this.fmtMoney(m.totalMatchedDebitsKes);
            document.getElementById('stmt-m-expected').textContent = this.fmtMoney(m.expectedClosingBalanceKes);
            document.getElementById('stmt-m-statement').textContent = this.fmtMoney(m.statementClosingBalanceKes);
            const diffEl = document.getElementById('stmt-m-diff');
            diffEl.textContent = this.fmtMoney(m.differenceKes);
            diffEl.style.color = m.differenceKes === 0 ? '#059669' : '#DC2626';

            const sumEl = document.getElementById('stmt-m-status-summary');
            const confirmBtn = document.getElementById('btn-confirm-monthly-recon');
            if (m.isConfirmedReconciled) {
              sumEl.innerHTML = `<span class="badge badge-success">✓ Month Reconciled</span> Confirmed by <strong>${this.escapeHtml(m.confirmedByUserName || 'Owner')}</strong>.`;
              if (confirmBtn) { confirmBtn.disabled = true; confirmBtn.textContent = '✓ Month Reconciled'; }
            } else if (m.canConfirm) {
              sumEl.innerHTML = `<span class="badge badge-success">Balanced (KES 0.00 variance)</span> Bank charges: ${this.fmtMoney(m.totalBankChargesKes)}. Ready for Owner confirmation.`;
              const isOwner = (this.currentUser?.role || '').toLowerCase() === 'owner';
              if (confirmBtn) { confirmBtn.disabled = !isOwner; confirmBtn.textContent = '✓ Confirm Month Reconciled'; }
            } else {
              sumEl.innerHTML = `<span class="badge badge-warning">Action Required</span> ${this.escapeHtml((m.blockers || []).join(' • '))}`;
              if (confirmBtn) { confirmBtn.disabled = true; confirmBtn.textContent = '✓ Confirm Month Reconciled'; }
            }
          } else {
            strip.style.display = 'none';
          }
        }

        // Update 3 top KPI summary cards from unified statement data
        const allLines = data.lines || [];
        const credits = allLines.filter(l => l.direction === 'Credit');
        const matchedCredits = credits.filter(l => l.matchStatus === 'AutoMatched' || l.matchStatus === 'ManuallyAllocated');
        const unmatchedAll = allLines.filter(l => l.matchStatus === 'Unmatched' || l.matchStatus === 'PendingMatch' || l.matchStatus === 'UnallocatedInflow');
        const kpiTotalAmt = document.getElementById('bank-kpi-total-amount');
        const kpiTotalCnt = document.getElementById('bank-kpi-total-count');
        const kpiAuto = document.getElementById('bank-kpi-auto');
        const kpiPending = document.getElementById('bank-kpi-pending');
        const kpiPendingSub = document.getElementById('bank-kpi-pending-sub');
        if (kpiTotalAmt) kpiTotalAmt.textContent = this.fmtMoney(credits.reduce((s, x) => s + (x.amountKes || 0), 0));
        if (kpiTotalCnt) kpiTotalCnt.textContent = `${credits.length} credit inflow(s) in period`;
        if (kpiAuto) kpiAuto.textContent = this.fmtMoney(matchedCredits.reduce((s, x) => s + (x.amountKes || 0), 0));
        if (kpiPending) kpiPending.textContent = this.fmtMoney(unmatchedAll.reduce((s, x) => s + (x.amountKes || 0), 0));
        if (kpiPendingSub) kpiPendingSub.textContent = `${unmatchedAll.length} unmatched line(s) awaiting action`;

        this.renderStatementLinesTable();
      } catch (err) {
        console.warn('[Recon] Failed to load statement reconciliation:', err);
      }
    },

    renderStatementLinesTable: function () {
      const tbody = document.getElementById('stmt-recon-lines-body');
      if (!tbody) return;
      const data = this._stmtReconCache;
      const rawLines = data?.lines || [];
      const pill = this._stmtFilterPill || 'all';
      const q = (document.getElementById('stmt-recon-search')?.value || '').trim().toLowerCase();

      const filtered = rawLines.filter(l => {
        if (pill === 'pending' && l.matchStatus !== 'PendingMatch') return false;
        if (pill === 'unmatched' && l.matchStatus !== 'Unmatched' && l.matchStatus !== 'PendingMatch' && l.matchStatus !== 'UnallocatedInflow') return false;
        if (pill === 'allocated' && l.matchStatus !== 'AutoMatched' && l.matchStatus !== 'ManuallyAllocated') return false;
        if (pill === 'debits' && l.direction !== 'Debit') return false;
        if (pill === 'reversed' && l.matchStatus !== 'Reversed') return false;
        if (q) {
          const hay = `${l.description || ''} ${l.counterpartyName || ''} ${l.reference || ''} ${l.matchedDriverName || ''} ${l.matchedVehicleReg || ''} ${l.appliedToSummary || ''}`.toLowerCase();
          if (!hay.includes(q)) return false;
        }
        return true;
      });

      if (filtered.length === 0) {
        const rangeTxt = data ? `${this.escapeHtml(data.rangeStart)} to ${this.escapeHtml(data.rangeEnd)}` : 'selected period';
        tbody.innerHTML = `<tr><td colspan="5" style="text-align:center; padding:24px; color:var(--text-muted);">No matching bank statement lines for ${rangeTxt}. Click <strong>Import Statement (CSV/Excel)</strong> to upload.</td></tr>`;
        return;
      }

      const isOwner = (this.currentUser?.role || '').toLowerCase() === 'owner';

      tbody.innerHTML = filtered.map(l => {
        const isCredit = l.direction === 'Credit';
        const hasAllocs = Array.isArray(l.allocations) && l.allocations.length > 0;
        const isPendingOrUnmatched = l.matchStatus === 'PendingMatch' || l.matchStatus === 'Unmatched' || l.matchStatus === 'UnallocatedInflow';
        const canExpand = hasAllocs || l.linkedPaymentId || l.linkedExpenseId || isPendingOrUnmatched;
        const isExpanded = !!this._stmtExpandedIds[l.id];

        const stColor = (l.matchStatus === 'AutoMatched' || l.matchStatus === 'ManuallyAllocated')
          ? 'badge-success'
          : (isPendingOrUnmatched ? 'badge-warning' : 'badge-secondary');
        const stLabel = l.matchStatus === 'PendingMatch'
          ? 'Pending Match'
          : l.matchStatus === 'UnallocatedInflow'
            ? 'Unallocated Inflow'
            : l.matchStatus === 'AutoMatched'
              ? 'Auto-Matched'
              : (l.matchStatus === 'ManuallyAllocated' ? 'Matched' : l.matchStatus);
        const appliedText = l.appliedToSummary || l.appliedSummary || (isCredit ? 'Unallocated Inflow' : 'Unmatched Debit');

        const expandBtn = canExpand
          ? `<button type="button" class="btn-link" onclick="FleetLedger.toggleStatementLineDetails(${l.id})" style="padding:0 4px; margin-left:6px; background:none; border:none; color:var(--color-primary); font-size:0.75rem; font-weight:600; cursor:pointer;">${isExpanded ? '▾ Hide' : '▸ Details'}</button>`
          : '';

        let actionsHtml = '';
        if (isPendingOrUnmatched) {
          if (l.id < 0) {
            actionsHtml = `<button type="button" class="btn btn-primary btn-sm" style="padding:3px 9px; font-size:0.74rem;" onclick="FleetLedger.openReconModal(${Math.abs(l.id)})">Review &amp; Match</button>`;
          } else {
            actionsHtml = isCredit
              ? `<button type="button" class="btn btn-primary btn-sm" style="padding:3px 9px; font-size:0.74rem;" onclick="FleetLedger.openStatementAllocateModal(${l.id})">Match &amp; Allocate</button>
                 ${l.matchStatus !== 'UnallocatedInflow' ? `<button type="button" class="btn btn-secondary btn-sm" style="padding:3px 8px; font-size:0.74rem;" onclick="FleetLedger.markStatementLineUnallocated(${l.id})">Mark Unallocated</button>` : ''}
                 <button type="button" class="btn btn-secondary btn-sm" style="padding:3px 8px; font-size:0.74rem;" onclick="FleetLedger.ignoreStatementLine(${l.id})">Ignore</button>`
              : `<button type="button" class="btn btn-primary btn-sm" style="padding:3px 9px; font-size:0.74rem;" onclick="FleetLedger.openStatementExpenseModal(${l.id})">Record Expense</button>
                 <button type="button" class="btn btn-secondary btn-sm" style="padding:3px 8px; font-size:0.74rem;" onclick="FleetLedger.ignoreStatementLine(${l.id})">Ignore</button>`;
          }
        } else if (isOwner && l.linkedPaymentId && l.matchStatus !== 'Reversed') {
          actionsHtml = `<button type="button" class="btn btn-secondary btn-sm" style="padding:3px 8px; font-size:0.74rem; color:#D97706; border-color:rgba(217,119,6,0.45);" onclick="FleetLedger.openReverseEntryModal('Payment', ${l.linkedPaymentId}, 'Payment #${l.linkedPaymentId} (${this.escapeHtml(l.reference || l.transactionDate)})')">↺ Reverse</button>`;
        } else if (isOwner && l.linkedExpenseId && l.matchStatus !== 'Reversed') {
          actionsHtml = `<button type="button" class="btn btn-secondary btn-sm" style="padding:3px 8px; font-size:0.74rem; color:#D97706; border-color:rgba(217,119,6,0.45);" onclick="FleetLedger.openReverseEntryModal('Expense', ${l.linkedExpenseId}, 'Expense #${l.linkedExpenseId} (${this.escapeHtml(l.reference || l.transactionDate)})')">↺ Reverse</button>`;
        } else {
          actionsHtml = '<span style="color:var(--text-muted); font-size:0.76rem;">-</span>';
        }

        const mainRow = `<tr>
          <td style="white-space:nowrap;"><strong>${this.escapeHtml(l.transactionDate)}</strong></td>
          <td>
            <div style="font-weight:600; color:var(--text-primary);">${this.escapeHtml(l.counterpartyName || l.description)}</div>
            <div style="font-size:0.74rem; color:var(--text-muted);">${l.reference ? `Ref: ${this.escapeHtml(l.reference)} &bull; ` : ''}${this.escapeHtml(l.description)}${l.matchedVehicleReg ? ` &bull; <strong>${this.escapeHtml(l.matchedVehicleReg)}</strong>` : ''}</div>
          </td>
          <td class="num" style="text-align:right; white-space:nowrap;">
            <span style="font-weight:700; color:${isCredit ? '#059669' : '#DC2626'};">${isCredit ? '+' : '&minus;'} ${this.fmtMoney(l.amountKes)}</span>
            ${l.runningBalanceKes != null ? `<div style="font-size:0.72rem; color:var(--text-muted);">Bal: ${this.fmtMoney(l.runningBalanceKes)}</div>` : ''}
          </td>
          <td>
            <span class="badge ${stColor}">${this.escapeHtml(stLabel)}</span>
            <span style="font-size:0.78rem; color:var(--text-secondary); margin-left:6px;">${this.escapeHtml(appliedText)}</span>
            ${expandBtn}
          </td>
          <td style="text-align:right; white-space:nowrap;"><div style="display:inline-flex; gap:5px; justify-content:flex-end;">${actionsHtml}</div></td>
        </tr>`;

        if (!isExpanded) return mainRow;

        let detailContent = '';
        if (hasAllocs) {
          detailContent = `<table style="width:100%; border-collapse:collapse; font-size:0.78rem;">
            <thead><tr style="color:var(--text-muted); border-bottom:1px solid var(--border-color);">
              <th style="text-align:left; padding:4px 8px;">Paid On (EAT)</th>
              <th style="text-align:left; padding:4px 8px;">Settled For Date</th>
              <th style="text-align:left; padding:4px 8px;">Allocation Type</th>
              <th style="text-align:right; padding:4px 8px;">Amount Applied</th>
              <th style="text-align:left; padding:4px 8px;">Linked Entry</th>
            </tr></thead>
            <tbody>${l.allocations.map(a => `<tr>
              <td style="padding:5px 8px;">${this.escapeHtml(a.paidOn)}</td>
              <td style="padding:5px 8px; font-weight:600;">${this.escapeHtml(a.settledForDate)}</td>
              <td style="padding:5px 8px;"><span class="badge badge-info" style="font-size:0.7rem;">${this.escapeHtml(a.allocationType || 'Remittance')}</span></td>
              <td style="padding:5px 8px; text-align:right; font-weight:600;">${this.fmtMoney(a.amountKes)}</td>
              <td style="padding:5px 8px; color:var(--text-muted);">Payment #${l.linkedPaymentId || '-'} &bull; Alloc #${a.allocationId}</td>
            </tr>`).join('')}</tbody>
          </table>`;
        } else if (l.linkedExpenseId) {
          detailContent = `<div style="font-size:0.8rem; color:var(--text-secondary);">Booked as <strong>Expense #${l.linkedExpenseId}</strong> &mdash; ${this.escapeHtml(l.appliedSummary || l.description)} (Paid On ${this.escapeHtml(l.transactionDate)}).</div>`;
        } else {
          detailContent = `<div style="font-size:0.8rem; color:var(--text-secondary);"><strong>${isCredit ? 'Unallocated Inflow' : 'Unmatched Debit'}:</strong> No payment allocation or expense has been linked yet. Use <strong>${isCredit ? 'Allocate' : 'Record Expense'}</strong> to reconcile this line.</div>`;
        }

        const detailRow = `<tr style="background:rgba(15, 23, 42, 0.025);">
          <td colspan="5" style="padding:10px 18px; border-top:none;">${detailContent}</td>
        </tr>`;
        return mainRow + detailRow;
      }).join('');
    },

    openImportStatementModal: function () {
      const fileEl = document.getElementById('imp-stmt-file');
      if (fileEl) fileEl.value = '';
      document.getElementById('imp-stmt-mapper').style.display = 'none';
      document.getElementById('imp-stmt-summary').style.display = 'none';
      document.getElementById('imp-stmt-preview-wrap').style.display = 'none';
      document.getElementById('imp-stmt-error').style.display = 'none';
      document.getElementById('btn-commit-stmt-import').disabled = true;
      this._stmtPreviewCache = null;
      this.openModal('modal-import-statement');
    },

    _buildStatementMappingPayload: function () {
      return {
        dateColumn: document.getElementById('imp-map-date')?.value || null,
        descriptionColumn: document.getElementById('imp-map-desc')?.value || null,
        referenceColumn: document.getElementById('imp-map-ref')?.value || null,
        creditColumn: document.getElementById('imp-map-credit')?.value || null,
        debitColumn: document.getElementById('imp-map-debit')?.value || null,
        runningBalanceColumn: document.getElementById('imp-map-bal')?.value || null
      };
    },

    previewBankStatementImport: async function (useCustomMapping = false) {
      const fileEl = document.getElementById('imp-stmt-file');
      const errEl = document.getElementById('imp-stmt-error');
      const commitBtn = document.getElementById('btn-commit-stmt-import');
      if (!fileEl || !fileEl.files || !fileEl.files[0]) return;

      errEl.style.display = 'none';
      commitBtn.disabled = true;

      const fd = new FormData();
      fd.append('file', fileEl.files[0]);
      const acctId = document.getElementById('imp-stmt-account')?.value;
      if (acctId) fd.append('bankAccountId', acctId);
      if (useCustomMapping) fd.append('mappingJson', JSON.stringify(this._buildStatementMappingPayload()));

      try {
        const res = await fetch('/api/reconciliation/import/preview', { method: 'POST', body: fd });
        const data = await res.json().catch(() => ({}));
        if (!res.ok) throw new Error(data.message || 'Failed to parse statement file.');

        this._stmtPreviewCache = data;
        const headers = data.detectedHeaders || [];
        const optHtml = '<option value="">-- Auto / None --</option>' +
          headers.map(h => `<option value="${this.escapeHtml(h)}">${this.escapeHtml(h)}</option>`).join('');

        const mapFields = [
          ['imp-map-date', data.appliedMapping?.dateColumn],
          ['imp-map-desc', data.appliedMapping?.descriptionColumn],
          ['imp-map-ref', data.appliedMapping?.referenceColumn],
          ['imp-map-credit', data.appliedMapping?.creditColumn],
          ['imp-map-debit', data.appliedMapping?.debitColumn],
          ['imp-map-bal', data.appliedMapping?.runningBalanceColumn]
        ];
        mapFields.forEach(([id, val]) => {
          const el = document.getElementById(id);
          if (el) { el.innerHTML = optHtml; el.value = val || ''; }
        });
        document.getElementById('imp-stmt-mapper').style.display = 'block';
        if (data.openingBalanceKes != null) document.getElementById('imp-stmt-open-bal').value = data.openingBalanceKes;
        if (data.closingBalanceKes != null) document.getElementById('imp-stmt-close-bal').value = data.closingBalanceKes;

        const sumEl = document.getElementById('imp-stmt-summary');
        sumEl.innerHTML = `<span class="fl-guide-icon">i</span><div class="fl-guide-body"><strong>${this.escapeHtml(data.fileName)} (${this.escapeHtml(data.fileFormat)}):</strong> ${data.totalRows} row(s) detected &mdash; <strong>${data.newRowsCount} New</strong>, <strong>${data.duplicateRowsCount} Duplicate (Skipped)</strong>, <strong>${data.closedPeriodRowsCount} Closed Period</strong>, <strong>${data.suggestedMatchesCount} Suggested Driver Match(es)</strong>.</div>`;
        sumEl.style.display = 'flex';

        const tbody = document.getElementById('imp-stmt-preview-body');
        tbody.innerHTML = (data.rows || []).slice(0, 100).map(r => {
          const stBadge = r.rowStatus === 'New'
            ? '<span class="badge badge-success">New</span>'
            : r.rowStatus === 'Duplicate'
              ? '<span class="badge badge-secondary">Duplicate (Skipped)</span>'
              : r.rowStatus === 'ClosedPeriod'
                ? '<span class="badge badge-warning">Closed Period</span>'
                : '<span class="badge badge-danger">Invalid</span>';
          const sug = r.suggestedDriverName
            ? `<span class="badge badge-info">${this.escapeHtml(r.suggestedDriverName)}${r.suggestedVehicleReg ? ` (${this.escapeHtml(r.suggestedVehicleReg)})` : ''}</span>`
            : '<span style="color:var(--text-muted);">-</span>';
          return `<tr>
            <td>${r.rowNumber}</td>
            <td>${this.escapeHtml(r.transactionDate)}</td>
            <td>${this.escapeHtml(r.description)}${r.reference ? ` <small style="color:var(--text-muted);">[${this.escapeHtml(r.reference)}]</small>` : ''}</td>
            <td>${this.escapeHtml(r.direction)}</td>
            <td class="num" style="text-align:right;">${this.fmtMoney(r.amountKes)}</td>
            <td>${stBadge}</td>
            <td>${sug}</td>
          </tr>`;
        }).join('');
        document.getElementById('imp-stmt-preview-wrap').style.display = 'block';
        commitBtn.disabled = data.newRowsCount === 0;
      } catch (err) {
        errEl.textContent = err.message;
        errEl.style.display = 'block';
      }
    },

    commitBankStatementImport: async function () {
      const fileEl = document.getElementById('imp-stmt-file');
      const btn = document.getElementById('btn-commit-stmt-import');
      const errEl = document.getElementById('imp-stmt-error');
      if (!fileEl || !fileEl.files || !fileEl.files[0]) return;

      btn.disabled = true;
      btn.textContent = 'Importing...';
      errEl.style.display = 'none';

      const fd = new FormData();
      fd.append('file', fileEl.files[0]);
      const acctId = document.getElementById('imp-stmt-account')?.value;
      if (acctId) fd.append('bankAccountId', acctId);
      fd.append('mappingJson', JSON.stringify(this._buildStatementMappingPayload()));
      const ob = document.getElementById('imp-stmt-open-bal')?.value;
      const cb = document.getElementById('imp-stmt-close-bal')?.value;
      if (ob !== '' && ob != null) fd.append('openingBalanceKes', ob);
      if (cb !== '' && cb != null) fd.append('closingBalanceKes', cb);
      fd.append('autoMatchHighConfidence', 'false');

      try {
        const res = await fetch('/api/reconciliation/import/commit', { method: 'POST', body: fd });
        const data = await res.json().catch(() => ({}));
        if (!res.ok) throw new Error(data.message || 'Statement import failed.');

        this.closeModal('modal-import-statement');
        this.showToast(`Staged ${data.importedRows} line(s) as Pending Match (${data.duplicateRowsSkipped} duplicate(s) skipped). Review and match each line below.`, 'success');
        this.setStatementFilterPill('pending');
        await this.loadStatementReconciliation();
        if (typeof this.loadDashboard === 'function') this.loadDashboard();
      } catch (err) {
        errEl.textContent = err.message;
        errEl.style.display = 'block';
      } finally {
        btn.disabled = false;
        btn.textContent = 'Confirm Import';
      }
    },

    openStatementAllocateModal: async function (lineId) {
      const line = (this._stmtReconCache?.lines || []).find(l => l.id === lineId);
      if (!line) return;
      document.getElementById('stmt-alloc-line-id').value = lineId;
      document.getElementById('stmt-alloc-info').innerHTML = `<strong>${this.escapeHtml(line.description)}</strong><br>Date: ${this.escapeHtml(line.transactionDate)} &bull; Amount: <strong style="color:#059669;">${this.fmtMoney(line.amountKes)}</strong>`;

      const [dRes, vRes] = await Promise.all([fetch('/api/drivers'), fetch('/api/vehicles')]);
      const drivers = dRes.ok ? await dRes.json() : [];
      const vehicles = vRes.ok ? await vRes.json() : [];
      const dSel = document.getElementById('stmt-alloc-driver');
      const vSel = document.getElementById('stmt-alloc-vehicle');
      dSel.innerHTML = '<option value="">-- Select Driver --</option>' + drivers.map(d => `<option value="${d.id}">${this.escapeHtml(d.fullName)}</option>`).join('');
      vSel.innerHTML = '<option value="">-- Select Vehicle --</option>' + vehicles.map(v => `<option value="${v.id}">${this.escapeHtml(v.registrationNumber)}</option>`).join('');
      if (line.matchedDriverId) dSel.value = line.matchedDriverId;
      if (line.matchedVehicleId) vSel.value = line.matchedVehicleId;
      this.openModal('modal-stmt-allocate');
    },

    submitStatementLineAllocate: async function (e) {
      e.preventDefault();
      const lineId = parseInt(document.getElementById('stmt-alloc-line-id').value, 10);
      const driverId = parseInt(document.getElementById('stmt-alloc-driver').value, 10);
      const vehicleId = parseInt(document.getElementById('stmt-alloc-vehicle').value, 10);
      const saveAsDepositorAlias = !!document.getElementById('stmt-alloc-save-alias')?.checked;
      const notes = document.getElementById('stmt-alloc-notes')?.value.trim() || null;

      const res = await fetch(`/api/reconciliation/lines/${lineId}/allocate-fifo`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ driverId, vehicleId, notes, saveAsDepositorAlias })
      });
      const data = await res.json().catch(() => ({}));
      if (!res.ok) { this.showToast(data.message || 'Allocation failed.', 'error'); return; }
      this.closeModal('modal-stmt-allocate');
      this.showToast(`Allocated FIFO: ${data.appliedSummary || 'Settled.'}`, 'success');
      await this.loadStatementReconciliation();
    },

    openStatementExpenseModal: async function (lineId) {
      const line = (this._stmtReconCache?.lines || []).find(l => l.id === lineId);
      if (!line) return;
      document.getElementById('stmt-exp-line-id').value = lineId;
      document.getElementById('stmt-exp-info').innerHTML = `<strong>${this.escapeHtml(line.description)}</strong><br>Date: ${this.escapeHtml(line.transactionDate)} &bull; Debit: <strong style="color:#DC2626;">${this.fmtMoney(line.amountKes)}</strong>`;
      document.getElementById('stmt-exp-desc').value = line.description || '';
      const vRes = await fetch('/api/vehicles');
      const vehicles = vRes.ok ? await vRes.json() : [];
      document.getElementById('stmt-exp-vehicle').innerHTML = '<option value="">-- Select Vehicle --</option>' +
        vehicles.map(v => `<option value="${v.id}">${this.escapeHtml(v.registrationNumber)}</option>`).join('');
      this.openModal('modal-stmt-expense');
    },

    submitStatementDebitExpense: async function (e) {
      e.preventDefault();
      const lineId = parseInt(document.getElementById('stmt-exp-line-id').value, 10);
      const scope = document.getElementById('stmt-exp-scope').value;
      const vehicleId = scope === 'Vehicle' ? (parseInt(document.getElementById('stmt-exp-vehicle').value, 10) || null) : null;
      const category = document.getElementById('stmt-exp-category').value;
      const description = document.getElementById('stmt-exp-desc').value.trim() || null;

      const res = await fetch(`/api/reconciliation/lines/${lineId}/record-expense`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ scope, vehicleId, category, description })
      });
      const data = await res.json().catch(() => ({}));
      if (!res.ok) { this.showToast(data.message || 'Failed to record expense.', 'error'); return; }
      this.closeModal('modal-stmt-expense');
      this.showToast(`Debit booked as ${data.appliedSummary || 'Expense'}.`, 'success');
      await this.loadStatementReconciliation();
    },

    markStatementLineUnallocated: async function (lineId) {
      const notes = prompt('Optional note for marking this credit as Unallocated Inflow (tracked without settling arrears):', 'Awaiting driver confirmation');
      if (notes === null) return;
      const res = await fetch(`/api/reconciliation/lines/${lineId}/mark-unallocated`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ reason: notes.trim() })
      });
      const data = await res.json().catch(() => ({}));
      if (!res.ok) { this.showToast(data.message || 'Failed to mark unallocated.', 'error'); return; }
      this.showToast('Credit line marked as Unallocated Inflow.', 'success');
      await this.loadStatementReconciliation();
    },

    ignoreStatementLine: async function (lineId) {
      const reason = prompt('Enter reason for ignoring this bank statement line (recorded in Audit Log):');
      if (!reason || !reason.trim()) return;
      const res = await fetch(`/api/reconciliation/lines/${lineId}/ignore`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ reason: reason.trim() })
      });
      const data = await res.json().catch(() => ({}));
      if (!res.ok) { this.showToast(data.message || 'Failed to ignore line.', 'error'); return; }
      this.showToast('Statement line marked Ignored.', 'success');
      await this.loadStatementReconciliation();
    },

    confirmMonthlyReconciliation: async function () {
      const m = this._stmtReconCache?.monthlySummary;
      if (!m || !m.canConfirm) return;
      if (!confirm(`Confirm monthly bank reconciliation for ${m.bankAccountName} (${m.year}-${String(m.month).padStart(2, '0')})?`)) return;

      const res = await fetch('/api/reconciliation/monthly/confirm', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          bankAccountId: m.bankAccountId,
          year: m.year,
          month: m.month,
          openingBalanceKes: m.statementOpeningBalanceKes,
          closingBalanceKes: m.statementClosingBalanceKes
        })
      });
      const data = await res.json().catch(() => ({}));
      if (!res.ok) { this.showToast(data.message || 'Could not confirm monthly reconciliation.', 'error'); return; }
      this.showToast('Monthly bank reconciliation confirmed and logged.', 'success');
      await this.loadStatementReconciliation();
    }
  };

  if (window.FleetLedger) {
    Object.assign(window.FleetLedger, reconModule);
  } else {
    document.addEventListener('DOMContentLoaded', () => {
      if (window.FleetLedger) Object.assign(window.FleetLedger, reconModule);
    });
  }
})();
