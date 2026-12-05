# Form control layout standard

Status: adopted for development in Phase C6 (decision C-52). It extends the ADR-PB-014 design validation standard and changes no color, token or theme rule. Sizes and type scale updated by the application-wide UI consistency standard (`docs/ui/UI_CONSISTENCY_STANDARD.md`, 2026-10-30), which made the approved My Records / Advanced Search styling the default for every screen.

Every labelled control in EnterpriseForms is built from the shared components in `src/frontend/packages/ui` (`TextInput`, `TextArea`, `Select`, `SearchableSelect`, `Checkbox`, `CheckboxGroup`, `RadioGroup`, `ToggleButtonGroup`, `Switch`, and `FieldShell` for anything else); fields that share a row sit in a `FieldRow`. **Do not hand-write label, help or error markup in a feature, and do not style a native control.** A feature that needs a new kind of control wraps it in `FieldShell`; a shared component that lacks something a screen needs is extended (never forked or overridden on the page). Lint enforces this (§8).

## 1. The order

Top to bottom, always:

1. **Label**, with the required marker (`*`, decorative, plus "(required)" for screen readers) after the text.
2. **The control**, and any buttons that belong to it, in one row.
3. **Help text**, then a **status note** (for example "Encrypted for privacy").
4. **The validation message.**

Help text is never placed between the label and the control. There is no per-screen order and no provider that changes it. `FieldLayoutProvider` remains only as a no-op so older wrappers compile; remove it when touching a screen.

## 2. Association and announcement

* The label is a real `<label for>` for the control; a group of checkboxes uses `<fieldset>` with `<legend>`.
* Help, note and error are tied to the control with `aria-describedby`, in that order.
* An error also sets `aria-invalid` and is announced when it appears (`role="alert"`).
* The visible label text is the accessible name; icons are decorative.

## 3. Sizes and spacing

The values are design tokens (`packages/design-tokens/src/tokens.css`), exposed as Tailwind utilities by `apps/web/src/app/styles.css`. Use the utilities, never raw pixel values or copies of the classes.

| Token / utility | Value | Used by |
|---|---|---|
| `--ui-control-height` / `min-h-control` | 2.5rem (40 px) | text inputs, selects, medium buttons, choice rows |
| `--ui-control-height-compact` / `min-h-control-compact` | 2.25rem (36 px) | small buttons (table rows, dense toolbars) |
| `--ui-control-radius` / `rounded-control` | 0.5rem (8 px) | inputs, selects, buttons, menus, tables, status messages |
| `--ui-panel-radius` / `rounded-panel` | 0.75rem (12 px) | cards, dialogs, panels, form sections |
| `--ui-text-control` / `text-control` | 0.875rem (14 px) | control values, button and menu labels |
| `--ui-text-label` / `text-label` | 0.8125rem (13 px), medium | field labels, legends, checkbox and radio labels, table headers |
| `--ui-text-help` / `text-help` | 0.75rem (12 px) | help text, notes, validation messages |
| `--ui-danger-text` / `text-danger` | #991b1b | errors, required marker, destructive buttons |

* Text inputs, selects and medium buttons share one height (`min-h-control`). A small button (`size="sm"`) is for table rows and dense toolbars, **not** next to a field. Icon-only buttons use `IconButton` (40 px, or 32 px with `size="sm"`).
* Label to control: `gap-1.5`. Control to its supporting text: `gap-1`. Help and notes are muted `text-help`; errors are `text-help` medium in `text-danger`. A hand-written legend, help or error uses the exported `legendClass`, `helpTextClass` and `errorTextClass`; a required marker is `RequiredMarker`.
* Cards have 20 px padding (`p-5`), 16 px between their parts (`gap-4`) and a 16 px semibold title.
* Fields in one row share a grid with `items-start`, so labels and controls line up on one baseline each: use `FieldRow` (§4B). Never use `items-end` to align a field with a button: a help text or error would push the button.
* No arbitrary margins, negative offsets or absolute positioning to compensate for misalignment.
* All sizes are rem-based, so the user's text-size preference (`--ui-font-scale`) and browser zoom scale them. 40 px exceeds the WCAG 2.2 AA target size (2.5.8, 24 px).

## 4. Buttons that belong to a control

Use the `actions` slot of `FieldShell` / `TextInput` / `Select` (for example Search and Clear next to a search box, "Add option" next to "New option", "New list" next to "Option list").

* The control and its buttons are one row, top-aligned at control height.
* On a narrow screen the buttons wrap **below the control, inside the field**, before the help text.
* Help and the error always sit below the whole group, so a message appearing never moves the buttons.

Action buttons use the shared icon convention (`Button icon={ActionIcons.…}`, icon left, text right; see `packages/ui/src/actionIcons.ts`). Cancel, Yes/No and informational controls get no icon.

## 4A. Repeatable condition groups (Phase C7 Advanced Search)

Advanced Search (`apps/web/src/features/search`) is the reference pattern for repeatable groups of controls:

* Each group is a `fieldset` whose `legend` names it ("Condition 2"), so every group's controls share short labels (Field, Condition, Value) and stay unambiguous for assistive technology.
* Within a group, the two selectors share one `items-start` two-column grid (`sm:grid-cols-2`) and the value control sits beneath them at full width. A range uses the same two-column grid (From | To) directly beneath, so its inputs align with the selectors above.
* A group's Remove button (ghost, `size="sm"`, delete icon, accessible name "Remove condition N") sits below the group's controls, never beside a field.
* The group actions (Add condition, then the primary Search records) form one row below the last group, with the shared icons; a limit message sits beneath that row.
* Disabled states keep the full layout and say why (for example "Not available yet") instead of hiding controls.
* Controls are enabled only where they work (Phase C7 M2): Field and Condition come from the server's approved capabilities and can be used to compose conditions, while the action that cannot run yet (Search records) stays disabled with the reason beside it.

## 4B. FieldRow and ToggleButtonGroup (2026-12-04)

* **`FieldRow`** is the standard row of fields: `grid items-start gap-4`, one column on a phone, `columns` 2 or 3 from `sm` (4 means two from `sm` and four from `lg`). A field with help text or an error below it never lifts or lowers its neighbours' controls. A button that belongs to a field goes in that field's `actions` slot, not in the row.
* **`ToggleButtonGroup`** is a single choice among a few short options shown as buttons (for example Phone | Tablet | Desktop). It is a `fieldset` whose `legend` uses the field label style and the label-to-control spacing, so in a `FieldRow` its buttons line up with a neighbouring `Select` or `TextInput`. The buttons are medium (control height), the chosen one is primary with `aria-pressed="true"`, each is a native button in the tab order, and spacing is logical so it mirrors right to left. Optional help text sits below; `hideLegend` keeps the legend for assistive technology only (for example in a card header), `stretch` shares the width equally (a pane switch on a phone), and `disabled` disables the whole group.
* **`Select`** accepts `id`, `onOpenChange` (for example to mark a required choice as visited once the list closes) and `className`; the closed control carries the selected option's `lang`/`dir`, so a native language name is marked in its own language. **`TextInput`/`TextArea`** accept `id` and keep a caller's `aria-describedby` (for example the source text a translation translates) before the help, note and error.

## 5. When to validate

* Do not show an error while someone is still typing a partial value. Validate on submit (Enter or the button), on leaving the field for rules that need a complete value, or on the server's answer.
* Editing a field clears its client-side error.

## 6. Responsive behavior

Layouts must work from 320 px (400 % zoom of a 1280 px window) and at 640 px (200 %) with no horizontal page scroll. Inputs keep a usable minimum width; wrapped buttons stay with their field.

## 7. How it is tested

`src/frontend/e2e/form-control-layout.spec.ts` measures the real browser (the My Records filters are checked as the C7 approved two-column rows Form | Status and Sort by | Rows per page; `advanced-field-search.spec.ts` checks the condition groups): label above control, help and error below, Search and Clear on the input's row and height, filter labels and controls aligned, an error that does not move adjacent buttons, 320 px and 640 px, and the same order in the designer's Add field dialog. Assertions use tolerances (2 px), not pixel baselines. `FormRenderer.test.tsx` checks the order and `aria-describedby` for record entry.

`form-control-layout.spec.ts` also checks the translations page (PG-036): Source language, Translate into and Show share a top within 2 px with their carets inside the triggers, and Preview language and the Preview width buttons share a top. `packages/ui/src/ToggleButtonGroup.test.tsx` covers `ToggleButtonGroup`, `FieldRow` and the `Select`/`TextInput` extensions.

New feature screens must use the shared components; a screen that does not is a defect to fix in the component, not on the screen.

## 8. Enforcement

`src/frontend/eslint.config.js` fails `npm run lint` in `apps/web/src/**`, `apps/platform-console/src/**`, `packages/form-renderer/src/**` and `packages/form-designer/src/**` (tests excluded; the development-only gallery is excluded) for:

* a JSX `<select>` or `<textarea>`: use `Select` / `SearchableSelect` / `TextArea`;
* a JSX `<input>` whose `type` is not `checkbox`, `radio`, `file` or `hidden`: use `TextInput` (or `FieldShell`); a visually hidden file input behind a shared button is allowed;
* a `className` string or template literal containing `items-end`: use `FieldRow` (`items-start`) and the `actions` slot; headings and toolbars use `items-start` or `items-center`;
* importing `inputClass` or `controlSurfaceClass` from `@enterpriseforms/ui` (they are internal to the shared components).

A genuine exception carries `// eslint-disable-next-line no-restricted-syntax -- <reason>` (for example the end-aligned note above a button in a table actions cell on the retention page, and the designer canvas's in-place heading rename input). Lint cannot see visual consistency: affected pages are also inspected in the running application before UI work is declared complete.
