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

<!-- impeccable:design-map -->
Name: Pipeline Builder
Colors: primary: route-teal #087E83; secondary: ochre #D2A83E; tertiary: coral #D75B43; neutral: ink-teal #18363A; primary: route-teal-deep #075F64; secondary: success-text #145B4C (+10 more in the sidecar)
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
- Do preserve the desktop rail and mobile top-navigation/card adaptations at their observed breakpoints.
Full: .impeccable/design-full.md (read a section when you need its detail)
