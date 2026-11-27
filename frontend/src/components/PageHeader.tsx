const links = [
  { label: 'Pipelines', href: '/', page: 'Pipelines' },
  { label: 'Schedules', href: '?page=schedules', page: 'Schedules' },
  { label: 'Run history', href: '?page=logs', page: 'Execution logs' },
];

export function PageHeader({ page }: { page: string }) {
  const activePage = page === 'Designer' ? 'Pipelines' : page;
  return <header className="app-rail">
    <a className="app-brand" href="/" aria-label="Pipeline Builder home">
      <span className="route-mark" aria-hidden="true"><i /><i /><i /></span>
      <span><h1>Pipeline Builder</h1><span className="page-subtitle">{page}</span></span>
    </a>
    <nav aria-label="Main navigation">
      {links.map(link => <a key={link.page} href={link.href} className={`rail-link${activePage === link.page ? ' is-active' : ''}`}
        aria-current={activePage === link.page ? 'page' : undefined}>
        <span className="rail-stop" aria-hidden="true" />{link.label}
      </a>)}
    </nav>
  </header>;
}
