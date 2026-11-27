---
name: Pipeline Builder
description: An operational workspace with route-atlas wayfinding.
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

## Overview

**Creative North Star: "Connected, legible work"**

Route Atlas borrows from public-transit diagrams for its connected lines, stops, transfer mark, warm map paper, deep teal ink, ochre highlight, and coral terminal. The signature move is a restrained route line with stops: it marks pipeline stages, the active navigation point, and run progress. These marks clarify relationships and state rather than decorate empty space.

The surrounding interface stays familiar: a compact application navigation, standard buttons and fields, and scannable tables. Atkinson Hyperlegible carries the labels and operational details; soft surfaces, clear contrast, visible focus, and reduced-motion support keep the route cues secondary to the work.

**Key Characteristics:**
- Route lines and stops used as wayfinding and progress cues.
- Warm paper, deep teal ink, teal routes, ochre selection, and coral for terminal or failure states.
- Familiar controls with restrained surfaces, limited shadows, and responsive layouts.

## Colors

The palette pairs muted teal ink and warm paper with a clear route teal; ochre and coral identify route stops and operational states.

### Primary
- **Route Teal** (`#087E83`): Primary actions and the connecting segments in pipeline and run routes.
- **Deep Route Teal** (`#075F64`): Hover treatment for primary actions and links.

### Secondary
- **Ochre** (`#D2A83E`): Active navigation and transfer stops.

### Tertiary
- **Route Coral** (`#D75B43`): Pipeline terminal markers and failed-run route marks.

### Neutral
- **Ink Teal** (`#18363A`): Main text and the dark navigation rail.
- **Map Paper** (`#F1F4EE`): Application background.
- **Surface** (`#FAFBF7`) and **Paper White** (`#FFFFFF`): Raised content and form-control surfaces.
- **Muted Text** (`#526A66`): Supporting descriptions and secondary labels.
- **Border** (`#BDCBC2`): Table, panel, and control outlines.
- **Failure Text** (`#8C3428`): Failure and field-error copy.
- **Success Text** (`#145B4C`) on **Success Surface** (`#E8F2EA`): Successful run results.
- **Pending Text** (`#415B5C`) on **Pending Surface** (`#EDF2EE`): Queued, running, or cancelled results.
- **Failure Surface** (`#F8E9E4`): Failed-run result background.

## Typography

**Display Font:** Atkinson Hyperlegible (with `ui-sans-serif, system-ui, sans-serif` fallback)  
**Body Font:** Atkinson Hyperlegible (with `ui-sans-serif, system-ui, sans-serif` fallback)  
**Label/Mono Font:** Atkinson Hyperlegible for labels; the CSS monospace stack is reserved for text areas and code.

**Character:** Self-hosted regular and bold faces make dense operational text distinct and readable. Tabular numerals keep revisions, counts, and timestamps aligned.

### Hierarchy
- **Headline** (700, `1.15rem`, line-height `1.5`): The Pipeline Builder wordmark in the navigation rail.
- **Title** (400, `1.45rem`): Screen headings.
- **Body** (400, browser-default size, line-height `1.5`): Main copy and table content; no explicit body font size is set in the stylesheet.
- **Label** (600, `0.9rem`): Form labels.
- **Table label** (700, `0.82rem`): Compact table headings.

## Layout

At desktop widths, a fixed 228px left rail anchors the workspace while the main content uses the remaining width. At `1000px` and below, the rail becomes a top navigation and the designer and schedule columns stack. At `680px` and below, pipeline, schedule, and run tables become labeled cards; at `520px`, pagination centers and wraps. The pipeline and history screens use roomy horizontal tables at desktop sizes and compact, clearly grouped cards on mobile. Keep familiar table, toolbar, and form patterns; the route marks supply the distinctive density cue.

## Elevation & Depth

Depth is mostly tonal: warm surfaces sit against the map-paper background, with borders defining panels and tables. Shadows are soft and limited to raised toolbars and panels (`0 2px 8px #18363a0b` / `#18363a0a`) or transient notices (`0 5px 18px #18363a1f`).

### Shadow Vocabulary
- **Toolbar / panel lift** (`0 2px 8px #18363a0b`; panels use `#18363a0a`): Subtle separation from the page.
- **Transient notice** (`0 5px 18px #18363a1f`): Toast separation while visible.

## Shapes

The interface uses small, functional corner radii: fields are gently rounded (`4px`), controls and route-navigation links use `5px`, and tables and panels use `6px`. Toolbars use a slightly softer `7px` radius. Thin muted borders define containers; route stops remain circular. Focus is explicit: a `3px` ochre outline with a `3px` offset.

## Components

Controls stay familiar and direct; route geometry is reserved for navigation, pipeline stages, and run progress.

### Buttons
- **Shape:** Compact, gently rounded action controls (`5px`); common actions have a `44px` minimum height.
- **Primary:** Route Teal with white text, bold label, and `9px 14px` padding.
- **Secondary:** Warm surface, ink text, and a muted border; used for utility actions.
- **Hover / Focus:** Primary actions deepen to `#075F64`; keyboard focus uses the visible ochre outline. Transitions are short and subdued.
- **Disabled:** Retain readable text and a muted surface; use the not-allowed cursor without fading the control.

### Inputs / Fields
- **Style:** White background, ink text, muted border, `4px` radius, and `0.5rem 0.65rem` padding. Selects use the same field treatment.
- **Focus:** Route Teal border with a translucent teal outline; keyboard focus remains visible.
- **Disabled:** Muted surface and text with the native control still legible.

### Navigation
- **Style:** A fixed deep-teal rail with familiar text links and stop markers; the active destination is an ochre rounded rectangle with ink text.
- **Hover / Active:** Hover uses a darker teal surface; active navigation uses ochre and an inset route-stop marker.
- **Responsive:** At `1000px` and below, the rail becomes a sticky top navigation with three evenly spaced links.

### Pipeline Route Marker
- A short horizontal route line connects three circular stops beside each pipeline name. The middle transfer stop is larger and ochre; the endpoint is coral. It is a compact map cue, not a replacement for the pipeline label.

### Run Result
- The result surface combines a three-stop progress route with a familiar status badge and supporting copy. Teal shows progress or success, coral identifies failure, and muted green-grey identifies pending or cancelled states. The status remains understandable from text and badge as well as color.

## Do's and Don'ts

### Do:
- **Do** use Route Teal for primary actions and route segments.
- **Do** use ochre for the active destination and transfer stop.
- **Do** keep labels and standard controls familiar, with visible keyboard focus and reduced-motion behavior.
- **Do** preserve the desktop rail and mobile top-navigation/card adaptations at their observed breakpoints.

### Don't:
- **Don't** use route lines as general-purpose decoration; keep them tied to navigation, pipeline stages, or run progress.
- **Don't** use coral as a general accent; reserve it for terminal markers and failure states.
- **Don't** replace familiar navigation or controls with transit-specific interaction patterns.
