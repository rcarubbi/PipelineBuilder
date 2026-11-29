import { PageHeader } from '../components/PageHeader';

export function HomePage() {
  return <>
    <PageHeader page="Home" />
    <main>
      <div className="screen-heading"><h2>Home</h2><p>Build and operate your data workflows.</p></div>
      <section className="home-actions" aria-label="Workspace">
        <a href="/?page=pipelines"><strong>Pipelines</strong><span>Create, edit, and run workflows.</span></a>
        <a href="/?page=schedules"><strong>Schedules</strong><span>Manage automated runs.</span></a>
        <a href="/?page=logs"><strong>Run history</strong><span>Review recent executions.</span></a>
      </section>
    </main>
  </>;
}
