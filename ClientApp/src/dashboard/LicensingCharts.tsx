import type { ChartDataset, LicensingExcludedIdentities, LicensingSegment, LicensingThreshold, LicensingView } from './api';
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

const excludedRows = (excluded: LicensingExcludedIdentities): ReadonlyArray<readonly [string, number]> => [
  [t.licenceExcludedAdTest, excluded.adTest],
  [t.licenceExcludedAdManagement, excluded.adManagement],
  [t.licenceExcludedAdDisabled, excluded.adDisabled],
  [t.licenceExcludedEntraTest, excluded.entraTest],
  [t.licenceExcludedEntraManagement, excluded.entraManagement],
  [t.licenceExcludedEntraDisabled, excluded.entraDisabled],
];

export function LicensingCurrentCount({ view }: { view: LicensingView }) {
  const count = view.currentCount;
  if (!count) return null;
  return (
    <section className="ad-source-card licensing-count" aria-labelledby="lic-count-title">
      <h2 id="lic-count-title">{t.licenceCountTitle}</h2>
      <p className="muted">{t.licenceCountHint}</p>
      {(!count.available || count.total === null) && <div className="licensing-count-status" role="status">
        <p>{t.licenceCountUnavailable}</p>
        <ul>{count.issues.map((issue) => <li key={issue}>{issue}</li>)}</ul>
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
      {breakdown.available && included && excluded ? <div className="kpi-detail-scroll">
        <table>
          <thead><tr><th scope="col">{t.licenceSourceStatistic}</th><th scope="col">{t.licenceSourcesIncluded}</th><th scope="col">{t.licenceSourcesExcluded}</th></tr></thead>
          <tbody>{rows.map(([label, i, e]) => <tr key={label}><th scope="row">{label}</th><td>{formatNumber(i)}</td><td>{formatNumber(e)}</td></tr>)}</tbody>
        </table>
      </div> : <p role="status">{t.licenceSourcesUnavailable}</p>}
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
