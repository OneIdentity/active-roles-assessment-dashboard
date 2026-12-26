import { strict as assert } from 'node:assert';
import { test } from 'node:test';
import { licensingChartMetrics } from '../src/dashboard/licensingMetrics.ts';
import type { LicensingIdentityResult, LicensingThreshold } from '../src/dashboard/api.ts';

const count: LicensingIdentityResult = {
  available: true, domain: 10, partition: 3, entra: 4, total: 17,
  correlated: 2, unresolved: 0, issues: [], diagnostics: null,
  confirmedMinimum: 17, conservativeEstimate: 17, ambiguousUsers: 0, classification: null, excludedIdentities: null,
};
const thresholds: LicensingThreshold[] = [
  { key: 'Domain', total: 1000, threshold: 11 },
  { key: 'Partition', total: 1000, threshold: 3 },
  { key: 'Azure', total: 1000, threshold: 3 },
  { key: 'Total', total: 1000, threshold: 20 },
];

test('current chart totals and entitlement status ignore historical totals', () => {
  assert.deepEqual(licensingChartMetrics(count, thresholds), {
    domain: 10, partition: 3, entra: 4, total: 17,
    thresholds: [
      { key: 'Domain', total: 10, threshold: 11 },
      { key: 'Partition', total: 3, threshold: 3 },
      { key: 'Azure', total: 4, threshold: 3 },
      { key: 'Total', total: 17, threshold: 20 },
    ],
    overThreshold: true,
  });
});

test('test-source selection changes and overlap attribution flow through to all charts', () => {
  const changed = licensingChartMetrics({ ...count, domain: 0, entra: 5, total: 8 }, thresholds);
  assert.equal(changed?.domain, 0);
  assert.equal(changed?.entra, 5);
  assert.equal(changed?.thresholds.find((row) => row.key === 'Total')?.total, 8);
  assert.equal(changed?.thresholds.find((row) => row.key === 'Azure')?.total, 5);
});

test('unavailable, inaccessible or inconsistent results never fall back to statistics', () => {
  assert.equal(licensingChartMetrics(null, thresholds), null);
  assert.equal(licensingChartMetrics({ ...count, available: false }, thresholds), null);
  assert.equal(licensingChartMetrics({ ...count, total: null }, thresholds), null);
  assert.equal(licensingChartMetrics({ ...count, total: 18 }, thresholds), null);
  assert.equal(licensingChartMetrics({ ...count, domain: -1 }, thresholds), null);
});

test('zero entitlement is unconfigured and zero counts remain valid', () => {
  const empty = { ...count, domain: 0, partition: 0, entra: 0, total: 0 };
  const result = licensingChartMetrics(empty, [{ key: 'Total', total: 500, threshold: 0 }]);
  assert.equal(result?.thresholds[0].total, 0);
  assert.equal(result?.overThreshold, false);
});
