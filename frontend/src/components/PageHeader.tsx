import { useEffect, useState } from 'react';
import { CalendarClock, ClipboardList, History, House, KeyRound, LogOut, Moon, PanelLeftClose, PanelLeftOpen, Sun, UsersRound, Workflow } from 'lucide-react';
import { useSession } from '../auth/SessionContext';

const links = [
  { label: 'Home', href: '/', page: 'Home', icon: House },
  { label: 'Pipelines', href: '/?page=pipelines', page: 'Pipelines', icon: Workflow },
  { label: 'Schedules', href: '/?page=schedules', page: 'Schedules', icon: CalendarClock },
  { label: 'Run history', href: '/?page=logs', page: 'Execution logs', icon: History },
];
const themeKey = 'pipeline-builder-theme';
type Theme = 'light' | 'dark';

export function PageHeader({ page }: { page: string }) {
  const { session, signOut } = useSession();
  const [sidebarCollapsed, setSidebarCollapsed] = useState(() => localStorage.getItem('sidebar-collapsed') === 'true');
  const [theme, setTheme] = useState<Theme>(() => {
    const saved = localStorage.getItem(themeKey);
    return saved === 'dark' || saved === 'light' ? saved : window.matchMedia?.('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
  });
  useEffect(() => {
    document.documentElement.dataset.theme = theme;
    localStorage.setItem(themeKey, theme);
  }, [theme]);
  function toggleSidebar() {
    const collapsed = !sidebarCollapsed;
    setSidebarCollapsed(collapsed);
    localStorage.setItem('sidebar-collapsed', String(collapsed));
  }
  const activePage = page === 'Designer' ? 'Pipelines' : page;
  const linksForUser = session.roles.includes('pipeline.admin')
     ? [...links, { label: 'Accounts', href: '/?page=users', page: 'Accounts', icon: UsersRound },
       { label: 'Audit log', href: '/?page=audit', page: 'Audit log', icon: ClipboardList }]
    : links;
  const crumbs = page === 'Home' ? ['Home']
    : page === 'Pipelines' ? ['Home', page]
      : page === 'Designer' ? ['Home', 'Pipelines', page]
        : page === 'Execution' ? ['Home', 'Run history', page]
          : page === 'Execution logs' ? ['Home', 'Run history']
            : ['Home', page];
  const crumbLinks: Record<string, string> = {
    Home: '/', Pipelines: '/?page=pipelines', Schedules: '/?page=schedules',
    'Run history': '/?page=logs', Accounts: '/?page=users',
    'Audit log': '/?page=audit',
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
      <button className="account-action" type="button" onClick={() => setTheme(value => value === 'dark' ? 'light' : 'dark')}
        aria-label={`Switch to ${theme === 'dark' ? 'light' : 'dark'} mode`} title={`Switch to ${theme === 'dark' ? 'light' : 'dark'} mode`}>
        {theme === 'dark' ? <Sun aria-hidden="true" /> : <Moon aria-hidden="true" />}
      </button>
      <a className="account-action" href="/?page=password" aria-label="Change password" title="Change password"><KeyRound aria-hidden="true" /></a>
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
