/**
 * FleetLedger Global Search (TASK-07)
 * Ctrl+K or Cmd+K to focus the search bar.
 * Renders grouped results from /api/search?q=
 */
(function () {
  'use strict';

  let debounceTimer = null;
  let resultsEl = null;

  function init() {
    const input = document.getElementById('global-search-input');
    const container = document.getElementById('global-search-container');
    if (!input || !container) return;

    resultsEl = document.getElementById('global-search-results');
    if (!resultsEl) {
      resultsEl = document.createElement('div');
      resultsEl.id = 'global-search-results';
      resultsEl.className = 'global-search-dropdown';
      container.appendChild(resultsEl);
    }

    // Proactively clear any browser autofill on page load
    input.value = '';

    const cleanUnwantedAutofill = () => {
      if (document.activeElement !== input) {
        if (input.value) {
          input.value = '';
          hideResults();
        }
      }
    };

    cleanUnwantedAutofill();
    [50, 150, 300, 600, 1200, 2000].forEach(ms => setTimeout(cleanUnwantedAutofill, ms));
    window.addEventListener('pageshow', cleanUnwantedAutofill);

    // Ctrl+K / Cmd+K shortcut
    document.addEventListener('keydown', (e) => {
      if ((e.ctrlKey || e.metaKey) && e.key === 'k') {
        e.preventDefault();
        input.removeAttribute('readonly');
        input.focus();
        input.select();
      }
      if (e.key === 'Escape') {
        hideResults();
        input.blur();
      }
    });

    input.addEventListener('input', () => {
      clearTimeout(debounceTimer);
      const q = input.value.trim();
      if (q.length < 2) { hideResults(); return; }
      debounceTimer = setTimeout(() => performSearch(q), 280);
    });

    input.addEventListener('focus', () => {
      input.removeAttribute('readonly');
      if (input.value.trim().length >= 2) performSearch(input.value.trim());
    });

    input.addEventListener('blur', () => {
      if (!input.value) {
        input.setAttribute('readonly', 'readonly');
      }
    });

    document.addEventListener('click', (e) => {
      if (!container.contains(e.target)) hideResults();
    });
  }

  async function performSearch(q) {
    try {
      const res = await fetch(`/api/search?q=${encodeURIComponent(q)}`);
      if (!res.ok) return;
      const data = await res.json();
      renderResults(data);
    } catch { hideResults(); }
  }

  function renderResults(data) {
    if (!resultsEl) return;
    const { drivers = [], vehicles = [] } = data;
    const all = [...drivers, ...vehicles];

    if (all.length === 0) {
      resultsEl.innerHTML = '<div class="search-no-results">No results found</div>';
      resultsEl.style.display = 'block';
      return;
    }

    const groups = [
      { label: 'Drivers', items: drivers },
      { label: 'Vehicles', items: vehicles }
    ].filter(g => g.items.length > 0);

    resultsEl.innerHTML = groups.map(g => `
      <div class="search-group-label">${g.label}</div>
      ${g.items.map(item => `
        <div class="search-result-item" onclick="navigateToResult('${item.section}', ${item.id})">
          <span class="search-result-label">${escHtml(item.label)}</span>
          <span class="search-result-sub">${escHtml(item.sub)}</span>
        </div>
      `).join('')}
    `).join('');

    resultsEl.style.display = 'block';
  }

  function hideResults() {
    if (resultsEl) resultsEl.style.display = 'none';
  }

  window.navigateToResult = function (section, id) {
    hideResults();
    document.getElementById('global-search-input').value = '';
    if (window.FleetLedger?.navigateTo) {
      window.FleetLedger.navigateTo(section);
    }
  };

  function escHtml(str) {
    return String(str).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', init);
  } else {
    init();
  }
})();
