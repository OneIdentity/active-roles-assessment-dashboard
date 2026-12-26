import type { LicensingIdentityResult, LicensingThreshold } from './api';

export type LicensingChartMetrics = {
  domain: number;
  partition: number;
  entra: number;
  total: number;
  thresholds: LicensingThreshold[];
  overThreshold: boolean;
};

export function licensingChartMetrics(
  count: LicensingIdentityResult | null,
  configuredThresholds: LicensingThreshold[],
): LicensingChartMetrics | null {
  if (!count?.available || count.domain === null || count.partition === null || count.entra === null || count.total === null)
    return null;

  const { domain, partition, entra, total } = count;
  if (![domain, partition, entra, total].every((value) => Number.isSafeInteger(value) && value >= 0)
      || domain + partition + entra !== total)
    return null;

  const values: Record<string, number> = { Domain: domain, Partition: partition, Azure: entra, Total: total };
  const thresholds = configuredThresholds
    .filter((row) => Object.hasOwn(values, row.key))
    .map((row) => ({ key: row.key, total: values[row.key], threshold: row.threshold }));
  return {
    domain, partition, entra, total, thresholds,
    overThreshold: thresholds.some((row) => row.threshold > 0 && row.total > row.threshold),
  };
}
