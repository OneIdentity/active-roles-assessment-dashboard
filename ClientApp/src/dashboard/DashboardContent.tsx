import type { DashboardView, ViewCategory, ViewKpi } from './api';
import { CertificatesDashboard } from './CertificatesDashboard';
import { LicensingDonuts, LicensingThresholds, LicensingTrend } from './LicensingCharts';
import { PerformanceTests } from './PerformanceTests';
import { RingChart } from './RingChart';
import { formatNumber, t } from './strings';

const SUMMARY_KEYS: Record<string, { icon: string; capacity: string }> = {
  ADUserAccounts: { icon: 'users', capacity: '28.4%' },
  AdOverviewUsers: { icon: 'users', capacity: '28.4%' },
  ADGroups: { icon: 'groups', capacity: '84.1%' },
  AdOverviewGroups: { icon: 'groups', capacity: '84.1%' },
  Computers: { icon: 'computers', capacity: '68.2%' },
  AdOverviewComputers: { icon: 'computers', capacity: '68.2%' },
};

/** Key of the main dashboard view; its single Risk & Governance category is expanded by default. */
const OVERVIEW = 'Overview';

const RISK_GROUPS = [
  ['EmptyGroups', 'NoGroupOwner', 'NoManagerServiceAccount', 'NoManagerUser', 'SpnUserAccounts', 'UserAccountLockedOut'],
  ['CircularGroupNesting', 'ExpiredUsers', 'NeverLoggedIn', 'ReversibleEncryption', 'StaleUsers', 'UnconstrainedComputers'],
];

const kpiValue = (kpi: ViewKpi) => kpi.error ?? formatNumber(kpi.count);
/** A KPI needs attention on error, or when its threshold severity is above none (any count when no thresholds apply). */
const hasRisk = (kpi: ViewKpi) => kpi.error != null || (kpi.severity ? kpi.severity !== 'none' : kpi.count > 0);
const severityClass = (kpi: ViewKpi) => (kpi.error == null && kpi.severity ? `severity-${kpi.severity}` : '');
const severityLabel = (kpi: ViewKpi) => {
  if (kpi.error != null || !kpi.severity) return '';
  return { none: t.severityNone, low: t.severityLow, medium: t.severityMedium, high: t.severityHigh }[kpi.severity];
};
const severitySuffix = (kpi: ViewKpi) => (severityLabel(kpi) ? ` (${severityLabel(kpi)})` : '');
const exclusionSuffix = (kpi: ViewKpi) => (kpi.exclusionsNotApplied ? `. ${t.exclusionsNotApplied}` : '');
const kpiTitle = (kpi: ViewKpi) => [severityLabel(kpi), kpi.exclusionsNotApplied ? t.exclusionsNotApplied : ''].filter(Boolean).join(' \u2013 ') || undefined;
const ExclusionMark = ({ kpi }: { kpi: ViewKpi }) =>
  kpi.exclusionsNotApplied ? <span className="kpi-exclusion-na" aria-hidden="true">*</span> : null;

function SummaryMetrics({ category }: { category: ViewCategory }) {
  const kpis = category.kpis.filter((k) => SUMMARY_KEYS[k.key]);
  if (kpis.length === 0) return null;
  return (
    <section className="ad-overview" aria-label={category.title}>
      <div className="ad-summary-metrics">
        {kpis.map((kpi) => {
          const meta = SUMMARY_KEYS[kpi.key];
          return (
            <div className="ad-summary-metric" key={kpi.key}>
              <div className="ad-summary-label">
                <span className={`ad-summary-icon ad-summary-icon-${meta.icon}`} aria-hidden="true" />
                <span>{kpi.label}</span>
              </div>
              <div className="ad-summary-value" title={kpiTitle(kpi)}>{kpiValue(kpi)}<ExclusionMark kpi={kpi} /></div>
              <div className="ad-capacity-track" aria-hidden="true"><span style={{ width: meta.capacity }} /></div>
            </div>
          );
        })}
      </div>
    </section>
  );
}

function SourceDistribution({ category, view }: { category: ViewCategory; view: DashboardView }) {
  return (
    <section className="ad-source-card" aria-labelledby="ad-source-title">
      <div className="ad-section-heading">
        <h2 id="ad-source-title">{t.sourceDistribution}</h2>
        <p>{t.sourceDistributionHint}</p>
      </div>
      {category.charts.length > 0 && (
        <div className="category-charts-wrap">
          <div className="category-charts-toolbar" />
          <div className="category-charts">
            {category.charts.map((chart) => (
              <RingChart key={chart.key} chart={chart} variant="source"
                extraLegendItem={chart.key === 'OverviewUsersBySource' && view.managedObjects ? (
                  <li className="ad-source-ars" title={t.arsLicensedUsersHint}>
                    <span className="ad-source-swatch" aria-hidden="true" />
                    <span>{t.arsManagedObjects}</span>
                    <strong>{kpiValue(view.managedObjects)}</strong>
                  </li>
                ) : undefined} />
            ))}
          </div>
        </div>
      )}
    </section>
  );
}

function Governance({ category, onKpi, defaultOpen }: { category: ViewCategory; onKpi: (kpi: ViewKpi) => void; defaultOpen: boolean }) {
  const actionRequired = category.kpis.filter(hasRisk).length;

  return (
    <details className="iris-accordion ad-governance-card" open={defaultOpen}>
      <summary className="iris-accordion-header ad-governance-header" aria-labelledby={`gov-${category.key}`}>
        <span className="iris-accordion-caret" aria-hidden="true" />
        <span className="ad-governance-heading">
          <h2 id={`gov-${category.key}`}>{category.title}</h2>
          <span className={`ad-risk-badge ${actionRequired === 0 ? 'clear' : ''}`}>
            {actionRequired === 0 ? t.noActionRequired : t.actionRequired}
          </span>
        </span>
      </summary>
      <div className="iris-accordion-content ad-governance-content ad-category-content">
        <KpiTiles category={category} onKpi={onKpi} sortAz describe />
      </div>
    </details>
  );
}

function CategoryCharts({ category }: { category: ViewCategory }) {
  if (category.charts.length === 0) return null;
  return (
    <div className="category-charts-wrap">
      <div className="category-charts-toolbar" />
      <div className="category-charts">
        {category.charts.map((chart) => <RingChart key={chart.key} chart={chart} />)}
      </div>
    </div>
  );
}

/** TRIAL: categories rendered as Certificates-style KPI tiles instead of rows. */
const TILE_CATEGORIES = new Set(['ADGroupsCategory', 'NHIs']);

/** Pass/warn/fail from the KPI's warn/fail thresholds; no (or non-applicable) thresholds stay neutral. */
const thresholdStatus = (kpi: ViewKpi): { cls: string; caption: string } => {
  const warn = kpi.warnThreshold, fail = kpi.failThreshold;
  if (kpi.error != null || warn == null || fail == null) return { cls: '', caption: t.thresholdNotSet };
  if (kpi.count >= fail) return { cls: 'is-fail', caption: t.failExceeded.replace('{0}', formatNumber(fail)) };
  if (kpi.count >= warn) return { cls: 'is-warn', caption: t.warnExceeded.replace('{0}', formatNumber(warn)) };
  return { cls: 'is-pass', caption: t.warnNotReached.replace('{0}', formatNumber(warn)) };
};

function KpiTiles({ category, onKpi, sortAz = false, describe = false }: { category: ViewCategory; onKpi: (kpi: ViewKpi) => void; sortAz?: boolean; describe?: boolean }) {
  const kpis = sortAz
    ? [...category.kpis].sort((a, b) => a.label.localeCompare(b.label, document.documentElement.lang || undefined, { sensitivity: 'base' }))
    : category.kpis;
  return (
    <div className="kpi-tiles">
      {kpis.map((kpi) => {
        const status = thresholdStatus(kpi);
        const description = describe ? t.risk[kpi.key] : undefined;
        return (
        <button type="button" key={kpi.key} data-section={kpi.sectionId} data-kpi-key={kpi.key} onClick={() => onKpi(kpi)}
          title={[description, status.caption, kpiTitle(kpi)].filter(Boolean).join('\n')} aria-label={`${kpi.label}: ${kpiValue(kpi)}. ${status.caption}${exclusionSuffix(kpi)}`}
          className={`kpi-tile ${kpi.isRisk ? 'is-risk' : ''} ${kpi.isRisk && hasRisk(kpi) ? 'has-risk' : ''} ${kpi.isRisk ? severityClass(kpi) : ''} ${status.cls}`}>
          <span className="kpi-tile-label"><span className="kpi-tile-icon" title={describe ? '' : kpi.isRisk ? t.kpiRiskIcon : t.kpiNoRiskIcon} aria-hidden="true" /><span>{kpi.label}</span></span>
          <span className="kpi-tile-value">{kpiValue(kpi)}<ExclusionMark kpi={kpi} /></span>
        </button>
        );
      })}
    </div>
  );
}

/** One collapsible accordion per category; any category charts sit directly under the header. */
function CategoryAccordion({ category, onKpi }: { category: ViewCategory; onKpi: (kpi: ViewKpi) => void }) {
  if (TILE_CATEGORIES.has(category.key)) {
    return (
      <details className="iris-accordion ad-category-accordion">
        <summary className="iris-accordion-header">
          <span className="iris-accordion-caret" aria-hidden="true" />
          <span>{category.title}</span>
        </summary>
        <div className="iris-accordion-content ad-category-content">
          <CategoryCharts category={category} />
          <KpiTiles category={category} onKpi={onKpi} />
        </div>
      </details>
    );
  }
  return (
    <details className="iris-accordion ad-category-accordion">
      <summary className="iris-accordion-header">
        <span className="iris-accordion-caret" aria-hidden="true" />
        <span>{category.title}</span>
      </summary>
      <div className="iris-accordion-content ad-category-content">
        <CategoryCharts category={category} />
        <div className="kpi-grid">
          {category.kpis.map((kpi) => (
            <button type="button" key={kpi.key} data-section={kpi.sectionId} data-kpi-key={kpi.key} onClick={() => onKpi(kpi)}
              title={kpiTitle(kpi)} aria-label={`${kpi.label}: ${kpiValue(kpi)}${severitySuffix(kpi)}${exclusionSuffix(kpi)}`}
              className={`kpi ${kpi.colorToken} iris-kpi-row ${kpi.isRisk ? 'is-risk' : ''} ${kpi.isRisk && hasRisk(kpi) ? 'has-risk' : ''} ${kpi.isRisk ? severityClass(kpi) : ''}`}>
              <span className="lbl">{kpi.label}</span>
              <span className="val">{kpiValue(kpi)}<ExclusionMark kpi={kpi} /></span>
            </button>
          ))}
        </div>
      </div>
    </details>
  );
}

interface Props {
  view: DashboardView;
  onKpi: (kpi: ViewKpi) => void;
  perfDashboards?: string[];
}

/** Port of the `.ad-sections` body of the UX `_AdDashboardFrame.cshtml`. */
export function DashboardContent({ view, onKpi, perfDashboards = [] }: Props) {
  if (view.certificates) return <CertificatesDashboard view={view.certificates} />;
  const overview = view.categories.find((c) => c.isOverview);
  const risk = view.categories.filter((c) => c.isRisk);
  const additional = view.categories
    .filter((c) => !c.isOverview && !c.isRisk)
    .sort((a, b) => a.title.localeCompare(b.title, document.documentElement.lang || undefined, { sensitivity: 'base' }));

  return (
    <div className="ad-sections">
      {overview && <SummaryMetrics category={overview} />}
      {overview && <SourceDistribution category={overview} view={view} />}
      {risk.map((c) => <Governance key={`${view.key}:${c.key}`} category={c} onKpi={onKpi} defaultOpen={view.key === OVERVIEW} />)}
      {view.licensing && <LicensingDonuts view={view.licensing} />}
      {view.licensing && <LicensingThresholds view={view.licensing} />}
      {additional.map((c) => <CategoryAccordion key={c.key} category={c} onKpi={onKpi} />)}
      {view.licensing && <LicensingTrend view={view.licensing} />}
      {perfDashboards.includes(view.key) && <PerformanceTests dashboard={view.key} />}
    </div>
  );
}
