import { useApi, useSession } from "@enterpriseforms/app-runtime";
import type { RecordProjectionResponse } from "@enterpriseforms/api-client";
import { FormLanguageSelector, FormRenderer, createFormText, valueStatusesOf, type RendererCatalog, interfaceAttributes, sentinel, useFormDisplayLanguage, withFragment, type DocumentElement, type FormLayout, type FormTextResolver, type RelatedElement, type ShownText } from "@enterpriseforms/form-renderer";
import { ActionIcons, Badge, Button, Card, DescriptionList, LoadingBlock, PageHeader, StatusMessage, Tabs, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { Link, useNavigate, useParams, useSearch } from "@tanstack/react-router";
import { useEffect, useId, useMemo, useState, type ReactNode } from "react";
import { langAttributes, useRenderedLanguage } from "@enterpriseforms/i18n";
import { RecordActivity } from "../../audit";
import { exportScopeState } from "../../exports";
import { DocumentCollection } from "../../documents";
import { FORM_NAME_SLOT, FormName } from "../../form-catalog";
import { ChildRecordList } from "../../related-forms";
import { RecordAccessPanel, RecordChallengeStatus, RequestAccessDialog } from "../../sharing";
import { enabledKeysOf, useCatalog } from "../../user-preferences";
import { ErrorPanel } from "../../support";
import { CopyReference } from "../components/CopyReference";
import { RegionMessage } from "../components/RegionMessage";
import { ViewLayoutNotice, layoutBadgeText } from "../components/VersionLayoutNotice";
import { LifecycleActions } from "../components/LifecycleActions";
import { RecordHistory } from "../components/RecordHistory";
import { formatDateTime, recordStatusLabel } from "../components/recordList";
import { parseProjectionLayout, toGroupInfos, toGroups, toRendererFields, toValueMap } from "../components/recordModel";
import type { RecordTab } from "../components/recordTabs";
import { lookup, useText } from "../i18n";

/** `lang`/`dir` attributes of a shown form text, for a label rendered outside the form region. */
const labelAttributes = (shown: ShownText | null) => (shown ? { lang: shown.lang, dir: shown.dir } : undefined);

/**
 * PG-016 record workspace (C-30): a summary of the record plus sections for its details, related records, documents,
 * sharing and activity. Everything shown comes from the verified, authorized projection — a partial (shared) view
 * receives only the shared fields and documents, never related lists, so those sections simply do not appear.
 * Phase C14 (OD-C14-15 B): the form display language is chosen per view from the languages this projection offers and kept in the
 * address as `formLang`; it changes presentation only.
 */
export function RecordPage() {
  const t = useText();
  const { formRecordId } = useParams({ from: "/app/records/$formRecordId" });
  const search = useSearch({ from: "/app/records/$formRecordId" });
  const navigate = useNavigate();
  const api = useApi();
  const session = useSession();
  const projection = useQuery({ queryKey: ["records", "projection", formRecordId], queryFn: () => api.records.projection(formRecordId).then((r) => r.result) });
  const [savedNotice, setSavedNotice] = useState(false);
  const [lifecycleNotice, setLifecycleNotice] = useState<string | null>(null);
  // C11 WP1 (PG-065): ask the owner or an access manager for more access to this discoverable record.
  const [requestingAccess, setRequestingAccess] = useState(false);
  const parsed = useMemo(() => (projection.data ? parseProjectionLayout(projection.data) : { layout: null, error: null }), [projection.data]);
  const rendererFields = useMemo(() => (projection.data ? toRendererFields(projection.data.fields) : undefined), [projection.data]);
  // OD-C14b-6: a language the organization disabled is not offered as a new form display language.
  const languages = useCatalog("languages");
  const display = useFormDisplayLanguage(parsed.layout, { fields: rendererFields, requested: search.formLang, enabledLanguages: enabledKeysOf(languages.data) });
  // Phase C14b (§4G, m3): the server's availability statuses of stored values, and the catalogue types it could not verify.
  const catalog = useMemo<RendererCatalog | undefined>(() => (projection.data ? { valueStatuses: valueStatusesOf(projection.data.record.values), integrityUnverifiedTypes: projection.data.record.catalogIntegrityUnverifiedTypes ?? [] } : undefined), [projection.data]);
  const formText = useMemo(() => (parsed.layout ? createFormText(parsed.layout, display.language) : null), [parsed.layout, display.language]);
  useEffect(() => {
    if (search.saved) {
      // Confirm once, then drop the flag from the URL so a reload does not repeat it.
      setSavedNotice(true);
      void navigate({ to: "/app/records/$formRecordId", params: { formRecordId }, search: (current) => ({ ...current, saved: undefined }), replace: true });
    }
  }, [search.saved, formRecordId, navigate]);

  if (projection.isPending) {
    return <LoadingBlock label={t("formRecords.view.verifying")} />;
  }
  if (projection.isError) {
    return <ErrorPanel error={projection.error} onRetry={() => void projection.refetch()} />;
  }
  const data = projection.data;
  const { layout, error } = parsed;
  // Phase C6 M1: Submitted and Archived records are locked; the server decides, this only follows its verified state.
  const contentEditable = data.lifecycle?.contentEditable !== false;
  const relatedElements = layout ? relatedListsOf(layout) : [];
  const documentElements = layout ? documentCollectionsOf(layout) : [];
  const relationshipsById = new Map(data.relationships.map((relationship) => [relationship.formRelationshipDefinitionId, relationship]));
  // Activity and history both need full read of the record (a shared view never has them, and the server refuses them anyway).
  // Phase C6 M2: history is part of the record's content, so only a person who can read the whole record sees it (a shared view never does).
  const sections: RecordTab[] = ["details", ...(relatedElements.length > 0 ? (["related"] as const) : []), ...(documentElements.length > 0 ? (["documents"] as const) : []), "sharing", ...(data.permissions.isCompleteProjection ? (["activity", "history"] as const) : [])];
  const tab: RecordTab = search.tab && sections.includes(search.tab) ? search.tab : "details";
  const showTab = (next: RecordTab) => void navigate({ to: "/app/records/$formRecordId", params: { formRecordId }, search: (current) => ({ ...current, tab: next === "details" ? undefined : next }), replace: true });
  const chooseLanguage = (code: string) => void navigate({ to: "/app/records/$formRecordId", params: { formRecordId }, search: (current) => ({ ...current, formLang: code === display.defaultLanguage ? undefined : code }), replace: true });

  const renderDocuments = (element: DocumentElement) => {
    const field = data.fields.find((candidate) => candidate.fieldDefinitionId === element.fieldDefinitionId);
    const shown = formText?.label(element) ?? null;
    return <DocumentCollection key={`${formRecordId}:${element.fieldDefinitionId}`} formRecordId={formRecordId} fieldDefinitionId={element.fieldDefinitionId} label={shown?.text || field?.fieldDisplayName || t("formRecords.common.documents")} labelAttributes={labelAttributes(shown)} documents={data.documents.filter((document) => document.fieldDefinitionId === element.fieldDefinitionId)} policy={element.upload} documentSecurity={element.documentSecurity} canEdit={data.permissions.canEdit && contentEditable} contentRevision={Number(data.record.contentRevision)} editLayoutVersionId={data.editLayoutVersionId ?? null} onChanged={() => void projection.refetch()} replaceableIds={data.replaceableDocumentIds ?? []} />;
  };

  return (
    <>
      <PageHeader
        title={<FormName form={data} />}
        lead={data.parentFormRecordId ? t("formRecords.view.leadChild") : t("formRecords.view.lead")}
        actions={
          <>
            {data.parentFormRecordId ? (
              <Link to="/app/records/$formRecordId" params={{ formRecordId: data.parentFormRecordId }} search={{ tab: "related" }}>
                <Button variant="ghost">{t("formRecords.view.parent")}</Button>
              </Link>
            ) : null}
            <Button variant="secondary" aria-label={t("formRecords.view.refreshLabel")} busy={projection.isFetching} onClick={() => void projection.refetch()}>
              {t("formRecords.common.refresh")}
            </Button>
            <LifecycleActions formRecordId={formRecordId} data={data} onDone={setLifecycleNotice} />
            {data.permissions.canEdit && contentEditable ? (
              <Link to="/app/records/$formRecordId/edit" params={{ formRecordId }} search={display.requestedHonoured && search.formLang ? { formLang: search.formLang } : {}}>
                <Button icon={ActionIcons.edit}>{t("formRecords.view.edit")}</Button>
              </Link>
            ) : !data.permissions.isCompleteProjection && data.permissions.canEditSharedFields && contentEditable ? (
              <Link to="/app/records/$formRecordId/edit" params={{ formRecordId }} search={display.requestedHonoured && search.formLang ? { formLang: search.formLang } : {}}>
                <Button icon={ActionIcons.edit}>{t("formRecords.view.editShared")}</Button>
              </Link>
            ) : null}
            {/* Phase C12 (PG-016 entry point): the server decides whether this record can be exported (export_records and read). The record id
                travels in navigation state bound to this organization, never in the address (like PG-015's results). */}
            {session.hasCapability("records.discover") && session.session?.organizationId ? (
              <Link to="/app/exports/new" state={exportScopeState(session.session.organizationId, [formRecordId], "record")}>
                <Button variant="secondary">{t("formRecords.view.export")}</Button>
              </Link>
            ) : null}
            {!data.permissions.canManageAccess ? (
              <Button variant="secondary" onClick={() => setRequestingAccess(true)}>
                {t("formRecords.view.requestAccess")}
              </Button>
            ) : null}
          </>
        }
      />
      {requestingAccess ? <RequestAccessDialog formRecordId={formRecordId} onClose={() => setRequestingAccess(false)} /> : null}
      {savedNotice ? (
        <div className="mb-4">
          <StatusMessage tone="success" title={t("formRecords.view.savedTitle")} actions={<Button size="sm" variant="ghost" onClick={() => setSavedNotice(false)}>{t("formRecords.common.dismiss")}</Button>}>
            {t("formRecords.view.savedBody")}
          </StatusMessage>
        </div>
      ) : null}
      {lifecycleNotice ? (
        <div className="mb-4">
          <StatusMessage tone="success" title={lifecycleNotice} actions={<Button size="sm" variant="ghost" onClick={() => setLifecycleNotice(null)}>{t("formRecords.common.dismiss")}</Button>}>
            {t("formRecords.view.lifecycleBody")}
          </StatusMessage>
        </div>
      ) : null}
      {!contentEditable ? (
        <div className="mb-4">
          <StatusMessage tone="info" title={data.lifecycle?.status === "Archived" ? t("formRecords.view.archivedTitle") : t("formRecords.view.submittedTitle")}>
            {data.lifecycle?.status === "Archived" ? t("formRecords.view.archivedBody") : t("formRecords.view.submittedBody")}
          </StatusMessage>
        </div>
      ) : null}
      <RecordSummary data={data} formRecordId={formRecordId} />
      {error ? (
        <StatusMessage tone="danger" title={t("formRecords.common.layoutError")}>
          {/* The parser's message is a technical English diagnostic (no code). */}
          <span lang="en">{error}</span>
        </StatusMessage>
      ) : null}
      <Tabs
        label={t("formRecords.view.sections")}
        value={tab}
        onValueChange={(value) => showTab(value as RecordTab)}
        items={[
          {
            value: "details",
            label: t("formRecords.view.tabDetails"),
            content: layout ? (
              <div className="flex flex-col gap-4">
                <FormLanguageSelector offered={display.offered} value={display.language} onChange={chooseLanguage} />
                <FormRenderer
                  catalog={catalog}
                  layout={layout}
                  fields={rendererFields ?? []}
                  values={toValueMap(data.record)}
                  groups={toGroups(data.record)}
                  groupInfos={toGroupInfos(data.record.groups)}
                  readOnly
                  applyRules={data.permissions.isCompleteProjection}
                  displayLanguage={display.language}
                  renderRelatedList={(element, text) => (
                    <SectionPointer
                      label={<RegionMessage message={FORM_NAME_SLOT} label={text.label(element)} fallbackLabel={relationshipsById.get(element.formRelationshipDefinitionId)?.relationshipDisplayName || t("formRecords.common.relatedRecords")} text={text} />}
                      labelText={text.label(element)?.text || relationshipsById.get(element.formRelationshipDefinitionId)?.relationshipDisplayName || t("formRecords.common.relatedRecords")}
                      target={t("formRecords.view.tabRelated")}
                      text={text}
                      onOpen={() => showTab("related")}
                    />
                  )}
                  renderDocumentCollection={(element, field, text) => {
                    const count = data.documents.filter((document) => document.fieldDefinitionId === element.fieldDefinitionId).length;
                    const fallback = field?.fieldDisplayName || t("formRecords.common.documents");
                    return (
                      <SectionPointer
                        label={<RegionMessage message={FORM_NAME_SLOT} label={text.label(element)} fallbackLabel={fallback} text={text} />}
                        labelText={text.label(element)?.text || fallback}
                        detail={t("formRecords.view.documentCount", { count })}
                        target={t("formRecords.view.tabDocuments")}
                        text={text}
                        onOpen={() => showTab("documents")}
                      />
                    );
                  }}
                />
              </div>
            ) : null,
          },
          ...(relatedElements.length > 0
            ? [
                {
                  value: "related",
                  label: t("formRecords.view.tabRelated"),
                  content: (
                    <div className="flex flex-col gap-4">
                      {relatedElements.map((element) => {
                        const relationship = relationshipsById.get(element.formRelationshipDefinitionId);
                        const shown = formText?.label(element) ?? null;
                        return relationship ? (
                          <ChildRecordList key={element.formRelationshipDefinitionId} parentFormRecordId={formRecordId} relationship={relationship} label={shown?.text ?? element.label} labelAttributes={labelAttributes(shown)} canEdit={data.permissions.canEdit && contentEditable} summaryFieldKeys={element.summaryFieldKeys} />
                        ) : (
                          <p key={element.formRelationshipDefinitionId} className="text-sm text-muted">
                            {t("formRecords.view.listUnavailable", { label: shown?.text ?? element.label })}
                          </p>
                        );
                      })}
                    </div>
                  ),
                },
              ]
            : []),
          ...(documentElements.length > 0 ? [{ value: "documents", label: t("formRecords.view.tabDocuments"), content: <div className="flex flex-col gap-4">{documentElements.map(renderDocuments)}</div> }] : []),
          { value: "sharing", label: t("formRecords.view.tabSharing"), content: <RecordAccessPanel formRecordId={formRecordId} projection={data} /> },
          ...(data.permissions.isCompleteProjection
            ? [
                { value: "activity", label: t("formRecords.view.tabActivity"), content: <Card title={t("formRecords.view.activityLog")}><RecordActivity formRecordId={formRecordId} /></Card> },
                { value: "history", label: t("formRecords.view.tabHistory"), content: <RecordHistory formRecordId={formRecordId} /> },
              ]
            : []),
        ]}
      />
    </>
  );
}

function RecordSummary({ data, formRecordId }: { data: RecordProjectionResponse; formRecordId: string }) {
  useFormatter();
  const t = useText();
  const summary = data.summary;
  const complete = data.permissions.isCompleteProjection;
  const sharedEditable = (data.sharedFieldAccess ?? []).filter((item) => item.editable).length;
  const access = complete
    ? data.permissions.canEdit && data.lifecycle?.contentEditable !== false
      ? t("formRecords.summary.fullAccess")
      : t("formRecords.summary.viewOnly")
    : sharedEditable > 0
      ? t("formRecords.summary.sharedEditable", { count: sharedEditable })
      : t("formRecords.summary.sharedOnly");
  const created: ReactNode = summary?.createdOn
    ? summary.createdByCurrentUser
      ? t("formRecords.summary.createdByYou", { time: formatDateTime(summary.createdOn) })
      : summary.createdByDisplayName
        ? t("formRecords.summary.createdBy", { time: formatDateTime(summary.createdOn), name: summary.createdByDisplayName })
        : formatDateTime(summary.createdOn)
    : t("formRecords.common.empty");
  return (
    <Card title={t("formRecords.summary.title")} aria-label={t("formRecords.summary.title")} className="mb-4">
      <div className="mb-3 flex flex-wrap gap-2">
        <Badge tone={data.record.integrityStatus === "Verified" ? "success" : "danger"}>{t("formRecords.summary.integrity", { status: lookup(`formRecords.integrity.${data.record.integrityStatus}`) ?? data.record.integrityStatus })}</Badge>
        <Badge tone="neutral">{t("formRecords.summary.revision", { revision: String(data.record.contentRevision) })}</Badge>
        <Badge tone="neutral">{layoutBadgeText(data)}</Badge>
        <Badge tone={data.lifecycle?.status === "Archived" ? "warning" : data.lifecycle?.status === "Submitted" ? "info" : "neutral"}>{recordStatusLabel(data.lifecycle?.status ?? data.record.recordStatus)}</Badge>
        {!complete ? <Badge tone="warning">{t("formRecords.summary.partial")}</Badge> : null}
        {/* Phase C15: passphrase protection and the caller's unlock (also schedules the purge of this record's content at unlock expiry). */}
        <RecordChallengeStatus formRecordId={formRecordId} />
      </div>
      <div className="mb-3 empty:hidden">
        <ViewLayoutNotice projection={data} canEdit={data.permissions.canEdit && data.lifecycle?.contentEditable !== false} />
      </div>
      <DescriptionList
        items={[
          { term: t("formRecords.summary.reference"), detail: summary?.recordReference ? <CopyReference reference={summary.recordReference} /> : t("formRecords.common.empty") },
          { term: t("formRecords.summary.status"), detail: recordStatusLabel(data.lifecycle?.status ?? data.record.recordStatus) },
          { term: t("formRecords.summary.created"), detail: created },
          { term: t("formRecords.summary.lastChanged"), detail: summary?.modifiedOn ? formatDateTime(summary.modifiedOn) : t("formRecords.common.empty") },
          { term: t("formRecords.summary.access"), detail: access },
        ]}
      />
    </Card>
  );
}

/** Stands in the Details form where the designer placed a related list or document collection; the content lives in its own section. */
function SectionPointer({ label, labelText, detail, target, text, onOpen }: { label: ReactNode; labelText: string; detail?: string; target: string; text: FormTextResolver; onOpen: () => void }) {
  const t = useText();
  const nameId = useId();
  const interfaceLanguage = useRenderedLanguage();
  void labelText;
  return (
    <div className="flex flex-wrap items-center justify-between gap-2 rounded-control border border-line bg-page px-3 py-2">
      <span>
        <span className="font-medium">{label}</span>
        {detail ? <span className="text-sm text-muted"> · <RegionMessage message={detail} label={null} fallbackLabel="" text={text} /></span> : null}
      </span>
      {/* The accessible name starts with the visible text (WCAG 2.5.3) and adds which list or collection it opens. */}
      {/* C14 M1: the accessible name is interface text with the label in its own language (an aria-label cannot carry two). */}
      <span id={nameId} hidden {...langAttributes(interfaceLanguage)}>
        {withFragment(t("formRecords.view.viewInLabel", { target, label: sentinel() }), <span {...langAttributes(text.region.lang)}>{label}</span>)}
      </span>
      <Button size="sm" variant="secondary" onClick={onOpen} aria-labelledby={nameId} {...interfaceAttributes(interfaceLanguage, text.region.lang)}>
        <RegionMessage message={t("formRecords.view.viewIn", { target })} label={null} fallbackLabel="" text={text} />
      </Button>
    </div>
  );
}

function relatedListsOf(layout: FormLayout): RelatedElement[] {
  return layout.sections.flatMap((section) => section.elements.filter((element): element is RelatedElement => element.kind === "relatedFormList"));
}

function documentCollectionsOf(layout: FormLayout): DocumentElement[] {
  return layout.sections.flatMap((section) => section.elements.filter((element): element is DocumentElement => element.kind === "documentCollection"));
}
