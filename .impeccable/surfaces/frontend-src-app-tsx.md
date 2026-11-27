---
version: 1
slug: "frontend-src-app-tsx"
primary_target: "frontend/src/App.tsx"
related_targets: ["frontend/src/Router.tsx","frontend/src/components/PageHeader.tsx","frontend/src/pages/PipelinesPage.tsx","frontend/src/pages/SchedulesPage.tsx","frontend/src/pages/ExecutionLogsPage.tsx","frontend/src/styles.css"]
---

# Pipeline Builder visual redesign

## Scope

Whole web application: pipeline list, designer, schedules, and run history. Mode: Operate. Audience: a mixed team building pipelines and monitoring their operation. Preserve the existing capabilities, API contracts, routes, and proof-of-concept limits.

## Direction contract

**THESIS:** Read the application as a route atlas for operational work, not four disconnected utility pages.

**OWN-WORLD:** Use public transit diagrams for their readable route lines, stops, transfer marks, and map palette. Use warm map stock, deep teal ink, teal routes, coral failures, and ochre highlights. Set interface text in self-hosted Atkinson Hyperlegible with tabular numerals. Route lines connect known pipeline stages in the designer; elsewhere they reinforce navigation and state without claiming unavailable pipeline details.

**STORY:** Users can find a pipeline, understand its latest state, edit or run it, and move to schedules or run history without losing context. Keep standard controls and labels; reveal advanced settings only where needed.

**FIRST VIEWPORT:** A compact left navigation names Pipelines, Schedules, and Run history. The pipeline list leads with a clear title and New pipeline action, followed by a scannable register of pipeline, revision, environment, schedules, and actions. Each row carries a small abstract input–transform–output route marker; warning colors remain reserved for actual warnings and failures.

**FORM:** Route Atlas, the top-ranked grounded candidate selected as IMPECCABLE’S PICK. Seed: `seed:c66b0107268f64ab`.

**FINISH:** unreviewed and undocumented is unfinished; this build ends with the finish review, the verdict, DESIGN.md, and every shipping raster carrying its provenance

## Constraints

Maintain keyboard and screen-reader access, reduced-motion behavior, responsive layouts, visible operational states, sensitive-value warnings, and all current API behavior. Do not add new product capabilities or dependencies for animation.
