import { useApi, useSession } from "@enterpriseforms/app-runtime";
import type { AuditEventResponse, DashboardUploadItemResponse, DashboardUploadQuery, FormDefinitionSummaryResponse, RecordListItemResponse } from "@enterpriseforms/api-client";
import { Badge, DataTable, EmptyState, Select, TextInput, localDateRange, useDebouncedValue, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { RECORD_STATUSES, parseLookupInput, recordStatusLabel } from "../../form-records";
import { AuditEvidenceText } from "../../audit";
import { FormName, formNameOf, useFormNameText } from "../i18n/formName";
import { has, t as text, useText } from "../i18n";
import { DashboardSection, useCursorRestart, usePageCursor } from "./DashboardSection";

/** Every dashboard list shows 15 rows per page by default (server-side). */
export const DASHBOARD_PAGE_SIZE = 15;

const formatInstant = (value: string) => getActiveFormatter().instant(value);

const filterGrid = "grid items-start gap-x-3 gap-y-2 sm:grid-cols-2";

const recordStatusTone = (status: string) => (status === "Submitted" ? "success" : status === "Archived" ? "neutral" : "info");

/** My Records (exact reference/ID lookup, status and form filters). The full search lives on the My Records page. */
export function RecordsSection() {
  useFormatter();
  const t = useText();
  const formNameText = useFormNameText();
  const api = useApi();
  const [text, setText] = useState("");
  const [status, setStatus] = useState("all");
  const [form, setForm] = useState("all");
  const settled = useDebouncedValue(text);
  const parsed = settled.trim() === "" ? null : parseLookupInput(settled);
  const invalidSearch = settled.trim() !== "" && parsed === null;
  const query = {
    pageSize: DASHBOARD_PAGE_SIZE,
    sortBy: "modifiedOn" as const,
    sortDirection: "desc" as const,
    ...(parsed ? { q: parsed.value } : {}),
    ...(status !== "all" ? { recordStatus: status } : {}),
    ...(form !== "all" ? { formDefinitionId: form } : {}),
  };
  const paging = usePageCursor();
  const records = useQuery({
    queryKey: ["dashboard", "records", query, paging.cursor],
    queryFn: ({ signal }) => api.records.list({ ...query, ...(paging.cursor ? { continuationToken: paging.cursor } : {}) }, signal).then((r) => r.result),
    enabled: !invalidSearch,
    placeholderData: (previous) => previous,
  });
  useCursorRestart(records.error, paging);
  const data = records.data;
  const filtered = text !== "" || status !== "all" || form !== "all";
  const formOptions = data?.availableForms ?? [];
  return (
    <DashboardSection
      id="dashboard-records"
      title={t("dashboard.records.title")}
      description={t("dashboard.records.description")}
      fullPage={{ to: "/app/records", label: t("dashboard.records.fullPage") }}
      filtered={filtered}
      onClear={() => paging.change(() => (setText(""), setStatus("all"), setForm("all")))}
      filters={
        <>
          <TextInput
            label={t("dashboard.records.find")}
            placeholder={t("dashboard.records.findPlaceholder")}
            value={text}
            autoComplete="off"
            spellCheck={false}
            error={invalidSearch ? t("dashboard.records.findInvalid") : undefined}
            onChange={(event) => paging.change(() => setText(event.target.value))}
          />
          <div className={filterGrid}>
            <Select label={t("dashboard.common.status")} value={status} options={[{ value: "all", label: t("dashboard.common.allStatuses") }, ...RECORD_STATUSES.map((s) => ({ value: s, label: recordStatusLabel(s) }))]} onValueChange={(value) => paging.change(() => setStatus(value))} />
            <Select
              label={t("dashboard.common.form")}
              value={form}
              options={[{ value: "all", label: t("dashboard.records.allForms") }, ...(form !== "all" && !formOptions.some((f) => f.formDefinitionId === form) ? [{ value: form, label: t("dashboard.records.selectedForm") }] : []), ...formOptions.map((f) => ({ value: f.formDefinitionId, label: f.formDefinitionName ? formNameText(formNameOf({ ...f, formDefinitionName: f.formDefinitionName })) : t("dashboard.common.unnamedForm") }))]}
              onValueChange={(value) => paging.change(() => setForm(value))}
            />
          </div>
        </>
      }
      loading={records.isPending && !invalidSearch}
      error={records.error}
      onRetry={() => void records.refetch()}
      onRefresh={() => void records.refetch()}
      refreshUnavailable={invalidSearch}
      page={data ? { totalCount: data.totalCount, pageStart: data.pageStart, pageSize: data.pageSize, nextToken: data.continuationToken ?? null, previousToken: data.previousToken ?? null } : undefined}
      itemCount={data?.items.length ?? 0}
      noun={t("dashboard.records.noun")}
      busy={records.isFetching}
      onPage={paging.setCursor}
    >
      {data && Number(data.totalCount) === 0 ? (
        <EmptyState title={filtered ? t("dashboard.records.noneMatch") : t("dashboard.records.noneYet")}>{filtered ? t("dashboard.records.noneMatchHelp") : t("dashboard.records.noneYetHelp")}</EmptyState>
      ) : null}
      {data && Number(data.totalCount) > 0 ? (
        <DataTable<RecordListItemResponse>
          caption={t("dashboard.records.caption")}
          rows={[...data.items]}
          rowKey={(row) => row.formRecordId}
          columns={[
            {
              key: "reference",
              header: t("dashboard.records.columnRecord"),
              isRowHeader: true,
              render: (row) => (
                <Link to="/app/records/$formRecordId" params={{ formRecordId: row.formRecordId }} className="font-mono underline-offset-4 hover:underline">
                  {row.recordReference}
                </Link>
              ),
            },
            { key: "form", header: t("dashboard.common.form"), render: (row) => (row.formDefinitionName ? <FormName source={formNameOf({ ...row, formDefinitionName: row.formDefinitionName })} /> : t("dashboard.common.unnamedForm")) },
            { key: "status", header: t("dashboard.common.status"), render: (row) => <Badge tone={recordStatusTone(row.recordStatus)}>{recordStatusLabel(row.recordStatus)}</Badge> },
            { key: "changed", header: t("dashboard.records.columnLastChanged"), render: (row) => <span className="whitespace-nowrap">{formatInstant(row.modifiedOn)}</span> },
          ]}
        />
      ) : null}
    </DashboardSection>
  );
}

/** Upload status groups by server code; the label comes from the catalog (`dashboard.uploads.status.<code>`). */
const UPLOAD_GROUPS = [
  { value: "InProgress", tone: "info" },
  { value: "Completed", tone: "success" },
  { value: "Failed", tone: "danger" },
  { value: "Cancelled", tone: "neutral" },
] as const;

const uploadGroupLabel = (code: string) => (has(`dashboard.uploads.status.${code}`) ? text(`dashboard.uploads.status.${code}` as "dashboard.uploads.status.Completed") : code);

/** A size in bytes, kilobytes or megabytes; the number through the shared formatter, the unit from the catalog. */
const formatBytes = (bytes: number) => {
  const formatter = getActiveFormatter();
  const oneDecimal = { minimumFractionDigits: 1, maximumFractionDigits: 1 };
  return bytes < 1024
    ? text("dashboard.uploads.sizeBytes", { size: formatter.number(bytes) })
    : bytes < 1024 * 1024
      ? text("dashboard.uploads.sizeKilobytes", { size: formatter.number(bytes / 1024, oneDecimal) })
      : text("dashboard.uploads.sizeMegabytes", { size: formatter.number(bytes / (1024 * 1024), oneDecimal) });
};

/** The caller's own uploads: file name search, status and date filters. */
export function UploadsSection() {
  useFormatter();
  const t = useText();
  const api = useApi();
  const [text, setText] = useState("");
  const [status, setStatus] = useState("all");
  const [fromDate, setFromDate] = useState("");
  const [toDate, setToDate] = useState("");
  const settled = useDebouncedValue(text).trim();
  const paging = usePageCursor();
  const query: DashboardUploadQuery = {
    pageSize: DASHBOARD_PAGE_SIZE,
    ...(settled ? { q: settled } : {}),
    ...(status !== "all" ? { status: status as NonNullable<DashboardUploadQuery["status"]> } : {}),
    ...localDateRange(fromDate, toDate),
  };
  const uploads = useQuery({
    queryKey: ["dashboard", "uploads", query, paging.cursor],
    queryFn: ({ signal }) => api.dashboard.uploads({ ...query, ...(paging.cursor ? { continuationToken: paging.cursor } : {}) }, signal).then((r) => r.result),
    placeholderData: (previous) => previous,
  });
  useCursorRestart(uploads.error, paging);
  const data = uploads.data;
  const filtered = text !== "" || status !== "all" || fromDate !== "" || toDate !== "";
  return (
    <DashboardSection
      id="dashboard-uploads"
      title={t("dashboard.uploads.title")}
      description={t("dashboard.uploads.description")}
      fullPage={{ to: "/app/uploads", label: t("dashboard.uploads.fullPage") }}
      filtered={filtered}
      onClear={() => paging.change(() => (setText(""), setStatus("all"), setFromDate(""), setToDate("")))}
      filters={
        <>
          <div className={filterGrid}>
            <TextInput label={t("dashboard.uploads.fileName")} placeholder={t("dashboard.uploads.fileNamePlaceholder")} value={text} autoComplete="off" onChange={(event) => paging.change(() => setText(event.target.value))} />
            <Select label={t("dashboard.common.status")} value={status} options={[{ value: "all", label: t("dashboard.common.allStatuses") }, ...UPLOAD_GROUPS.map((g) => ({ value: g.value, label: uploadGroupLabel(g.value) }))]} onValueChange={(value) => paging.change(() => setStatus(value))} />
          </div>
          <div className={filterGrid}>
            <TextInput label={t("dashboard.common.from")} type="date" value={fromDate} max={toDate || undefined} onChange={(event) => paging.change(() => setFromDate(event.target.value))} />
            <TextInput label={t("dashboard.common.to")} type="date" value={toDate} min={fromDate || undefined} onChange={(event) => paging.change(() => setToDate(event.target.value))} />
          </div>
        </>
      }
      loading={uploads.isPending}
      error={uploads.error}
      onRetry={() => void uploads.refetch()}
      onRefresh={() => void uploads.refetch()}
      page={data}
      itemCount={data?.items.length ?? 0}
      noun={t("dashboard.uploads.noun")}
      busy={uploads.isFetching}
      onPage={paging.setCursor}
    >
      {data && Number(data.totalCount) === 0 ? <EmptyState title={filtered ? t("dashboard.uploads.noneMatch") : t("dashboard.uploads.noneYet")}>{filtered ? t("dashboard.uploads.noneMatchHelp") : t("dashboard.uploads.noneYetHelp")}</EmptyState> : null}
      {data && Number(data.totalCount) > 0 ? (
        <DataTable<DashboardUploadItemResponse>
          caption={t("dashboard.uploads.caption")}
          rows={[...data.items]}
          rowKey={(row) => row.uploadSessionId}
          columns={[
            {
              key: "file",
              header: t("dashboard.uploads.columnFile"),
              isRowHeader: true,
              render: (row) => (
                <Link to="/app/records/$formRecordId" params={{ formRecordId: row.formRecordId }} className="break-all underline-offset-4 hover:underline">
                  {row.originalFileName}
                </Link>
              ),
            },
            {
              key: "status",
              header: t("dashboard.common.status"),
              render: (row) => {
                const group = UPLOAD_GROUPS.find((g) => g.value === row.statusGroup);
                return <Badge tone={group?.tone ?? "neutral"}>{uploadGroupLabel(row.statusGroup)}</Badge>;
              },
            },
            { key: "started", header: t("dashboard.uploads.columnStarted"), render: (row) => <span className="whitespace-nowrap">{formatInstant(row.sessionCreatedOn)}</span> },
            { key: "size", header: t("dashboard.uploads.columnSize"), render: (row) => <span className="tabular-nums">{formatBytes(Number(row.declaredSizeBytes))}</span> },
          ]}
        />
      ) : null}
    </DashboardSection>
  );
}

/** Activity outcomes by server code; the label comes from the catalog (`dashboard.activity.outcome.<code>`). */
const OUTCOMES = [
  { value: "Success", tone: "success" },
  { value: "Failed", tone: "danger" },
  { value: "Denied", tone: "warning" },
] as const;

const outcomeLabel = (code: string) => (has(`dashboard.activity.outcome.${code}`) ? text(`dashboard.activity.outcome.${code}` as "dashboard.activity.outcome.Success") : code);

/** An audit category code's label; an uncatalogued (future) category shows its code, never English prose. */
const categoryLabel = (code: string) => (has(`dashboard.activity.category.${code}`) ? text(`dashboard.activity.category.${code}` as "dashboard.activity.category.Record") : code);

/** The caller's own activity (audit events): type, outcome and date filters. */
export function ActivitySection() {
  useFormatter();
  const t = useText();
  const api = useApi();
  const [category, setCategory] = useState("all");
  const [outcome, setOutcome] = useState("all");
  const [fromDate, setFromDate] = useState("");
  const [toDate, setToDate] = useState("");
  const paging = usePageCursor();
  const query = {
    pageSize: DASHBOARD_PAGE_SIZE,
    ...(category !== "all" ? { category } : {}),
    ...(outcome !== "all" ? { outcome } : {}),
    ...localDateRange(fromDate, toDate),
  };
  const activity = useQuery({
    queryKey: ["dashboard", "activity", query, paging.cursor],
    queryFn: ({ signal }) => api.dashboard.activity({ ...query, ...(paging.cursor ? { continuationToken: paging.cursor } : {}) }, signal).then((r) => r.result),
    placeholderData: (previous) => previous,
  });
  useCursorRestart(activity.error, paging);
  const data = activity.data;
  const filtered = category !== "all" || outcome !== "all" || fromDate !== "" || toDate !== "";
  const categories = data?.availableCategories ?? [];
  return (
    <DashboardSection
      id="dashboard-activity"
      title={t("dashboard.activity.title")}
      description={t("dashboard.activity.description")}
      fullPage={{ to: "/app/activity", label: t("dashboard.activity.fullPage") }}
      filtered={filtered}
      onClear={() => paging.change(() => (setCategory("all"), setOutcome("all"), setFromDate(""), setToDate("")))}
      filters={
        <>
          <div className={filterGrid}>
            <Select
              label={t("dashboard.activity.type")}
              value={category}
              options={[{ value: "all", label: t("dashboard.activity.allTypes") }, ...(category !== "all" && !categories.includes(category) ? [{ value: category, label: categoryLabel(category) }] : []), ...categories.map((c) => ({ value: c, label: categoryLabel(c) }))]}
              onValueChange={(value) => paging.change(() => setCategory(value))}
            />
            <Select label={t("dashboard.activity.outcome")} value={outcome} options={[{ value: "all", label: t("dashboard.activity.allOutcomes") }, ...OUTCOMES.map((o) => ({ value: o.value, label: outcomeLabel(o.value) }))]} onValueChange={(value) => paging.change(() => setOutcome(value))} />
          </div>
          <div className={filterGrid}>
            <TextInput label={t("dashboard.common.from")} type="date" value={fromDate} max={toDate || undefined} onChange={(event) => paging.change(() => setFromDate(event.target.value))} />
            <TextInput label={t("dashboard.common.to")} type="date" value={toDate} min={fromDate || undefined} onChange={(event) => paging.change(() => setToDate(event.target.value))} />
          </div>
        </>
      }
      loading={activity.isPending}
      error={activity.error}
      onRetry={() => void activity.refetch()}
      onRefresh={() => void activity.refetch()}
      page={data}
      itemCount={data?.items.length ?? 0}
      noun={t("dashboard.activity.noun")}
      busy={activity.isFetching}
      onPage={paging.setCursor}
    >
      {data && Number(data.totalCount) === 0 ? <EmptyState title={filtered ? t("dashboard.activity.noneMatch") : t("dashboard.activity.noneYet")}>{filtered ? t("dashboard.activity.noneMatchHelp") : t("dashboard.activity.noneYetHelp")}</EmptyState> : null}
      {data && Number(data.totalCount) > 0 ? (
        <DataTable<AuditEventResponse>
          caption={t("dashboard.activity.caption")}
          rows={[...data.items]}
          rowKey={(row) => row.auditEventId}
          columns={[
            { key: "when", header: t("dashboard.activity.columnWhen"), isRowHeader: true, render: (row) => <span className="whitespace-nowrap">{formatInstant(row.eventOccurredOn)}</span> },
            // The stored description is immutable audit evidence in its source language: shown unaltered and marked as such through the
            // audit feature's single switch point (R-L-WEB-2-10).
            { key: "what", header: t("dashboard.activity.columnActivity"), render: (row) => <AuditEvidenceText text={row.eventDescription} /> },
            { key: "type", header: t("dashboard.activity.columnType"), render: (row) => categoryLabel(row.eventCategory) },
            {
              key: "outcome",
              header: t("dashboard.activity.outcome"),
              render: (row) => {
                const known = OUTCOMES.find((o) => o.value === row.eventOutcome);
                return <Badge tone={known?.tone ?? "neutral"}>{outcomeLabel(row.eventOutcome)}</Badge>;
              },
            },
          ]}
        />
      ) : null}
    </DashboardSection>
  );
}

/** Forms the caller may use (create records) or design, by name. */
export function FormsSection() {
  useFormatter();
  const t = useText();
  const formNameText = useFormNameText();
  const api = useApi();
  const session = useSession();
  const designer = session.hasCapability("forms.design");
  const [text, setText] = useState("");
  const [access, setAccess] = useState("all");
  const [status, setStatus] = useState("all");
  const settled = useDebouncedValue(text).trim();
  const paging = usePageCursor();
  const query = {
    pageSize: DASHBOARD_PAGE_SIZE,
    ...(settled ? { q: settled } : {}),
    ...(access !== "all" ? { access: access as "create" | "design" } : {}),
    ...(status !== "all" ? { status: status as "published" | "unpublished" } : {}),
  };
  const forms = useQuery({
    queryKey: ["dashboard", "forms", query, paging.cursor],
    queryFn: ({ signal }) => api.dashboard.forms({ ...query, ...(paging.cursor ? { continuationToken: paging.cursor } : {}) }, signal).then((r) => r.result),
    placeholderData: (previous) => previous,
  });
  useCursorRestart(forms.error, paging);
  const data = forms.data;
  const filtered = text !== "" || access !== "all" || status !== "all";
  return (
    <DashboardSection
      id="dashboard-forms"
      title={t("dashboard.forms.title")}
      description={t("dashboard.forms.description")}
      fullPage={{ to: "/app/forms", label: t("dashboard.forms.fullPage") }}
      filtered={filtered}
      onClear={() => paging.change(() => (setText(""), setAccess("all"), setStatus("all")))}
      filters={
        <>
          <TextInput label={t("dashboard.forms.name")} placeholder={t("dashboard.forms.namePlaceholder")} value={text} autoComplete="off" onChange={(event) => paging.change(() => setText(event.target.value))} />
          <div className={filterGrid}>
            <Select
              label={t("dashboard.forms.access")}
              value={access}
              options={[{ value: "all", label: t("dashboard.forms.anyAccess") }, { value: "create", label: t("dashboard.forms.canCreate") }, ...(designer ? [{ value: "design", label: t("dashboard.forms.canDesign") }] : [])]}
              onValueChange={(value) => paging.change(() => setAccess(value))}
            />
            <Select
              label={t("dashboard.common.status")}
              value={status}
              options={[
                { value: "all", label: t("dashboard.common.allStatuses") },
                { value: "published", label: t("dashboard.forms.published") },
                { value: "unpublished", label: t("dashboard.forms.notPublished") },
              ]}
              onValueChange={(value) => paging.change(() => setStatus(value))}
            />
          </div>
        </>
      }
      loading={forms.isPending}
      error={forms.error}
      onRetry={() => void forms.refetch()}
      onRefresh={() => void forms.refetch()}
      page={data}
      itemCount={data?.items.length ?? 0}
      noun={t("dashboard.forms.noun")}
      busy={forms.isFetching}
      onPage={paging.setCursor}
    >
      {data && Number(data.totalCount) === 0 ? <EmptyState title={filtered ? t("dashboard.forms.noneMatch") : t("dashboard.forms.noneYet")}>{filtered ? t("dashboard.forms.noneMatchHelp") : t("dashboard.forms.noneYetHelp")}</EmptyState> : null}
      {data && Number(data.totalCount) > 0 ? (
        <DataTable<FormDefinitionSummaryResponse>
          caption={t("dashboard.forms.caption")}
          rows={[...data.items]}
          rowKey={(row) => row.formDefinitionId}
          stickyActions
          columns={[
            { key: "name", header: t("dashboard.common.form"), isRowHeader: true, render: (row) => (row.formDefinitionName ? <FormName source={formNameOf({ ...row, formDefinitionName: row.formDefinitionName })} /> : t("dashboard.common.unnamedForm")) },
            { key: "version", header: t("dashboard.forms.columnVersion"), render: (row) => (row.currentVersionNumber === null || row.currentVersionNumber === undefined ? <Badge tone="neutral">{t("dashboard.forms.notPublished")}</Badge> : t("dashboard.forms.versionNumber", { version: String(row.currentVersionNumber) })) },
            { key: "access", header: t("dashboard.forms.access"), render: (row) => [row.canCreateRecord ? t("dashboard.forms.accessCreate") : null, row.canDesign ? t("dashboard.forms.accessDesign") : null].filter(Boolean).join(t("dashboard.forms.accessSeparator")) },
            {
              key: "actions",
              header: t("dashboard.forms.columnActions"),
              isActions: true,
              render: (row) => (
                <span className="flex justify-end gap-3">
                  {row.canCreateRecord && row.currentVersionNumber !== null && row.currentVersionNumber !== undefined ? (
                    <Link to="/app/forms/$formDefinitionId/records/new" params={{ formDefinitionId: row.formDefinitionId }} className="underline underline-offset-4" aria-label={t("dashboard.forms.newRecordFor", { form: formNameText(formNameOf(row)) })}>
                      {t("dashboard.forms.newRecord")}
                    </Link>
                  ) : null}
                  {row.canDesign ? (
                    <Link to="/app/forms/$formDefinitionId/design" params={{ formDefinitionId: row.formDefinitionId }} className="underline underline-offset-4" aria-label={t("dashboard.forms.designForm", { form: formNameText(formNameOf(row)) })}>
                      {t("dashboard.forms.design")}
                    </Link>
                  ) : null}
                </span>
              ),
            },
          ]}
        />
      ) : null}
    </DashboardSection>
  );
}
