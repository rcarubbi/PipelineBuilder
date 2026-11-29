import { useEffect, useState, type FormEvent } from 'react';
import { api } from '../pipeline/api';
import { PageHeader } from '../components/PageHeader';
import { ToastFeedback } from '../components/Toast';
import { Input } from '../components/ui/input';
import { Select } from '../components/ui/select';
import { validateEmail, validatePassword } from '../lib/form-validation';
import { Card } from '../components/ui/card';
import { Table, TableBody, TableCaption, TableCell, TableHead, TableHeader, TableRow } from '../components/ui/table';
import { Badge } from '../components/ui/badge';
import { IconButton } from '../components/Icon';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { useSession } from '../auth/SessionContext';

type User = { id: string; email: string; roles: string[]; lockoutEnd: string | null; emailConfirmed: boolean };
const roles = [
  ['pipeline.viewer', 'Viewer'],
  ['pipeline.operator', 'Operator'],
  ['pipeline.admin', 'Administrator'],
] as const;
const roleName = (role: string) => roles.find(([value]) => value === role)?.[1] ?? role;

export function UsersPage() {
  const { session } = useSession();
  const [users, setUsers] = useState<User[]>([]);
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [role, setRole] = useState('pipeline.operator');
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [deleting, setDeleting] = useState<User | null>(null);
  const [busy, setBusy] = useState(false);

  async function refresh() {
    const result = await api.users();
    setUsers(result.users);
  }
  useEffect(() => { void refresh().catch(reason => setError(reason instanceof Error ? reason.message : 'Could not load accounts.')); }, []);

  async function create(event: FormEvent) {
    event.preventDefault();
    setError('');
    setNotice('');
    const validationError = validateEmail(email) ?? validatePassword(password, 'Temporary password');
    if (validationError) { setError(validationError); return; }
    setBusy(true);
    try {
      const created = await api.createUser(email.trim(), password, role);
      setEmail('');
      setPassword('');
      setNotice(created.activationEmailQueued
        ? `Created account for ${email.trim()}. Activation email queued for delivery.`
        : `Created account for ${email.trim()}, but the activation email could not be queued.`);
      await refresh();
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'Could not create account.');
    } finally { setBusy(false); }
  }

  async function remove(user: User) {
    setBusy(true);
    setError('');
    setNotice('');
    try {
      await api.deleteUser(user.id);
      setNotice(`Deleted account ${user.email}.`);
      await refresh();
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'Could not delete account.');
    } finally { setBusy(false); }
  }

  return <>
    <PageHeader page="Accounts" />
    <main className="users-page">
    <div className="screen-heading"><h2>Accounts</h2><p>Create and manage user access.</p></div>
    <ToastFeedback error={error} notice={notice} />
    <Card className="page-toolbar users-toolbar" aria-label="Account actions">
      <form noValidate onSubmit={event => void create(event)}>
        <label>Email<Input type="email" autoComplete="off" value={email} onChange={event => setEmail(event.target.value)} /></label>
        <label>Temporary password<Input type="password" autoComplete="new-password" value={password} onChange={event => setPassword(event.target.value)} /></label>
        <label>Role<Select value={role} onChange={event => setRole(event.target.value)}>
          {roles.map(([value, label]) => <option key={value} value={value}>{label}</option>)}
        </Select></label>
        <button className="action-button primary" type="submit" disabled={busy}>Create account</button>
      </form>
      <span className="toolbar-note">{users.length} {users.length === 1 ? 'account' : 'accounts'}</span>
    </Card>
    {users.length === 0 ? <p className="empty-state">No accounts found.</p> : <div className="history-table users-table">
      <Table aria-label="Accounts">
        <TableCaption>User accounts</TableCaption>
        <TableHeader><TableRow>
          <TableHead scope="col">Email</TableHead><TableHead scope="col">Role</TableHead>
          <TableHead scope="col">Status</TableHead><TableHead scope="col">Actions</TableHead>
        </TableRow></TableHeader>
        <TableBody>{users.map(user => {
          const locked = user.lockoutEnd !== null && Date.parse(user.lockoutEnd) > Date.now();
          return <TableRow key={user.id}>
            <TableCell><strong>{user.email}</strong></TableCell>
            <TableCell>{user.roles.map(roleName).join(', ')}</TableCell>
            <TableCell><Badge variant={locked ? 'destructive' : user.emailConfirmed ? 'secondary' : 'outline'}>
              {locked ? 'Locked' : user.emailConfirmed ? 'Active' : 'Pending activation'}
            </Badge></TableCell>
            <TableCell><div className="actions">
              <IconButton icon="trash" label={`Delete account ${user.email}`} className="danger"
                disabled={busy || user.email === session.email} title={user.email === session.email ? 'You cannot delete your own account' : undefined}
                onClick={() => setDeleting(user)} />
            </div></TableCell>
          </TableRow>;
        })}</TableBody>
      </Table>
    </div>}
    <ConfirmDialog open={!!deleting} title={`Delete account ${deleting?.email}?`}
      description="This account will lose access immediately. This action cannot be undone."
      confirmLabel="Delete account" onCancel={() => setDeleting(null)}
      onConfirm={() => { if (!deleting) return; const user = deleting; setDeleting(null); void remove(user); }} />
    </main>
  </>;
}
