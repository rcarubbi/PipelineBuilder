# Issue tracker: GitHub

Issues and specs live in [rcarubbi/PipelineBuilder](https://github.com/rcarubbi/PipelineBuilder/issues).
Use `gh` with `--repo rcarubbi/PipelineBuilder` for issue operations.

- Publish: `gh issue create --title "..." --body-file <file>`.
- Fetch: `gh issue view <number> --json number,title,body,labels,comments`.
- Find: `gh issue list --state open`, with `--label` as needed.
- Label: `gh issue edit <number> --add-label "..."` or `--remove-label "..."`.
- Close: post the reason with `gh issue comment <number> --body "..."`, then run `gh issue close <number>`.
- Parent and blockers: use GitHub sub-issues and native issue dependencies.
  If unavailable, put `Part of #<parent>` and `Blocked by: #<number>` at the top of the child issue.
  A ticket is unblocked once all blockers are closed.

## Pull requests as a triage surface

**PRs as a request surface: no.** Set to `yes` to triage external PRs using the
same labels and states via `gh pr`. GitHub issues and PRs share a number space.

## Wayfinding

Use one issue labeled `wayfinder:map` and link tickets as sub-issues. Label
tickets `wayfinder:<type>` (`research`, `prototype`, `grilling`, or `task`).
Start with the first open, unassigned ticket in map order whose blockers are
closed. Assign it to yourself before work. On resolution, comment, close it,
and add a link and decision summary to the map.
