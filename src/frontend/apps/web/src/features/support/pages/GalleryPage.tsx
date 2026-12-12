import { emptyLayout, FormRenderer, type RendererField } from "@enterpriseforms/form-renderer";
import { applyBranding, resetBranding, setThemePreference, readThemePreference, type ThemePreference } from "@enterpriseforms/app-runtime";
import { ActionIcons, Badge, Button, Card, ChartPanel, Checkbox, DataTable, Dialog, Disclosure, DonutChart, EmptyState, FilterBar, IconButton, InfoPopover, KeyValueList, KpiStrip, LinkButton, LoadingBlock, OverflowMenu, PageHeader, Pager, ProgressBar, RowList, Section, SecurityBadge, Select, SidePanel, Skeleton, Stepper, StatusMessage, Tabs, TextArea, TextInput, Toolbar, ToastProvider, ToggleButtonGroup, useToast } from "@enterpriseforms/ui";
import type { BrandingResponse, FieldSearchCapabilitiesResponse } from "@enterpriseforms/api-client";
import { useState } from "react";
import { AdvancedFieldSearch } from "../../search";
import { getGalleryLanguage, setGalleryLanguage } from "../galleryLanguage";

const ids = { name: "0199a2b3-c4d5-7e6f-8123-456789abcde1", age: "0199a2b3-c4d5-7e6f-8123-456789abcde2", dob: "0199a2b3-c4d5-7e6f-8123-456789abcde3", custody: "0199a2b3-c4d5-7e6f-8123-456789abcde4", status: "0199a2b3-c4d5-7e6f-8123-456789abcde5" };
const galleryFields: RendererField[] = [
  { fieldDefinitionId: ids.name, fieldKey: "given_name", fieldDisplayName: "Given name", fieldDataType: "String", options: [] },
  { fieldDefinitionId: ids.age, fieldKey: "age", fieldDisplayName: "Age", fieldDataType: "Integer", options: [] },
  { fieldDefinitionId: ids.dob, fieldKey: "date_of_birth", fieldDisplayName: "Date of birth", fieldDataType: "Date", options: [] },
  { fieldDefinitionId: ids.custody, fieldKey: "in_custody", fieldDisplayName: "In custody", fieldDataType: "Boolean", options: [] },
  { fieldDefinitionId: ids.status, fieldKey: "status", fieldDisplayName: "Status", fieldDataType: "Option", options: [{ fieldOptionId: "a", optionKey: "active", optionDisplayText: "Active", optionSortOrder: 1, isActive: true }, { fieldOptionId: "b", optionKey: "closed", optionDisplayText: "Closed", optionSortOrder: 2, isActive: true }] },
];
const galleryLayout = {
  ...emptyLayout("Gallery form"),
  sections: [
    {
      sectionKey: "main",
      title: "Four-column grid sample",
      gridColumns: 4 as const,
      elements: [
        { kind: "field" as const, fieldDefinitionId: ids.name, control: "text" as const, label: "Given name", required: true, layout: { columnSpan: 2 as const, startOnNewRow: false }, validation: { maxLength: 100 } },
        { kind: "field" as const, fieldDefinitionId: ids.age, control: "number" as const, label: "Age", required: false, layout: { columnSpan: 1 as const, startOnNewRow: false } },
        { kind: "field" as const, fieldDefinitionId: ids.dob, control: "date" as const, label: "Date of birth", required: false, layout: { columnSpan: 1 as const, startOnNewRow: false } },
        { kind: "field" as const, fieldDefinitionId: ids.status, control: "select" as const, label: "Status", required: false, layout: { columnSpan: 2 as const, startOnNewRow: true } },
        { kind: "field" as const, fieldDefinitionId: ids.custody, control: "checkbox" as const, label: "In custody", required: false, layout: { columnSpan: 2 as const, startOnNewRow: false } },
      ],
    },
  ],
};

/**
 * Synthetic capability response for the Advanced Search preview only: these fields do not exist, nothing is loaded from the
 * API and Search records only reports what would be sent. My Records takes its capabilities from the server exclusively.
 */
const previewCapabilities: FieldSearchCapabilitiesResponse = {
  formDefinitionId: "0199a2b3-c4d5-7e6f-8123-456789abcdf9",
  fieldValueSearchAvailable: true,
  unavailableReasonCode: null,
  maximumConditions: 5,
  conditionJoin: "And",
  policyRevision: null,
  fields: [
    { fieldDefinitionId: ids.name, displayLabel: "Given name (sample)", valueType: "String", operators: ["equals", "startsWith"], options: [], minimumTextLength: 3, maximumTextLength: 200, inCurrentVersion: true },
    { fieldDefinitionId: ids.age, displayLabel: "Age (sample)", valueType: "Integer", operators: ["equals", "greaterThan", "lessThan", "between"], options: [], minimumTextLength: null, maximumTextLength: null, inCurrentVersion: true },
    { fieldDefinitionId: ids.dob, displayLabel: "Date of birth (sample)", valueType: "Date", operators: ["equals", "before", "after", "between"], options: [], minimumTextLength: null, maximumTextLength: null, inCurrentVersion: true },
    { fieldDefinitionId: ids.custody, displayLabel: "In custody (sample)", valueType: "Boolean", operators: ["isTrue", "isFalse"], options: [], minimumTextLength: null, maximumTextLength: null, inCurrentVersion: true },
    { fieldDefinitionId: ids.status, displayLabel: "Status (sample)", valueType: "Option", operators: ["is"], options: [{ fieldOptionId: "0199a2b3-c4d5-7e6f-8123-456789abcdf1", displayText: "Active" }, { fieldOptionId: "0199a2b3-c4d5-7e6f-8123-456789abcdf2", displayText: "Closed" }], minimumTextLength: null, maximumTextLength: null, inCurrentVersion: true },
  ],
  notSearchableFields: [{ fieldDefinitionId: "0199a2b3-c4d5-7e6f-8123-456789abcdfa", displayLabel: "Case notes (sample)", reasonCode: "ENCRYPTED" }],
};

/** Sample organization branding (valid, accessible pairs) used only by the gallery controls. */
const sampleBranding: BrandingResponse = {
  organizationDisplayName: "Sample organization",
  hasLogo: false,
  logoAlternativeText: null,
  primaryButtonBackgroundColor: "#0b3d91",
  primaryButtonForegroundColor: "#ffffff",
  secondaryButtonBackgroundColor: "#ffffff",
  secondaryButtonForegroundColor: "#0b3d91",
  secondaryButtonBorderColor: "#0b3d91",
  organizationDefaultTextScalePercent: 100,
  organizationColorMode: "Light",
  brandingRevision: 1,
};

const people = [
  { id: "1", name: "Avery Lee", role: "Clerk" },
  { id: "2", name: "Jordan Kim", role: "Reviewer" },
  { id: "3", name: "Sam Rivera with a deliberately long display name that has to wrap inside a 320 pixel wide row", role: "Owner" },
];

/**
 * Gallery controls (synthetic, development only; standalone page only, so they never alter the signed-in user's theme preference,
 * the organization's real branding or the application language): theme, sample organization branding, interface language and text size. Forced colours and reduced motion are browser
 * emulations (DevTools, Playwright `emulateMedia`), not controls.
 */
function GalleryControls() {
  const [theme, setTheme] = useState<ThemePreference>(readThemePreference());
  const [branded, setBranded] = useState(false);
  const [language, setLanguage] = useState<"en" | "fr">(getGalleryLanguage());
  const [size, setSize] = useState<"100" | "150">("100");
  const apply = (nextBranded: boolean, nextSize: "100" | "150") => {
    if (nextBranded || nextSize !== "100") applyBranding(nextBranded ? sampleBranding : null, Number(nextSize));
    else resetBranding();
  };
  return (
    <Section title="Gallery controls" level={2} summary="Synthetic, development only. Forced colours and reduced motion are browser emulations (DevTools rendering panel or Playwright), not controls." rule={false}>
      <Toolbar
        label="Gallery controls"
        start={
          <>
            <ToggleButtonGroup legend="Theme" value={theme} onValueChange={(v) => { setTheme(v); setThemePreference(v); apply(branded, size); }} options={[{ value: "light", label: "Light" }, { value: "dark", label: "Dark" }, { value: "system", label: "System" }]} />
            <ToggleButtonGroup legend="Organization branding" value={branded ? "on" : "off"} onValueChange={(v) => { setBranded(v === "on"); apply(v === "on", size); }} options={[{ value: "off", label: "Default" }, { value: "on", label: "Sample branding" }]} />
            <ToggleButtonGroup legend="Language" value={language} onValueChange={(v) => { setLanguage(v); setGalleryLanguage(v); }} options={[{ value: "en", label: "English" }, { value: "fr", label: "Français" }]} />
            <ToggleButtonGroup legend="Text size" value={size} onValueChange={(v) => { setSize(v); apply(branded, v); }} options={[{ value: "100", label: "100 %" }, { value: "150", label: "150 %" }]} />
          </>
        }
      />
    </Section>
  );
}

/** PG-069 internal component gallery: every shared component in every supported state, synthetic data only (ADR-PB-014). `standalone` is the API-free `gallery.html` entry. */
export function GalleryPage({ standalone = false }: { standalone?: boolean } = {}) {
  // The standalone entry has no application shell, so it brings its own toast queue; inside the shell the shell's provider is used.
  return standalone ? (
    <ToastProvider>
      <GalleryContent standalone={standalone} />
    </ToastProvider>
  ) : (
    <GalleryContent standalone={standalone} />
  );
}

function GalleryContent({ standalone }: { standalone: boolean }) {
  const [checked, setChecked] = useState(true);
  const [select, setSelect] = useState<string | undefined>("active");
  const [dialog, setDialog] = useState(false);
  const [panel, setPanel] = useState(false);
  const [values, setValues] = useState<Record<string, string>>({ given_name: "Avery", status: "active", in_custody: "true" });
  const [previewRuns, setPreviewRuns] = useState<number | null>(null);
  const [selected, setSelected] = useState<string | undefined>("2");
  const [pageSize, setPageSize] = useState(25);
  const [step, setStep] = useState(1);
  const [filterText, setFilterText] = useState("");
  const [kpiState, setKpiState] = useState<"ready" | "loading" | "failed">("ready");
  const toast = useToast();
  const RefreshIcon = ActionIcons.refresh;
  const refreshButton = (name: string) => (
    <IconButton size="sm" label={`Refresh ${name}`} disabled={kpiState === "loading"} onClick={() => { setKpiState("loading"); setTimeout(() => setKpiState("ready"), 800); }}>
      <RefreshIcon aria-hidden="true" focusable="false" strokeWidth={2} className={`h-4 w-4 shrink-0 ${kpiState === "loading" ? "motion-safe:animate-spin" : ""}`} />
    </IconButton>
  );
  return (
    <div className="flex flex-col gap-2">
      <PageHeader
        title="Component gallery"
        lead="Internal design-system validation page (PG-069). All data on this page is synthetic."
        eyebrow="Development only"
        primary={<Button onClick={() => toast.show({ text: "Saved. This toast is synthetic.", tone: "success" })}>Show a toast</Button>}
        secondary={<Button variant="secondary">Secondary action</Button>}
        overflow={[{ key: "a", content: <span>Duplicate</span> }, { key: "b", content: <span>Archive</span> }]}
      />
      {standalone ? (
        <GalleryControls />
      ) : (
        <Section title="Gallery controls" level={2} summary="Theme, sample branding, language and text-size controls are available on the standalone gallery page (gallery.html), where they cannot alter this session's real preferences or organization branding." rule={false} />
      )}
      <StatusMessage tone="info" title="Synthetic content">
        Nothing here is loaded from the API; the gallery exists so keyboard, focus, zoom and contrast behaviour can be reviewed in isolation.
      </StatusMessage>

      <Section title="Buttons and link buttons" summary="Real elements: hover and focus them to review those states.">
        <div className="flex flex-wrap gap-2">
          <Button>Primary</Button>
          <Button variant="secondary">Secondary</Button>
          <Button variant="danger">Danger</Button>
          <Button variant="ghost">Ghost</Button>
          <Button disabled>Disabled</Button>
          <Button busy>Busy</Button>
          <Button size="sm">Small</Button>
          <Button icon={ActionIcons.add}>With icon</Button>
        </div>
        <div className="flex flex-wrap gap-2">
          <LinkButton href="#gallery-link" variant="primary">Link button primary</LinkButton>
          <LinkButton href="#gallery-link" variant="secondary" icon={ActionIcons.download}>Link with icon</LinkButton>
          <LinkButton href="#gallery-link" variant="ghost">Link ghost</LinkButton>
          <LinkButton href="#gallery-link" disabled>Link disabled</LinkButton>
          <span className="text-help text-muted">Disabled link: unavailable until a document is ready.</span>
        </div>
      </Section>

      <Section title="Status, badges and security indicators">
        <div className="flex flex-col gap-2">
          <StatusMessage tone="success">Saved.</StatusMessage>
          <StatusMessage tone="warning">Review before publishing.</StatusMessage>
          <StatusMessage tone="danger">The request failed.</StatusMessage>
          <div className="flex flex-wrap gap-2">
            <Badge tone="success">Ready</Badge>
            <Badge tone="warning">Scanning</Badge>
            <Badge tone="danger">Rejected</Badge>
            <Badge tone="neutral">Draft</Badge>
          </div>
          <div className="flex flex-wrap gap-2">
            <SecurityBadge kind="pin" />
            <SecurityBadge kind="encrypted" />
            <SecurityBadge kind="unlocked" expiresAt={new Date("2026-12-11T20:30:00Z")} />
            <SecurityBadge kind="protected" size="sm" />
            <SecurityBadge kind="classification" />
            <SecurityBadge kind="classification" label="Confidential" detail="Level 2" />
          </div>
        </div>
      </Section>

      <Section title="Form controls">
        <div className="grid grid-cols-1 gap-3 lg:grid-cols-2">
          <TextInput label="Text input" helpText="Help text sits under the label." defaultValue="Sample" />
          <TextInput label="Invalid input" error="This value is required" defaultValue="" required />
          <TextInput label="Disabled input" disabled defaultValue="Read only" />
          <TextArea label="Text area" defaultValue="Multi-line sample text." />
          <Select label="Select" value={select} onValueChange={setSelect} options={[{ value: "active", label: "Active" }, { value: "closed", label: "Closed" }, { value: "retired", label: "Retired (no longer available)", disabled: true }]} />
          <div className="flex flex-col gap-2">
            <Checkbox label="Checked state is a black fill with a white check mark" checked={checked} onCheckedChange={setChecked} />
            <Checkbox label="Disabled checkbox" checked={false} onCheckedChange={() => undefined} disabled />
          </div>
        </div>
      </Section>

      <Section title="Toolbar and filter bar" summary="Search first, filters next, Clear last.">
        <Toolbar label="Sample toolbar" controlsOnly start={<Button variant="secondary" size="sm">First</Button>} end={<Button variant="secondary" size="sm">Last</Button>} />
        <FilterBar
          label="Filter the sample list"
          search={<TextInput label="Search people" value={filterText} onChange={(e) => setFilterText(e.target.value)} />}
          filters={[<Select key="s" label="Status" value={select} onValueChange={setSelect} options={[{ value: "active", label: "Active" }, { value: "closed", label: "Closed" }]} />]}
          onClear={() => { setFilterText(""); setSelect(undefined); }}
          resultsText={`${people.length} people`}
        />
      </Section>

      <Section title="Row list" summary="Selectable rows are buttons; selection is also shown as text.">
        <RowList label="Sample people" items={people} rowKey={(p) => p.id} header="Name and role" emptyState={<EmptyState title="No people" />} selectable={{ selectedKey: selected, onSelect: setSelected }} renderRow={(p) => <span>{p.name} <span className="text-muted">· {p.role}</span></span>} />
        <RowList label="Plain list" items={people.slice(0, 2)} rowKey={(p) => p.id} emptyState={<EmptyState title="No people" />} renderRow={(p) => <span>{p.name}</span>} />
        <RowList label="Empty list" items={[]} rowKey={(p: { id: string }) => p.id} emptyState={<EmptyState title="No records yet">Nothing matches.</EmptyState>} renderRow={() => null} />
        <RowList label="Loading list" items={[]} loading rowKey={(p: { id: string }) => p.id} emptyState={null} renderRow={() => null} />
      </Section>

      <Section title="Pager">
        <Pager label="Sample pages (known total)" pageStart={26} itemCount={25} totalCount={120} pageSize={pageSize} hasPrevious hasNext onPrevious={() => undefined} onNext={() => undefined} onPageSizeChange={setPageSize} />
        <Pager label="Sample pages (open-ended)" pageStart={1} itemCount={25} pageSize={25} hasPrevious={false} hasNext onPrevious={() => undefined} onNext={() => undefined} />
      </Section>

      <Section title="Cards, key-value list and progress">
        <div className="grid grid-cols-1 gap-4 lg:grid-cols-3">
          <Card title="Plain card">Content that is only shown.</Card>
          <Card title="Form card" variant="form">
            <TextInput label="Inside a form card" />
          </Card>
          <Card title="Interactive card" variant="interactive" as="div">
            <a href="#gallery-link" className="underline">The whole card is one target</a>
          </Card>
        </div>
        <KeyValueList columns={3} items={[{ term: "Given name", detail: "Avery" }, { term: "Status", detail: <Badge tone="success">Ready</Badge> }, { term: "Notes", detail: "A long value that wraps inside its column without overflowing the page at 320 pixels." }]} />
        <ProgressBar label="warrant.pdf" value={62} />
      </Section>

      <Section title="KPI strip and chart panel (P1 extensions)" summary="Open strip: two cells per row on a phone, four on a tablet, one row on a desktop; a short last row is shared. The panel is a heading, an actions slot and a body frame around the existing charts.">
        <ToggleButtonGroup legend="Sample state" value={kpiState} onValueChange={setKpiState} options={[{ value: "ready", label: "Ready" }, { value: "loading", label: "Loading" }, { value: "failed", label: "Failed" }]} />
        <KpiStrip
          label="Sample summary"
          actions={refreshButton("sample summary")}
          items={[
            { key: "records", label: "Accessible records", value: "128", detail: "Top-level records", loading: kpiState === "loading", failed: kpiState === "failed" },
            { key: "draft", label: "Draft", value: "12", loading: kpiState === "loading", failed: kpiState === "failed" },
            { key: "submitted", label: "Submitted", value: "116", loading: kpiState === "loading", failed: kpiState === "failed" },
            { key: "forms", label: "Permitted forms", value: "6", detail: "Published, you can create records" },
            { key: "activity", label: "Your activity", value: "43", detail: "Last 30 days" },
            { key: "uploads", label: "Uploads", value: "9", detail: "Last 30 days" },
            { key: "failed", label: "Failed uploads", value: "1", detail: "Last 30 days", failed: kpiState === "failed" },
          ]}
        />
        <KpiStrip label="Four metrics" items={[{ key: "a", label: "Open", value: "3" }, { key: "b", label: "Investigating", value: "1" }, { key: "c", label: "Resolved", value: "40" }, { key: "d", label: "False positives", value: "2" }]} />
        <KpiStrip label="Empty strip" items={[]} empty={<EmptyState title="No metrics">Nothing to summarize yet.</EmptyState>} />
        <div className="grid grid-cols-1 gap-x-8 gap-y-6 lg:grid-cols-2">
          <ChartPanel title="Records by status" summary="Sample data." actions={refreshButton("Records by status chart")} loading={kpiState === "loading"} loadingLabel="Loading records by status" error={kpiState === "failed" ? <StatusMessage tone="danger">The request failed. Use the refresh control to try again.</StatusMessage> : undefined}>
            <DonutChart title="Records by status" totalLabel="records" slices={[{ key: "d", label: "Draft", value: 12, color: "chart-1" }, { key: "s", label: "Submitted", value: 116, color: "chart-2" }, { key: "a", label: "Archived", value: 4, color: "chart-3" }]} />
          </ChartPanel>
          <ChartPanel title="Panel as a region" level={3} region busy={kpiState === "loading"}>
            <p className="text-body-copy">A level-3 panel that is a labelled region; `busy` marks a refresh of data that stays visible.</p>
          </ChartPanel>
        </div>
      </Section>

      <Section title="Loading, skeleton and empty">
        <LoadingBlock label="Loading records" />
        <Skeleton lines={3} />
        <Skeleton lines={1} width="third" label="Loading a title" />
        <EmptyState title="No records yet" actions={<Button variant="secondary">Create one</Button>}>
          Create a record from a published form.
        </EmptyState>
      </Section>

      <Section title="Disclosure and info popover">
        <Disclosure summary="Limits" detail="· max 100 characters" level={3}>
          <p className="text-body-copy">Text can be up to 100 characters.</p>
        </Disclosure>
        <Disclosure summary="Already open" defaultOpen level={3}>
          <p className="text-body-copy">Open by default.</p>
        </Disclosure>
        <p className="flex items-center gap-1 text-body-copy">
          Retention period
          <InfoPopover label="About retention period">Records are kept for the period set by the organization and then reviewed.</InfoPopover>
        </p>
      </Section>

      <Section title="Dialog, side panel, toast and overflow menu">
        <div className="flex flex-wrap items-center gap-2">
          <Button variant="secondary" onClick={() => setDialog(true)}>Open dialog</Button>
          <Button variant="secondary" onClick={() => setPanel(true)}>Open side panel</Button>
          <Button variant="secondary" onClick={() => toast.show({ text: "Information toast.", tone: "info" })}>Info toast</Button>
          <OverflowMenu label="Sample actions" groups={[{ key: "g1", label: "Group one", items: [{ key: "x", content: <span>Duplicate</span> }, { key: "y", content: <span>Move</span> }] }, { key: "g2", items: [{ key: "z", content: <span>Export</span> }] }]} destructive={{ key: "d", content: <span>Delete</span> }} />
        </div>
        <Dialog open={dialog} onOpenChange={setDialog} title="Confirm action" description="Focus is trapped; Escape closes." footer={<Button onClick={() => setDialog(false)}>Close</Button>}>
          <p>Dialog content.</p>
        </Dialog>
        <SidePanel open={panel} onClose={() => setPanel(false)} title="Sample panel" description="Collapsible and resizable." collapsible resizable footer={<Button onClick={() => setPanel(false)}>Done</Button>}>
          <p>Side panel content.</p>
        </SidePanel>
      </Section>

      <Section title="Stepper">
        <Stepper label="Sample steps" current={step} onStepSelect={setStep} steps={[{ key: "a", label: "Choose" }, { key: "b", label: "Review", description: "Check the details" }, { key: "c", label: "Confirm" }]} />
        <div className="flex gap-2">
          <Button variant="secondary" size="sm" disabled={step === 0} onClick={() => setStep((n) => Math.max(0, n - 1))}>Back</Button>
          <Button variant="secondary" size="sm" disabled={step === 2} onClick={() => setStep((n) => Math.min(2, n + 1))}>Next step</Button>
        </div>
      </Section>

      <Section title="Tabs (horizontal overflow)">
        <Tabs label="Gallery tabs" items={[{ value: "one", label: "First", content: <p>First panel</p> }, { value: "two", label: "Second", content: <p>Second panel</p> }, ...["Third", "Fourth", "Fifth", "Sixth", "Seventh", "Eighth", "Ninth"].map((n) => ({ value: n, label: `${n} section`, content: <p>{n} panel</p> }))]} />
      </Section>

      <Section title="Table">
        <DataTable caption="Sample rows" rowKey={(row) => row.id} rows={[{ id: "1", name: "Avery Lee", status: "Ready" }, { id: "2", name: "Jordan Kim", status: "Scanning" }]} columns={[{ key: "name", header: "Name", isRowHeader: true, render: (row) => row.name }, { key: "status", header: "Status", render: (row) => <Badge tone={row.status === "Ready" ? "success" : "warning"}>{row.status}</Badge> }]} />
      </Section>

      <Section title="Advanced Search (synthetic preview)">
        <div className="max-w-3xl">
          <AdvancedFieldSearch
            formSelected
            capabilities={previewCapabilities}
            defaultExpanded
            onSearch={(conditions) => setPreviewRuns(conditions.length)}
            notice={
              <StatusMessage tone="info" title="Preview only">
                Sample fields, not connected to any form. Search records sends nothing; in My Records the server decides which fields can be searched.
              </StatusMessage>
            }
          />
          {previewRuns !== null ? (
            <p className="mt-3 text-sm" role="status">
              Preview: a search with {previewRuns} {previewRuns === 1 ? "condition" : "conditions"} would be sent. Nothing was searched.
            </p>
          ) : null}
        </div>
      </Section>

      <Section title="Form renderer (responsive 4/2/1)">
        <FormRenderer layout={galleryLayout} fields={galleryFields} values={values} onChange={(key, value) => setValues((current) => ({ ...current, [key]: value }))} />
      </Section>
    </div>
  );
}
