---
name: Pipeline Builder
description: An operational workspace with route-atlas wayfinding and a user-selectable dark theme.
colors:
  ink-teal: "#18363A"
  map-paper: "#F1F4EE"
  surface: "#FAFBF7"
  paper-white: "#FFFFFF"
  route-teal: "#087E83"
  route-teal-deep: "#075F64"
  ochre: "#D2A83E"
  coral: "#D75B43"
  muted-text: "#526A66"
  failure-text: "#8C3428"
  border: "#BDCBC2"
  success-text: "#145B4C"
  success-surface: "#E8F2EA"
  failure-surface: "#F8E9E4"
  pending-text: "#415B5C"
  pending-surface: "#EDF2EE"
  dark-background: "#101817"
  dark-surface: "#192623"
  dark-raised: "#22332E"
  dark-text: "#E5EEE9"
  dark-muted-text: "#B9CBC3"
  dark-border: "#304641"
typography:
  body:
    fontFamily: "Atkinson Hyperlegible, ui-sans-serif, system-ui, sans-serif"
    fontWeight: 400
    lineHeight: 1.5
  headline:
    fontFamily: "Atkinson Hyperlegible, ui-sans-serif, system-ui, sans-serif"
    fontSize: "1.15rem"
    fontWeight: 700
    lineHeight: 1.5
  title:
    fontFamily: "Atkinson Hyperlegible, ui-sans-serif, system-ui, sans-serif"
    fontSize: "1.45rem"
    fontWeight: 400
  label:
    fontFamily: "Atkinson Hyperlegible, ui-sans-serif, system-ui, sans-serif"
    fontSize: "0.9rem"
    fontWeight: 600
  table-label:
    fontFamily: "Atkinson Hyperlegible, ui-sans-serif, system-ui, sans-serif"
    fontSize: "0.82rem"
    fontWeight: 700
rounded:
  field: "4px"
  action: "5px"
  container: "6px"
  toolbar: "7px"
components:
  button-primary:
    backgroundColor: "{colors.route-teal}"
    textColor: "{colors.paper-white}"
    rounded: "{rounded.action}"
    padding: "9px 14px"
  button-secondary:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.ink-teal}"
    rounded: "{rounded.action}"
    padding: "9px 14px"
  field:
    backgroundColor: "{colors.paper-white}"
    textColor: "{colors.ink-teal}"
    rounded: "{rounded.field}"
    padding: "0.5rem 0.65rem"
  navigation-active:
    backgroundColor: "{colors.ochre}"
    textColor: "{colors.ink-teal}"
    rounded: "{rounded.action}"
---

# Design System: Pipeline Builder

<!-- impeccable:design-map -->
Name: Pipeline Builder
Colors: primary: route-teal #087E83; secondary: ochre #D2A83E; tertiary: coral #D75B43; neutral: ink-teal #18363A; primary: route-teal-deep #075F64 (+17 more in the sidecar)
Fonts: Atkinson Hyperlegible (body, headline, title, label, table-label)
Radius: field 4px, action 5px, container 6px, toolbar 7px
North Star: "Connected, legible work"
Elevation:
- Toolbar / panel lift: 0 2px 8px #18363a0b
- Transient notice: 0 5px 18px #18363a1f
Don't:
- Don't use route lines as general-purpose decoration; keep them tied to navigation, pipeline stages, or run progress.
- Don't use coral as a general accent; reserve it for terminal markers and failure states.
- Don't replace familiar navigation or controls with transit-specific interaction patterns.
Do:
- Do use Route Teal for primary actions and route segments.
- Do use ochre for the active destination and transfer stop.
- Do keep labels and standard controls familiar, with visible keyboard focus and reduced-motion behavior.
- Do preserve the collapsible desktop rail, compact mobile navigation, and responsive table adaptations.
Full: .impeccable/design-full.md (read a section when you need its detail)

## Overview

**Creative North Star: "Connected, legible work"**

Route Atlas borrows transit-map logic—connected lines, stops, and transfer marks—to make pipelines, navigation, and run progress easier to scan. Warm map paper and deep teal ink establish a calm operational canvas; route teal carries primary actions and connections, ochre marks selection, and coral is reserved for terminal or failure states.

The visual metaphor supports familiar application controls rather than replacing them. Tables, forms, tabs, and clear text labels remain recognizable. The interface also supports a persistent user-selected dark theme, which carries the same teal-green character into darker surfaces.

**Key Characteristics:**
- Route lines and stops explain pipeline stages, navigation, and run progress.
- Warm, softly layered light surfaces have a coordinated deep-green dark theme.
- Familiar controls, strong text contrast, visible keyboard focus, and reduced-motion support.

## Colors

The palette uses green-leaning teal and warm paper as its foundation, with ochre and coral reserved for distinct wayfinding and state roles.

### Primary
- **Route Teal** (`#087E83`): Primary actions, links, pipeline connections, and successful run progress.
- **Deep Route Teal** (`#075F64`): Hover and emphasis color for actions and links.

### Secondary
- **Ochre** (`#D2A83E`): Active navigation, transfer stops, and keyboard focus.

### Tertiary
- **Route Coral** (`#D75B43`): Pipeline terminal marker and failed-run progress.
- **Failure Text** (`#8C3428`): Failure and field-error copy.

### Neutral
- **Ink Teal** (`#18363A`): Main light-theme text and application navigation.
- **Map Paper** (`#F1F4EE`): Light-theme page background.
- **Warm Surface** (`#FAFBF7`) and **Paper White** (`#FFFFFF`): Panels, cards, and controls.
- **Muted Text** (`#526A66`) and **Muted Border** (`#BDCBC2`): Supporting copy and structural outlines.
- **Success Text** (`#145B4C`) on **Success Surface** (`#E8F2EA`): Successful run details.
- **Pending Text** (`#415B5C`) on **Pending Surface** (`#EDF2EE`): Queued, running, or cancelled states.
- **Failure Surface** (`#F8E9E4`): Failed-run result background.
- **Dark Background** (`#101817`), **Dark Surface** (`#192623`), and **Dark Raised** (`#22332E`): User-selected dark-theme page, panel, and raised-control surfaces.
- **Dark Text** (`#E5EEE9`), **Dark Muted Text** (`#B9CBC3`), and **Dark Border** (`#304641`): Dark-theme copy and outlines.

### Named Rules
**The State-Color Rule.** Color communicates route, selection, success, or failure; never make color the only carrier of status.

## Typography

**Display Font:** Atkinson Hyperlegible (with `ui-sans-serif, system-ui, sans-serif` fallback)

**Body Font:** Atkinson Hyperlegible (with `ui-sans-serif, system-ui, sans-serif` fallback)

**Label/Mono Font:** Atkinson Hyperlegible for labels; a system monospace stack for code and JSON.

**Character:** Self-hosted regular and bold faces make operational details distinct. Tabular numerals align counts, revisions, and timestamps.

### Hierarchy
- **Display:** Bold, responsive `clamp(2.7rem, 5vw, 4.45rem)` on the login introduction.
- **Headline:** Bold (`700`, `1.15rem`) for the navigation wordmark.
- **Title:** Regular (`400`, `1.45rem`) for screen headings; the main page heading is bold (`1.75rem`).
- **Body:** Regular (`400`, line-height `1.5`); supporting copy is often capped at `65ch`.
- **Label:** Semibold (`600`, `0.9rem`) for form labels.
- **Table label:** Bold (`700`, `0.82rem`) for compact table headings.

## Layout

The app uses a fixed top bar and collapsible left rail. The rail is `228px` when expanded and `72px` when collapsed; below `1000px` it defaults to the compact width and can expand. Main content begins below the top bar and breadcrumb row, with fluid side padding.

At `1000px` and below, designer and schedule columns stack. At `680px` and below, pipeline, schedule, run, and user tables become labeled cards; the navigation rail can collapse completely. At `520px`, pagination centers and wraps. File-management panels also tighten at `640px`. Preserve content-specific responsive behavior rather than forcing one breakpoint pattern onto every surface.

The designer uses a resizable properties pane beside the canvas on wider screens. The pane can collapse, and its contents scroll independently rather than stretching the workspace.

## Elevation & Depth

Depth is primarily tonal: surfaces contrast with the page background, while thin borders define panels and tables. Shadows are soft and limited to toolbars, panels, login cards, and transient notices. The dark theme changes surface and border values while retaining the same layered structure.

### Shadow Vocabulary
- **Toolbar / panel lift** (`0 2px 8px #18363a0b`; panels use `#18363a0a`): Subtle separation from the page.
- **Transient notice** (`0 5px 18px #18363a1f`): Toast separation while visible.
- **Authentication panels** (`0 18px 55px #18363a12`): Larger, diffuse lift for login surfaces.

### Named Rules
**The Restrained Lift Rule.** Keep everyday panels nearly flat; reserve deeper shadows for focused entry surfaces and transient notices.

## Shapes

The interface uses compact functional radii: fields (`4px`), actions (`5px`), containers (`6px`), and toolbars (`7px`). Login cards use softer `8px`–`10px` corners. Thin muted borders establish boundaries; route stops are circular. Run-detail overview uses a square surface with a colored inset status bar.

## Components

Controls stay familiar and direct; route geometry is reserved for navigation, pipeline stages, and run progress.

### Buttons
- **Shape:** Compact, gently rounded (`5px`); primary actions are at least `44px` tall.
- **Primary:** Route Teal with white text, semibold or bold label, and `9px 14px` padding.
- **Secondary:** Warm surface, ink text, and a muted border for utility actions.
- **Hover / Focus:** Primary actions deepen to `#075F64`; keyboard focus uses a visible `3px` ochre outline with `3px` offset.
- **Disabled:** Retain readable text and a muted surface; use the not-allowed cursor without fading the control.

### Chips
- **Style:** Compact status badges use a tinted surface and readable text; run-status badges are fully rounded.
- **State:** Success, failure, and pending states use distinct text and background colors as well as labels.

### Cards / Containers
- **Corner Style:** Usually `6px`; login panels use `8px`–`10px`.
- **Background:** Warm surface in light theme; dark-green surface in dark theme.
- **Shadow Strategy:** Mostly flat with muted outlines; see Elevation & Depth.
- **Border:** Thin muted outline; status panels may use a colored inset top edge instead.
- **Internal Padding:** Commonly `14px`–`20px`; denser mobile panels reduce padding.

### Inputs / Fields
- **Style:** White light-theme background, ink text, muted border, `4px` radius, and `0.5rem 0.65rem` padding.
- **Focus:** Route Teal border with a translucent teal outline; keyboard focus remains visible.
- **Error / Disabled:** Failure text and restrained error surface; disabled controls remain legible in both themes.

### Navigation
- **Style:** Deep-teal collapsible rail with familiar links and route-stop markers; the active destination uses ochre in light theme.
- **Hover / Active:** Hover uses a darker teal surface; active navigation uses ochre and an inset route-stop marker. Dark theme uses a dark green rail and teal active state.
- **Responsive:** Rail compacts below `1000px` and can collapse to a hidden drawer on small screens.

### Pipeline Route Marker
A short horizontal line connects three circular stops beside a pipeline name. The center transfer stop is larger and ochre; the endpoint is coral. It is a compact map cue, not a replacement for the pipeline label.

### Run Result
A result surface combines route progress, a text status badge, and supporting detail. Teal shows progress or success, coral identifies failure, and muted green-grey identifies pending or cancelled states. Text and badge keep status understandable without color.

### Authentication Surfaces
The sign-in view pairs a large, responsive product introduction and compact pipeline preview with a focused access panel. Smaller screens stack these sections; the rest of the authentication pages use centered, restrained form cards.

### Loading and Dialogs
A full-viewport loading scrim centers a bordered status panel with a spinning route-colored indicator. Confirmation and Blockly dialogs use a constrained width and scroll within the viewport. Loading, dialog, and designer transitions honor reduced-motion preferences.

## Do's and Don'ts

### Do:
- **Do** use Route Teal for primary actions and route segments.
- **Do** use ochre for the active destination and transfer stop in the light theme.
- **Do** keep labels and standard controls familiar, with visible keyboard focus and reduced-motion behavior.
- **Do** preserve both themes and their semantic state colors.
- **Do** preserve the collapsible rail and mobile card adaptations at their observed breakpoints.

### Don't:
- **Don't** use route lines as general-purpose decoration; keep them tied to navigation, pipeline stages, or run progress.
- **Don't** use coral as a general accent; reserve it for terminal markers and failure states.
- **Don't** replace familiar navigation or controls with transit-specific interaction patterns.
- **Don't** communicate operational state through color alone.
