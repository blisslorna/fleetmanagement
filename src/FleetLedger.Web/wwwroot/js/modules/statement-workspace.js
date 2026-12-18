/* FleetLedger Dual-Pane Statement Reconciliation Workspace & Closed Archive */
(function () {
  if (!window.FleetLedger) return;

  const FL = window.FleetLedger;

  Object.assign(FL, {
    _wsCurrent: null,
    _wsSelectedLineId: null,
    _wsExpandedLines: new Set(),
    _wsSelectedLedgerKeys: new Set(),
    _wsAccountsCache: [],

    switchBankReconSubTab: function (tab) {
      const tabs = ['live', 'workspace', 'archive'];
      tabs.forEach(t => {
        const pane = document.getElementById(`bank-subpane-${t}`);
        const btn = document.getElementById(`btn-bank-subtab-${t}`);
        if (pane) pane.style.display = t === tab ? 'block' : 'none';
        if (btn) {
          btn.classList.toggle('btn-primary', t === tab);
          btn.classList.toggle('btn-secondary', t !== tab);
        }
      });

      if (tab === 'archive') {
        this.wsLoadHistory();
      } else if (tab === 'workspace' && !this._wsCurrent) {
        this.wsLoadHistory(true);
      } else if (tab === 'live') {
        this.loadBankRecon();
      }
    },

    openWorkspaceImportModal: async function () {
      const fileEl = document.getElementById('ws-imp-file');
      const sumEl = document.getElementById('ws-imp-summary');
      const errEl = document.getElementById('ws-imp-error');
      const wrapEl = document.getElementById('ws-imp-preview-wrap');
      const mapEl = document.getElementById('ws-imp-mapper');
      const btn = document.getElementById('btn-ws-commit-import');
      if (fileEl) fileEl.value = '';
      if (sumEl) { sumEl.style.display = 'none'; sumEl.innerHTML = ''; }
      if (errEl) { errEl.style.display = 'none'; errEl.textContent = ''; }
      if (wrapEl) wrapEl.style.display = 'none';
      if (mapEl) mapEl.style.display = 'none';
      if (btn) { btn.disabled = true; btn.textContent = 'Import & Open Workspace'; }

      // Populate bank accounts from summary endpoint
      const accSel = document.getElementById('ws-imp-account');
      if (accSel) {
        try {
          const res = await fetch('/api/reconciliation/summary?mode=daily');
          if (res.ok) {
            const d = await res.json();
            this._wsAccountsCache = d.bankAccounts || [];
            accSel.innerHTML = this._wsAccountsCache.map(a =>
              `<option value="${a.id}">${this.escapeHtml(a.name)}</option>`
            ).join('') || '<option value="1">Primary Bank Account (1020)</option>';
          }
        } catch (_) {
          accSel.innerHTML = '<option value="1">Primary Bank Account (1020)</option>';
        }
      }

      this.openModal('modal-ws-import');
    },

    wsPreviewImport: async function (useCustomMapping) {
      const fileEl = document.getElementById('ws-imp-file');
      const sumEl = document.getElementById('ws-imp-summary');
      const errEl = document.getElementById('ws-imp-error');
      const wrapEl = document.getElementById('ws-imp-preview-wrap');
      const mapEl = document.getElementById('ws-imp-mapper');
      const tbody = document.getElementById('ws-imp-preview-body');
      const btn = document.getElementById('btn-ws-commit-import');
      if (!fileEl?.files?.length) return;

      if (errEl) { errEl.style.display = 'none'; errEl.textContent = ''; }
      if (btn) { btn.disabled = true; btn.textContent = 'Analyzing...'; }

      const fd = new FormData();
      fd.append('file', fileEl.files[0]);
      const acctId = document.getElementById('ws-imp-account')?.value;
      if (acctId) fd.append('bankAccountId', acctId);

      if (useCustomMapping) {
        const mapping = {
          dateColumn: document.getElementById('ws-map-date')?.value || null,
          valueDateColumn: document.getElementById('ws-map-valdate')?.value || null,
          referenceColumn: document.getElementById('ws-map-ref')?.value || null,
          transactionTypeColumn: document.getElementById('ws-map-type')?.value || null,
          descriptionColumn: document.getElementById('ws-map-desc')?.value || null,
          debitColumn: document.getElementById('ws-map-debit')?.value || null,
          creditColumn: document.getElementById('ws-map-credit')?.value || null,
          runningBalanceColumn: document.getElementById('ws-map-bal')?.value || null
        };
        fd.append('mappingJson', JSON.stringify(mapping));
      }

      try {
        const res = await fetch('/api/reconciliation/import/preview', { method: 'POST', body: fd });
        const data = await res.json();
        if (!res.ok) {
          if (errEl) { errEl.textContent = data.message || 'Could not parse statement.'; errEl.style.display = 'block'; }
          if (wrapEl) wrapEl.style.display = 'none';
          if (btn) { btn.disabled = true; btn.textContent = 'Import & Open Workspace'; }
          return;
        }

        // Populate column mapping dropdowns
        if (mapEl && data.detectedHeaders) {
          const opts = '<option value="">-- Auto / None --</option>' +
            data.detectedHeaders.map(h => `<option value="${this.escapeHtml(h)}">${this.escapeHtml(h)}</option>`).join('');
          const setSel = (id, val) => {
            const el = document.getElementById(id);
            if (el) { el.innerHTML = opts; el.value = val || ''; }
          };
          const m = data.appliedMapping || {};
          setSel('ws-map-date', m.dateColumn);
          setSel('ws-map-valdate', m.valueDateColumn);
          setSel('ws-map-ref', m.referenceColumn);
          setSel('ws-map-type', m.transactionTypeColumn);
          setSel('ws-map-desc', m.descriptionColumn);
          setSel('ws-map-debit', m.debitColumn);
          setSel('ws-map-credit', m.creditColumn);
          setSel('ws-map-bal', m.runningBalanceColumn);
          mapEl.style.display = 'block';
        }

        if (sumEl) {
          sumEl.innerHTML = `
            <span class="fl-guide-icon">✓</span>
            <div class="fl-guide-body">
              <strong>${data.newRowsCount} new row${data.newRowsCount === 1 ? '' : 's'}</strong>
              &middot; ${data.duplicateRowsCount} duplicate${data.duplicateRowsCount === 1 ? '' : 's'} skipped
              ${data.closedPeriodRowsCount ? `&middot; <span style="color:#EF4444;">${data.closedPeriodRowsCount} closed-period skipped</span>` : ''}
              ${data.invalidRowsCount ? `&middot; ${data.invalidRowsCount} invalid` : ''}
              ${data.openingBalanceKes != null ? `&middot; Opening: ${this.fmtMoney(data.openingBalanceKes)}` : ''}
              ${data.closingBalanceKes != null ? `&middot; Ending: ${this.fmtMoney(data.closingBalanceKes)}` : ''}
            </div>`;
          sumEl.style.display = 'flex';
        }

        if (tbody && wrapEl) {
          const rows = (data.rows || []).slice(0, 150);
          tbody.innerHTML = rows.map(r => {
            const badge = r.rowStatus === 'New' ? '<span class="badge badge-success">New</span>'
              : r.rowStatus === 'Duplicate' ? '<span class="badge badge-warning">Duplicate</span>'
              : r.rowStatus === 'ClosedPeriod' ? '<span class="badge badge-danger">Closed Period</span>'
              : '<span class="badge badge-danger">Invalid</span>';
            const hints = [];
            if (r.hintVehicleReg) hints.push(`<span class="badge badge-neutral">${this.escapeHtml(r.hintVehicleReg)}</span>`);
            if (r.hintCategory) hints.push(`<span class="badge badge-warning">${this.escapeHtml(r.hintCategory)}</span>`);
            if (r.suggestedDriverName) hints.push(`<span class="badge badge-info">Hint: ${this.escapeHtml(r.suggestedDriverName)}</span>`);
            const amtColor = r.direction === 'Credit' ? '#10B981' : '#EF4444';
            const sign = r.direction === 'Credit' ? '+' : '−';
            return `
              <tr style="${r.rowStatus !== 'New' ? 'opacity:0.6;' : ''}">
                <td>${r.rowNumber}</td>
                <td>
                  <div>${this.escapeHtml(r.transactionDate)}</div>
                  ${r.valueDate && r.valueDate !== r.transactionDate ? `<div style="font-size:0.7rem; color:var(--text-muted);">Val: ${this.escapeHtml(r.valueDate)}</div>` : ''}
                </td>
                <td>
                  <div style="font-family:monospace; font-size:0.74rem;">${this.escapeHtml(r.reference || '-')}</div>
                  ${r.transactionType ? `<div style="font-size:0.7rem; color:var(--text-muted);">${this.escapeHtml(r.transactionType)}</div>` : ''}
                </td>
                <td>
                  <div>${this.escapeHtml(r.description)}</div>
                  ${hints.length ? `<div style="display:flex; gap:4px; flex-wrap:wrap; margin-top:3px;">${hints.join('')}</div>` : ''}
                </td>
                <td class="num" style="text-align:right; font-weight:700; color:${amtColor};">${sign} ${this.fmtMoney(r.amountKes)}</td>
                <td>${badge}</td>
              </tr>`;
          }).join('');
          wrapEl.style.display = 'block';
        }

        if (btn) {
          btn.disabled = (data.newRowsCount || 0) === 0;
          btn.textContent = data.newRowsCount > 0 ? `Import ${data.newRowsCount} Rows & Open Workspace` : 'Nothing New to Import';
        }
      } catch (err) {
        if (errEl) { errEl.textContent = err.message || 'Network error.'; errEl.style.display = 'block'; }
        if (btn) { btn.disabled = true; btn.textContent = 'Import & Open Workspace'; }
      }
    },

    wsCommitImport: async function () {
      const fileEl = document.getElementById('ws-imp-file');
      const errEl = document.getElementById('ws-imp-error');
      const btn = document.getElementById('btn-ws-commit-import');
      if (!fileEl?.files?.length) return;

      if (btn) { btn.disabled = true; btn.textContent = 'Importing & Auto-Matching...'; }
      const fd = new FormData();
      fd.append('file', fileEl.files[0]);
      const acctId = document.getElementById('ws-imp-account')?.value;
      if (acctId) fd.append('bankAccountId', acctId);

      try {
        const res = await fetch('/api/reconciliation/import/commit', { method: 'POST', body: fd });
        const data = await res.json();
        if (!res.ok) {
          if (errEl) { errEl.textContent = data.message || 'Import failed.'; errEl.style.display = 'block'; }
          if (btn) { btn.disabled = false; btn.textContent = 'Import & Open Workspace'; }
          return;
        }
        this.closeModal('modal-ws-import');
        this.showToast(`Imported ${data.importedRows} rows (${data.autoMatchedCount} debit(s) auto-matched by bank reference, ${data.duplicateRowsSkipped} duplicates skipped).`, 'success');
        this.switchBankReconSubTab('workspace');
        await this.wsOpenStatement(data.importId);
      } catch (err) {
        if (errEl) { errEl.textContent = err.message || 'Network error.'; errEl.style.display = 'block'; }
        if (btn) { btn.disabled = false; btn.textContent = 'Import & Open Workspace'; }
      }
    },

    wsLoadHistory: async function (autoOpenLatest) {
      const yr = document.getElementById('ws-archive-year')?.value || '';
      const tbody = document.getElementById('ws-archive-body');
      try {
        const url = `/api/reconciliation/history${yr ? `?year=${encodeURIComponent(yr)}` : ''}`;
        const res = await fetch(url);
        if (!res.ok) return;
        const list = await res.json();
        if (autoOpenLatest && list.length > 0 && !this._wsCurrent) {
          await this.wsOpenStatement(list[0].statementId);
          return;
        }
        if (!tbody) return;
        if (!list.length) {
          tbody.innerHTML = '<tr><td colspan="7" style="text-align:center; padding:24px; color:var(--text-muted);">No bank statements imported yet. Click <strong>↑ Import New Statement</strong> to begin.</td></tr>';
          return;
        }
        tbody.innerHTML = list.map(item => {
          const statusBadge = item.isReconciled
            ? '<span class="badge badge-success">Finalized</span>'
            : '<span class="badge badge-warning">In Progress</span>';
          const diffColor = Math.abs(item.differenceKes) < 0.01 ? '#10B981' : '#EF4444';
          return `
            <tr>
              <td><strong>${this.escapeHtml(item.period)}</strong></td>
              <td>
                <div style="font-weight:600;">${this.escapeHtml(item.bankAccountName)}</div>
                <div style="font-size:0.75rem; color:var(--text-muted);">${this.escapeHtml(item.fileName)}</div>
              </td>
              <td class="num" style="text-align:right; font-weight:600;">${this.fmtMoney(item.statementEndingKes)}</td>
              <td class="num" style="text-align:right; font-weight:700; color:${diffColor};">${this.fmtMoney(item.differenceKes)}</td>
              <td style="font-size:0.78rem;">${item.totalLinesCount} total (${item.matchedCount}M / ${item.adjustedCount}A / ${item.excludedCount}E)</td>
              <td>
                ${statusBadge}
                ${item.finalizedByUserName ? `<div style="font-size:0.7rem; color:var(--text-muted);">by ${this.escapeHtml(item.finalizedByUserName)}</div>` : ''}
              </td>
              <td>
                <div style="display:flex; gap:6px; flex-wrap:nowrap;">
                  <button type="button" class="btn btn-primary btn-sm" onclick="FleetLedger.wsOpenStatement(${item.statementId}, ${item.isReconciled ? 'true' : 'false'})">${item.isReconciled ? '👁 View Snapshot' : 'Open Workspace'}</button>
                  <a href="/api/reconciliation/${item.statementId}/export?format=csv" class="btn btn-secondary btn-sm" style="text-decoration:none;" download>CSV</a>
                </div>
              </td>
            </tr>`;
        }).join('');
      } catch (_) { }
    },

    wsOpenStatement: async function (statementId, isSnapshot) {
      this.switchBankReconSubTab('workspace');
      const filter = document.getElementById('ws-ledger-filter')?.value || 'all';
      const url = isSnapshot
        ? `/api/reconciliation/${statementId}/snapshot`
        : `/api/reconciliation/workspace/${statementId}?ledgerFilter=${encodeURIComponent(filter)}`;
      try {
        const res = await fetch(url);
        const data = await res.json();
        if (!res.ok) {
          this.showToast(data.message || 'Could not load statement workspace.', 'error');
          return;
        }
        this._wsCurrent = data;
        this._wsSelectedLineId = null;
        this._wsSelectedLedgerKeys = new Set();
        this.wsRenderWorkspace();
      } catch (err) {
        this.showToast(err.message || 'Failed to load statement workspace.', 'error');
      }
    },

    wsReloadLedgerFilter: async function () {
      if (!this._wsCurrent) return;
      await this.wsOpenStatement(this._wsCurrent.statementId, this._wsCurrent.isReadOnly);
    },

    wsRenderWorkspace: function () {
      const ws = this._wsCurrent;
      const emptyEl = document.getElementById('ws-empty-state');
      const activeEl = document.getElementById('ws-active-container');
      if (!ws) {
        if (emptyEl) emptyEl.style.display = 'block';
        if (activeEl) activeEl.style.display = 'none';
        return;
      }
      if (emptyEl) emptyEl.style.display = 'none';
      if (activeEl) activeEl.style.display = 'block';

      const roBanner = document.getElementById('ws-readonly-banner');
      if (roBanner) {
        if (ws.isReadOnly) {
          const finEat = ws.finalizedAtUtc ? new Date(new Date(ws.finalizedAtUtc).getTime() + 3 * 3600000).toISOString().replace('T', ' ').substring(0, 16) + ' EAT' : '';
          roBanner.innerHTML = `<strong>🔒 Finalized &amp; Read-Only:</strong> Signed off by <strong>${this.escapeHtml(ws.finalizedByUserName || 'Owner')}</strong>${finEat ? ` on ${this.escapeHtml(finEat)}` : ''}. Mutations are locked (409 Conflict). Post any post-close adjustments in the current open EAT period via Owner Reversal.`;
          roBanner.style.display = 'block';
        } else {
          roBanner.style.display = 'none';
        }
      }

      const chainEl = document.getElementById('ws-chain-warning-banner');
      if (chainEl) {
        const warns = ws.balanceChainWarnings || [];
        if (warns.length > 0) {
          chainEl.innerHTML = `<strong>⚠ Running Balance Chain Break Detected (${warns.length}):</strong> ${this.escapeHtml(warns[0])}${warns.length > 1 ? ` (+${warns.length - 1} more)` : ''}`;
          chainEl.style.display = 'block';
        } else {
          chainEl.style.display = 'none';
        }
      }

      const pairEl = document.getElementById('ws-selfrev-banner');
      if (pairEl) {
        const pairs = ws.selfReversingPairs || [];
        if (pairs.length > 0 && !ws.isReadOnly) {
          const p = pairs[0];
          pairEl.innerHTML = `<div style="display:flex; justify-content:space-between; align-items:center; flex-wrap:wrap; gap:8px;">
            <div><strong>🔁 Self-Reversing Failed Transfer Detected (${pairs.length}):</strong> Ref <code>${this.escapeHtml(p.reference)}</code> (${this.fmtMoney(p.amountKes)}) has matching Debit &amp; Credit reversal rows.</div>
            <button type="button" class="btn btn-primary btn-sm" onclick="FleetLedger.wsPairSelfReversing(${p.debitLineId}, ${p.creditLineId})">Pair as Self-Reversing</button>
          </div>`;
          pairEl.style.display = 'block';
        } else {
          pairEl.style.display = 'none';
        }
      }

      document.querySelectorAll('#ws-toolbar .ws-mut-btn').forEach(b => {
        b.disabled = !!ws.isReadOnly;
      });
      const finBtn = document.getElementById('ws-btn-finalize');
      if (finBtn) finBtn.disabled = ws.isReadOnly || !ws.canFinalize;

      const titleEl = document.getElementById('ws-title');
      if (titleEl) titleEl.textContent = `${ws.bankAccountName} · ${ws.currency}`;
      const statusBadge = document.getElementById('ws-status-badge');
      if (statusBadge) {
        statusBadge.textContent = ws.isReadOnly ? 'Finalized' : 'In progress';
        statusBadge.className = `badge ${ws.isReadOnly ? 'badge-success' : 'badge-warning'}`;
      }
      const periodBadge = document.getElementById('ws-period-badge');
      if (periodBadge) periodBadge.textContent = `${ws.period} · EAT (UTC+3)`;

      const metaEl = document.getElementById('ws-meta-subline');
      if (metaEl) {
        const saved = ws.lastSavedAtUtc ? new Date(ws.lastSavedAtUtc).toLocaleString() : '-';
        metaEl.textContent = `Statement #${ws.statementId} · ${ws.fileName} · Last saved: ${saved}`;
      }

      const progBar = document.getElementById('ws-progress-bar');
      if (progBar) progBar.style.width = `${ws.progressPct || 0}%`;
      const progLbl = document.getElementById('ws-progress-label');
      if (progLbl) progLbl.textContent = `${ws.resolvedLinesCount} / ${ws.totalLinesCount} lines resolved (${ws.progressPct}%)`;

      const setTxt = (id, txt) => { const el = document.getElementById(id); if (el) el.textContent = txt; };
      setTxt('ws-kpi-ending', this.fmtMoney(ws.statementEndingKes));
      setTxt('ws-kpi-opening', `Opening: ${this.fmtMoney(ws.statementOpeningKes)}`);
      setTxt('ws-kpi-book', this.fmtMoney(ws.bookBalanceKes));
      setTxt('ws-kpi-outstanding', `+${Number(ws.outstandingDepositsKes || 0).toLocaleString('en-KE', { minimumFractionDigits: 2 })} / −${Number(ws.outstandingChecksKes || 0).toLocaleString('en-KE', { minimumFractionDigits: 2 })}`);
      setTxt('ws-kpi-pending-cnt', `${ws.pendingLinesCount} pending line${ws.pendingLinesCount === 1 ? '' : 's'}`);

      const diffEl = document.getElementById('ws-kpi-diff');
      if (diffEl) {
        diffEl.textContent = this.fmtMoney(ws.differenceKes);
        diffEl.style.color = Math.abs(ws.differenceKes) < 0.01 ? '#10B981' : '#EF4444';
      }
      const blkEl = document.getElementById('ws-kpi-blockers');
      if (blkEl) {
        blkEl.textContent = ws.blockers && ws.blockers.length > 0 ? ws.blockers[0] : 'Ready to finalize (KES 0.00)';
      }

      this.wsRenderBankLines();
      this.wsRenderLedgerCandidates();
    },

    wsRenderBankLines: function () {
      const ws = this._wsCurrent;
      const tbody = document.getElementById('ws-bank-lines-body');
      if (!ws || !tbody) return;

      const statusFilter = document.getElementById('ws-left-status-filter')?.value || 'all';
      const q = (document.getElementById('ws-left-search')?.value || '').trim().toLowerCase();

      const lines = (ws.bankLines || []).filter(l => {
        if (statusFilter === 'pending' && !['PendingMatch', 'Unmatched', 'UnallocatedInflow'].includes(l.matchStatus)) return false;
        if (statusFilter === 'matched' && !['AutoMatched', 'ManuallyAllocated'].includes(l.matchStatus)) return false;
        if (statusFilter === 'adjusted' && l.matchStatus !== 'Adjusted') return false;
        if (statusFilter === 'carryforward' && l.matchStatus !== 'CarryForward') return false;
        if (statusFilter === 'excluded' && l.matchStatus !== 'Ignored') return false;
        if (q) {
          const hay = `${l.description || ''} ${l.reference || ''} ${l.transactionType || ''} ${l.hintVehicleReg || ''} ${l.appliedToSummary || ''}`.toLowerCase();
          if (!hay.includes(q)) return false;
        }
        return true;
      });

      const cntEl = document.getElementById('ws-left-count');
      if (cntEl) cntEl.textContent = `${lines.length} of ${(ws.bankLines || []).length} lines`;

      if (!lines.length) {
        tbody.innerHTML = '<tr><td colspan="7" style="text-align:center; padding:20px; color:var(--text-muted);">No bank lines match this filter.</td></tr>';
        return;
      }

      tbody.innerHTML = lines.map(l => {
        const isSel = this._wsSelectedLineId === l.id;
        const isExp = this._wsExpandedLines.has(l.id);
        const isCredit = l.direction === 'Credit';
        const amtColor = isCredit ? '#10B981' : '#EF4444';
        const sign = isCredit ? '+' : '−';

        let badge = '<span class="badge badge-warning">Pending Match</span>';
        if (l.matchStatus === 'AutoMatched' || l.matchStatus === 'ManuallyAllocated') badge = '<span class="badge badge-success">Matched</span>';
        else if (l.matchStatus === 'Adjusted') badge = '<span class="badge badge-info">Adjusted</span>';
        else if (l.matchStatus === 'CarryForward') badge = '<span class="badge badge-info">Carry-Forward</span>';
        else if (l.matchStatus === 'Ignored') badge = '<span class="badge badge-neutral">Excluded</span>';

        const hints = [];
        if (l.hintVehicleReg) hints.push(`<span class="badge badge-neutral" style="font-size:0.68rem;">${this.escapeHtml(l.hintVehicleReg)}</span>`);
        if (l.hintCategory) hints.push(`<span class="badge badge-warning" style="font-size:0.68rem;">${this.escapeHtml(l.hintCategory)}</span>`);
        if (l.matchWarning) hints.push(`<div style="font-size:0.72rem; color:#F59E0B; margin-top:2px;">⚠ ${this.escapeHtml(l.matchWarning)}</div>`);

        const hasDetails = (l.linkedItems && l.linkedItems.length > 0) || (l.allocations && l.allocations.length > 0) || l.exclusionReason || l.appliedToSummary;
        const quickBtn = !ws.isReadOnly && ['PendingMatch', 'Unmatched', 'UnallocatedInflow'].includes(l.matchStatus)
          ? (isCredit
              ? `<button type="button" class="btn btn-primary btn-sm" style="padding:2px 7px; font-size:0.72rem;" onclick="FleetLedger.wsOpenAllocateCreditModal(${l.id})">Allocate</button>`
              : `<button type="button" class="btn btn-secondary btn-sm" style="padding:2px 7px; font-size:0.72rem;" onclick="FleetLedger.wsOpenAdjustmentModal(${l.id})">Adjust</button>`)
          : (ws.isReadOnly && l.matchStatus === 'CarryForward' && isCredit
              ? `<button type="button" class="btn btn-primary btn-sm" style="padding:2px 7px; font-size:0.7rem; white-space:nowrap;" onclick="FleetLedger.wsOpenClearCarryForwardModal(${l.id})">Clear 2140</button>`
              : (hasDetails ? `<button type="button" class="btn btn-secondary btn-sm" style="padding:2px 7px; font-size:0.72rem;" onclick="FleetLedger.wsToggleExpandLine(${l.id})">${isExp ? '▲' : '▼'}</button>` : ''));

        let subRow = '';
        if (isExp && hasDetails) {
          const parts = [];
          if (l.linkedItems && l.linkedItems.length > 0) {
            parts.push('<strong>Linked Ledger Items:</strong> ' + l.linkedItems.map(it =>
              `${this.escapeHtml(it.entityType)} #${it.entityId} (${this.escapeHtml(it.date)} · ${this.fmtMoney(it.amountKes)} · ${this.escapeHtml(it.description)})`
            ).join(' | '));
          }
          if (l.allocations && l.allocations.length > 0) {
            parts.push('<strong>FIFO Allocations (PaidOn &rarr; SettledForDate):</strong> ' + l.allocations.map(a =>
              `${this.escapeHtml(a.paidOn)} &rarr; ${this.escapeHtml(a.settledForDate)} (${this.fmtMoney(a.amountKes)} · ${this.escapeHtml(a.allocationType)})`
            ).join(' | '));
          }
          if (l.exclusionReason) {
            parts.push(`<strong>Exclusion Reason:</strong> ${this.escapeHtml(l.exclusionReason)}`);
          } else if (parts.length === 0 && l.appliedToSummary) {
            parts.push(this.escapeHtml(l.appliedToSummary));
          }
          subRow = `<tr style="background:var(--bg-body);"><td colspan="7" style="padding:8px 16px; font-size:0.76rem; color:var(--text-muted);">${parts.join('<br>')}</td></tr>`;
        }

        return `
          <tr style="${isSel ? 'background:rgba(16,185,129,0.08);' : ''}">
            <td><input type="checkbox" ${isSel ? 'checked' : ''} onclick="FleetLedger.wsSelectBankLine(${l.id})"></td>
            <td>
              <div style="font-weight:600;">${this.escapeHtml(l.transactionDate)}</div>
              ${l.valueDate && l.valueDate !== l.transactionDate ? `<div style="font-size:0.7rem; color:var(--text-muted);" title="Value Date">Val: ${this.escapeHtml(l.valueDate)}</div>` : ''}
            </td>
            <td>
              <div style="cursor:pointer;" onclick="FleetLedger.wsToggleExpandLine(${l.id})">${this.escapeHtml(l.description)}</div>
              ${hints.length ? `<div style="margin-top:2px;">${hints.join(' ')}</div>` : ''}
            </td>
            <td>
              <div style="font-family:monospace; font-size:0.74rem;">${this.escapeHtml(l.reference || '-')}</div>
              ${l.transactionType ? `<div style="font-size:0.7rem; color:var(--text-muted);">${this.escapeHtml(l.transactionType)}</div>` : ''}
            </td>
            <td class="num" style="text-align:right; font-weight:700; color:${amtColor}; white-space:nowrap;">${sign} ${this.fmtMoney(l.amountKes)}</td>
            <td>${badge}</td>
            <td>${quickBtn}</td>
          </tr>${subRow}`;
      }).join('');
    },

    wsRenderLedgerCandidates: function () {
      const ws = this._wsCurrent;
      const tbody = document.getElementById('ws-ledger-candidates-body');
      if (!ws || !tbody) return;

      const cands = ws.ledgerCandidates || [];
      if (!cands.length) {
        tbody.innerHTML = `<tr><td colspan="4" style="text-align:center; padding:20px; color:var(--text-muted);">${ws.isReadOnly ? 'Statement is finalized (read-only).' : 'No unlinked ledger entries found.'}</td></tr>`;
        return;
      }

      tbody.innerHTML = cands.map(c => {
        const key = `${c.candidateType}:${c.entityId}`;
        const checked = this._wsSelectedLedgerKeys.has(key);
        return `
          <tr style="${c.conflictHint ? 'background:rgba(245,158,11,0.08);' : ''}">
            <td><input type="checkbox" ${checked ? 'checked' : ''} ${ws.isReadOnly ? 'disabled' : ''} onchange="FleetLedger.wsToggleLedgerCandidate('${key}', this.checked)"></td>
            <td>
              <div style="font-weight:700; font-family:monospace; font-size:0.74rem;">${this.escapeHtml(c.journalReference)}</div>
              <div style="font-size:0.7rem; color:var(--text-muted);">${this.escapeHtml(c.date)}${c.isPriorUncleared ? ' · Prior' : ''}</div>
            </td>
            <td>
              <div>${this.escapeHtml(c.description)}</div>
              ${c.bankReference ? `<div style="font-size:0.7rem; font-family:monospace; color:var(--text-muted);">Ref: ${this.escapeHtml(c.bankReference)}</div>` : ''}
              ${c.conflictHint ? `<div style="font-size:0.7rem; color:#F59E0B;">⚠ ${this.escapeHtml(c.conflictHint)}</div>` : ''}
            </td>
            <td class="num" style="text-align:right; font-weight:700; color:#EF4444; white-space:nowrap;">${this.fmtMoney(c.netAmountKes)}</td>
          </tr>`;
      }).join('');
    },

    wsSelectBankLine: function (lineId) {
      this._wsSelectedLineId = this._wsSelectedLineId === lineId ? null : lineId;
      this.wsRenderBankLines();
    },

    wsToggleExpandLine: function (lineId) {
      if (this._wsExpandedLines.has(lineId)) this._wsExpandedLines.delete(lineId);
      else this._wsExpandedLines.add(lineId);
      this.wsRenderBankLines();
    },

    wsToggleLedgerCandidate: function (key, checked) {
      if (checked) this._wsSelectedLedgerKeys.add(key);
      else this._wsSelectedLedgerKeys.delete(key);
      this.wsUpdatePartialReadout();
    },

    wsUpdatePartialReadout: function () {
      const el = document.getElementById('ws-partial-readout');
      if (!el || !this._wsCurrent) return;
      const allowPartial = !!document.getElementById('ws-allow-partial')?.checked;
      if (!allowPartial || !this._wsSelectedLineId || this._wsSelectedLedgerKeys.size !== 1) {
        el.textContent = '';
        return;
      }
      const line = (this._wsCurrent.bankLines || []).find(l => l.id === this._wsSelectedLineId);
      const [t, idStr] = Array.from(this._wsSelectedLedgerKeys)[0].split(':');
      const cand = (this._wsCurrent.ledgerCandidates || []).find(c => c.candidateType === t && String(c.entityId) === idStr);
      if (line && cand && t === 'Expense') {
        const payableAmt = Math.abs(Number(cand.netAmountKes || 0));
        const rem = Math.max(0, payableAmt - Number(line.amountKes || 0));
        el.textContent = `Remaining Payable: ${this.fmtMoney(rem)}`;
        el.style.color = rem === 0 ? '#10B981' : '#F59E0B';
      } else {
        el.textContent = '';
      }
    },

    wsRunAutoMatch: async function () {
      if (!this._wsCurrent) return;
      const res = await fetch(`/api/reconciliation/${this._wsCurrent.statementId}/auto-match`, { method: 'POST' });
      const data = await res.json();
      if (!res.ok) {
        this.showToast(data.message || 'Auto-match failed.', 'error');
        return;
      }
      this.showToast(`Auto-match complete: ${data.singleMatchedCount} exact, ${data.splitMatchedCount} split (1-to-Many), ${data.conflictsFlaggedCount} conflict(s).`, 'success');
      await this.wsOpenStatement(this._wsCurrent.statementId);
    },

    wsMatchSelected: async function () {
      if (!this._wsCurrent || !this._wsSelectedLineId) {
        this.showToast('Select a bank line on the left first.', 'warning');
        return;
      }
      const selLine = (this._wsCurrent.bankLines || []).find(l => l.id === this._wsSelectedLineId);
      if (selLine && selLine.direction === 'Credit' && this._wsSelectedLedgerKeys.size === 0) {
        await this.wsOpenAllocateCreditModal(selLine.id);
        return;
      }
      if (this._wsSelectedLedgerKeys.size === 0) {
        this.showToast('Select one or more ledger candidates on the right to match.', 'warning');
        return;
      }
      const expenseIds = [];
      const maintenanceRecordIds = [];
      let businessLoanId = null;
      let driverLoanId = null;
      this._wsSelectedLedgerKeys.forEach(k => {
        const [t, id] = k.split(':');
        if (t === 'Expense') expenseIds.push(parseInt(id, 10));
        else if (t === 'Maintenance') maintenanceRecordIds.push(parseInt(id, 10));
        else if (t === 'BusinessLoan') businessLoanId = parseInt(id, 10);
        else if (t === 'DriverLoan') driverLoanId = parseInt(id, 10);
      });
      const allowPartialSettlement = !!document.getElementById('ws-allow-partial')?.checked;

      const res = await fetch(`/api/reconciliation/lines/${this._wsSelectedLineId}/link-ledger`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ expenseIds, maintenanceRecordIds, businessLoanId, driverLoanId, allowPartialSettlement })
      });
      const data = await res.json();
      if (!res.ok) {
        this.showToast(data.message || 'Could not link selected items.', 'error');
        return;
      }
      this.showToast(allowPartialSettlement ? (data.appliedSummary || 'Partial settlement recorded.') : 'Bank line matched to selected ledger item(s).', 'success');
      await this.wsOpenStatement(this._wsCurrent.statementId);
    },

    wsUnmatchSelected: async function () {
      if (!this._wsCurrent || !this._wsSelectedLineId) {
        this.showToast('Select a matched/adjusted/excluded bank line to unmatch.', 'warning');
        return;
      }
      const res = await fetch(`/api/reconciliation/lines/${this._wsSelectedLineId}/unmatch`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ reason: 'Unmatched from workspace' })
      });
      const data = await res.json();
      if (!res.ok) {
        this.showToast(data.message || 'Unmatch blocked.', 'error');
        return;
      }
      this.showToast('Line unmatched back to Pending Match.', 'success');
      await this.wsOpenStatement(this._wsCurrent.statementId);
    },

    wsOpenExcludeModal: function (lineId) {
      const id = lineId || this._wsSelectedLineId;
      if (!id || !this._wsCurrent) {
        this.showToast('Select a bank line first.', 'warning');
        return;
      }
      const line = (this._wsCurrent.bankLines || []).find(l => l.id === id);
      if (!line) return;
      document.getElementById('ws-excl-line-id').value = id;
      document.getElementById('ws-excl-reason').value = '';
      document.getElementById('ws-excl-info').innerHTML = `<strong>${this.escapeHtml(line.transactionDate)}</strong> · ${this.escapeHtml(line.description)} · <strong>${this.fmtMoney(line.amountKes)}</strong>`;
      this.openModal('modal-ws-exclude');
    },

    wsSubmitExclude: async function (e) {
      e.preventDefault();
      const id = document.getElementById('ws-excl-line-id').value;
      const reason = document.getElementById('ws-excl-reason').value.trim();
      const res = await fetch(`/api/reconciliation/lines/${id}/ignore`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ reason })
      });
      const data = await res.json();
      if (!res.ok) {
        this.showToast(data.message || 'Could not exclude line.', 'error');
        return;
      }
      this.closeModal('modal-ws-exclude');
      this.showToast('Bank line excluded with recorded reason.', 'success');
      await this.wsOpenStatement(this._wsCurrent.statementId);
    },

    wsOpenCarryForwardModal: function (lineId) {
      const id = lineId || this._wsSelectedLineId;
      if (!id || !this._wsCurrent) {
        this.showToast('Select a bank line first.', 'warning');
        return;
      }
      const line = (this._wsCurrent.bankLines || []).find(l => l.id === id);
      if (!line) return;
      document.getElementById('ws-cf-line-id').value = id;
      document.getElementById('ws-cf-note').value = '';
      document.getElementById('ws-cf-info').innerHTML = `<strong>${this.escapeHtml(line.transactionDate)}</strong> · ${this.escapeHtml(line.description)} · <strong>${this.fmtMoney(line.amountKes)}</strong>`;
      this.openModal('modal-ws-carry-forward');
    },

    wsSubmitCarryForward: async function (e) {
      e.preventDefault();
      const id = document.getElementById('ws-cf-line-id').value;
      const note = document.getElementById('ws-cf-note').value.trim();
      const res = await fetch(`/api/reconciliation/lines/${id}/carry-forward`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ note })
      });
      const data = await res.json();
      if (!res.ok) {
        this.showToast(data.message || 'Could not flag carry-forward.', 'error');
        return;
      }
      this.closeModal('modal-ws-carry-forward');
      this.showToast('Line flagged as Carry-Forward with Owner note.', 'success');
      await this.wsOpenStatement(this._wsCurrent.statementId);
    },

    wsOpenAdjustmentModal: async function (lineId) {
      const id = lineId || this._wsSelectedLineId;
      if (!id || !this._wsCurrent) {
        this.showToast('Select a bank line first.', 'warning');
        return;
      }
      const line = (this._wsCurrent.bankLines || []).find(l => l.id === id);
      if (!line) return;
      document.getElementById('ws-adj-line-id').value = id;
      document.getElementById('ws-adj-info').innerHTML = `<strong>${this.escapeHtml(line.transactionDate)}</strong> · ${this.escapeHtml(line.description)} (${this.escapeHtml(line.reference || 'No Ref')}) · <strong>${this.fmtMoney(line.amountKes)}</strong>`;
      document.getElementById('ws-adj-desc').value = line.description || '';
      document.getElementById('ws-adj-notes').value = '';

      const typeSel = document.getElementById('ws-adj-type');
      if (typeSel) {
        if (line.hintCategory === 'ExciseDuty') typeSel.value = 'ExciseDuty';
        else if (line.hintCategory === 'BankCharges') typeSel.value = 'BankCharges';
        else if (line.direction === 'Credit') typeSel.value = 'BankInterest';
        else typeSel.value = 'BankCharges';
      }

      const vSel = document.getElementById('ws-adj-vehicle');
      if (vSel) {
        try {
          const vr = await fetch('/api/vehicles');
          const vs = vr.ok ? await vr.json() : [];
          vSel.innerHTML = '<option value="">-- Select Vehicle --</option>' +
            vs.map(v => `<option value="${v.id}">${this.escapeHtml(v.registrationNumber)}</option>`).join('');
        } catch (_) { }
      }
      this.wsToggleAdjVehicle();
      this.openModal('modal-ws-adjustment');
    },

    wsToggleAdjVehicle: function () {
      const typeVal = document.getElementById('ws-adj-type')?.value;
      const wrap = document.getElementById('ws-adj-veh-wrap');
      if (wrap) wrap.style.display = typeVal === 'VehicleExpense' ? 'block' : 'none';
    },

    wsSubmitAdjustment: async function (e) {
      e.preventDefault();
      const id = document.getElementById('ws-adj-line-id').value;
      const adjType = document.getElementById('ws-adj-type').value;
      const scope = adjType === 'VehicleExpense' ? 'Vehicle' : 'General';
      const vehicleId = scope === 'Vehicle' ? (parseInt(document.getElementById('ws-adj-vehicle').value, 10) || null) : null;
      const description = document.getElementById('ws-adj-desc').value.trim();
      const notes = document.getElementById('ws-adj-notes').value.trim();

      const res = await fetch(`/api/reconciliation/lines/${id}/adjustment`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ adjustmentType: adjType, scope, vehicleId, description, notes })
      });
      const data = await res.json();
      if (!res.ok) {
        this.showToast(data.message || 'Adjustment failed.', 'error');
        return;
      }
      this.closeModal('modal-ws-adjustment');
      this.showToast('Adjustment posted and Book Balance updated.', 'success');
      await this.wsOpenStatement(this._wsCurrent.statementId);
    },

    wsOpenAllocateCreditModal: async function (lineId) {
      if (!this._wsCurrent) return;
      const line = (this._wsCurrent.bankLines || []).find(l => l.id === lineId);
      if (!line) return;
      document.getElementById('ws-alloc-line-id').value = lineId;
      document.getElementById('ws-alloc-info').innerHTML = `<strong>${this.escapeHtml(line.transactionDate)}</strong> · ${this.escapeHtml(line.description)} · <strong style="color:#10B981;">+${this.fmtMoney(line.amountKes)}</strong>`;
      document.getElementById('ws-alloc-notes').value = '';

      const dSel = document.getElementById('ws-alloc-driver');
      const vSel = document.getElementById('ws-alloc-vehicle');
      try {
        const [dr, vr] = await Promise.all([fetch('/api/drivers'), fetch('/api/vehicles')]);
        const ds = dr.ok ? await dr.json() : [];
        const vs = vr.ok ? await vr.json() : [];
        if (dSel) {
          dSel.innerHTML = '<option value="">-- Select Driver --</option>' +
            ds.map(d => `<option value="${d.id}">${this.escapeHtml(d.fullName)}</option>`).join('');
          if (line.matchedDriverId) dSel.value = String(line.matchedDriverId);
        }
        if (vSel) {
          vSel.innerHTML = '<option value="">-- Select Vehicle --</option>' +
            vs.map(v => `<option value="${v.id}">${this.escapeHtml(v.registrationNumber)}</option>`).join('');
          if (line.matchedVehicleId) vSel.value = String(line.matchedVehicleId);
        }
      } catch (_) { }
      this.openModal('modal-ws-allocate-credit');
    },

    wsSubmitAllocateCredit: async function (e) {
      e.preventDefault();
      const id = document.getElementById('ws-alloc-line-id').value;
      const driverId = parseInt(document.getElementById('ws-alloc-driver').value, 10);
      const vehicleId = parseInt(document.getElementById('ws-alloc-vehicle').value, 10);
      const saveAsDepositorAlias = !!document.getElementById('ws-alloc-alias')?.checked;
      const notes = document.getElementById('ws-alloc-notes').value.trim();
      const splitLoan = parseFloat(document.getElementById('ws-alloc-split-loan')?.value || '0') || 0;
      const splitPrepay = parseFloat(document.getElementById('ws-alloc-split-prepay')?.value || '0') || 0;

      const res = await fetch(`/api/reconciliation/lines/${id}/allocate-fifo`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          driverId,
          vehicleId,
          notes,
          saveAsDepositorAlias,
          splitDriverLoanAmountKes: splitLoan > 0 ? splitLoan : null,
          splitPrepaymentAmountKes: splitPrepay > 0 ? splitPrepay : null
        })
      });
      const data = await res.json();
      if (!res.ok) {
        this.showToast(data.message || 'FIFO allocation failed.', 'error');
        return;
      }
      this.closeModal('modal-ws-allocate-credit');
      if (Number(data.remainingSurplusKes || 0) > 0.01) {
        this._wsLastSurplus = { lineId: id, driverId, vehicleId, amount: Number(data.remainingSurplusKes) };
        const info = document.getElementById('ws-surplus-info');
        if (info) info.innerHTML = `<strong>Remaining Surplus: ${this.fmtMoney(data.remainingSurplusKes)}</strong> after settling FIFO arrears and shift target.`;
        this.openModal('modal-ws-surplus');
      } else {
        this.showToast('Credit allocated FIFO (arrears + shift target settled).', 'success');
      }
      await this.wsOpenStatement(this._wsCurrent.statementId);
    },

    wsApplySurplusChoice: async function (destination) {
      const s = this._wsLastSurplus;
      if (!s || !s.lineId || !s.amount) {
        this.closeModal('modal-ws-surplus');
        return;
      }
      try {
        const res = await fetch(`/api/reconciliation/lines/${s.lineId}/apply-surplus`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ destination, amountKes: s.amount })
        });
        const data = await res.json();
        if (!res.ok) {
          this.showToast(data.message || 'Could not post surplus allocation.', 'error');
          return;
        }
        this.closeModal('modal-ws-surplus');
        this._wsLastSurplus = null;
        this.showToast(data.summary || 'Surplus posted cleanly.', 'success');
        if (this._wsCurrent) await this.wsOpenStatement(this._wsCurrent.statementId);
      } catch (err) {
        this.showToast(err.message || 'Network error while posting surplus.', 'error');
      }
    },

    wsOpenClearCarryForwardModal: async function (lineId) {
      if (!this._wsCurrent) return;
      const line = (this._wsCurrent.bankLines || []).find(l => l.id === lineId);
      if (!line) return;
      document.getElementById('ws-clrcf-line-id').value = lineId;
      document.getElementById('ws-clrcf-info').innerHTML = `<strong>Closed Line #${line.id}</strong> (${this.escapeHtml(line.transactionDate)}) · ${this.escapeHtml(line.description)} · <strong style="color:#10B981;">${this.fmtMoney(line.amountKes)}</strong>`;
      document.getElementById('ws-clrcf-notes').value = '';
      try {
        const [dr, vr] = await Promise.all([fetch('/api/drivers'), fetch('/api/vehicles')]);
        const ds = dr.ok ? await dr.json() : [];
        const vs = vr.ok ? await vr.json() : [];
        document.getElementById('ws-clrcf-driver').innerHTML = '<option value="">-- Select Driver --</option>' +
          ds.map(d => `<option value="${d.id}">${this.escapeHtml(d.fullName)}</option>`).join('');
        document.getElementById('ws-clrcf-vehicle').innerHTML = '<option value="">-- Select Vehicle --</option>' +
          vs.map(v => `<option value="${v.id}">${this.escapeHtml(v.registrationNumber)}</option>`).join('');
      } catch (_) { }
      this.openModal('modal-ws-clear-cf');
    },

    wsSubmitClearCarryForward: async function (e) {
      e.preventDefault();
      const id = document.getElementById('ws-clrcf-line-id').value;
      const driverId = parseInt(document.getElementById('ws-clrcf-driver').value, 10);
      const vehicleId = parseInt(document.getElementById('ws-clrcf-vehicle').value, 10);
      const notes = document.getElementById('ws-clrcf-notes').value.trim();
      try {
        const res = await fetch(`/api/reconciliation/lines/${id}/clear-carry-forward`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ driverId, vehicleId, notes })
        });
        const data = await res.json();
        if (!res.ok) {
          this.showToast(data.message || 'Could not clear Carry-Forward.', 'error');
          return;
        }
        this.closeModal('modal-ws-clear-cf');
        this.showToast(data.summary || 'Carry-Forward GL 2140 cleared in current open EAT period.', 'success');
      } catch (err) {
        this.showToast(err.message || 'Network error while clearing Carry-Forward.', 'error');
      }
    },

    wsOpenFinalizeModal: function () {
      const ws = this._wsCurrent;
      if (!ws || ws.isReadOnly) return;
      document.getElementById('ws-fin-summary').innerHTML =
        `<strong>${this.escapeHtml(ws.bankAccountName)}</strong> · Period <strong>${this.escapeHtml(ws.period)}</strong> (EAT)<br>` +
        `Statement Ending: <strong>${this.fmtMoney(ws.statementEndingKes)}</strong> · Book Balance: <strong>${this.fmtMoney(ws.bookBalanceKes)}</strong>`;
      document.getElementById('ws-fin-dit').value = '0';
      document.getElementById('ws-fin-out').value = '0';
      document.getElementById('ws-fin-notes').value = '';
      this.wsUpdateFinalizeMath();
      this.openModal('modal-ws-finalize');
    },

    wsUpdateFinalizeMath: function () {
      const ws = this._wsCurrent;
      if (!ws) return;
      const dit = parseFloat(document.getElementById('ws-fin-dit')?.value || '0') || 0;
      const outW = parseFloat(document.getElementById('ws-fin-out')?.value || '0') || 0;
      const adjBank = Number(ws.statementEndingKes || 0) + dit - outW;
      const diff = Math.round((adjBank - Number(ws.bookBalanceKes || 0)) * 100) / 100;
      const mathEl = document.getElementById('ws-fin-math');
      const btn = document.getElementById('btn-ws-confirm-finalize');
      if (mathEl) {
        const ok = Math.abs(diff) < 0.01 && (ws.pendingLinesCount || 0) === 0;
        mathEl.innerHTML =
          `Statement Ending (${this.fmtMoney(ws.statementEndingKes)}) + Deposits in Transit (${this.fmtMoney(dit)}) − Outstanding Withdrawals (${this.fmtMoney(outW)}) = <strong>${this.fmtMoney(adjBank)}</strong><br>` +
          `Adjusted Bank − Book Balance (${this.fmtMoney(ws.bookBalanceKes)}) = <strong style="color:${ok ? '#10B981' : '#EF4444'};">${this.fmtMoney(diff)}</strong>` +
          ((ws.pendingLinesCount || 0) > 0 ? `<div style="color:#EF4444; margin-top:4px;">⚠ ${ws.pendingLinesCount} unresolved line(s) remaining.</div>` : '');
      }
      if (btn) btn.disabled = Math.abs(diff) >= 0.01 || (ws.pendingLinesCount || 0) > 0;
    },

    wsSubmitFinalize: async function (e) {
      e.preventDefault();
      const ws = this._wsCurrent;
      if (!ws || ws.isReadOnly) return;
      const depositsInTransitKes = parseFloat(document.getElementById('ws-fin-dit')?.value || '0') || 0;
      const outstandingWithdrawalsKes = parseFloat(document.getElementById('ws-fin-out')?.value || '0') || 0;
      const notes = document.getElementById('ws-fin-notes')?.value?.trim() || null;

      const res = await fetch('/api/reconciliation/monthly/confirm', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          bankAccountId: ws.bankAccountId,
          year: ws.year,
          month: ws.month,
          openingBalanceKes: ws.statementOpeningKes,
          closingBalanceKes: ws.statementEndingKes,
          statementId: ws.statementId,
          depositsInTransitKes,
          outstandingWithdrawalsKes,
          notes
        })
      });
      const data = await res.json();
      if (!res.ok) {
        this.showToast(data.message || 'Finalization failed.', 'error');
        return;
      }
      this.closeModal('modal-ws-finalize');
      this.showToast(`Statement ${ws.period} finalized and archived as read-only.`, 'success');
      await this.wsOpenStatement(ws.statementId, true);
    },

    wsExportCsv: function () {
      if (!this._wsCurrent) return;
      window.location.href = `/api/reconciliation/${this._wsCurrent.statementId}/export?format=csv`;
    },

    wsPairSelfReversing: async function (debitLineId, creditLineId) {
      const res = await fetch('/api/reconciliation/lines/pair-self-reversing', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ debitLineId, creditLineId, reason: 'Failed transfer and bank reversal pair' })
      });
      const data = await res.json();
      if (!res.ok) {
        this.showToast(data.message || 'Could not pair self-reversing lines.', 'error');
        return;
      }
      this.showToast('Paired both rows as Excluded (Bank Reversal Pair).', 'success');
      await this.wsOpenStatement(this._wsCurrent.statementId);
    },

    wsOpenInternalTransferModal: function () {
      if (!this._wsCurrent || !this._wsSelectedLineId) {
        this.showToast('Select a bank line first.', 'warning');
        return;
      }
      const line = (this._wsCurrent.bankLines || []).find(l => l.id === this._wsSelectedLineId);
      if (!line) return;
      document.getElementById('ws-trf-line-id').value = line.id;
      document.getElementById('ws-trf-info').innerHTML = `<strong>${this.escapeHtml(line.transactionDate)}</strong> · ${this.escapeHtml(line.description)} · <strong>${this.fmtMoney(line.amountKes)}</strong>`;
      document.getElementById('ws-trf-notes').value = '';
      this.openModal('modal-ws-internal-transfer');
    },

    wsSubmitInternalTransfer: async function (e) {
      e.preventDefault();
      const id = document.getElementById('ws-trf-line-id').value;
      const counterpartyAccountCode = document.getElementById('ws-trf-acct').value;
      const notes = document.getElementById('ws-trf-notes').value.trim();
      const res = await fetch(`/api/reconciliation/lines/${id}/internal-transfer`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ counterpartyAccountCode, notes })
      });
      const data = await res.json();
      if (!res.ok) {
        this.showToast(data.message || 'Internal transfer failed.', 'error');
        return;
      }
      this.closeModal('modal-ws-internal-transfer');
      this.showToast('Internal contra transfer posted (zero P&L impact).', 'success');
      await this.wsOpenStatement(this._wsCurrent.statementId);
    },

    wsOpenCreateEntryModal: async function () {
      if (!this._wsCurrent || !this._wsSelectedLineId) {
        this.showToast('Select a bank debit line first.', 'warning');
        return;
      }
      const line = (this._wsCurrent.bankLines || []).find(l => l.id === this._wsSelectedLineId);
      if (!line) return;
      document.getElementById('ws-ce-line-id').value = line.id;
      document.getElementById('ws-ce-info').innerHTML = `<strong>${this.escapeHtml(line.transactionDate)}</strong> · ${this.escapeHtml(line.description)} · <strong>${this.fmtMoney(line.amountKes)}</strong>`;
      document.getElementById('ws-ce-desc').value = line.description || '';
      try {
        const [vr, dr] = await Promise.all([fetch('/api/vehicles'), fetch('/api/drivers')]);
        const vs = vr.ok ? await vr.json() : [];
        const ds = dr.ok ? await dr.json() : [];
        document.getElementById('ws-ce-vehicle').innerHTML = '<option value="">-- Select Vehicle --</option>' +
          vs.map(v => `<option value="${v.id}">${this.escapeHtml(v.registrationNumber)}</option>`).join('');
        document.getElementById('ws-ce-driver').innerHTML = '<option value="">-- Select Driver --</option>' +
          ds.map(d => `<option value="${d.id}">${this.escapeHtml(d.fullName)}</option>`).join('');
      } catch (_) { }
      this.wsToggleCreateEntryFields();
      this.openModal('modal-ws-create-entry');
    },

    wsToggleCreateEntryFields: function () {
      const t = document.getElementById('ws-ce-type')?.value;
      document.getElementById('ws-ce-veh-wrap').style.display = t === 'VehicleExpense' ? 'block' : 'none';
      document.getElementById('ws-ce-drv-wrap').style.display = (t === 'DriverLoanPayout' || t === 'DriverSavingsPayout') ? 'block' : 'none';
      document.getElementById('ws-ce-cat-wrap').style.display = (t === 'VehicleExpense' || t === 'GeneralOverhead') ? 'block' : 'none';
    },

    wsSubmitCreateEntry: async function (e) {
      e.preventDefault();
      const id = document.getElementById('ws-ce-line-id').value;
      const entryType = document.getElementById('ws-ce-type').value;
      const vehicleId = parseInt(document.getElementById('ws-ce-vehicle').value, 10) || null;
      const driverId = parseInt(document.getElementById('ws-ce-driver').value, 10) || null;
      const category = document.getElementById('ws-ce-cat').value;
      const description = document.getElementById('ws-ce-desc').value.trim();

      const res = await fetch(`/api/reconciliation/lines/${id}/create-entry`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ entryType, vehicleId, driverId, category, description })
      });
      const data = await res.json();
      if (!res.ok) {
        this.showToast(data.message || 'Could not create entry.', 'error');
        return;
      }
      this.closeModal('modal-ws-create-entry');
      this.showToast('Entry created and matched to bank line.', 'success');
      await this.wsOpenStatement(this._wsCurrent.statementId);
    },

    wsOpenSplitLoanModal: async function () {
      if (!this._wsCurrent || !this._wsSelectedLineId) {
        this.showToast('Select a business loan debit line first.', 'warning');
        return;
      }
      const line = (this._wsCurrent.bankLines || []).find(l => l.id === this._wsSelectedLineId);
      if (!line) return;
      document.getElementById('ws-sl-line-id').value = line.id;
      document.getElementById('ws-sl-info').innerHTML = `<strong>${this.escapeHtml(line.transactionDate)}</strong> · ${this.escapeHtml(line.description)} · Total Withdrawal: <strong>${this.fmtMoney(line.amountKes)}</strong>`;
      document.getElementById('ws-sl-principal').value = Number(line.amountKes).toFixed(2);
      document.getElementById('ws-sl-interest').value = '0';
      document.getElementById('ws-sl-fee').value = '0';
      document.getElementById('ws-sl-notes').value = '';

      const sel = document.getElementById('ws-sl-loan');
      const loanCands = (this._wsCurrent.ledgerCandidates || []).filter(c => c.candidateType === 'BusinessLoan');
      sel.innerHTML = loanCands.length
        ? loanCands.map(l => `<option value="${l.entityId}">${this.escapeHtml(l.description)}</option>`).join('')
        : '<option value="">No active Business Loans found</option>';
      this.openModal('modal-ws-split-loan');
    },

    wsSubmitSplitLoan: async function (e) {
      e.preventDefault();
      const id = document.getElementById('ws-sl-line-id').value;
      const businessLoanId = parseInt(document.getElementById('ws-sl-loan').value, 10);
      const principalKes = parseFloat(document.getElementById('ws-sl-principal').value || '0') || 0;
      const interestKes = parseFloat(document.getElementById('ws-sl-interest').value || '0') || 0;
      const feeKes = parseFloat(document.getElementById('ws-sl-fee').value || '0') || 0;
      const notes = document.getElementById('ws-sl-notes').value.trim();

      const res = await fetch(`/api/reconciliation/lines/${id}/split-loan-repayment`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ businessLoanId, principalKes, interestKes, feeKes, notes })
      });
      const data = await res.json();
      if (!res.ok) {
        this.showToast(data.message || 'Split loan repayment failed.', 'error');
        return;
      }
      this.closeModal('modal-ws-split-loan');
      this.showToast('Balanced split Business Loan repayment posted.', 'success');
      await this.wsOpenStatement(this._wsCurrent.statementId);
    }
  });

  // Support direct deep link: /reconciliation/{statementId}
  const m = window.location.pathname.match(/^\/reconciliation\/(\d+)$/i);
  if (m) {
    const stmtId = parseInt(m[1], 10);
    window.addEventListener('load', () => {
      setTimeout(() => {
        if (typeof FL.navigate === 'function') FL.navigate('financial-hub');
        if (typeof FL.switchFinancialHubTab === 'function') FL.switchFinancialHubTab('bank-transactions');
        FL.wsOpenStatement(stmtId);
      }, 600);
    });
  }
})();
