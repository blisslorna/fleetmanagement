/**
 * FleetLedger Dashboard Charts (TASK-05)
 * Requires Chart.js loaded from CDN before this file.
 * Charts: Weekly Revenue Bar, Revenue vs Expenses Line, Vehicle Utilization Doughnut
 */
window.FleetCharts = (function () {
  'use strict';

  let revenueChart = null;
  let revExpChart = null;
  let utilizationChart = null;
  let ownerTrendChart = null;
  const pendingCharts = {};

  const PALETTE = {
    primary: '#6366F1',
    success: '#10B981',
    warning: '#F59E0B',
    danger: '#EF4444',
    muted: '#475569',
    grid: 'rgba(148,163,184,0.1)'
  };

  const baseOptions = {
    responsive: true,
    maintainAspectRatio: false,
    animation: false,
    plugins: {
      legend: { labels: { color: '#94a3b8', font: { family: 'Inter, sans-serif', size: 12 } } },
      tooltip: { backgroundColor: '#1e293b', titleColor: '#f1f5f9', bodyColor: '#94a3b8', borderColor: '#334155', borderWidth: 1 }
    },
    scales: {
      x: { ticks: { color: '#64748b' }, grid: { color: PALETTE.grid } },
      y: { ticks: { color: '#64748b' }, grid: { color: PALETTE.grid } }
    }
  };

  function isVisible(el) {
    return !!(el && el.offsetParent !== null && el.clientWidth > 0);
  }

  function arraysEqual(a, b) {
    if (a === b) return true;
    if (!a || !b || a.length !== b.length) return false;
    for (let i = 0; i < a.length; i++) {
      if (a[i] !== b[i]) return false;
    }
    return true;
  }

  function initWeeklyRevenue(canvasId, labels, data) {
    const ctx = document.getElementById(canvasId);
    if (!ctx) return;
    if (!isVisible(ctx)) {
      pendingCharts.weeklyRevenue = { canvasId, labels, data };
      return;
    }
    delete pendingCharts.weeklyRevenue;

    if (revenueChart && revenueChart.ctx) {
      const currentLabels = revenueChart.data.labels || [];
      const currentData = (revenueChart.data.datasets && revenueChart.data.datasets[0]?.data) || [];
      if (arraysEqual(currentLabels, labels) && arraysEqual(currentData, data)) {
        return; // Data has not changed: zero redraw, zero flickering
      }

      revenueChart.data.labels = labels;
      if (revenueChart.data.datasets && revenueChart.data.datasets[0]) {
        revenueChart.data.datasets[0].data = data;
      }
      revenueChart.update('none');
      return;
    }

    if (revenueChart) {
      revenueChart.destroy();
      revenueChart = null;
    }

    revenueChart = new Chart(ctx, {
      type: 'bar',
      data: {
        labels,
        datasets: [{
          label: 'Daily Revenue (KES)',
          data,
          backgroundColor: PALETTE.primary + 'BB',
          borderColor: PALETTE.primary,
          borderWidth: 1,
          borderRadius: 4
        }]
      },
      options: { ...baseOptions }
    });
  }

  function initRevenueVsExpenses(canvasId, labels, revenueData, expenseData) {
    const ctx = document.getElementById(canvasId);
    if (!ctx) return;
    if (!isVisible(ctx)) {
      pendingCharts.revenueVsExpenses = { canvasId, labels, revenueData, expenseData };
      return;
    }
    delete pendingCharts.revenueVsExpenses;

    if (revExpChart && revExpChart.ctx) {
      const currentLabels = revExpChart.data.labels || [];
      const currentRev = (revExpChart.data.datasets && revExpChart.data.datasets[0]?.data) || [];
      const currentExp = (revExpChart.data.datasets && revExpChart.data.datasets[1]?.data) || [];
      if (arraysEqual(currentLabels, labels) && arraysEqual(currentRev, revenueData) && arraysEqual(currentExp, expenseData)) {
        return; // Data has not changed: zero redraw
      }

      revExpChart.data.labels = labels;
      if (revExpChart.data.datasets) {
        if (revExpChart.data.datasets[0]) revExpChart.data.datasets[0].data = revenueData;
        if (revExpChart.data.datasets[1]) revExpChart.data.datasets[1].data = expenseData;
      }
      revExpChart.update('none');
      return;
    }

    if (revExpChart) {
      revExpChart.destroy();
      revExpChart = null;
    }

    revExpChart = new Chart(ctx, {
      type: 'line',
      data: {
        labels,
        datasets: [
          { label: 'Revenue', data: revenueData, borderColor: PALETTE.success, backgroundColor: PALETTE.success + '20', tension: 0.4, fill: true, pointRadius: 3 },
          { label: 'Expenses', data: expenseData, borderColor: PALETTE.danger, backgroundColor: PALETTE.danger + '20', tension: 0.4, fill: true, pointRadius: 3 }
        ]
      },
      options: { ...baseOptions }
    });
  }

  function initVehicleUtilization(canvasId, labels, data) {
    const ctx = document.getElementById(canvasId);
    if (!ctx) return;
    if (!isVisible(ctx)) {
      pendingCharts.vehicleUtilization = { canvasId, labels, data };
      return;
    }
    delete pendingCharts.vehicleUtilization;

    if (utilizationChart && utilizationChart.ctx) {
      const currentLabels = utilizationChart.data.labels || [];
      const currentData = (utilizationChart.data.datasets && utilizationChart.data.datasets[0]?.data) || [];
      if (arraysEqual(currentLabels, labels) && arraysEqual(currentData, data)) {
        return; // Data has not changed: zero redraw, zero flickering
      }

      utilizationChart.data.labels = labels;
      if (utilizationChart.data.datasets && utilizationChart.data.datasets[0]) {
        utilizationChart.data.datasets[0].data = data;
      }
      utilizationChart.update('none');
      return;
    }

    if (utilizationChart) {
      utilizationChart.destroy();
      utilizationChart = null;
    }

    utilizationChart = new Chart(ctx, {
      type: 'doughnut',
      data: {
        labels,
        datasets: [{
          data,
          backgroundColor: [PALETTE.success + 'CC', PALETTE.warning + 'CC', PALETTE.danger + 'CC', PALETTE.muted + 'CC'],
          borderColor: '#0F172A',
          borderWidth: 2
        }]
      },
      options: {
        responsive: true,
        maintainAspectRatio: false,
        animation: false,
        plugins: {
          legend: { position: 'bottom', labels: { color: '#94a3b8', padding: 12, font: { size: 12 } } },
          tooltip: { backgroundColor: '#1e293b', titleColor: '#f1f5f9', bodyColor: '#94a3b8' }
        },
        cutout: '65%'
      }
    });
  }

  function initOwnerCollectionTrend(canvasId, labels, expectedData, collectedData) {
    const ctx = document.getElementById(canvasId);
    if (!ctx) return;
    if (!isVisible(ctx)) {
      pendingCharts.ownerTrend = { canvasId, labels, expectedData, collectedData };
      return;
    }
    delete pendingCharts.ownerTrend;

    if (ownerTrendChart && ownerTrendChart.ctx) {
      const cLabels = ownerTrendChart.data.labels || [];
      const cExp = ownerTrendChart.data.datasets?.[0]?.data || [];
      const cCol = ownerTrendChart.data.datasets?.[1]?.data || [];
      if (arraysEqual(cLabels, labels) && arraysEqual(cExp, expectedData) && arraysEqual(cCol, collectedData)) {
        return;
      }
      ownerTrendChart.data.labels = labels;
      ownerTrendChart.data.datasets[0].data = expectedData;
      ownerTrendChart.data.datasets[1].data = collectedData;
      ownerTrendChart.update('none');
      return;
    }

    if (ownerTrendChart) {
      ownerTrendChart.destroy();
      ownerTrendChart = null;
    }

    ownerTrendChart = new Chart(ctx, {
      type: 'bar',
      data: {
        labels,
        datasets: [
          {
            label: 'Expected (KES)',
            data: expectedData,
            backgroundColor: 'rgba(148, 163, 184, 0.35)',
            borderColor: '#94a3b8',
            borderWidth: 1,
            borderRadius: 4
          },
          {
            label: 'Collected (KES)',
            data: collectedData,
            backgroundColor: PALETTE.success + 'CC',
            borderColor: PALETTE.success,
            borderWidth: 1,
            borderRadius: 4
          }
        ]
      },
      options: {
        ...baseOptions,
        plugins: {
          ...baseOptions.plugins,
          tooltip: {
            ...baseOptions.plugins.tooltip,
            callbacks: {
              label: (item) => `${item.dataset.label}: KES ${Number(item.raw || 0).toLocaleString()}`
            }
          }
        },
        scales: {
          x: { ticks: { color: '#64748b' }, grid: { display: false } },
          y: {
            beginAtZero: true,
            ticks: { color: '#64748b', callback: (v) => 'KES ' + Number(v).toLocaleString() },
            grid: { color: PALETTE.grid }
          }
        }
      }
    });
  }

  function renderPendingCharts() {
    if (pendingCharts.ownerTrend) {
      const p = pendingCharts.ownerTrend;
      initOwnerCollectionTrend(p.canvasId, p.labels, p.expectedData, p.collectedData);
    }
    if (pendingCharts.weeklyRevenue) {
      const p = pendingCharts.weeklyRevenue;
      initWeeklyRevenue(p.canvasId, p.labels, p.data);
    }
    if (pendingCharts.revenueVsExpenses) {
      const p = pendingCharts.revenueVsExpenses;
      initRevenueVsExpenses(p.canvasId, p.labels, p.revenueData, p.expenseData);
    }
    if (pendingCharts.vehicleUtilization) {
      const p = pendingCharts.vehicleUtilization;
      initVehicleUtilization(p.canvasId, p.labels, p.data);
    }
  }

  function destroyAll() {
    [revenueChart, revExpChart, utilizationChart, ownerTrendChart].forEach(c => c?.destroy());
    revenueChart = revExpChart = utilizationChart = ownerTrendChart = null;
  }

  return { initWeeklyRevenue, initRevenueVsExpenses, initVehicleUtilization, initOwnerCollectionTrend, renderPendingCharts, destroyAll };
})();
