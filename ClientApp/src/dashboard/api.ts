export interface DashboardCapabilities {
  isActiveRolesAdmin: boolean;
  canAccessSettings: boolean;
  canViewSnapshots: boolean;
  canViewExposureReport: boolean;
  canViewAssessments: boolean;
  canExportDashboardData: boolean;
  canRebuildCache: boolean;
  canViewTools: boolean;
  canManageScheduledTasks: boolean;
  canUseGroupAnalyzer: boolean;
  canUsePermissionTracker: boolean;
  cacheRebuildInProgress: boolean;
  performanceTestDashboards: string[];
}

export interface DashboardTab {
  key: string;
  title: string;
}

export interface SegmentPartition {
  id: string;
  displayName?: string | null;
  namingContext: string;
  configurationNamingContext: string;
}

export interface SegmentFilterView {
  enabled: boolean;
  availableDomains: string[];
  selectedDomains: string[];
  availableTenants: string[];
  selectedTenants: string[];
  availablePartitions: SegmentPartition[];
  selectedPartitions: string[];
}

export interface DashboardPayload {
  userName: string;
  userRole: string;
  autoRefreshMinutes: number;
  capabilities: DashboardCapabilities;
  segmentFilter: SegmentFilterView;
  tabs: DashboardTab[];
  kpiIndex: SearchKpi[];
  generatedAtUtc: string;
}

export interface SearchKpi {
  dashboardKey: string;
  dashboardTitle: string;
  categoryKey: string;
  categoryTitle: string;
  kpi: ViewKpi;
}

export interface ChartDataset {
  key: string;
  title: string;
  type: string;
  disableTypeToggle: boolean;
  sliceOffset: number;
  labels: string[];
  values: number[];
  colors: string[];
  colorTokens: string[];
}

export interface ViewKpi {
  key: string;
  label: string;
  count: number;
  error: string | null;
  colorToken: string;
  color: string;
  sectionId: string;
  isRisk: boolean;
  severity?: 'none' | 'low' | 'medium' | 'high' | null;
  warnThreshold?: number | null;
  failThreshold?: number | null;
  exclusionsNotApplied?: boolean;
}

export interface ViewCategory {
  key: string;
  title: string;
  isOverview: boolean;
  isRisk: boolean;
  kpis: ViewKpi[];
  charts: ChartDataset[];
}

export interface SourceSplitItem {
  source: string;
  count: number;
}

export interface DashboardView {
  key: string;
  title: string;
  categories: ViewCategory[];
  sourceSplit: SourceSplitItem[];
  managedObjects: ViewKpi | null;
  licensing: LicensingView | null;
  certificates?: CertificatesView | null;
  generatedAtUtc: string;
}

export type CertificateRowStatus = 'Ok' | 'Expiring' | 'Expired' | 'NotYetValid' | 'Error' | 'NotChecked';

export interface CertificateRow {
  id: string;
  name: string;
  environment: string;
  host: string;
  port: number;
  protocol: string;
  enabled: boolean;
  status: CertificateRowStatus;
  subject: string | null;
  issuer: string | null;
  notAfterUtc: string | null;
  daysRemaining: number | null;
  hostnameMatches: boolean | null;
  selfSigned: boolean | null;
  chainErrorCount: number;
  error: string | null;
  checkedAtUtc: string | null;
}

export interface CertificatesView {
  warningDays: number;
  total: number;
  ok: number;
  expiring: number;
  expired: number;
  notYetValid: number;
  unreachable: number;
  notChecked: number;
  trustIssues: number;
  kpis: ViewKpi[];
  endpoints: CertificateRow[];
}

export interface LicensingSegment {
  name: string;
  kind: string;
  value: number;
}

export interface LicensingThreshold {
  key: string;
  total: number;
  threshold: number;
}

export interface LicensingTrendSeries {
  name: string;
  category: string;
  values: number[];
}

export interface LicensingStatisticsTotals {
  domain: number;
  partition: number;
  cloudOnly: number;
  hybrid: number;
  guest: number;
}

export interface LicensingSourceBreakdown {
  available: boolean;
  included: LicensingStatisticsTotals | null;
  excluded: LicensingStatisticsTotals | null;
}

export interface LicensingTenantDiagnostics {
  name: string | null;
  users: number;
  missingSyncAndAnchor: number;
  syncedWithoutAnchor: number;
  matchedAnchor: number;
  unmatchedAnchor: number;
}

export interface LicensingIdentityDiagnostics {
  adUsers: number;
  entraUsers: number;
  adUsersWithoutSource: number;
  entraUsersWithoutSource: number;
  sourcesWithoutDistinguishedName: number;
  nonzeroSourcesWithoutMappedUsers: number;
  entraInvalidObjectIds: number;
  entraEnabledUnknown: number;
  entraSyncMissing: number;
  entraSyncInvalid: number;
  entraSyncMissingWithoutAnchor: number;
  entraSyncedWithoutAnchor: number;
  entraInvalidAnchor: number;
  entraUnmatchedAnchor: number;
  tenants: LicensingTenantDiagnostics[];
}

export interface LicensingIdentityClassification {
  adOnly: number;
  trueHybrid: number;
  cloudOnly: number;
  hybridOther: number;
  ambiguous: number;
  partition: number;
}

export interface LicensingExcludedIdentities {
  adTest: number;
  adManagement: number;
  adDisabled: number;
  entraTest: number;
  entraManagement: number;
  entraDisabled: number;
}

export interface LicensingIdentityResult {
  available: boolean;
  total: number | null;
  domain: number | null;
  partition: number | null;
  entra: number | null;
  correlated: number;
  unresolved: number;
  issues: string[];
  diagnostics: LicensingIdentityDiagnostics | null;
  confirmedMinimum: number | null;
  conservativeEstimate: number | null;
  ambiguousUsers: number | null;
  classification: LicensingIdentityClassification | null;
  excludedIdentities: LicensingExcludedIdentities | null;
}

export interface LicensingView {
  error: string | null;
  sourceBreakdown: LicensingSourceBreakdown | null;
  currentCount: LicensingIdentityResult | null;
  trendLabels: string[];
  trend: LicensingTrendSeries[];
  thresholds: LicensingThreshold[];
  overThreshold: boolean;
  composition: LicensingSegment[];
  excluded: LicensingSegment[];
}

export interface KpiDetail {
  key: string;
  label: string;
  count: number;
  error: string | null;
  columns: string[];
  rows: string[][];
  groupTreeDn?: string | null;
  rowGroupTreeDns?: (string | null)[] | null;
  exclusionsNotApplied?: boolean;
  webInterfaceUrl?: string;
}

export interface AdLdsPartitionKey {
  configurationNamingContext: string;
  namingContext: string;
}

export interface AdLdsPartitionDisplay extends AdLdsPartitionKey {
  displayName: string | null;
  nameError: string | null;
}

export interface AdLdsQueryResult {
  availablePartitions: AdLdsPartitionDisplay[];
  metrics: Record<string, { value: number | null; error: string | null }>;
  partitionSummaries: {
    partition: AdLdsPartitionKey;
    users: { value: number | null; error: string | null };
    groups: { value: number | null; error: string | null };
  }[];
  detail: { columns: string[]; rows: string[][]; error: string | null } | null;
}

export interface RefreshStatus {
  sequence: number;
  refreshing: boolean;
  failed: boolean;
  error: string | null;
}

export class HttpError extends Error {
  constructor(public readonly status: number) {
    super(`Request failed with status ${status}`);
  }
}

/**
 * Application path base (e.g. "/ActiveRolesDashboard" when hosted as an IIS sub-application,
 * "" at the server root), derived from the SPA location, which is always "{base}/app/...".
 */
export const appBase = (() => {
  const path = window.location.pathname;
  const idx = path.toLowerCase().indexOf('/app/');
  return idx > 0 ? path.slice(0, idx) : idx === 0 ? '' : path.toLowerCase().endsWith('/app') ? path.slice(0, -4) : '';
})();

/** Prefixes a root-relative application path ("/api/...") with the application path base. */
export const withBase = (path: string) => (path.startsWith('/') ? `${appBase}${path}` : path);

const loginUrl = () => withBase(`/Login?ReturnUrl=${encodeURIComponent(window.location.pathname)}`);

async function request<T>(url: string, init?: RequestInit): Promise<T> {
  const response = await fetch(withBase(url), { credentials: 'same-origin', ...init });
  // A cookie-auth challenge is answered with a redirect to the Razor login page.
  if (response.redirected && new URL(response.url).pathname.toLowerCase().startsWith(withBase('/login').toLowerCase())) {
    window.location.href = loginUrl();
    return new Promise<T>(() => {});
  }
  if (response.status === 401) {
    window.location.href = loginUrl();
    return new Promise<T>(() => {});
  }
  if (!response.ok) throw new HttpError(response.status);
  return (await response.json()) as T;
}

export const getDashboard = () => request<DashboardPayload>('/api/dashboard');

export const getDashboardView = (key: string) =>
  request<DashboardView>(`/api/dashboard/view/${encodeURIComponent(key)}`);

export const getAdLdsPartitions = () =>
  request<{ partitions: AdLdsPartitionKey[] }>('/api/dashboard/adlds/partitions');

export const queryAdLds = (selectedPartitions: AdLdsPartitionKey[] | null, detailKpiKey?: string) =>
  request<AdLdsQueryResult>('/api/dashboard/adlds/query', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ selectedPartitions, detailKpiKey }),
  });

export const rebuildCache = () =>
  request<{ refreshFrom: number }>('/api/dashboard/rebuild', { method: 'POST' });

export const getRefreshStatus = () => request<RefreshStatus>('/api/dashboard/refresh-status');

export const getKpiDetail = (key: string) =>
  request<KpiDetail>(`/api/dashboard/kpi/${encodeURIComponent(key)}`);

export type SegmentDimension = 'Domain' | 'Tenant' | 'Partition';

export const setSegments = (dimension: SegmentDimension, segments: string[]) =>
  request<{ domains: string[] | null; tenants: string[] | null; partitions: string[] | null }>('/api/dashboard/segment', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ dimension, segments }),
  });

export type PerfStatus = 'Ok' | 'Warn' | 'Fail' | 'Skipped';

export interface PerfTarget {
  id: string;
  name: string;
  serverType: string;
  applicableTests: string[];
}

export interface PerfProbe {
  targetId: string;
  targetName: string;
  serverType: string;
  testType: string;
  status: PerfStatus;
  latencyMs: number | null;
  message: string;
}

export interface PerfRunResult {
  error?: string;
  okCount: number;
  warnCount: number;
  failCount: number;
  probes: PerfProbe[];
}

export interface PerfTrendSeries {
  targetId: string;
  targetName: string;
  serverType: string;
  testType: string;
  samples: { timestampUtc: string; latencyMs: number | null; status: PerfStatus }[];
}

export interface PerfTrendResponse {
  intervalMinutes: number;
  retentionHours: number;
  series: PerfTrendSeries[];
  samplingEnabled?: boolean;
  samplingFailed?: boolean;
}

export const getPerfTargets = (dashboard: string) =>
  request<PerfTarget[] | { error: string }>(`/api/diagnostics/targets?dashboard=${encodeURIComponent(dashboard)}`);

export const getAdLdsPerfTargets = (selectedPartitions: AdLdsPartitionKey[] | null) =>
  request<PerfTarget[]>('/api/diagnostics/adlds/targets', {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ selectedPartitions }),
  });

export const runAdLdsPerfTests = (selectedPartitions: AdLdsPartitionKey[] | null, testType: string | null, targetIds: string[]) =>
  request<PerfRunResult>('/api/diagnostics/adlds/run', {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ selectedPartitions, testType, targetIds }),
  });

export const getPerfTrends = (dashboard: string, periodHours: number) =>
  request<PerfTrendResponse>(`/api/diagnostics/trends?dashboard=${encodeURIComponent(dashboard)}&periodHours=${periodHours}`);

export const getAdLdsPerfTrends = (selectedPartitions: AdLdsPartitionKey[] | null, periodHours: number) =>
  request<PerfTrendResponse>('/api/diagnostics/adlds/trends', {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ selectedPartitions, periodHours }),
  });

export const runPerfTests = (dashboard: string, testType: string | null, targetIds: string[]) =>
  request<PerfRunResult>('/api/diagnostics/run', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ dashboard, testType, targetIds }),
  });

export interface ExportRequest {
  scope: 'Dashboard' | 'SubDashboard' | 'Category' | 'Kpi';
  format: 'Pdf' | 'Word' | 'Excel';
  dashboardKey: string;
  subDashboardKey?: string;
  categoryKey?: string;
  kpiKey?: string;
  includeDetails: boolean;
}

/** Posts to the existing server export endpoint and saves the returned file. */
export async function exportReport(req: ExportRequest): Promise<void> {
  const form = new FormData();
  form.set('Scope', req.scope);
  form.set('Format', req.format);
  form.set('DashboardKey', req.dashboardKey);
  if (req.subDashboardKey) form.set('SubDashboardKey', req.subDashboardKey);
  if (req.categoryKey) form.set('CategoryKey', req.categoryKey);
  if (req.kpiKey) form.set('KpiKey', req.kpiKey);
  form.set('IncludeDetails', String(req.includeDetails));
  const response = await fetch(withBase('/Export'), { method: 'POST', body: form, credentials: 'same-origin' });
  if (response.status === 401) {
    window.location.href = loginUrl();
    return;
  }
  if (!response.ok) throw new HttpError(response.status);
  const disposition = response.headers.get('Content-Disposition') ?? '';
  const match = /filename\*=UTF-8''([^;]+)|filename="?([^";]+)"?/i.exec(disposition);
  const fileName = match ? decodeURIComponent(match[1] ?? match[2]) : 'export';
  const url = URL.createObjectURL(await response.blob());
  const a = document.createElement('a');
  a.href = url;
  a.download = fileName;
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}
