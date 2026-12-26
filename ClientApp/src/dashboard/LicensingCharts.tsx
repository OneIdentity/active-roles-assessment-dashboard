import { useId, useState } from 'react';
import type { ChartDataset, LicensingExcludedIdentities, LicensingIdentityClassification, LicensingIdentityDiagnostics, LicensingIdentityResult, LicensingSegment, LicensingThreshold, LicensingView } from './api';
import { licensingChartMetrics } from './licensingMetrics';
import { RingChart, ringColor } from './RingChart';
import { formatNumber, t } from './strings';

const PALETTE = ['blue', 'teal', 'purple', 'amber', 'pink', 'indigo', 'orange', 'green', 'slate', 'red'];
const seriesColor = (i: number) => `var(--chart-color-${PALETTE[i % PALETTE.length]})`;

const segmentLabel = (s: LicensingSegment) => {
  const suffix = t.licKind[s.kind];
  return suffix ? `${s.name} \u2014 ${suffix}` : s.name;
};

const toRing = (key: string, title: string, segments: LicensingSegment[]): ChartDataset => ({
  key,
  title,
  type: 'doughnut',
  disableTypeToggle: true,
  sliceOffset: 0,
  labels: segments.map(segmentLabel),
  values: segments.map((s) => s.value),
  colors: [],
  colorTokens: segments.map((_, i) => PALETTE[i % PALETTE.length]),
});

const W = 640;
const H = 240;
const PAD = { top: 12, right: 16, bottom: 28, left: 48 };

function TrendChart({ view }: { view: LicensingView }) {
  const n = view.trendLabels.length;
  if (n === 0 || view.trend.length === 0) return <p className="muted">{t.noData}</p>;
  const max = Math.max(1, ...view.trend.flatMap((s) => s.values));
  const x = (i: number) => PAD.left + (n === 1 ? (W - PAD.left - PAD.right) / 2 : (i * (W - PAD.left - PAD.right)) / (n - 1));
  const y = (v: number) => PAD.top + (H - PAD.top - PAD.bottom) * (1 - v / max);
  const ticks = [0, 0.5, 1].map((f) => Math.round(max * f));
  const labelStep = Math.max(1, Math.ceil(n / 6));

  return (
    <div className="licensing-trend">
      <svg viewBox={`0 0 ${W} ${H}`} width="100%" role="img" aria-label={t.managedObjectsTrend}>
        {ticks.map((v) => (
          <g key={v}>
            <line x1={PAD.left} x2={W - PAD.right} y1={y(v)} y2={y(v)} stroke="var(--oi-border-color-muted)" />
            <text x={PAD.left - 6} y={y(v) + 4} textAnchor="end" fontSize="11" fill="var(--oi-content-color-tertiary)">{formatNumber(v)}</text>
          </g>
        ))}
        {view.trendLabels.map((label, i) => (i % labelStep === 0 || i === n - 1) && (
          <text key={label + i} x={x(i)} y={H - 8} textAnchor="middle" fontSize="11" fill="var(--oi-content-color-tertiary)">{label.slice(0, 10)}</text>
        ))}
        {view.trend.map((s, si) => (
          <g key={s.category + s.name}>
            <polyline fill="none" stroke={seriesColor(si)} strokeWidth="2"
              points={s.values.map((v, i) => `${x(i)},${y(v)}`).join(' ')} />
            {s.values.map((v, i) => <circle key={i} cx={x(i)} cy={y(v)} r="3" fill={seriesColor(si)}><title>{`${s.name}: ${formatNumber(v)}`}</title></circle>)}
          </g>
        ))}
      </svg>
      <ul className="ad-source-legend">
        {view.trend.map((s, si) => (
          <li key={s.category + s.name}>
            <span className="ad-source-swatch" style={{ ['--source-color' as string]: seriesColor(si) }} />
            <span>{s.name}</span>
            <strong>{formatNumber(s.values[s.values.length - 1] ?? 0)}</strong>
          </li>
        ))}
      </ul>
    </div>
  );
}

function ThresholdChart({ thresholds }: { thresholds: LicensingThreshold[] }) {
  return (
    <ul className="licensing-thresholds">
      {thresholds.map((row) => {
        const scale = Math.max(1, row.total, row.threshold);
        const over = row.threshold > 0 && row.total > row.threshold;
        return (
          <li key={row.key}>
            <div className="licensing-threshold-head">
              <span>{row.key === 'Azure' ? t.licenceCountEntra : (t.licCat[row.key] ?? row.key)}</span>
              <strong>
                {formatNumber(row.total)}
                {' / '}
                {row.threshold > 0 ? formatNumber(row.threshold) : t.notConfigured}
              </strong>
            </div>
            <div className="ad-capacity-track licensing-threshold-track" aria-hidden="true">
              <span style={{ width: `${(row.total * 100) / scale}%`, background: over ? 'var(--oi-base-color-error)' : undefined }} />
              {row.threshold > 0 && (
                <i className="licensing-threshold-marker" style={{ left: `${(row.threshold * 100) / scale}%` }} title={t.entitlement} />
              )}
            </div>
          </li>
        );
      })}
    </ul>
  );
}

function DonutWithLegend({ chartKey, title, segments }: { chartKey: string; title: string; segments: LicensingSegment[] }) {
  if (segments.length === 0) {
    return <div className="category-chart"><h3 className="category-chart-title">{title}</h3><p className="muted">{t.noData}</p></div>;
  }
  const chart = toRing(chartKey, title, segments);
  return (
    <div className="licensing-donut">
      <RingChart chart={chart} />
      <ul className="ad-source-legend licensing-donut-legend" aria-label={title}>
        {segments.map((s, i) => (
          <li key={`${s.kind}-${s.name}`}>
            <span className="ad-source-swatch" style={{ ['--source-color' as string]: ringColor(chart.colorTokens[i]) }} />
            <span>{segmentLabel(s)}</span>
            <strong>{formatNumber(s.value)}</strong>
          </li>
        ))}
      </ul>
    </div>
  );
}

const classificationRows = (classification: LicensingIdentityClassification): ReadonlyArray<readonly [string, number]> => [
  [t.licenceClassAd, classification.adOnly],
  [t.licenceClassHybrid, classification.trueHybrid],
  [t.licenceClassCloud, classification.cloudOnly],
  [t.licenceClassOther, classification.hybridOther],
  [t.licenceClassAmbiguous, classification.ambiguous],
  [t.licenceSourcePartition, classification.partition],
];

const excludedRows = (excluded: LicensingExcludedIdentities): ReadonlyArray<readonly [string, number]> => [
  [t.licenceExcludedAdTest, excluded.adTest],
  [t.licenceExcludedAdManagement, excluded.adManagement],
  [t.licenceExcludedAdDisabled, excluded.adDisabled],
  [t.licenceExcludedEntraTest, excluded.entraTest],
  [t.licenceExcludedEntraManagement, excluded.entraManagement],
  [t.licenceExcludedEntraDisabled, excluded.entraDisabled],
];

const diagnosticRows = (diagnostics: LicensingIdentityDiagnostics): ReadonlyArray<readonly [string, number]> => [
  [t.licenceDiagAdUsers, diagnostics.adUsers],
  [t.licenceDiagEntraUsers, diagnostics.entraUsers],
  [t.licenceDiagAdSource, diagnostics.adUsersWithoutSource],
  [t.licenceDiagEntraSource, diagnostics.entraUsersWithoutSource],
  [t.licenceDiagMissingSourceDn, diagnostics.sourcesWithoutDistinguishedName],
  [t.licenceDiagUnmappedSources, diagnostics.nonzeroSourcesWithoutMappedUsers],
  [t.licenceDiagInvalidId, diagnostics.entraInvalidObjectIds],
  [t.licenceDiagEnabled, diagnostics.entraEnabledUnknown],
  [t.licenceDiagSyncMissing, diagnostics.entraSyncMissing],
  [t.licenceDiagSyncInvalid, diagnostics.entraSyncInvalid],
  [t.licenceDiagSyncAndAnchorMissing, diagnostics.entraSyncMissingWithoutAnchor],
  [t.licenceDiagSyncedNoAnchor, diagnostics.entraSyncedWithoutAnchor],
  [t.licenceDiagInvalidAnchor, diagnostics.entraInvalidAnchor],
  [t.licenceDiagUnmatchedAnchor, diagnostics.entraUnmatchedAnchor],
];

export function licensingCountCsv(count: LicensingIdentityResult): string | null {
  const exact = count.available && count.total !== null;
  const estimate = count.confirmedMinimum !== null && count.conservativeEstimate !== null && count.ambiguousUsers !== null;
  if (!exact && !estimate) return null;

  const rows: Array<readonly [string, string, string | number]> = [
    [t.licenceCsvGeneral, t.licenceCsvStatus, exact ? t.licenceCsvExact : t.licenceCsvEstimate],
    [t.licenceCsvGeneral, t.licenceCsvScope, t.licenceCountHint],
  ];
  if (count.classification) {
    rows.push([t.licenceClassTitle, t.licenceCsvNotes, t.licenceClassHint]);
    rows.push(...classificationRows(count.classification).map(([label, value]) => [t.licenceClassTitle, label, value] as const));
  }
  if (count.excludedIdentities) {
    rows.push([t.licenceExcludedTitle, t.licenceCsvNotes, t.licenceExcludedHint]);
    rows.push(...excludedRows(count.excludedIdentities).map(([label, value]) => [t.licenceExcludedTitle, label, value] as const));
  }
  if (count.available && count.total !== null) {
    rows.push(
      [t.licenceCountTitle, t.licenceSourceDomain, count.domain ?? ''],
      [t.licenceCountTitle, t.licenceSourcePartition, count.partition ?? ''],
      [t.licenceCountTitle, t.licenceCountEntra, count.entra ?? ''],
      [t.licenceCountTitle, t.licenceCountCorrelated, count.correlated],
      [t.licenceCountTitle, t.licenceCountTotal, count.total],
    );
  } else if (count.confirmedMinimum !== null && count.conservativeEstimate !== null && count.ambiguousUsers !== null) {
    rows.push(
      [t.licenceEstimateTitle, t.licenceCsvNotes, t.licenceEstimateHint],
      [t.licenceEstimateTitle, t.licenceEstimateMinimum, count.confirmedMinimum],
      [t.licenceEstimateTitle, t.licenceEstimateMaximum, count.conservativeEstimate],
      [t.licenceEstimateTitle, t.licenceEstimateAmbiguous, count.ambiguousUsers],
      ...count.issues.map((issue) => [t.licenceCsvGeneral, t.licenceCsvIssue, issue] as const),
    );
  }
  if (count.diagnostics) {
    rows.push([t.licenceDiagTitle, t.licenceCsvNotes, t.licenceDiagHint]);
    rows.push(...diagnosticRows(count.diagnostics).map(([label, value]) => [t.licenceDiagTitle, label, value] as const));
    rows.push([t.licenceDiagTenantTitle, t.licenceCsvNotes, t.licenceDiagTenantHint]);
    for (const tenant of count.diagnostics.tenants) {
      const name = tenant.name ?? t.licenceDiagUnmappedTenant;
      rows.push(
        [t.licenceDiagTenantTitle, t.licenceSourceName, name],
        [t.licenceDiagTenantTitle, t.licenceDiagTenantUsers, tenant.users],
        [t.licenceDiagTenantTitle, t.licenceDiagTenantMissing, tenant.missingSyncAndAnchor],
        [t.licenceDiagTenantTitle, t.licenceDiagTenantSyncedMissing, tenant.syncedWithoutAnchor],
        [t.licenceDiagTenantTitle, t.licenceDiagTenantMatched, tenant.matchedAnchor],
        [t.licenceDiagTenantTitle, t.licenceDiagTenantUnmatched, tenant.unmatchedAnchor],
      );
    }
  }
  const cell = (value: string | number) => {
    const text = String(value);
    const safe = typeof value === 'string' && /^[\s]*[=+@\-\t\r]/.test(text) ? `'${text}` : text;
    return `"${safe.replaceAll('"', '""')}"`;
  };
  return [[t.licenceCsvSection, t.licenceCsvStatistic, t.licenceCsvValue], ...rows]
    .map((row) => row.map(cell).join(',')).join('\r\n');
}

export function LicensingCurrentCount({ view, canExport }: { view: LicensingView; canExport: boolean }) {
  const [detailsOpen, setDetailsOpen] = useState(false);
  const detailsId = useId();
  const count = view.currentCount;
  if (!count) return null;
  const diagnostics = count.diagnostics;
  const classification = count.classification;
  const observedRows = classification ? classificationRows(classification) : [];
  const csv = canExport ? licensingCountCsv(count) : null;
  const rows = [
    [t.licenceSourceDomain, count.domain],
    [t.licenceSourcePartition, count.partition],
    [t.licenceCountEntra, count.entra],
    [t.licenceCountCorrelated, count.correlated],
    [t.licenceCountTotal, count.total],
  ] as const;
  const exportCount = () => {
    if (csv === null) return;
    const url = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = 'current-licensing-count.csv';
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  };
  return (
    <section className="ad-source-card licensing-count" aria-labelledby="lic-count-title">
      <div className="licensing-count-header">
        <h2 id="lic-count-title">{t.licenceCountTitle}</h2>
        {(csv !== null || diagnostics) && <div className="licensing-actions" role="group" aria-label={t.licenceActions}>
          {csv !== null && <button type="button" className="btn-chart-toggle" title={t.licenceCountExport} aria-label={t.licenceCountExport} onClick={exportCount}>
            <svg viewBox="0 0 24 24" width="16" height="16" aria-hidden="true"><path d="M12 3v12m0 0 4-4m-4 4-4-4M5 16v4h14v-4" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" /></svg>
          </button>}
          {diagnostics && <button type="button" className="btn-chart-toggle" title={detailsOpen ? t.licenceDetailsHide : t.licenceDetailsShow} aria-label={detailsOpen ? t.licenceDetailsHide : t.licenceDetailsShow} aria-expanded={detailsOpen} aria-controls={detailsId} onClick={() => setDetailsOpen(!detailsOpen)}>
            <svg viewBox="0 0 24 24" width="16" height="16" aria-hidden="true"><path d="M2 12s3.5-6 10-6 10 6 10 6-3.5 6-10 6-10-6-10-6Z" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinejoin="round" /><circle cx="12" cy="12" r="2.5" fill="none" stroke="currentColor" strokeWidth="1.8" /></svg>
          </button>}
        </div>}
      </div>
      <p className="muted">{t.licenceCountHint}</p>
      {classification && <>
        <h3>{t.licenceClassTitle}</h3>
        <p className="muted">{t.licenceClassHint}</p>
        <table><tbody>{observedRows.map(([label, value]) => <tr key={label}><th scope="row">{label}</th><td>{formatNumber(value)}</td></tr>)}</tbody></table>
      </>}
      {count.available && count.total !== null ? <>
        <table><tbody>{rows.map(([label, value]) => <tr key={label}><th scope="row">{label}</th><td>{value === null ? t.noData : formatNumber(value)}</td></tr>)}</tbody></table>
      </> : <div className="licensing-count-status" role="status">
        <p>{t.licenceCountUnavailable}</p><ul>{count.issues.map((issue) => <li key={issue}>{issue}</li>)}</ul>
        {count.confirmedMinimum !== null && count.conservativeEstimate !== null && count.ambiguousUsers !== null && <>
          <h3>{t.licenceEstimateTitle}</h3>
          <p className="muted">{t.licenceEstimateHint}</p>
          <table><tbody>
            <tr><th scope="row">{t.licenceEstimateMinimum}</th><td>{formatNumber(count.confirmedMinimum)}</td></tr>
            <tr><th scope="row">{t.licenceEstimateMaximum}</th><td>{formatNumber(count.conservativeEstimate)}</td></tr>
            <tr><th scope="row">{t.licenceEstimateAmbiguous}</th><td>{formatNumber(count.ambiguousUsers)}</td></tr>
          </tbody></table>
        </>}
      </div>}
      {diagnostics && <div id={detailsId} className="licensing-details-content" hidden={!detailsOpen}>
          <h3>{t.licenceDiagTitle}</h3>
          <p className="muted">{t.licenceDiagHint}</p>
          <table><tbody>{diagnosticRows(diagnostics).map(([label, value]) => <tr key={label}><th scope="row">{label}</th><td>{formatNumber(value)}</td></tr>)}</tbody></table>
          <h3>{t.licenceDiagTenantTitle}</h3>
          <p className="muted">{t.licenceDiagTenantHint}</p>
          <div className="kpi-detail-scroll"><table>
            <thead><tr><th scope="col">{t.licenceSourceName}</th><th scope="col">{t.licenceDiagTenantUsers}</th><th scope="col">{t.licenceDiagTenantMissing}</th><th scope="col">{t.licenceDiagTenantSyncedMissing}</th><th scope="col">{t.licenceDiagTenantMatched}</th><th scope="col">{t.licenceDiagTenantUnmatched}</th></tr></thead>
            <tbody>{diagnostics.tenants.map((tenant, index) => <tr key={tenant.name ?? `unmapped-${index}`}>
              <th scope="row">{tenant.name ?? t.licenceDiagUnmappedTenant}</th><td>{formatNumber(tenant.users)}</td><td>{formatNumber(tenant.missingSyncAndAnchor)}</td><td>{formatNumber(tenant.syncedWithoutAnchor)}</td><td>{formatNumber(tenant.matchedAnchor)}</td><td>{formatNumber(tenant.unmatchedAnchor)}</td>
            </tr>)}</tbody>
          </table></div>
      </div>}
    </section>
  );
}

export function LicensingSourceBreakdown({ view }: { view: LicensingView }) {
  const breakdown = view.sourceBreakdown;
  if (!breakdown) return null;
  const { included, excluded } = breakdown;
  const rows = included && excluded ? [
    [t.licenceSourceDomain, included.domain, excluded.domain],
    [t.licenceSourcePartition, included.partition, excluded.partition],
    [t.licenceSourceCloud, included.cloudOnly, excluded.cloudOnly],
    [t.licenceSourceHybrid, included.hybrid, excluded.hybrid],
    [t.licenceSourceGuest, included.guest, excluded.guest],
  ] as const : [];
  return (
    <section className="ad-source-card" aria-labelledby="lic-source-title">
      <h2 id="lic-source-title">{t.licenceSourcesTitle}</h2>
      <p className="muted">{t.licenceSourcesHint}</p>
      {breakdown.available && included && excluded && breakdown.sources ? <>
        <div className="kpi-detail-scroll">
          <table>
            <thead><tr><th scope="col">{t.licenceSourceStatistic}</th><th scope="col">{t.licenceSourcesIncluded}</th><th scope="col">{t.licenceSourcesExcluded}</th></tr></thead>
            <tbody>{rows.map(([label, i, e]) => <tr key={label}><th scope="row">{label}</th><td>{formatNumber(i)}</td><td>{formatNumber(e)}</td></tr>)}</tbody>
          </table>
        </div>
        <h3>{t.licenceSourceDetails}</h3>
        <div className="kpi-detail-scroll">
          <table>
            <thead><tr><th scope="col">{t.licenceSourceName}</th><th scope="col">{t.licenceSourceClassification}</th><th scope="col">{t.licenceSourceObjects}</th><th scope="col">{t.licenceSourceCloud}</th><th scope="col">{t.licenceSourceHybrid}</th><th scope="col">{t.licenceSourceGuest}</th></tr></thead>
            <tbody>{breakdown.sources.map((source) => {
              const isAzure = source.category.toLowerCase() === 'azure';
              return <tr key={source.key}>
                <th scope="row">{source.displayName} ({source.category})</th>
                <td>{source.excluded ? t.licenceSourcesExcluded : t.licenceSourcesIncluded}</td>
                <td>{isAzure ? '—' : formatNumber(source.total)}</td>
                <td>{isAzure ? formatNumber(source.cloudOnly) : '—'}</td>
                <td>{isAzure ? formatNumber(source.hybrid) : '—'}</td>
                <td>{isAzure ? formatNumber(source.guest) : '—'}</td>
              </tr>;
            })}</tbody>
          </table>
        </div>
      </> : <p role="status">{t.licenceSourcesUnavailable}</p>}
    </section>
  );
}

export function LicensingDonuts({ view }: { view: LicensingView }) {
  if (view.error) {
    return <section className="ad-source-card"><p className="muted">{view.error}</p></section>;
  }
  const count = view.currentCount;
  const classification = count?.classification;
  const excludedSegments: LicensingSegment[] = count?.excludedIdentities
    ? excludedRows(count.excludedIdentities).map(([name, value]) => ({ name, value, kind: 'excluded' })) : [];
  const validExcluded = excludedSegments.length > 0
    && excludedSegments.every((segment) => Number.isSafeInteger(segment.value) && segment.value >= 0)
    && Number.isSafeInteger(excludedSegments.reduce((sum, segment) => sum + segment.value, 0));
  const segments: LicensingSegment[] = classification ? [
    { name: t.licenceClassAd, kind: 'domain', value: classification.adOnly },
    { name: t.licenceClassHybrid, kind: 'hybrid', value: classification.trueHybrid },
    { name: t.licenceClassCloud, kind: 'cloud', value: classification.cloudOnly },
    { name: t.licenceClassOther, kind: 'other', value: classification.hybridOther },
    { name: t.licenceClassAmbiguous, kind: 'ambiguous', value: classification.ambiguous },
    { name: t.licenceSourcePartition, kind: 'partition', value: classification.partition },
  ] : [];
  if (!count || count.conservativeEstimate === null || segments.length === 0
      || !segments.every((segment) => Number.isSafeInteger(segment.value) && segment.value >= 0)
      || segments.reduce((sum, segment) => sum + segment.value, 0) !== count.conservativeEstimate) {
    return <section className="ad-source-card"><p role="status">{count ? t.licenceChartsUnavailable : t.licenceChartsVisibility}</p></section>;
  }
  return (
    <section className="ad-source-card" aria-label={t.licenceChartTitle}>
      <div className="category-charts-wrap">
        <div className="category-charts">
          <DonutWithLegend chartKey="licComposition" title={t.licenceChartTitle} segments={segments} />
          {validExcluded ? <DonutWithLegend chartKey="licExcluded" title={t.licenceExcludedTitle} segments={excludedSegments} />
            : <div className="category-chart"><h3 className="category-chart-title">{t.licenceExcludedTitle}</h3><p role="status">{t.licenceExcludedUnavailable}</p></div>}
        </div>
      </div>
      <p className="muted licensing-intro">{t.licenceClassHint} {t.licenceEstimateHint}</p>
      <p className="muted licensing-intro">{t.licenceExcludedHint}</p>
    </section>
  );
}

export function LicensingThresholds({ view }: { view: LicensingView }) {
  const metrics = licensingChartMetrics(view.currentCount, view.thresholds);
  if (view.error || !metrics || !metrics.thresholds.some((r) => r.threshold > 0)) return null;
  return (
    <section className="ad-source-card" aria-labelledby="lic-threshold-title">
      <div className="ad-section-heading">
        <h2 id="lic-threshold-title">
          {t.licenceThresholdTitle}
          {metrics.overThreshold && <span className="ad-risk-badge licensing-over-badge">{t.overEntitlement}</span>}
        </h2>
      </div>
      <p className="muted">{t.licenceThresholdHint}</p>
      <ThresholdChart thresholds={metrics.thresholds} />
    </section>
  );
}

export function LicensingTrend({ view }: { view: LicensingView }) {
  if (view.error) return null;
  return (
    <section className="ad-source-card" aria-labelledby="lic-trend-title">
      <div className="ad-section-heading">
        <h2 id="lic-trend-title">{t.managedObjectsTrend}</h2>
      </div>
      <p className="muted">{t.licenceTrendHint}</p>
      <TrendChart view={view} />
    </section>
  );
}
