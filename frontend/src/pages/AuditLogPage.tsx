import { useEffect, useState } from 'react';
import { Badge } from '../components/ui/badge';
import { Loading } from '../components/Loading';
import { PageHeader } from '../components/PageHeader';
import { Table, TableBody, TableCaption, TableCell, TableHead, TableHeader, TableRow } from '../components/ui/table';
import { ToastFeedback } from '../components/Toast';
import { formatDateTime } from '../lib/date';
import { api } from '../pipeline/api';

type AuditEvent = { id: string; occurredAt: string; actor: string; action: string; target: string; requestUrl: string; statusCode: number };

function describeAction(action: string) {
  const [method, ...route] = action.split(' ');
  const path = route.join(' ').replace(/^\/?api\/v[^/]+\//, '');
  const resource = path.replace(/[{}]/g, '').replaceAll('/', ' › ');
  const commonActions: Record<string, string> = {
    'POST auth › login': 'Signed in',
    'POST auth › logout': 'Signed out',
    'POST auth › password': 'Changed password',
    'POST auth › email › confirm': 'Confirmed account email',
    'POST auth › users': 'Created account',
    'POST runs': 'Started pipeline run',
  };
  if (commonActions[`${method} ${resource}`]) return commonActions[`${method} ${resource}`];
  const verb = ({ POST: 'Submitted', PUT: 'Updated', PATCH: 'Changed', DELETE: 'Deleted' } as Record<string, string>)[method] ?? method;
  return `${verb} ${resource || 'resource'}`;
}

export function AuditLogPage() {
  const [events, setEvents] = useState<AuditEvent[] | null>(null);
  const [error, setError] = useState('');
  useEffect(() => {
    let active = true;
    api.auditLog().then(result => { if (active) setEvents(result.events); })
      .catch(reason => { if (active) setError(reason instanceof Error ? reason.message : 'Could not load audit events.'); });
    return () => { active = false; };
  }, []);

  return <>
    <PageHeader page="Audit log" />
    <main>
      <div className="screen-heading"><h2>Audit log</h2><p>Recent account and pipeline operations. Request bodies and secrets are not recorded.</p></div>
      <ToastFeedback error={error} />
      {events === null ? <Loading label="Loading audit log…" /> : events.length === 0
        ? <p className="empty-state">No recorded actions yet.</p>
        : <div className="history-table audit-table">
          <Table aria-label="Audit log">
            <TableCaption>Latest {events.length} recorded actions</TableCaption>
            <TableHeader><TableRow>
              <TableHead scope="col">When</TableHead><TableHead scope="col">Actor</TableHead>
              <TableHead scope="col">What happened</TableHead><TableHead scope="col">Target</TableHead>
              <TableHead scope="col">Request URL</TableHead><TableHead scope="col">Result</TableHead>
            </TableRow></TableHeader>
            <TableBody>{events.map(event => <TableRow key={event.id}>
              <TableCell data-label="When"><time dateTime={event.occurredAt}>{formatDateTime(event.occurredAt)}</time></TableCell>
              <TableCell data-label="Actor">{event.actor}</TableCell>
              <TableCell data-label="What happened"><span>{describeAction(event.action)}</span><small className="audit-technical">{event.action}</small></TableCell>
              <TableCell data-label="Target">{event.target || '—'}</TableCell>
              <TableCell data-label="Request URL"><code className="audit-url">{event.requestUrl}</code></TableCell>
              <TableCell data-label="Result"><Badge variant={event.statusCode < 300 ? 'secondary' : 'destructive'}>{event.statusCode}</Badge></TableCell>
            </TableRow>)}</TableBody>
          </Table>
        </div>}
    </main>
  </>;
}
