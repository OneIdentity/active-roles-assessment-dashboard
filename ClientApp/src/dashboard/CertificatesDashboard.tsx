import { withBase, type CertificateRow, type CertificatesView } from './api';
import { formatNumber, t } from './strings';

const formatDate = (value: string | null) =>
  value ? new Date(value).toLocaleString(document.documentElement.lang || undefined) : '';

const statusClass = (status: CertificateRow['status']) =>
  ({ Ok: 'is-clear', Expiring: 'severity-medium', Expired: 'severity-high', NotYetValid: 'severity-medium', Error: 'severity-high', NotChecked: '' })[status] ?? '';

const trustNotes = (row: CertificateRow) =>
  [
    row.hostnameMatches === false ? t.cert.hostnameMismatch : '',
    row.selfSigned ? t.cert.selfSigned : '',
    row.chainErrorCount > 0 ? `${t.cert.chainErrors}: ${row.chainErrorCount}` : '',
  ].filter(Boolean);

/** Read-only view of the latest monitored endpoint certificate results. */
export function CertificatesDashboard({ view }: { view: CertificatesView }) {
  const metrics: [string, number, boolean][] = [
    [t.cert.monitored, view.total, false],
    [t.cert.valid, view.ok, false],
    [t.cert.expiring, view.expiring, view.expiring > 0],
    [t.cert.expired, view.expired, view.expired > 0],
    [t.cert.notYetValid, view.notYetValid, view.notYetValid > 0],
    [t.cert.unreachable, view.unreachable, view.unreachable > 0],
    [t.cert.trustIssues, view.trustIssues, view.trustIssues > 0],
    [t.cert.notChecked, view.notChecked, false],
  ];

  return (
    <div className="ad-sections">
      <section className="ad-overview" aria-label={t.cert.title}>
        <div className="ad-summary-metrics">
          {metrics.map(([label, value, risk]) => (
            <div className={`ad-summary-metric ${risk ? 'has-risk' : ''}`} key={label}>
              <div className="ad-summary-label"><span>{label}</span></div>
              <div className="ad-summary-value">{formatNumber(value)}</div>
            </div>
          ))}
        </div>
        <p className="cert-hint">{t.cert.warningHint(view.warningDays)}</p>
      </section>

      <section className="ad-source-card" aria-labelledby="cert-endpoints-title">
        <div className="ad-section-heading">
          <h2 id="cert-endpoints-title">{t.cert.endpoints}</h2>
          <p><a href={withBase('/Tools/CertificateInspector')}>{t.cert.manage}</a></p>
        </div>
        {view.endpoints.length === 0 ? (
          <p>{t.cert.none}</p>
        ) : (
          <div className="cert-table-wrap">
            <table className="cert-table">
              <thead>
                <tr>
                  <th>{t.cert.environment}</th>
                  <th>{t.cert.endpoint}</th>
                  <th>{t.cert.protocol}</th>
                  <th>{t.cert.status}</th>
                  <th>{t.cert.subject}</th>
                  <th>{t.cert.expires}</th>
                  <th>{t.cert.daysLeft}</th>
                  <th>{t.cert.checked}</th>
                </tr>
              </thead>
              <tbody>
                {view.endpoints.map((row) => {
                  const notes = trustNotes(row);
                  return (
                    <tr key={row.id} className={row.enabled ? '' : 'is-disabled'}>
                      <td>{row.environment}</td>
                      <td>
                        <div>{row.name}</div>
                        <small>{row.host}:{row.port}{row.enabled ? '' : ` (${t.cert.disabled})`}</small>
                      </td>
                      <td>{row.protocol}</td>
                      <td>
                        <span className={`cert-status ${statusClass(row.status)}`} title={row.error ?? undefined}>
                          {t.cert.statuses[row.status] ?? row.status}
                        </span>
                        {notes.length > 0 && <small className="cert-notes">{notes.join(', ')}</small>}
                      </td>
                      <td title={row.issuer ?? undefined}>{row.subject ?? row.error ?? ''}</td>
                      <td>{formatDate(row.notAfterUtc)}</td>
                      <td>{row.daysRemaining ?? ''}</td>
                      <td>{formatDate(row.checkedAtUtc)}</td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </div>
  );
}
