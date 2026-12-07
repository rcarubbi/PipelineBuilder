import { useState } from 'react';
import { CalendarClock, ClipboardList, Files, History, House, KeyRound, LogOut, PanelLeftClose, PanelLeftOpen, UsersRound, Workflow } from 'lucide-react';
import { useSession } from '../auth/SessionContext';
import { ThemeToggle } from './ThemeToggle';

const links = [
  { label: 'Home', href: '/', page: 'Home', icon: House },
  { label: 'Pipelines', href: '/pipelines', page: 'Pipelines', icon: Workflow },
  { label: 'Schedules', href: '/schedules', page: 'Schedules', icon: CalendarClock },
  { label: 'Run history', href: '/logs', page: 'Execution logs', icon: History },
  { label: 'Files', href: '/files', page: 'Files', icon: Files },
];

export function PageHeader({ page }: { page: string }) {
  const { session, signOut } = useSession();
  const [sidebarCollapsed, setSidebarCollapsed] = useState(() => localStorage.getItem('sidebar-collapsed') === 'true');
  function toggleSidebar() {
    const collapsed = !sidebarCollapsed;
    setSidebarCollapsed(collapsed);
    localStorage.setItem('sidebar-collapsed', String(collapsed));
  }
  const activePage = page === 'Designer' ? 'Pipelines' : page;
  const linksForUser = session.roles.includes('pipeline.admin')
      ? [...links, { label: 'Accounts', href: '/users', page: 'Accounts', icon: UsersRound },
         { label: 'Audit log', href: '/audit', page: 'Audit log', icon: ClipboardList },
         { label: 'Runner settings', href: '/runner-settings', page: 'Runner settings', icon: ClipboardList }]
    : links;
  const crumbs = page === 'Home' ? ['Home']
    : page === 'Pipelines' ? ['Home', page]
      : page === 'Designer' ? ['Home', 'Pipelines', page]
        : page === 'Execution' ? ['Home', 'Run history', page]
          : page === 'Execution logs' ? ['Home', 'Run history']
            : ['Home', page];
  const crumbLinks: Record<string, string> = {
    Home: '/', Pipelines: '/pipelines', Schedules: '/schedules',
    'Run history': '/logs', Accounts: '/users',
    'Audit log': '/audit', 'Runner settings': '/runner-settings',
  };
  return <>
  <header className="app-topbar">
    <button className="sidebar-toggle" type="button" onClick={toggleSidebar}
      aria-label={sidebarCollapsed ? 'Expand sidebar' : 'Collapse sidebar'} aria-controls="main-navigation"
      aria-expanded={!sidebarCollapsed}>
      {sidebarCollapsed ? <PanelLeftOpen aria-hidden="true" /> : <PanelLeftClose aria-hidden="true" />}
    </button>
    <a className="app-brand" href="/" aria-label="Pipeline Builder home">
      <span className="route-mark" aria-hidden="true"><i /><i /><i /></span>
      <span><h1>Pipeline Builder</h1></span>
    </a>
    {session.authenticated && <div className="account-menu">
      <span className="account-email" title={session.email ?? undefined}>{session.email}</span>
      <ThemeToggle className="account-action" />
      <a className="account-action" href="/password" aria-label="Change password" title="Change password"><KeyRound aria-hidden="true" /></a>
      <button className="account-action" type="button" onClick={signOut} aria-label="Sign out" title="Sign out"><LogOut aria-hidden="true" /></button>
    </div>}
  </header>
  <aside className={`app-rail${sidebarCollapsed ? ' is-collapsed' : ''}`}>
    <nav id="main-navigation" aria-label="Main navigation">
      {linksForUser.map(link => <a key={link.page} href={link.href} title={sidebarCollapsed ? link.label : undefined} className={`rail-link${activePage === link.page ? ' is-active' : ''}`}
        aria-current={activePage === link.page ? 'page' : undefined}>
        <span className="rail-stop" aria-hidden="true" /><link.icon className="rail-icon" aria-hidden="true" /><span className="rail-label">{link.label}</span>
      </a>)}
    </nav>
  </aside>
  <nav className="breadcrumbs" aria-label="Breadcrumb">
    <ol>{crumbs.map((crumb, index) => <li key={`${crumb}-${index}`}>
      {index < crumbs.length - 1
        ? <a href={crumbLinks[crumb]}>{crumb}</a>
        : <span aria-current="page">{crumb}</span>}
    </li>)}</ol>
  </nav>
  </>;
}
