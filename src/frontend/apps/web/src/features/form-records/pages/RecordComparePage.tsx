import { useApi } from "@enterpriseforms/app-runtime";
import type { RecordVersionListResponse, RecordVersionViewResponse } from "@enterpriseforms/api-client";
import { UserValue } from "@enterpriseforms/form-renderer";
import { Badge, Button, Card, Checkbox, DataTable, LoadingBlock, PageHeader, Select, StatusMessage, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { Link, useNavigate, useParams, useSearch } from "@tanstack/react-router";
import { useMemo, useState } from "react";
import { FormName } from "../../form-catalog";
import { ErrorPanel } from "../../support";
import { compareDocuments, compareRows, type CompareRow } from "../components/compareModel";
import { useText } from "../i18n";

/**
 * Phase C16 FR-C6-06 — two versions of a record side by side. Each side is the server's verified version view (the same endpoint as
 * the version page): only a person who may read the whole record now gets it, after any record challenge, and protected values are
 * released only as that view releases them. The comparison is computed here from the two authorized projections and shows nothing
 * else; values are matched by stable field and entry identity.
 */
export function RecordComparePage() {
  useFormatter();
  const t = useText();
  const api = useApi();
  const navigate = useNavigate();
  const { formRecordId } = useParams({ from: "/app/records/$formRecordId/compare" });
  const search = useSearch({ from: "/app/records/$formRecordId/compare" });
  const [onlyDifferences, setOnlyDifferences] = useState(true);
  const versions = useQuery<RecordVersionListResponse>({ queryKey: ["records", "versions", formRecordId, "compare"], queryFn: ({ signal }) => api.records.versions(formRecordId, undefined, signal).then((r) => r.result), retry: false });
  const current = versions.data ? Number(versions.data.currentContentRevision) : undefined;
  const from = search.from;
  const to = search.to ?? current;
  const valid = from !== undefined && to !== undefined && from !== to;
  const left = useQuery<RecordVersionViewResponse>({ queryKey: ["records", "version", formRecordId, from], queryFn: ({ signal }) => api.records.version(formRecordId, from!, signal).then((r) => r.result), enabled: valid, retry: false });
  const right = useQuery<RecordVersionViewResponse>({ queryKey: ["records", "version", formRecordId, to], queryFn: ({ signal }) => api.records.version(formRecordId, to!, signal).then((r) => r.result), enabled: valid, retry: false });
  const rows = useMemo(() => (left.data && right.data ? compareRows(left.data.projection, right.data.projection) : []), [left.data, right.data]);
  const documents = useMemo(() => (left.data && right.data ? compareDocuments(left.data.projection, right.data.projection) : []), [left.data, right.data]);
  const shown = onlyDifferences ? rows.filter((row) => row.changed) : rows;
  const options = (versions.data?.versions ?? []).map((item) => ({
    value: String(item.contentRevision),
    label: item.isCurrent ? t("formRecords.compare.currentOption", { version: String(item.contentRevision) }) : t("formRecords.compare.versionOption", { version: String(item.contentRevision) }),
  }));
  const choose = (next: { from?: number | undefined; to?: number | undefined }) => void navigate({ to: "/app/records/$formRecordId/compare", params: { formRecordId }, search: { from, to, ...next } });
  const value = (row: CompareRow, side: "left" | "right") => {
    const text = side === "left" ? row.left : row.right;
    const encrypted = side === "left" ? row.leftEncrypted : row.rightEncrypted;
    return (
      <span className="flex flex-col gap-1">
        {/* Stored data: language unknown, bidi-isolated, never translated (C14 M2). */}
        <UserValue className="break-words">{text}</UserValue>
        {encrypted ? <Badge tone="neutral">{t("formRecords.restore.encrypted")}</Badge> : null}
      </span>
    );
  };
  const failed = versions.error ?? left.error ?? right.error;

  return (
    <>
      <PageHeader
        title={right.data ? <FormName form={right.data.projection} /> : t("formRecords.compare.title")}
        lead={valid ? t("formRecords.compare.lead", { from: String(from), to: String(to) }) : t("formRecords.compare.title")}
        actions={
          <Link to="/app/records/$formRecordId" params={{ formRecordId }} search={{ tab: "history" }}>
            <Button variant="secondary">{t("formRecords.version.backToHistory")}</Button>
          </Link>
        }
      />
      <Card title={t("formRecords.compare.title")} aria-label={t("formRecords.compare.title")} className="mb-4">
        <div className="grid gap-3 sm:grid-cols-2">
          <Select label={t("formRecords.compare.from")} value={from === undefined ? undefined : String(from)} options={options} onValueChange={(next) => choose({ from: Number(next) })} />
          <Select label={t("formRecords.compare.to")} value={to === undefined ? undefined : String(to)} options={options} onValueChange={(next) => choose({ to: Number(next) })} />
        </div>
        <Checkbox label={t("formRecords.compare.onlyDifferences")} checked={onlyDifferences} onCheckedChange={setOnlyDifferences} />
      </Card>
      {failed ? <ErrorPanel error={failed} onRetry={() => void Promise.all([versions.refetch(), left.refetch(), right.refetch()])} /> : null}
      {!failed && versions.data && !valid ? <StatusMessage tone="info" title={t("formRecords.compare.invalid")} /> : null}
      {valid && !failed && (left.isPending || right.isPending) ? <LoadingBlock label={t("formRecords.compare.loading", { from: String(from), to: String(to) })} /> : null}
      {left.data && right.data && valid ? (
        <div className="flex flex-col gap-4">
          <DataTable
            caption={t("formRecords.compare.caption", { from: String(from), to: String(to) })}
            rowKey={(row) => row.key}
            rows={shown}
            emptyMessage={t("formRecords.compare.noDifferences")}
            columns={[
              {
                key: "field",
                header: t("formRecords.compare.field"),
                isRowHeader: true,
                render: (row) => (
                  <span className="flex flex-col gap-1">
                    <bdi dir="auto">{row.label}</bdi>
                    {row.sectionLabel ? <span className="text-xs text-muted">{t("formRecords.compare.entry", { section: row.sectionLabel, position: String(row.entryPosition) })}</span> : null}
                    {row.inCurrentForm ? null : <Badge tone="warning">{t("formRecords.compare.otherField")}</Badge>}
                  </span>
                ),
              },
              { key: "left", header: t("formRecords.compare.version", { version: String(from) }), render: (row) => value(row, "left") },
              { key: "right", header: t("formRecords.compare.version", { version: String(to) }), render: (row) => value(row, "right") },
              { key: "difference", header: t("formRecords.compare.difference"), render: (row) => (row.changed ? <Badge tone="warning">{t("formRecords.compare.changed")}</Badge> : t("formRecords.compare.same")) },
            ]}
          />
          {documents.length > 0 ? (
            <DataTable
              caption={t("formRecords.compare.documentsCaption", { from: String(from), to: String(to) })}
              rowKey={(row) => row.fileAttachmentId}
              rows={onlyDifferences ? documents.filter((row) => row.changed) : documents}
              emptyMessage={t("formRecords.compare.noDifferences")}
              columns={[
                { key: "left", header: t("formRecords.compare.version", { version: String(from) }), isRowHeader: true, render: (row) => (row.leftName === null ? <span className="text-muted">{t("formRecords.compare.notInVersion")}</span> : <span><UserValue>{row.leftName}</UserValue> · {t("formRecords.compare.versionOption", { version: String(row.leftVersion) })}</span>) },
                { key: "right", header: t("formRecords.compare.version", { version: String(to) }), render: (row) => (row.rightName === null ? <span className="text-muted">{t("formRecords.compare.notInVersion")}</span> : <span><UserValue>{row.rightName}</UserValue> · {t("formRecords.compare.versionOption", { version: String(row.rightVersion) })}</span>) },
                { key: "difference", header: t("formRecords.compare.difference"), render: (row) => (row.changed ? <Badge tone="warning">{t("formRecords.compare.changed")}</Badge> : t("formRecords.compare.same")) },
              ]}
            />
          ) : null}
        </div>
      ) : null}
    </>
  );
}
