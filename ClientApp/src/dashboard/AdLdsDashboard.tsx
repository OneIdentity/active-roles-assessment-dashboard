import { useCallback, useEffect, useRef, useState } from 'react';
import { HttpError, queryAdLds, type AdLdsPartitionKey, type AdLdsQueryResult, type ChartDataset, type KpiDetail, type ViewCategory, type ViewKpi } from './api';
import { CategoryAccordion, Governance, SummaryMetrics } from './DashboardContent';
import { KpiDetailModal } from './KpiDetailModal';
import { PerformanceTests } from './PerformanceTests';
import { RingChart } from './RingChart';
import { SegmentSelector } from './SegmentFilter';
import { t } from './strings';

const partitionId = (p: AdLdsPartitionKey) => JSON.stringify([p.configurationNamingContext.toLowerCase(), p.namingContext.toLowerCase()]);

const categories = [
  { title: t.adLds.groups, keys: ['AdLdsTotalGroups'] },
  { title: t.adLds.infrastructure, keys: ['AdLdsPartitionInstances'] },
  { title: t.adLds.users, keys: ['AdLdsTotalUsers', 'AdLdsEnabledUsers', 'AdLdsDisabledUsers', 'AdLdsLockedUsers', 'AdLdsPasswordNotRequired', 'AdLdsPasswordNeverExpires'] },
].sort((a, b) => a.title.localeCompare(b.title, document.documentElement.lang || undefined, { sensitivity: 'base' }));

const riskKeys = ['AdLdsLockedUsers', 'AdLdsPasswordNotRequired', 'AdLdsPasswordNeverExpires'];
const palette = ['blue', 'green', 'purple', 'teal', 'amber', 'pink', 'slate', 'red', 'orange', 'indigo'];

function chart(key: string, title: string, labels: string[], values: number[], colors?: string[]): ChartDataset {
  return { key, title, labels, values, type: 'pie', disableTypeToggle: false, sliceOffset: 0,
    colorTokens: colors ?? labels.map((_, i) => palette[i % palette.length]), colors: [] };
}

function category(title: string, kpis: ViewKpi[], charts: ChartDataset[] = [], risk = false): ViewCategory {
  return { key: title, title, kpis, charts, isOverview: false, isRisk: risk };
}

const labels: Record<string, string> = {
  AdLdsPartitions: t.adLds.totalPartitions, AdLdsTotalUsers: t.adLds.totalUsers, AdLdsTotalGroups: t.adLds.totalGroups,
  AdLdsPartitionInstances: t.adLds.partitionInstances,
  AdLdsEnabledUsers: t.adLds.enabled, AdLdsDisabledUsers: t.adLds.disabled, AdLdsLockedUsers: t.adLds.locked,
  AdLdsPasswordNotRequired: t.adLds.passwordNotRequired, AdLdsPasswordNeverExpires: t.adLds.passwordNeverExpires,
};

function toKpi(key: string, result: AdLdsQueryResult): ViewKpi {
  const metric = result.metrics[key];
  return {
    key, label: labels[key] ?? key, count: metric?.value ?? 0,
    error: metric?.error ?? (metric?.value == null ? t.adLds.queryFailed : null),
    colorToken: 'blue', color: '#2563eb', sectionId: key, isRisk: riskKeys.includes(key),
  };
}

export function AdLdsDashboard({ refresh, selection, onSelection, canRunPerformance, active }: {
  refresh: number; selection: AdLdsPartitionKey[] | null; onSelection: (selection: AdLdsPartitionKey[] | null) => void;
  canRunPerformance: boolean; active: boolean;
}) {
  const [result, setResult] = useState<AdLdsQueryResult | null>(null);
  const [busy, setBusy] = useState(true);
  const [failed, setFailed] = useState<'query' | 'selection' | null>(null);
  const [detail, setDetail] = useState<{ kpi: ViewKpi; data: KpiDetail } | null>(null);
  const sequence = useRef(0);
  const closeDetail = useCallback(() => setDetail(null), []);

  const load = useCallback(async (selected: AdLdsPartitionKey[] | null, key?: string) => {
    const request = ++sequence.current;
    setBusy(true);
    setFailed(null);
    try {
      const next = await queryAdLds(selected, key);
      if (request !== sequence.current) return;
      if (key && !next.detail) throw new Error('AD LDS detail was not returned');
      setResult(next);
      if (key && next.detail) {
        const kpi = toKpi(key, next);
        setDetail({ kpi, data: { key, label: kpi.label, count: kpi.count, error: next.detail.error ?? kpi.error,
          columns: next.detail.columns, rows: next.detail.rows } });
      }
    } catch (error) {
      if (request !== sequence.current) return;
      setResult(null);
      setDetail(null);
      setFailed(error instanceof HttpError && error.status === 400 && selected !== null ? 'selection' : 'query');
    } finally {
      if (request === sequence.current) setBusy(false);
    }
  }, []);

  useEffect(() => {
    setDetail(null);
    void load(selection);
    return () => { sequence.current++; };
  }, [selection, refresh, load]);

  const partitionLabel = (key: AdLdsPartitionKey) => {
    const partitions = result?.availablePartitions ?? [];
    const partition = partitions.find((item) => partitionId(item) === partitionId(key));
    if (!partition?.displayName) return `${key.namingContext} (${t.adLds.nameUnavailable})`;
    const duplicate = partitions.filter((item) => item.displayName?.toLocaleLowerCase() === partition.displayName!.toLocaleLowerCase()).length > 1;
    return duplicate ? `${partition.displayName} (${partition.namingContext}; ${partition.configurationNamingContext})` : partition.displayName;
  };
  const overview = result && category(t.adLds.overview, ['AdLdsTotalUsers', 'AdLdsTotalGroups', 'AdLdsPartitions'].map((key) => toKpi(key, result)));
  const sourceCharts = result && (['users', 'groups'] as const).map((kind) => {
    const sources = result.partitionSummaries;
    if (sources.some((source) => source[kind].error || source[kind].value == null)) return null;
    return chart(kind, kind === 'users' ? t.adLds.usersBySource : t.adLds.groupsBySource,
      sources.map((source) => partitionLabel(source.partition)),
      sources.map((source) => source[kind].value!));
  });
  const enabled = result?.metrics.AdLdsEnabledUsers;
  const disabled = result?.metrics.AdLdsDisabledUsers;
  const accountChart = enabled?.value != null && !enabled.error && disabled?.value != null && !disabled.error
    ? chart('state', t.adLds.accountState, [t.adLds.enabled, t.adLds.disabled], [enabled.value, disabled.value], ['green', 'red']) : null;
  const passwordChart = (key: string, title: string, series: { metric: string; label: string; color: string }[]): ChartDataset | null => {
    if (!result || series.some((s) => result.metrics[s.metric]?.value == null || result.metrics[s.metric]?.error)) return null;
    return { ...chart(key, title, series.map((s) => s.label), series.map((s) => result.metrics[s.metric].value!), series.map((s) => s.color)), type: 'bar', disableTypeToggle: true };
  };
  const neverExpires = { metric: 'AdLdsAppPasswordNeverExpires', label: t.adLds.passwordNeverExpires, color: 'purple' };
  const notRequired = { metric: 'AdLdsAppPasswordNotRequired', label: t.adLds.passwordNotRequired, color: 'amber' };
  const optionsChart = passwordChart('options', t.adLds.accountOptions, [neverExpires, notRequired]);
  const hygieneChart = passwordChart('hygiene', t.adLds.passwordHygiene, [neverExpires, notRequired,
    { metric: 'AdLdsAppPasswordExpired', label: t.adLds.passwordExpired, color: 'red' }]);
  const unavailableCharts = result ? [
    !accountChart && t.adLds.accountState,
    !optionsChart && t.adLds.accountOptions,
    !hygieneChart && t.adLds.passwordHygiene,
  ].filter((value): value is string => !!value) : [];
  const userCharts = [accountChart, optionsChart, hygieneChart].filter((value): value is ChartDataset => value !== null);

  return (
    <div className="ad-sections" aria-busy={busy}>
      <p role="note">{t.adLds.preview}</p>
      {busy && <p role="status">{t.loading}</p>}
      {failed && <p role="alert">{failed === 'selection' ? t.adLds.staleSelection : t.adLds.queryFailed}</p>}
      {failed === 'selection' && <button type="button" onClick={() => onSelection(null)}>{t.adLds.resetSelection}</button>}
      {result && !busy && (
        <>
          {result.availablePartitions.length === 0 ? <p>{t.adLds.none}</p> : (
            <div className="segment-filter react-segment-bar">
              <SegmentSelector label={t.adLds.partitions} available={result.availablePartitions.map(partitionId)}
                selected={(selection ?? result.availablePartitions).map(partitionId)}
                displayLabel={(id) => {
                  const partition = result.availablePartitions.find((item) => partitionId(item) === id)!;
                  return partitionLabel(partition);
                }}
                onApply={(ids) => {
                  const selected = result.availablePartitions.filter((partition) => ids.includes(partitionId(partition)));
                  setResult(null);
                  setBusy(true);
                  onSelection(selected.length === result.availablePartitions.length ? null : selected);
                }} />
            </div>
          )}
          {result.availablePartitions.some((partition) => partition.nameError) && <p role="alert">{t.adLds.nameUnavailable}</p>}
          {overview && <SummaryMetrics category={overview} />}
          <section className="ad-source-card" aria-label={t.sourceDistribution}>
            <div className="ad-section-heading"><h2>{t.sourceDistribution}</h2><p>{t.sourceDistributionHint}</p></div>
            <div className="category-charts-wrap"><div className="category-charts">
              {sourceCharts?.map((source, i) => source ? <RingChart key={source.key} chart={source} variant="source" />
                : <p key={i} role="alert">{i === 0 ? t.adLds.usersBySource : t.adLds.groupsBySource}: {t.adLds.chartUnavailable}</p>)}
            </div></div>
          </section>
          <Governance category={category(t.adLds.governance, riskKeys.map((key) => toKpi(key, result)), [], true)}
            onKpi={(kpi) => void load(selection, kpi.key)} defaultOpen={false} />
          {categories.map((item) => (
            <CategoryAccordion key={item.title}
              category={category(item.title, item.keys.map((key) => toKpi(key, result)), item.title === t.adLds.users ? userCharts : [])}
              chartError={item.title === t.adLds.users && unavailableCharts.length ? `${unavailableCharts.join(', ')}: ${t.adLds.chartUnavailable}` : undefined}
              onKpi={(kpi) => void load(selection, kpi.key)} />
          ))}
          {canRunPerformance && <PerformanceTests dashboard="AdLds" selectedPartitions={selection} active={active} />}
        </>
      )}
      {detail && <KpiDetailModal kpi={detail.kpi} suppliedDetail={detail.data} canExport={false} showObjectActions={false}
        columnLabels={{ 'Partition': t.adLds.detailPartition, 'Configuration partition': t.adLds.configuration, 'Replica location': t.adLds.detailReplica, 'Name': t.adLds.detailName, 'Distinguished Name': t.adLds.detailDn }}
        onClose={closeDetail} onExport={() => {}} />}
    </div>
  );
}
