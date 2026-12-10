import { lazy, Suspense, useEffect, useRef, useState, type ComponentType } from 'react';
import { Loading } from './components/Loading';
import { api } from './pipeline/api';
import { registerProviderPlugins } from './plugins/register';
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
import { ThemeToggle } from './components/ThemeToggle';
import { AuditLogPage } from './pages/AuditLogPage';
import { ActivateAccountPage } from './pages/ActivateAccountPage';
import type { PipelineTemplate } from './pipeline/templates';
import { FilesPage } from './pages/FilesPage';
import { RunnerSettingsPage } from './pages/RunnerSettingsPage';
import { useDesignerHistory } from './pipeline/useDesignerHistory';
import type { DesignerProps } from './App';

const Designer = lazy(() => import('./App').then(module => ({ default: module.App })));

export function Router() {
  const [opened, setOpened] = useState<{ component: ComponentType<DesignerProps>; pipeline?: SavedPipeline; pipelineId?: string; draft?: PipelineTemplate | null } | null>(null);
  const [opening, setOpening] = useState(false);
  const [openError, setOpenError] = useState('');
  const [session, setSession] = useState<Session | null>(null);
  const [sessionError, setSessionError] = useState('');
  const [providerPluginsLoaded, setProviderPluginsLoaded] = useState(false);
  const openingRef = useRef(false);
  const [path, setPath] = useState(location.pathname);
  const route = path.replace(/\/+$/, '') || '/';
  const [queryString, setQueryString] = useState(location.search);
  const parameters = new URLSearchParams(queryString);
  const pageRoutes: Record<string, string> = {
    '/': 'home', '/pipelines': 'pipelines', '/designer': 'designer', '/schedules': 'schedules',
    '/logs': 'logs', '/files': 'files', '/password': 'password', '/users': 'users',
    '/audit': 'audit', '/runner-settings': 'runner-settings', '/recovery': 'recovery', '/reset': 'reset', '/activate': 'activate',
  };
  const runPath = route.match(/^\/run\/([^/]+)$/);
  const currentPage = runPath || route === '/run'
    ? 'run'
    : route === '/files' && parameters.has('pipeline')
      ? 'pipeline-files'
      : pageRoutes[route];
  const runId = runPath ? decodeURIComponent(runPath[1]) : parameters.get('run');
  const isUnknownPath = currentPage === undefined;
  useEffect(() => {
    let active = true;
    api.session().then(result => { if (active) setSession(result); })
      .catch(error => { if (active) setSessionError(error instanceof Error ? error.message : 'Could not check sign-in status.'); });
    return () => { active = false; };
  }, []);
  useEffect(() => {
    if (!session?.authenticated || providerPluginsLoaded) return;
    let active = true;
    void registerProviderPlugins().catch(error => console.error('Could not load provider plugin frontends.', error))
      .finally(() => { if (active) setProviderPluginsLoaded(true); });
    return () => { active = false; };
  }, [session?.authenticated, providerPluginsLoaded]);
  const { leaveGuard, pushDesigner } = useDesignerHistory(() => {
    setPath(location.pathname);
    setQueryString(location.search);
    setOpened(null);
  });
  async function openDesigner(pipelineId?: string, draft?: PipelineTemplate | null) {
    if (openingRef.current) return;
    openingRef.current = true;
    setOpening(true); setOpenError('');
    try {
      const [module, pipeline] = await Promise.all([import('./App'), pipelineId ? api.load(pipelineId) : Promise.resolve(undefined)]);
      const url = pipelineId ? `/designer?pipeline=${encodeURIComponent(pipelineId)}` : '/designer';
      pushDesigner(url);
      setPath('/designer');
      setQueryString(pipelineId ? `?pipeline=${encodeURIComponent(pipelineId)}` : '');
      setOpened({ component: module.App, pipeline, pipelineId, draft });
    } catch (error) {
      setOpenError(error instanceof Error ? error.message : 'Could not open designer.');
    } finally { openingRef.current = false; setOpening(false); }
  }
  if (currentPage === 'activate') return <ActivateAccountPage />;
  if (currentPage === 'reset') return <ResetPasswordPage />;
  if (currentPage === 'run' && !runId) return <main role="alert">Run ID is required.</main>;
  if (!session) return sessionError
    ? <main className="auth-page">
        <ThemeToggle className="public-theme-toggle" />
        <section className="auth-card session-error" role="alert" aria-labelledby="session-error-title">
          <a className="login-brand" href="/" aria-label="Pipeline Builder home"><span className="login-brand-mark" aria-hidden="true">P</span> Pipeline Builder</a>
          <h1 id="session-error-title">Unable to connect</h1>
          <p>{sessionError}</p>
          <button type="button" className="action-button primary" onClick={() => window.location.reload()}>Retry</button>
        </section>
      </main>
    : <Loading label="Checking sign-in…" />;
  if (!session.authenticated) return isUnknownPath
    ? <LoginPage onLogin={setSession} />
    : currentPage === 'recovery'
    ? <RecoveryPage />
    : <LoginPage onLogin={setSession} />;
  if (!providerPluginsLoaded) return <Loading label="Loading provider plugins…" />;

  let page;
  if (isUnknownPath) {
    page = <>
      <PageHeader page="Page not found" />
      <main className="not-found-page">
        <span className="not-found-code" aria-hidden="true">404</span>
        <h2>Page not found</h2>
        <p>This address doesn’t lead to a page in Pipeline Builder.</p>
        <a className="action-button primary" href="/">Return home</a>
      </main>
    </>;
  } else if (opened) {
    const OpenedDesigner = opened.component;
    page = <OpenedDesigner pipelineId={opened.pipelineId} initialPipeline={opened.pipeline} initialDraft={opened.draft} leaveGuard={leaveGuard} />;
  } else {
    if (currentPage === 'run') page = <RunDetailsPage runId={runId!} />;
    else if (currentPage === 'logs') page = <ExecutionLogsPage />;
    else if (currentPage === 'files' || currentPage === 'pipeline-files') page = <FilesPage />;
    else if (currentPage === 'schedules') page = <SchedulesPage />;
    else if (currentPage === 'password') page = <PasswordPage />;
    else if (currentPage === 'users')
      page = session.roles.includes('pipeline.admin') ? <UsersPage /> : <>
        <PageHeader page="Accounts" />
        <main role="alert">Administrator privileges are required to manage accounts.</main>
      </>;
    else if (currentPage === 'audit')
      page = session.roles.includes('pipeline.admin') ? <AuditLogPage /> : <>
        <PageHeader page="Audit log" />
        <main role="alert">Administrator privileges are required to view the audit log.</main>
      </>;
    else if (currentPage === 'runner-settings')
      page = session.roles.includes('pipeline.admin') ? <RunnerSettingsPage /> : <>
        <PageHeader page="Runner settings" />
        <main role="alert">Administrator privileges are required to change runner settings.</main>
      </>;
    else if (currentPage === 'designer')
      page = <Suspense fallback={<Loading label="Loading designer…" />}><Designer key={queryString} pipelineId={parameters.get('pipeline') ?? undefined} leaveGuard={leaveGuard} /></Suspense>;
    else if (currentPage === 'pipelines') page = <>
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
