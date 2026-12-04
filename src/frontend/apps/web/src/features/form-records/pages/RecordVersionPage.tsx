import { DOWNLOAD_PATH, presentError, resolvePath, useApi } from "@enterpriseforms/app-runtime";
import type { RecordRestoreResponse, RecordVersionViewResponse } from "@enterpriseforms/api-client";
import { FormLanguageSelector, FormRenderer, UserValue, contentNode, useFormDisplayLanguageState, valueStatusesOf, type FormLayout, type RendererCatalog } from "@enterpriseforms/form-renderer";
import { ActionIcons, Badge, Button, Card, DescriptionList, LoadingBlock, PageHeader, StatusMessage, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { useMemo, useState } from "react";
import { Link, useParams } from "@tanstack/react-router";
import { FORM_NAME_SLOT, FormName } from "../../form-catalog";
import { ErrorPanel } from "../../support";
import { actorText, changeText, otherRecordedValues } from "../components/historyModel";
import { RestoreVersionAction } from "../components/RecordRestore";
import { formatDateTime, recordStatusLabel } from "../components/recordList";
import { RegionMessage } from "../components/RegionMessage";
import { parseProjectionLayout, toGroupInfos, toGroups, toRendererFields, toValueMap } from "../components/recordModel";
import { useText } from "../i18n";
import { enabledKeysOf, useCatalog } from "../../user-preferences";

/**
 * Phase C6 M2 — one earlier version of a record, read-only. The server shows it only after the Authorization Authority has
 * checked that version's saved content, and only to someone who can read the whole record now. Field names and the
 * arrangement of the form are today's; the values, documents and status are the version's. Phase C6 M3: the owner of a Draft
 * record can restore this version as a new version (the server checks every condition again).
 */
export function RecordVersionPage() {
  useFormatter();
  const t = useText();
  const { formRecordId, contentRevision } = useParams({ from: "/app/records/$formRecordId/versions/$contentRevision" });
  const revision = Number(contentRevision);
  const api = useApi();
  const version = useQuery<RecordVersionViewResponse>({
    queryKey: ["records", "version", formRecordId, revision],
    queryFn: ({ signal }) => api.records.version(formRecordId, revision, signal).then((r) => r.result),
    enabled: Number.isInteger(revision) && revision > 0,
    retry: false,
  });
  // The current record (permissions and status) decides whether Restore is offered; the server decides whether it happens.
  const current = useQuery({ queryKey: ["records", "projection", formRecordId], queryFn: () => api.records.projection(formRecordId).then((r) => r.result), retry: false });
  const [restored, setRestored] = useState<RecordRestoreResponse | null>(null);
  const parsedVersion = useMemo(() => (version.data ? parseProjectionLayout(version.data.projection) : { layout: null, error: null }), [version.data]);
  const versionFields = useMemo(() => (version.data ? toRendererFields(version.data.projection.fields) : undefined), [version.data]);
  // Phase C14 (OD-C14-15 B): the form display language of this view, from the version's authorized projection.
  // OD-C14b-6: a language the organization disabled is not offered as a new form display language.
  const languages = useCatalog("languages");
  const display = useFormDisplayLanguageState(parsedVersion.layout, versionFields, enabledKeysOf(languages.data));
  // Phase C14b (§4G, m3): the server's CURRENT availability statuses of this version's stored values (historical labels are kept;
  // statuses describe today's organization policy), and the catalogue types it could not verify.
  const catalog = useMemo<RendererCatalog | undefined>(() => {
    const record = version.data?.projection.record;
    return record ? { valueStatuses: valueStatusesOf(record.values), integrityUnverifiedTypes: record.catalogIntegrityUnverifiedTypes ?? [] } : undefined;
  }, [version.data]);
  const back = (
    <Link to="/app/records/$formRecordId" params={{ formRecordId }} search={{ tab: "history" }}>
      <Button variant="secondary">{t("formRecords.version.backToHistory")}</Button>
    </Link>
  );

  if (!Number.isInteger(revision) || revision < 1) {
    return <VersionUnavailable formRecordId={formRecordId} title={t("formRecords.version.invalidTitle")} detail={t("formRecords.version.invalidNumber")} />;
  }
  if (version.isPending) {
    return <LoadingBlock label={t("formRecords.version.checking", { version: String(revision) })} />;
  }
  if (version.isError) {
    const error = presentError(version.error);
    if (error.status === 404) {
      return <VersionUnavailable formRecordId={formRecordId} title={t("formRecords.version.invalidTitle")} detail={t("formRecords.version.notFound")} />;
    }
    // Phase C16 (OD-AI-9): content deleted by an approved retention purge is a planned deletion, never shown as an integrity failure.
    if (error.code === "RECORD_PURGED") {
      return <VersionUnavailable formRecordId={formRecordId} title={t("formRecords.version.purgedTitle")} detail={t("formRecords.version.purgedBody")} />;
    }
    if (error.code === "INTEGRITY_VERIFICATION_FAILED" || error.code === "INTEGRITY_QUARANTINE") {
      return <VersionUnavailable formRecordId={formRecordId} tone="danger" title={t("formRecords.version.unverifiedTitle")} detail={t("formRecords.version.unverifiedBody")} />;
    }
    if (error.code === "HISTORIC_VERSION_UNVERIFIABLE" || error.code === "KEY_UNAVAILABLE" || error.code === "ENCRYPTION_UNAVAILABLE") {
      return <VersionUnavailable formRecordId={formRecordId} title={t("formRecords.version.keyTitle")} detail={t("formRecords.version.keyBody")} />;
    }
    return <ErrorPanel error={version.error} onRetry={() => void version.refetch()} />;
  }

  const data = version.data;
  const projection = data.projection;
  const item = data.version;
  const { layout, error } = parsedVersion;
  const currentRevision = Number(data.currentContentRevision);
  const change = changeText(item);
  const others = layout ? otherRecordedValues(layout, projection.record.values, projection.fields) : [];
  const documentsOf = (fieldDefinitionId: string) => projection.documents.filter((document) => document.fieldDefinitionId === fieldDefinitionId);

  return (
    <>
      <PageHeader
        title={<FormName form={projection} />}
        lead={t("formRecords.version.lead", { version: String(revision), current: String(currentRevision) })}
        actions={
          <>
            {back}
            {item.isCurrent ? null : (
              <Link to="/app/records/$formRecordId/compare" params={{ formRecordId }} search={{ from: revision, to: currentRevision }}>
                <Button variant="secondary">{t("formRecords.version.compareWithCurrent")}</Button>
              </Link>
            )}
            <Link to="/app/records/$formRecordId" params={{ formRecordId }}>
              <Button>{t("formRecords.version.openCurrent")}</Button>
            </Link>
          </>
        }
      />
      {restored ? (
        <div className="mb-4">
          <StatusMessage
            tone="success"
            title={t("formRecords.version.restoredTitle", { version: String(revision), newVersion: String(restored.contentRevision) })}
            actions={
              <>
                <Link to="/app/records/$formRecordId/edit" params={{ formRecordId }}>
                  <Button size="sm" icon={ActionIcons.edit}>{t("formRecords.version.editRecord")}</Button>
                </Link>
                <Link to="/app/records/$formRecordId" params={{ formRecordId }} search={{ tab: "history" }}>
                  <Button size="sm" variant="secondary">{t("formRecords.version.history")}</Button>
                </Link>
              </>
            }
          >
            {t("formRecords.version.restoredBody")}
          </StatusMessage>
        </div>
      ) : null}
      <div className="mb-4 flex flex-col gap-3">
        <StatusMessage tone={item.isCurrent ? "info" : "warning"} title={item.isCurrent ? t("formRecords.version.currentTitle", { version: String(revision) }) : t("formRecords.version.earlierTitle", { version: String(revision), current: String(currentRevision) })}>
          {t("formRecords.version.savedBy", { time: formatDateTime(item.acceptedOn), actor: actorText(item) })}
        </StatusMessage>
        {restored ? null : (
          <div className="flex flex-wrap items-start gap-2">
            <RestoreVersionAction formRecordId={formRecordId} version={item} projection={current.data} onRestored={setRestored} />
          </div>
        )}
      </div>
      {Number(data.retentionDisposedValueCount ?? 0) > 0 ? (
        <div className="mb-4">
          <StatusMessage tone="info" title={t("formRecords.version.disposedTitle")}>
            {t("formRecords.version.disposedBody", { count: String(data.retentionDisposedValueCount) })}
          </StatusMessage>
        </div>
      ) : null}
      <Card title={t("formRecords.version.about")} aria-label={t("formRecords.version.about")} className="mb-4">
        <div className="flex flex-wrap gap-2">
          <Badge tone="neutral">{t("formRecords.version.badgeVersion", { version: String(revision) })}</Badge>
          <Badge tone="success">{t("formRecords.version.checked")}</Badge>
          <Badge tone="neutral">{t("formRecords.version.statusInVersion", { status: recordStatusLabel(projection.lifecycle?.status ?? projection.record.recordStatus) })}</Badge>
        </div>
        <DescriptionList
          items={[
            { term: t("formRecords.version.reference"), detail: projection.summary?.recordReference ?? t("formRecords.common.empty") },
            { term: t("formRecords.version.saved"), detail: formatDateTime(item.acceptedOn) },
            { term: t("formRecords.version.by"), detail: actorText(item) },
            { term: t("formRecords.version.change"), detail: change.note ? t("formRecords.version.changeWithNote", { change: change.text, note: change.note }) : change.text },
          ]}
        />
        <p className="text-sm text-muted">{t("formRecords.version.aboutNote")}</p>
      </Card>
      {error ? (
        <StatusMessage tone="danger" title={t("formRecords.version.layoutError")}>
          {/* The parser's message is a technical English diagnostic (no code). */}
          <span lang="en">{error}</span>
        </StatusMessage>
      ) : null}
      {layout ? (
        <Card title={t("formRecords.version.details", { version: String(revision) })} aria-label={t("formRecords.version.details", { version: String(revision) })} className="mb-4">
          <FormLanguageSelector className="mb-4" offered={display.offered} value={display.language} onChange={display.choose} />
          <FormRenderer
            catalog={catalog}
            displayLanguage={display.language}
            layout={layout as FormLayout}
            fields={toRendererFields(projection.fields)}
            values={toValueMap(projection.record)}
            groups={toGroups(projection.record)}
            groupInfos={toGroupInfos(projection.record.groups)}
            readOnly
            applyRules={false}
            renderRelatedList={(element, text) => (
              <p key={element.formRelationshipDefinitionId} className="rounded-control border border-line bg-page px-3 py-2 text-sm text-muted">
                <RegionMessage message={t("formRecords.version.relatedNotPart", { label: FORM_NAME_SLOT })} label={text.label(element)} fallbackLabel={t("formRecords.common.relatedRecords")} text={text} />
              </p>
            )}
            renderDocumentCollection={(element, field, text) => {
              const documents = documentsOf(element.fieldDefinitionId);
              return (
                <div key={element.fieldDefinitionId} className="rounded-control border border-line bg-page px-3 py-2">
                  <p className="font-medium">{text.label(element) ? contentNode(text.label(element), text.region.lang) : field?.fieldDisplayName || t("formRecords.common.documents")}</p>
                  {documents.length === 0 ? (
                    <p className="text-sm text-muted">
                      <RegionMessage message={t("formRecords.version.noDocuments")} label={null} fallbackLabel="" text={text} />
                    </p>
                  ) : (
                    <ul className="mt-1 flex flex-col gap-1 text-sm">
                      {documents.map((document) => (
                        <li key={`${document.fileAttachmentId}-${document.currentVersionNumber}`} className="flex flex-wrap items-center gap-2">
                          <span>{document.originalFileName}</span>
                          <span className="text-muted">
                            <RegionMessage message={t("formRecords.version.documentVersion", { version: String(document.currentVersionNumber) })} label={null} fallbackLabel="" text={text} />
                          </span>
                          {document.isDisposedByRetention ? (
                            <span className="text-muted">
                              <RegionMessage message={t("formRecords.version.documentDisposed")} label={null} fallbackLabel="" text={text} />
                            </span>
                          ) : (
                            <a href={`${resolvePath(DOWNLOAD_PATH, { formRecordId, fileAttachmentId: document.fileAttachmentId })}?versionNumber=${document.currentVersionNumber}`} download={document.originalFileName} className="underline underline-offset-4" aria-label={t("formRecords.version.downloadLabel", { fileName: document.originalFileName, version: String(document.currentVersionNumber) })}>
                              <RegionMessage message={t("formRecords.version.download")} label={null} fallbackLabel="" text={text} />
                            </a>
                          )}
                        </li>
                      ))}
                    </ul>
                  )}
                </div>
              );
            }}
          />
        </Card>
      ) : null}
      {others.length > 0 ? (
        <Card title={t("formRecords.version.otherValues")} aria-label={t("formRecords.version.otherValues")} className="mb-4">
          <p className="text-sm text-muted">{t("formRecords.version.otherValuesNote")}</p>
          <DescriptionList items={others.map((other) => ({ term: other.retired ? t("formRecords.version.retired", { label: other.label }) : other.label, detail: other.value ? <UserValue>{other.value}</UserValue> : t("formRecords.common.empty") }))} />
        </Card>
      ) : null}
    </>
  );
}

function VersionUnavailable({ formRecordId, title, detail, tone = "info" }: { formRecordId: string; title: string; detail: string; tone?: "info" | "danger" }) {
  const t = useText();
  return (
    <>
      <PageHeader title={t("formRecords.version.pageTitle")} lead={t("formRecords.version.readOnly")} />
      <StatusMessage tone={tone} title={title}>
        {detail}
      </StatusMessage>
      <div className="mt-3 flex gap-2">
        <Link to="/app/records/$formRecordId" params={{ formRecordId }}>
          <Button variant="secondary">{t("formRecords.common.backToRecord")}</Button>
        </Link>
        <Link to="/app/records">
          <Button variant="ghost">{t("formRecords.version.myRecords")}</Button>
        </Link>
      </div>
    </>
  );
}
