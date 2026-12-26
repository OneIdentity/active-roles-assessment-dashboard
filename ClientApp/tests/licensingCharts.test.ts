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

test('licensing export follows dashboard permission and requires an exact or estimated result', () => {
  const dashboardView: DashboardView = {
    key: 'Licensing', title: 'Licensing', categories: [], sourceSplit: [], managedObjects: null,
    licensing: view, generatedAtUtc: '',
  };
  const renderDashboard = (canExport: boolean, licensing: LicensingView) => renderToStaticMarkup(
    React.createElement(dashboard.DashboardContent, { view: { ...dashboardView, licensing }, onKpi: () => {}, canExport }),
  );
  const button = /<button type="button" class="btn-chart-toggle" title="Export licensing results \(CSV\)" aria-label="Export licensing results \(CSV\)"/;
  assert.match(renderDashboard(true, view), button);
  assert.doesNotMatch(renderDashboard(false, view), button);
  assert.match(renderDashboard(false, view), /Current total<\/th><td>17<\/td>/);
  const estimate = { ...view, currentCount: { ...view.currentCount!, available: false, total: null } };
  assert.match(renderDashboard(true, estimate), button);
  assert.doesNotMatch(renderDashboard(false, estimate), button);
  const unavailable = { ...estimate, currentCount: { ...estimate.currentCount, confirmedMinimum: null, conservativeEstimate: null, ambiguousUsers: null, classification: null } };
  assert.doesNotMatch(renderDashboard(true, unavailable), button);
  assert.doesNotMatch(renderDashboard(true, { ...view, currentCount: null }), button);
});

test('CSV distinguishes exact and estimated results and preserves classifications and caveats', () => {
  const exact = charts.licensingCountCsv(view.currentCount!);
  assert.ok(exact);
  assert.match(exact, /"Result","Status","Exact count under stated assumptions"/);
  assert.match(exact, /"Current correlated licensing count","Current total","17"/);
  assert.match(exact, /"Observed identity classifications","Hybrid","2"/);
  const count = { ...view.currentCount!, available: false, total: null, domain: null, partition: null, entra: null,
    confirmedMinimum: 5697, conservativeEstimate: 5714, ambiguousUsers: 17,
    classification: { adOnly: 5036, trueHybrid: 661, cloudOnly: 17, hybridOther: 0, ambiguous: 0, partition: 0 },
    issues: ['missing "sync", state', '=untrusted'] };
  const csv = charts.licensingCountCsv(count);
  assert.ok(csv);
  assert.match(csv, /"Result","Status","Observed-inventory estimate; exact count unavailable"/);
  assert.match(csv, /"Observed-inventory estimate","Confirmed minimum","5697"/);
  assert.match(csv, /"Observed-inventory estimate","Conservative estimate","5714"/);
  assert.match(csv, /"Observed-inventory estimate","Additional users with uncertain eligibility or overlap","17"/);
  assert.match(csv, /"Observed identity classifications","Cloud only","17"/);
  assert.match(csv, /"Observed identity classifications","Ambiguous","0"/);
  assert.match(csv, /not a guaranteed upper bound/);
  assert.match(csv, /"Result","Issue","missing ""sync"", state"/);
  assert.match(csv, /"Result","Issue","'=untrusted"/);
  assert.doesNotMatch(csv, /"Current total"/);
  assert.equal(charts.licensingCountCsv({ ...count, confirmedMinimum: null, conservativeEstimate: null, ambiguousUsers: null }), null);
  assert.ok(charts.licensingCountCsv({ ...count, confirmedMinimum: 0, conservativeEstimate: 0, ambiguousUsers: 0 }));
});

test('source statistics show names and classifications without source keys', () => {
  const included = { domain: 10, partition: 0, cloudOnly: 0, hybrid: 0, guest: 0 };
  const excluded = { domain: 0, partition: 0, cloudOnly: 3, hybrid: 2, guest: 1 };
  const sourceBreakdown = { available: true, included, excluded, sources: [
    { key: 'Domain.11111111-1111-1111-1111-111111111111', displayName: 'Example domain', category: 'Domain', excluded: false, total: 10, cloudOnly: 0, hybrid: 0, guest: 0 },
    { key: 'Azure.22222222-2222-2222-2222-222222222222', displayName: 'Example tenant', category: 'Azure', excluded: true, total: 6, cloudOnly: 3, hybrid: 2, guest: 1 },
  ] };
  const html = render(charts.LicensingSourceBreakdown, { ...view, sourceBreakdown });
  assert.match(html, /Example domain \(Domain\)<\/th><td>Production Sources<\/td><td>10<\/td>/);
  assert.match(html, /Example tenant \(Azure\)<\/th><td>Test Sources<\/td><td>—<\/td><td>3<\/td><td>2<\/td><td>1<\/td>/);
  assert.doesNotMatch(html, /11111111-1111-1111-1111-111111111111|22222222-2222-2222-2222-222222222222/);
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
  const csv = charts.licensingCountCsv(view.currentCount!);
  assert.ok(csv);
  assert.match(csv, /"Observed excluded identities","Entra disabled","6"/);
  assert.match(csv, /Missing or unmatched anchors/);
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

test('unavailable result displays aggregate diagnostics without a licence total', () => {
  const diagnostics = {
    adUsers: 50, entraUsers: 20, adUsersWithoutSource: 2, entraUsersWithoutSource: 3,
    sourcesWithoutDistinguishedName: 1, nonzeroSourcesWithoutMappedUsers: 1,
    entraInvalidObjectIds: 0, entraEnabledUnknown: 0, entraSyncMissing: 5,
    entraSyncInvalid: 0, entraSyncMissingWithoutAnchor: 4, entraSyncedWithoutAnchor: 1,
    entraInvalidAnchor: 1, entraUnmatchedAnchor: 8,
    tenants: [{ name: 'tenant.example', users: 20, missingSyncAndAnchor: 4, syncedWithoutAnchor: 1, matchedAnchor: 6, unmatchedAnchor: 8 }],
  };
  const currentCount = { ...view.currentCount!, available: false, total: null, diagnostics, confirmedMinimum: 10, conservativeEstimate: 18, ambiguousUsers: 8 };
  const html = renderToStaticMarkup(React.createElement(charts.LicensingCurrentCount, { view: { ...view, currentCount }, canExport: true }));
  assert.match(html, /<h2 id="lic-count-title">Current correlated licensing count<\/h2><div class="licensing-actions" role="group" aria-label="Licensing actions">/);
  const detailButton = html.match(/aria-label="Show detailed information" aria-expanded="false" aria-controls="([^"]+)"/);
  assert.ok(detailButton);
  assert.ok(html.includes(`<div id="${detailButton[1]}" class="licensing-details-content" hidden=""`));
  assert.match(html, /Confirmed minimum<\/th><td>10<\/td>/);
  assert.match(html, /Conservative estimate<\/th><td>18<\/td>/);
  assert.match(html, /Additional users with uncertain eligibility or overlap<\/th><td>8<\/td>/);
  assert.match(html, /AD only<\/th><td>8<\/td>/);
  assert.match(html, /Hybrid<\/th><td>2<\/td>/);
  assert.match(html, /Cloud only<\/th><td>4<\/td>/);
  assert.match(html, /Hybrid \(other\)<\/th><td>0<\/td>/);
  assert.match(html, /Ambiguous<\/th><td>0<\/td>/);
  assert.match(html, /These classifications are provisional/);
  assert.match(html, /Correlation diagnostics/);
  assert.match(html, /Entra users with missing sync state and immutable ID<\/th><td>4<\/td>/);
  assert.match(html, /AD users without a unique source match<\/th><td>2<\/td>/);
  assert.match(html, /tenant.example<\/th><td>20<\/td><td>4<\/td><td>1<\/td><td>6<\/td><td>8<\/td>/);
  assert.match(html, /Export licensing results \(CSV\)/);
  const csv = charts.licensingCountCsv(currentCount);
  assert.ok(csv);
  assert.match(csv, /"Correlation diagnostics","Collected AD users","50"/);
  assert.match(csv, /"Correlation diagnostics","Entra users with missing sync state and immutable ID","4"/);
  assert.match(csv, /"Identity diagnostics by tenant","Source","tenant.example"\r\n"Identity diagnostics by tenant","Collected users","20"/);
  assert.match(csv, /"Identity diagnostics by tenant","No AD anchor match","8"/);
  assert.match(csv, /not licensing totals/);
  const exactCsv = charts.licensingCountCsv({ ...view.currentCount!, diagnostics: { ...diagnostics, tenants: [{ ...diagnostics.tenants[0], name: '=unsafe,"tenant"' }, { ...diagnostics.tenants[0], name: null }] } });
  assert.ok(exactCsv);
  assert.match(exactCsv, /"Identity diagnostics by tenant","Source","'=unsafe,""tenant"""/);
  assert.match(exactCsv, /"Identity diagnostics by tenant","Source","Unmapped source"/);
  assert.doesNotMatch(charts.licensingCountCsv(view.currentCount!)!, /"Correlation diagnostics"/);
});
