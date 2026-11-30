import { lazy, Suspense, useEffect, useRef, useState, type ComponentType } from 'react';
import { Loading } from './components/Loading';
import { api } from './pipeline/api';
import type { SavedPipeline } from './pipeline/types';
import { ExecutionLogsPage } from './pages/ExecutionLogsPage';
import { PipelinesPage } from './pages/PipelinesPage';
import { SchedulesPage } from './pages/SchedulesPage';
import { RunDetailsPage } from './pages/RunDetailsPage';
import { Toast, Toaster } from './components/Toast';
import { LoginPage } from './pages/LoginPage';
import { UsersPage } from './pages/UsersPage';
import { PasswordPage } from './pages/PasswordPage';
import { SessionProvider, type Session } from './auth/SessionContext';
import { RecoveryPage } from './pages/RecoveryPage';
import { HomePage } from './pages/HomePage';
import { ResetPasswordPage } from './pages/ResetPasswordPage';
import { PageHeader } from './components/PageHeader';
import { AuditLogPage } from './pages/AuditLogPage';
import { ActivateAccountPage } from './pages/ActivateAccountPage';
import type { PipelineTemplate } from './pipeline/templates';
import { FilesPage } from './pages/FilesPage';

const Designer = lazy(() => import('./App').then(module => ({ default: module.App })));

export function Router() {
  const [opened, setOpened] = useState<{ component: ComponentType<{ pipelineId?: string; initialPipeline?: SavedPipeline; initialDraft?: PipelineTemplate | null }>; pipeline?: SavedPipeline; pipelineId?: string; draft?: PipelineTemplate | null } | null>(null);
  const [opening, setOpening] = useState(false);
  const [openError, setOpenError] = useState('');
  const [session, setSession] = useState<Session | null>(null);
  const [sessionError, setSessionError] = useState('');
  const openingRef = useRef(false);
  useEffect(() => {
    let active = true;
    api.session().then(result => { if (active) setSession(result); })
      .catch(error => { if (active) setSessionError(error instanceof Error ? error.message : 'Could not check sign-in status.'); });
    return () => { active = false; };
  }, []);
  useEffect(() => {
    const onPopState = () => window.location.reload();
    window.addEventListener('popstate', onPopState);
    return () => window.removeEventListener('popstate', onPopState);
  }, []);
  async function openDesigner(pipelineId?: string, draft?: PipelineTemplate | null) {
    if (openingRef.current) return;
    openingRef.current = true;
    setOpening(true); setOpenError('');
    try {
      const [module, pipeline] = await Promise.all([import('./App'), pipelineId ? api.load(pipelineId) : Promise.resolve(undefined)]);
      const url = pipelineId ? `?page=designer&pipeline=${encodeURIComponent(pipelineId)}` : '?page=designer';
      history.pushState(null, '', url);
      setOpened({ component: module.App, pipeline, pipelineId, draft });
    } catch (error) {
      setOpenError(error instanceof Error ? error.message : 'Could not open designer.');
    } finally { openingRef.current = false; setOpening(false); }
  }
  const parameters = new URLSearchParams(location.search);
  if (parameters.get('page') === 'activate') return <ActivateAccountPage />;
  if (parameters.get('page') === 'reset') return <ResetPasswordPage />;
  if (!session) return sessionError
    ? <main role="alert">{sessionError} <button onClick={() => window.location.reload()}>Retry</button></main>
    : <Loading label="Checking sign-in…" />;
  if (!session.authenticated) return new URLSearchParams(location.search).get('page') === 'recovery'
    ? <RecoveryPage />
    : <LoginPage onLogin={setSession} />;

  let page;
  if (opened) {
    const OpenedDesigner = opened.component;
    page = <OpenedDesigner pipelineId={opened.pipelineId} initialPipeline={opened.pipeline} initialDraft={opened.draft} />;
  } else {
    if (parameters.get('page') === 'run' && parameters.has('run')) page = <RunDetailsPage runId={parameters.get('run')!} />;
    else if (parameters.get('page') === 'logs') page = <ExecutionLogsPage />;
    else if (parameters.get('page') === 'files') page = <FilesPage />;
    else if (parameters.get('page') === 'schedules') page = <SchedulesPage />;
    else if (parameters.get('page') === 'password') page = <PasswordPage />;
    else if (parameters.get('page') === 'reset') page = <ResetPasswordPage />;
    else if (parameters.get('page') === 'users')
      page = session.roles.includes('pipeline.admin') ? <UsersPage /> : <>
        <PageHeader page="Accounts" />
        <main role="alert">Administrator privileges are required to manage accounts.</main>
      </>;
    else if (parameters.get('page') === 'audit')
      page = session.roles.includes('pipeline.admin') ? <AuditLogPage /> : <>
        <PageHeader page="Audit log" />
        <main role="alert">Administrator privileges are required to view the audit log.</main>
      </>;
    else if (parameters.get('page') === 'designer' || parameters.has('pipeline'))
      page = <Suspense fallback={<Loading label="Loading designer…" />}><Designer pipelineId={parameters.get('pipeline') ?? undefined} /></Suspense>;
    else if (parameters.get('page') === 'pipelines') page = <>
      <PipelinesPage onOpenDesigner={openDesigner} />
      {openError && <Toaster><Toast key={`error:${openError}`} variant="destructive">{openError}</Toast></Toaster>}
      {opening && <Loading label="Loading designer…" />}
    </>;
    else page = <HomePage />;
  }

  async function signOut() {
    await api.logout();
    setSession({ authenticated: false, email: null, roles: [] });
  }
  return <SessionProvider value={{ session, signOut: () => void signOut() }}>{page}</SessionProvider>;
}
