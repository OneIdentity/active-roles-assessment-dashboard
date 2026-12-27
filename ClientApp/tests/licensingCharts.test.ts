import { strict as assert } from 'node:assert';
import { after, before, test } from 'node:test';
import { fileURLToPath } from 'node:url';
import React from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { createServer } from 'vite';
import type { DashboardView, LicensingView } from '../src/dashboard/api.ts';

let server: Awaited<ReturnType<typeof createServer>>;
let charts: typeof import('../src/dashboard/LicensingCharts');
let dashboard: typeof import('../src/dashboard/DashboardContent');

before(async () => {
  Object.defineProperty(globalThis, 'document', { configurable: true, value: { documentElement: { lang: 'en' } } });
  Object.defineProperty(globalThis, 'window', { configurable: true, value: { location: { pathname: '/app/' } } });
  server = await createServer({ root: fileURLToPath(new URL('..', import.meta.url)), server: { middlewareMode: true }, appType: 'custom' });
  charts = await server.ssrLoadModule('/src/dashboard/LicensingCharts.tsx');
  dashboard = await server.ssrLoadModule('/src/dashboard/DashboardContent.tsx');
});
after(async () => {
  await server?.close();
  delete (globalThis as { document?: unknown }).document;
  delete (globalThis as { window?: unknown }).window;
});

const view: LicensingView = {
  error: null,
  currentCount: { available: true, domain: 10, partition: 3, entra: 4, total: 17, correlated: 2, unresolved: 0, issues: [], diagnostics: null, confirmedMinimum: 17, conservativeEstimate: 17, ambiguousUsers: 0, classification: { adOnly: 8, trueHybrid: 2, cloudOnly: 4, hybridOther: 0, ambiguous: 0, partition: 3 }, excludedIdentities: { adTest: 1, adManagement: 2, adDisabled: 3, entraTest: 4, entraManagement: 5, entraDisabled: 6 } },
  sourceBreakdown: null,
  trend: [], trendLabels: [],
  thresholds: [{ key: 'Total', total: 9999, threshold: 18 }, { key: 'Azure', total: 9999, threshold: 5 }],
  overThreshold: true,
  composition: [{ name: 'Stale composition', kind: 'tenant', value: 9999 }],
  excluded: [{ name: 'Stale excluded hybrid', kind: 'tenant-hybrid', value: 9999 }],
};

function render(component: React.ComponentType<{ view: LicensingView }>, value: LicensingView) {
  return renderToStaticMarkup(React.createElement(component, { view: value }));
}

test('licensing count card keeps its caveat and reports unavailable reasons without duplicate KPI tables', () => {
  const dashboardView: DashboardView = {
    key: 'Licensing', title: 'Licensing', categories: [], sourceSplit: [], managedObjects: null,
    licensing: view, generatedAtUtc: '',
  };
  const renderDashboard = (licensing: LicensingView) => renderToStaticMarkup(
    React.createElement(dashboard.DashboardContent, { view: { ...dashboardView, licensing }, onKpi: () => {}, canExport: true }),
  );
  const exact = renderDashboard(view);
  assert.match(exact, /Current correlated licensing count/);
  assert.match(exact, /production sources/);
  assert.doesNotMatch(exact, /licensing-actions|Export licensing results|Current total<\/th>/);

  const unavailable = { ...view, currentCount: { ...view.currentCount!, available: false, total: null, issues: ['Collection is incomplete.'] } };
  const html = renderDashboard(unavailable);
  assert.match(html, /An exact licensing count is unavailable/);
  assert.match(html, /Collection is incomplete\./);
  assert.doesNotMatch(html, /Observed-inventory estimate<\/h3>|licensing-details-content|Identity diagnostics by tenant/);
});

test('licensing categories retain definition order', () => {
  const categories: DashboardView['categories'] = ['Observed identity classifications', 'Observed-inventory estimate', 'Correlation diagnostics', 'Source statistics']
    .map((title, index) => ({ key: `category-${index}`, title, isOverview: false, isRisk: false, kpis: [], charts: [] }));
  const html = renderToStaticMarkup(React.createElement(dashboard.DashboardContent, {
    view: { key: 'Licensing', title: 'Licensing', categories, sourceSplit: [], managedObjects: null, licensing: null, generatedAtUtc: '' },
    onKpi: () => {}, canExport: false,
  }));
  const positions = categories.map(({ title }) => html.indexOf(title));
  assert.deepEqual(positions, [...positions].sort((a, b) => a - b));
});

test('source statistics card keeps aggregate totals but leaves source-level detail to KPI drilldowns', () => {
  const included = { domain: 10, partition: 0, cloudOnly: 0, hybrid: 0, guest: 0 };
  const excluded = { domain: 0, partition: 0, cloudOnly: 3, hybrid: 2, guest: 1 };
  const sourceBreakdown = { available: true, included, excluded };
  const html = render(charts.LicensingSourceBreakdown, { ...view, sourceBreakdown });
  assert.match(html, /Licensing Statistics with classification/);
  assert.match(html, /AD domain objects<\/th><td>10<\/td><td>0<\/td>/);
  assert.match(html, /Entra hybrid<\/th><td>0<\/td><td>2<\/td>/);
  assert.doesNotMatch(html, /Statistics by source|Example domain|Example tenant|Saved classification/);
});

test('current charts render correlated values and do not render legacy segments or status', () => {
  const composition = render(charts.LicensingDonuts, view);
  assert.match(composition, /Observed licensing composition \(conservative estimate\)/);
  assert.match(composition, />17</);
  assert.match(composition, /Cloud only/);
  assert.match(composition, /Observed excluded identities/);
  assert.match(composition, /AD test source<\/span><strong>1<\/strong>/);
  assert.match(composition, /Entra disabled<\/span><strong>6<\/strong>/);
  assert.match(composition, /Guests and AD LDS partition statistics are not included/);
  assert.match(composition, />21</);
  assert.doesNotMatch(composition, /Stale composition|Stale excluded hybrid|9,999/);
  const comparison = render(charts.LicensingThresholds, view);
  assert.match(comparison, /<strong>17 \/ 18<\/strong>/);
  assert.match(comparison, /<strong>4 \/ 5<\/strong>/);
  assert.doesNotMatch(comparison, /9,999|Over entitlement/);
});

test('unavailable and delegated views never render stale licensing charts', () => {
  for (const currentCount of [null, { ...view.currentCount!, available: false, classification: null }]) {
    const unavailable = { ...view, currentCount };
    assert.match(render(charts.LicensingDonuts, unavailable), /unavailable|full visibility/i);
    assert.equal(render(charts.LicensingThresholds, unavailable), '');
  }
});

test('excluded chart shows unavailable instead of stale or invalid data', () => {
  for (const excludedIdentities of [null, { ...view.currentCount!.excludedIdentities!, adTest: -1 }]) {
    const html = render(charts.LicensingDonuts, { ...view, currentCount: { ...view.currentCount!, excludedIdentities } });
    assert.match(html, /Excluded identity breakdown unavailable/);
    assert.doesNotMatch(html, /Stale excluded hybrid|9,999/);
  }
});

test('provisional classification chart uses estimate while exact entitlement remains unavailable', () => {
  const currentCount = { ...view.currentCount!, available: false, total: null, conservativeEstimate: 18,
    classification: { adOnly: 7, trueHybrid: 3, cloudOnly: 4, hybridOther: 2, ambiguous: 1, partition: 1 } };
  const html = render(charts.LicensingDonuts, { ...view, currentCount });
  assert.match(html, />18</);
  assert.match(html, /Hybrid \(other\)/);
  assert.equal(render(charts.LicensingThresholds, { ...view, currentCount }), '');
  assert.match(render(charts.LicensingDonuts, { ...view, currentCount: { ...currentCount, conservativeEstimate: 19 } }), /unavailable/i);
});

test('a valid zero count renders zero instead of unavailable data', () => {
  const currentCount = { ...view.currentCount!, domain: 0, partition: 0, entra: 0, total: 0, conservativeEstimate: 0,
    classification: { adOnly: 0, trueHybrid: 0, cloudOnly: 0, hybridOther: 0, ambiguous: 0, partition: 0 } };
  const composition = render(charts.LicensingDonuts, { ...view, currentCount });
  assert.match(composition, />0</);
  assert.doesNotMatch(composition, /No data available|unavailable/);
});

test('unavailable licensing count surfaces issues without a duplicate diagnostic disclosure', () => {
  const currentCount = { ...view.currentCount!, available: false, total: null, diagnostics: null,
    confirmedMinimum: null, conservativeEstimate: null, ambiguousUsers: null, issues: ['Entra collection is unavailable.'] };
  const html = renderToStaticMarkup(React.createElement(charts.LicensingCurrentCount, { view: { ...view, currentCount } }));
  assert.match(html, /An exact licensing count is unavailable/);
  assert.match(html, /Entra collection is unavailable\./);
  assert.doesNotMatch(html, /licensing-actions|licensing-details-content|<table/);
});
