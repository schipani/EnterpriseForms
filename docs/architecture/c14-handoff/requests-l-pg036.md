# Requests from lane L-PG036 (Phase C14)

Branch `c14/lane-pg036`. Each request names the owner, the exact change and why. Nothing below has been done by L-PG036 except
where "Done by L-PG036" is stated (listed for the orchestrator's merge).

## R-PG036-1 — L-I18N: register the PG-036 route (`apps/web/src/app/router.tsx`)

```ts
const translationsRoute = createRoute({ getParentRoute: () => appRoute, path: "/forms/$formDefinitionId/translations", component: lazyRouteComponent(() => import("../features/form-designer"), "TranslationsPage") });
```
Add it to the route tree next to `designerRoute`. Deviation noted: design §3.4 names `/app/designer/:formDefinitionId/translations`; the
existing designer route is `/app/forms/$formDefinitionId/design`, so the sibling path `/app/forms/$formDefinitionId/translations` is used
for consistency. `TranslationsPage` reads `formDefinitionId` through `useParams({ strict: false })` (or accepts it as a prop). If the
wide-layout regex in `AppShellLayout.tsx:54` should also cover PG-036, extend it to `/(design|translations)$`.

## R-PG036-2 — L-I18N: widen `@enterpriseforms/ui` field text props to `ReactNode` and use logical CSS (`packages/ui/src`)

The renderer must mark fallback fragments (`lang`/`dir`) inside labels, help texts, notes, errors and option labels (§3.4/§3.8,
AC-C14-05). Please change, backward-compatibly (string ⊂ ReactNode):
- `FieldShellProps`, `TextInputProps`, `TextAreaProps`: `label`, `helpText`, `note`, `error` → `ReactNode`;
- `SelectProps.label/helpText/note/error` and `SelectOption.label` → `ReactNode` (Radix `ItemText` accepts nodes);
- `CheckboxProps.label/helpText/error` → `ReactNode`.
Until then the renderer passes marked nodes through one adapter, `asUiText` (`packages/form-renderer/src/languageMarks.tsx`), which
becomes an identity function (and can be removed) once the props are widened.

RTL (AC-C14-18): replace physical classes with logical ones — `RequiredMarker` `ml-1` → `ms-1`; `Checkbox` help/error `pl-9` → `ps-9`;
`Select` trigger `text-left` → `text-start`, option trailing `ml-3` → `ms-3`, indicator `ml-auto pl-2` → `ms-auto ps-2`. The
`RequiredMarker` screen-reader text " (required)" is a literal English string — please catalogue it.

## R-PG036-3 — L-I18N: request-coordinator endpoint keys (`packages/work-queue/src/endpoints.ts`)

```ts
"forms.nameTranslations": { method: "GET", path: "/api/v1/form-definitions/{formDefinitionId}/name-translations" },
"forms.replaceNameTranslations": { method: "PUT", path: "/api/v1/form-definitions/{formDefinitionId}/name-translations" },
```

## R-PG036-4 — Orchestrator: generated-client methods (`packages/api-client/src/index.ts`, `forms` group)

```ts
/** C14: form-name translations (design authority). ETag "{nameTranslationsRevision}". */
nameTranslations: (formDefinitionId: string, signal?: AbortSignal) => read<S["FormNameTranslationsResponse"]>("forms.nameTranslations", { formDefinitionId }, undefined, "interactive-read", signal),
/** If-Match carries the aggregate token read last (428 when missing, 412 when stale); a PUT replaces the whole active map. */
replaceNameTranslations: (formDefinitionId: string, request: S["ReplaceFormNameTranslationsRequest"], expectedRevision: string) => write<S["FormNameTranslationsResponse"]>("PUT", "forms.replaceNameTranslations", { formDefinitionId }, request, { resourceKey: `form:${formDefinitionId}:name-translations`, expectedRevision }),
```
The PG-036 name editor binds to exactly these names (`translations/nameTranslationsApi.ts`) and shows "can't be edited here yet" until
they exist; no other transport is used.

## R-PG036-5 — L-WEB-1: navigation to PG-036 and mounting the form display language selector

1. Add a "Translations" entry/link in the designer (`DesignerPage.tsx`) to `/app/forms/$formDefinitionId/translations` (design authority
   only, as the designer itself).
2. Record view/edit (and child-record pages): mount the selector and pass the language to the renderer (OD-C14-15 B):
   ```tsx
   const search = useSearch({ strict: false }) as { formLang?: string };
   const display = useFormDisplayLanguage(layout, { fields, requested: search.formLang });
   <FormLanguageSelector offered={display.offered} value={display.language} onChange={(code) => navigate({ search: (s) => ({ ...s, formLang: code }) })} />
   <FormRenderer … displayLanguage={display.language} interfaceErrorKeys={serverErrorKeys} />
   ```
   and pass the same language to `validateValues(…, { applyRules, language: display.language })` and
   `validateGroups(…, applyRules, display.language)`. Server (Problem Details) messages merged into the renderer's `errors` are
   interface-language text: list their keys in `interfaceErrorKeys` so they are marked `lang` = interface language.
3. `renderRelatedList(element, text)` and `renderDocumentCollection(element, field, text)` now receive the form's `FormTextResolver`:
   use `text.label(element)` / `text.helpText(element)` and `contentNode(shown, text.region.lang)` for translated list and document
   collection labels. `displayValue(field, value, element, text)` accepts the resolver for translated option labels.
4. `LayoutComparisonView.tsx` and `PublishReview.tsx`: "Done by L-PG036" — see the list of edits to non-owned files below; please keep
   the two lines when migrating those files.

## R-PG036-6 — L-I18N: glossary additions (`packages/i18n/GLOSSARY.md`)

placeholder → *texte indicatif*; source changed → *texte source modifié*; mark as reviewed → *marquer comme revue*; completeness (of
translations) → *état des traductions*; fallback (language) → *langue de repli*.

## Edits to files L-PG036 does not own (done, minimal; for the orchestrator's merge)

- `src/frontend/apps/web/src/features/form-designer/index.ts`: `export { TranslationsPage } from "./translations";` (one line).
- `src/frontend/apps/web/src/features/form-designer/components/LayoutComparisonView.tsx`: one import of `translationDetail` and the detail
  line `{translationDetail(detail) ?? describeDetail(detail)}` (key now includes `languageCode`).
- `src/frontend/apps/web/src/features/form-designer/components/PublishReview.tsx`: one import and `<TranslationCompletenessSummary impact={data} />`
  after the comparison card.
- `src/frontend/package-lock.json`: the workspace entry `packages/form-renderer` gains `"@enterpriseforms/i18n": "0.0.0"` (matches the
  package.json dependency; no new third-party package).

## R-PG036-7 — L-WEB-1: rule summaries are now interface-language text (R-WEB1-3, phase 2)

`describeCondition` and `OPERATOR_LABEL` (`@enterpriseforms/form-renderer`) are worded from the renderer catalog in the rendered
interface language (English/French), so the `lang="en"` marking in `RulesTab.tsx:327-330` is now wrong. Replace it with the new
component, which marks the summary with the interface language and each field name / option label with its own language:

```tsx
import { ConditionSummary, sourceLanguageOf } from "@enterpriseforms/form-renderer";
<p className="text-xs text-muted">
  <ConditionSummary data-testid={`${ruleKind}-summary`} condition={group} fieldsById={new Map(all.map((source) => [source.fieldDefinitionId, source]))} optionLabel={optionLabel} contentLanguage={sourceLanguageOf(layout)} />
</p>
```
(`contentLanguage` = the layout's source language: the catalog names and option texts passed in are designer texts in that language.
Pass `fieldLabel={(id) => text.fieldLabel(id, catalogName)}` from `createFormText(layout, displayLanguage)` to show a field's label in
another language.) Do the same for the two `describeCondition(...)` calls in `DesignerPage.tsx:1314-1315` (the "Shown when"/"Required"
columns); for `designer.views.requiredWhen` render the message with the summary node inserted. `describeConditionParts` gives the
same pieces as data if a string-composing caller needs them.
