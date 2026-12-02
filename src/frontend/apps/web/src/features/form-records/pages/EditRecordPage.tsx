import { OperationError, presentError, useApi } from "@enterpriseforms/app-runtime";
import type { RecordProjectionResponse } from "@enterpriseforms/api-client";
import { FormLanguageSelector, FormRenderer, UserValue, unavailableOptionErrors, displayValue, groupPayload, SelectionText, sentinel, sourceLanguageOf, useFormDisplayLanguage, validateAll, withFragment, type ErrorMap, type FormLayout, type GroupValueMap, type RecordGroupPayload, type RendererField, type ValueMap } from "@enterpriseforms/form-renderer";
import { langAttributes } from "@enterpriseforms/i18n";
import { ActionIcons, Button, Dialog, LoadingBlock, PageHeader, StatusMessage } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link, useBlocker, useNavigate, useParams, useSearch } from "@tanstack/react-router";
import { useEffect, useMemo, useRef, useState } from "react";
import { FORM_NAME_SLOT, FormNameMessage } from "../../form-catalog";
import { ErrorPanel } from "../../support";
import { isDirty, mergeEdits, withholdUnaccepted, type EditSnapshot, type FieldConflict } from "../components/editMerge";
import { editableTargets, layoutValues, parseProjectionLayout, toGroupInfos, toGroups, toRendererFields, toValueMap } from "../components/recordModel";
import { EditLayoutNotice } from "../components/VersionLayoutNotice";
import { invalidateRecordReadsAfterNewerRevision, recordEditQueryKey, recordSideReads } from "../components/recordCache";
import { RegionMessage } from "../components/RegionMessage";
import { useRecordCatalog } from "../components/useRecordCatalog";
import { lookup, t as text, useText } from "../i18n";

/** The version of the record this editing session is based on: layout, fields and values all come from it (C-31). */
interface EditBase {
  projection: RecordProjectionResponse;
  snapshot: EditSnapshot;
}

interface MergeReport {
  reapplied: number;
  /** Phase C9: changes the reloaded layout cannot take, with the label and value as this person saw them before the reload. */
  withheld: Array<{ label: string; mine: string }>;
  withheldSections: string[];
  conflicts: FieldConflict[];
  sectionConflicts: string[];
}

const baseOf = (projection: RecordProjectionResponse): EditBase => ({ projection, snapshot: { values: toValueMap(projection.record), groups: toGroups(projection.record) } });

/** Why a shared field is view only (Phase C5), by the server's reason code; never describes a field the viewer cannot see. */
const viewOnlyReason = (code: string | null | undefined): string => (code ? lookup(`formRecords.viewOnly.${code}`) : undefined) ?? text("formRecords.viewOnly.other");

/**
 * PG-017 record editor. The save is a full snapshot checked against the revision this session started from (If-Match),
 * never against whatever was fetched later, so a background refresh can never turn into a silent overwrite. A conflict
 * offers to reapply the user's own changes onto the latest version, with fields both people changed resolved by hand.
 * Shared mode (Phase C5): a person with shared edit access sees only the fields shared with them; the ones they may
 * change are inputs, the others are marked read-only, and the save sends only the changed shared values. The server and
 * the Authority decide what may change; this page never relies on hidden controls.
 */
export function EditRecordPage() {
  const t = useText();
  const { formRecordId } = useParams({ from: "/app/records/$formRecordId/edit" });
  // Phase C14 (OD-C14-15 B): the form display language of this view, kept in the address as `formLang`.
  const search = useSearch({ strict: false }) as { formLang?: string };
  const api = useApi();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  // Phase C9: the editor reads the edit layout of the form's version behaviour (Hybrid views and edits with different versions).
  const projection = useQuery({ queryKey: recordEditQueryKey(formRecordId), queryFn: ({ signal }) => api.records.projection(formRecordId, signal, "edit").then((r) => r.result) });
  const [base, setBase] = useState<EditBase | null>(null);
  const [values, setValues] = useState<ValueMap>({});
  const [groups, setGroups] = useState<GroupValueMap>({});
  const [errors, setErrors] = useState<ErrorMap>({});
  // The form display language the client validation messages were written in (C14 M1): they are re-worded when it changes.
  const [errorsLanguage, setErrorsLanguage] = useState<string | null>(null);
  const [report, setReport] = useState<MergeReport | null>(null);
  const [revoked, setRevoked] = useState(false);
  // Fields the server named in its last validation failure (C-31); labelled at render time.
  const [serverFieldKeys, setServerFieldKeys] = useState<string[]>([]);
  const [reloading, setReloading] = useState(false);
  const [nothingToSave, setNothingToSave] = useState(false);
  const summaryRef = useRef<HTMLDivElement>(null);
  const formRef = useRef<HTMLFormElement>(null);
  const leaving = useRef(false);
  const baseLayout = useMemo(() => (base ? parseProjectionLayout(base.projection).layout : null), [base]);
  const baseFields = useMemo(() => (base ? toRendererFields(base.projection.fields) : undefined), [base]);
  // Phase C14b: organization availability, dependent choices and stored-value statuses of this edit (presentation; enforced server-side).
  const { catalog, enabledLanguages } = useRecordCatalog(baseLayout, baseFields, values, groups, base?.projection.record);
  const display = useFormDisplayLanguage(baseLayout, { fields: baseFields, requested: search.formLang, enabledLanguages });
  const chooseLanguage = (code: string) => void navigate({ to: "/app/records/$formRecordId/edit", params: { formRecordId }, search: { ...(code === display.defaultLanguage ? {} : { formLang: code }) } as never, replace: true });

  useEffect(() => {
    if (projection.data && base === null) {
      const initial = baseOf(projection.data);
      setBase(initial);
      setValues(initial.snapshot.values);
      setGroups(initial.snapshot.groups);
    }
  }, [projection.data, base]);

  // C12-VF1 review m1: the editor's own load may already show a newer saved revision than the overview holds; mark the other record
  // reads stale so the overview shows it when the user returns. Review m2: the editor's projection is dropped when the editor closes,
  // so a later visit starts from a fresh read, never from a cached older base.
  const loadedRevision = projection.data ? Number(projection.data.record.contentRevision) : null;
  useEffect(() => {
    if (loadedRevision === null) {
      return;
    }
    const overview = queryClient.getQueryData<{ record: { contentRevision: number | string } }>(["records", "projection", formRecordId]);
    if (overview && Number(overview.record.contentRevision) < loadedRevision) {
      void invalidateRecordReadsAfterNewerRevision(queryClient, formRecordId);
    }
  }, [loadedRevision, formRecordId, queryClient]);
  useEffect(() => () => queryClient.removeQueries({ queryKey: recordEditQueryKey(formRecordId), exact: true }), [formRecordId, queryClient]);

  const dirty = base !== null && !revoked && isDirty(base.snapshot, { values, groups });
  const dirtyRef = useRef(false);
  dirtyRef.current = dirty;
  // Unsaved changes block in-app navigation (with a confirmation) and closing or reloading the tab. Signing out is not
  // blocked: the session has already ended, so the changes could not be saved anyway (and are discarded with the page).
  const blocker = useBlocker({ shouldBlockFn: ({ next }) => dirtyRef.current && !leaving.current && next.pathname !== "/login", enableBeforeUnload: () => dirtyRef.current && !leaving.current, withResolver: true });

  const focusSummary = () => requestAnimationFrame(() => summaryRef.current?.focus());

  const update = useMutation({
    // Every repeating section is sent as its complete entry list (stable ids kept, new entries without one, removed ones omitted).
    // Phase C9 (D9-5): the edit layout the values were prepared with travels along; a different current one is refused (409).
    mutationFn: (payload: { revision: number; layoutVersionId: string; values: Record<string, string>; groups: RecordGroupPayload[] }) =>
      api.records.update(formRecordId, { expectedContentRevision: payload.revision, expectedLayoutVersionId: payload.layoutVersionId, values: payload.values, groups: payload.groups }).then((r) => r.result),
    onSuccess: async () => {
      leaving.current = true;
      await Promise.all([queryClient.invalidateQueries({ queryKey: ["records"] }), ...recordSideReads(formRecordId).map((queryKey) => queryClient.invalidateQueries({ queryKey }))]);
      await navigate({ to: "/app/records/$formRecordId", params: { formRecordId }, search: { saved: true } });
    },
    onError: (error) => {
      const presented = presentError(error);
      if (presented.code === "CATALOG_POLICY_CHANGED" || presented.code === "CATALOG_POLICY_PENDING" || presented.code === "CATALOG_INTEGRITY_UNVERIFIED") {
        // The organization's available options moved on: refresh them (the next save validates against the new policy).
        void queryClient.invalidateQueries({ queryKey: ["catalog"] });
      } else if (presented.kind === "conflict") {
        // C12-VF1 F2: the saved record has moved on (someone else saved, the layout changed or it was locked). The other views of the
        // record are refreshed the next time they are shown; this editor and its unsaved changes are untouched.
        void invalidateRecordReadsAfterNewerRevision(queryClient, formRecordId);
      }
      // A 403 that names fields (for example a read-only field) is a validation answer, not lost access; so is "editing
      // shared fields is not enabled", which is shown as an error rather than clearing the page.
      if ((presented.kind === "access-denied" || presented.kind === "not-found") && presented.fieldKeys.length === 0 && presented.code !== "CONTRIBUTOR_WRITES_DISABLED") {
        // Access was removed while editing: stop, and drop the local changes (they can no longer be saved or shown).
        setRevoked(true);
        setValues({});
        setGroups({});
        return;
      }
      setServerFieldKeys(presented.fieldKeys);
      if (presented.fieldKeys.length > 0) {
        focusSummary();
      }
    },
  });

  if (projection.isError && base === null) {
    return <ErrorPanel error={projection.error} onRetry={() => void projection.refetch()} />;
  }
  if (base === null) {
    return <LoadingBlock label={t("formRecords.edit.loading")} />;
  }
  const data = base.projection;
  if (revoked) {
    // Access changed during editing: the form (which holds content this user may no longer see) is removed entirely.
    return (
      <StatusMessage tone="danger" title={t("formRecords.edit.revokedTitle")} actions={<Link to="/app/records/$formRecordId" params={{ formRecordId }}><Button size="sm" variant="secondary">{t("formRecords.common.backToRecord")}</Button></Link>}>
        {t("formRecords.edit.revokedBody")}
      </StatusMessage>
    );
  }
  const shared = !data.permissions.isCompleteProjection;
  if (data.lifecycle && !data.lifecycle.contentEditable) {
    return (
      <StatusMessage tone="info" title={lookup(`formRecords.edit.lockedTitle.${data.lifecycle.status}`) ?? t("formRecords.edit.lockedTitle.other", { status: data.lifecycle.status })} actions={<Link to="/app/records/$formRecordId" params={{ formRecordId }}><Button variant="secondary">{t("formRecords.common.backToRecord")}</Button></Link>}>
        {data.lifecycle.status === "Archived" ? t("formRecords.edit.lockedArchived") : t("formRecords.edit.lockedSubmitted")}
      </StatusMessage>
    );
  }
  if (!data.permissions.canEdit && !(shared && data.permissions.canEditSharedFields)) {
    return (
      <StatusMessage tone="danger" title={t("formRecords.edit.cannotTitle")} actions={<Link to="/app/records/$formRecordId" params={{ formRecordId }}><Button variant="secondary">{t("formRecords.common.backToRecord")}</Button></Link>}>
        {!shared ? t("formRecords.edit.cannotOwner") : data.permissions.contributorWritesEnabled ? t("formRecords.edit.cannotShared") : t("formRecords.edit.cannotDisabled")}
      </StatusMessage>
    );
  }
  const { layout: parsedLayout, error } = parseProjectionLayout(data);
  if (!parsedLayout) {
    return (
      <StatusMessage tone="danger" title={t("formRecords.common.layoutError")}>
        {/* The parser's message is a technical English diagnostic (no code). */}
        <span lang="en">{error}</span>
      </StatusMessage>
    );
  }
  const fields = toRendererFields(data.fields);
  // Shared mode: fields the person may not change are rendered read-only (the server refuses them regardless).
  const access = shared ? (data.sharedFieldAccess ?? []) : [];
  const editableKeys = new Set(access.filter((item) => item.editable).map((item) => item.fieldKey));
  const viewOnly = access.filter((item) => !item.editable);
  const keyById = new Map(fields.map((field) => [field.fieldDefinitionId, field.fieldKey]));
  const layout: FormLayout = shared
    ? { ...parsedLayout, sections: parsedLayout.sections.map((section) => ({ ...section, elements: section.elements.map((element) => (element.kind === "field" && !editableKeys.has(keyById.get(element.fieldDefinitionId) ?? "") ? { ...element, readOnly: true } : element)) })) }
    : parsedLayout;
  const presented = update.isError ? presentError(update.error) : null;
  // A locked record (submitted or archived in the meantime) is a different answer from "someone else saved": no merge helps.
  const lockedNow = presented?.code === "RECORD_NOT_EDITABLE";
  // Phase C9 (D9-5): a new edit layout (a version published, or the version behaviour changed) is not "someone else saved".
  const layoutChanged = presented?.code === "EDIT_LAYOUT_CHANGED";
  // Phase C14b (OD-C14b-4, m4): the organization's catalogue policy changed or is being applied while saving. Nothing was saved; the
  // person saves again, which is a NEW request with a new Idempotency-Key (the old key would reproduce the aborted operation).
  const catalogRetry = presented?.code === "CATALOG_POLICY_CHANGED" || presented?.code === "CATALOG_POLICY_PENDING";
  const conflict = presented?.kind === "conflict" && !lockedNow && !layoutChanged && !catalogRetry;
  const applyRules = data.permissions.isCompleteProjection;
  const infos = toGroupInfos(data.record.groups);
  const unresolved = report?.conflicts ?? [];

  const submit = () => {
    setNothingToSave(false);
    if (unresolved.length > 0) {
      focusSummary();
      return;
    }
    // Validation first: an unchanged record can still hold a value that is no longer valid (for example an option the
    // organization deactivated), and the user must see that rather than "nothing to save".
    const validation = validateAll(layout, fields, values, groups, infos, "edit", applyRules, display.language);
    setErrors(validation);
    setErrorsLanguage(display.language);
    setServerFieldKeys([]);
    if (Object.keys(validation).length > 0) {
      focusSummary();
      return;
    }
    if (!dirty) {
      // An unchanged snapshot would still become a new revision; there is nothing to save.
      setNothingToSave(true);
      return;
    }
    if (shared) {
      // Only the changed values the person may change are sent; repeating sections are never part of a share.
      const changed = Object.fromEntries([...editableKeys].filter((key) => (values[key] ?? "") !== (base.snapshot.values[key] ?? "")).map((key) => [key, values[key] ?? ""]));
      if (Object.keys(changed).length === 0) {
        setNothingToSave(true);
        return;
      }
      update.mutate({ revision: Number(data.record.contentRevision), layoutVersionId: data.layoutVersion.formVersionId, values: changed, groups: [] });
      return;
    }
    update.mutate({ revision: Number(data.record.contentRevision), layoutVersionId: data.layoutVersion.formVersionId, values: layoutValues(layout, fields, values, base.snapshot.values, applyRules), groups: groupPayload(layout, fields, values, groups, infos, applyRules) });
  };

  const loadLatest = async (keepMine: boolean) => {
    setReloading(true);
    try {
      const latest = await projection.refetch();
      if (!latest.data) {
        return;
      }
      const next = baseOf(latest.data);
      if (Number(latest.data.record.contentRevision) !== Number(base.projection.record.contentRevision)) {
        // C12-VF1 F2: the overview, list and history still hold the older revision; refresh them when they are shown again.
        void invalidateRecordReadsAfterNewerRevision(queryClient, formRecordId);
      }
      if (keepMine) {
        const mine = { values, groups };
        // Phase C9 (D9-5): the latest version may come with another edit layout; what it cannot take is withheld and shown.
        const nextLayout = parseProjectionLayout(latest.data).layout;
        const nextShared = !latest.data.permissions.isCompleteProjection;
        const targets = nextLayout
          ? editableTargets(nextLayout, toRendererFields(latest.data.fields), toGroupInfos(latest.data.record.groups), nextShared ? new Set((latest.data.sharedFieldAccess ?? []).filter((item) => item.editable).map((item) => item.fieldKey)) : null)
          : { fieldKeys: new Set<string>(), groupKeys: new Set<string>() };
        const merged = withholdUnaccepted(mergeEdits(base.snapshot, mine, next.snapshot), base.snapshot, mine, next.snapshot, targets);
        setValues(merged.values);
        setGroups(merged.groups);
        setReport({
          reapplied: merged.reapplied.length,
          conflicts: merged.conflicts,
          sectionConflicts: merged.sectionConflicts,
          withheld: merged.withheld.map((item) => ({ label: labelForKey(layout, fields, item.fieldKey), mine: shown(layout, fields, item.fieldKey, item.mine) })),
          withheldSections: merged.withheldSections.map((key) => sectionTitle(layout, infos, key)),
        });
      } else {
        setValues(next.snapshot.values);
        setGroups(next.snapshot.groups);
        setReport(null);
      }
      setBase(next);
      setErrors({});
      setServerFieldKeys([]);
      update.reset();
    } finally {
      setReloading(false);
    }
  };

  const resolve = (conflictItem: FieldConflict, choice: "mine" | "theirs") => {
    setValues((current) => ({ ...current, [conflictItem.fieldKey]: choice === "mine" ? conflictItem.mine : conflictItem.theirs }));
    setReport((current) => (current ? { ...current, conflicts: current.conflicts.filter((item) => item.fieldKey !== conflictItem.fieldKey) } : current));
  };

  const focusField = (key: string) => {
    const root = formRef.current;
    const cell = root?.querySelector<HTMLElement>(`[data-field-key="${CSS.escape(key)}"]`) ?? root?.querySelector<HTMLElement>(`[data-repeating-section="${CSS.escape(key)}"]`);
    const control = cell?.querySelector<HTMLElement>("input:not([type=hidden]):not([disabled]),textarea:not([disabled]),select:not([disabled]),[role=combobox],button:not([disabled])");
    cell?.scrollIntoView({ block: "center" });
    control?.focus();
  };

  // Client validation messages are in the form display language; after a language switch they are produced again (never stale).
  const clientErrors = errorsLanguage !== null && errorsLanguage !== display.language && Object.keys(errors).length > 0 ? validateAll(layout, fields, values, groups, infos, "edit", applyRules, display.language) : errors;
  const shownErrors: ErrorMap = { ...clientErrors };
  // Server messages are interface-language text (the error code's title): the renderer marks them with the interface language.
  const interfaceErrorKeys = new Set<string>();
  // Phase C14b (AC-C14b-05, m2): a refusal's unavailable_options name each held value by cause; the stored value is never cleared.
  const unavailable = update.isError && update.error instanceof OperationError ? unavailableOptionErrors(update.error.problem) : {};
  for (const key of update.isError ? [...new Set([...serverFieldKeys, ...Object.keys(unavailable)])] : []) {
    shownErrors[key] = t("formRecords.edit.fieldProblem", { label: labelForKey(layout, fields, key), problem: unavailable[key] ?? presented?.title ?? t("formRecords.edit.notAccepted") });
    interfaceErrorKeys.add(key);
  }
  const errorEntries = Object.entries(shownErrors).filter(([, message]) => Boolean(message));
  return (
    <>
      <PageHeader title={<FormNameMessage message={shared ? t("formRecords.edit.titleShared", { name: FORM_NAME_SLOT }) : t("formRecords.edit.title", { name: FORM_NAME_SLOT })} form={data} />} lead={t("formRecords.edit.lead", { revision: String(data.record.contentRevision), version: String(data.layoutVersion.versionNumber) })} />
      <FormLanguageSelector className="mb-4" offered={display.offered} value={display.language} onChange={chooseLanguage} />
      <EditLayoutNotice projection={data} />
      {shared ? (
        <div className="mb-4">
          <StatusMessage tone="info" title={t("formRecords.edit.sharedTitle", { count: editableKeys.size })}>
            <p>{t("formRecords.edit.sharedBody")}</p>
            {viewOnly.length > 0 ? (
              <ul className="mt-2 flex list-disc flex-col gap-1 pl-5" aria-label={t("formRecords.edit.viewOnlyList")}>
                {viewOnly.map((item) => (
                  <li key={item.fieldKey}>
                    {t("formRecords.edit.viewOnlyItem", { label: labelForKey(layout, fields, item.fieldKey), reason: viewOnlyReason(item.notEditableReason) })}
                  </li>
                ))}
              </ul>
            ) : null}
          </StatusMessage>
        </div>
      ) : null}
      <form
        ref={formRef}
        noValidate
        className="flex flex-col gap-4"
        onSubmit={(event) => {
          event.preventDefault();
          submit();
        }}
      >
        <div ref={summaryRef} tabIndex={-1} className="flex flex-col gap-3 outline-none">
          {layoutChanged ? (
            <StatusMessage
              tone="warning"
              title={t("formRecords.edit.layoutChangedTitle")}
              actions={
                <>
                  <Button size="sm" busy={reloading} onClick={() => void loadLatest(true)}>
                    {t("formRecords.edit.reloadKeep")}
                  </Button>
                  <Button size="sm" variant="secondary" busy={reloading} onClick={() => void loadLatest(false)}>
                    {t("formRecords.edit.discardReload")}
                  </Button>
                </>
              }
            >
              {t("formRecords.edit.layoutChangedBody")}
            </StatusMessage>
          ) : catalogRetry ? (
            <StatusMessage
              tone="warning"
              title={presented?.title}
              actions={
                <Button size="sm" busy={update.isPending} onClick={submit}>
                  {t("formRecords.edit.catalogRetry")}
                </Button>
              }
            />
          ) : conflict ? (
            <StatusMessage
              tone="warning"
              title={t("formRecords.edit.conflictTitle")}
              actions={
                <>
                  <Button size="sm" busy={reloading} onClick={() => void loadLatest(true)}>
                    {t("formRecords.edit.reviewReapply")}
                  </Button>
                  <Button size="sm" variant="secondary" busy={reloading} onClick={() => void loadLatest(false)}>
                    {t("formRecords.edit.discardLatest")}
                  </Button>
                </>
              }
            >
              {t("formRecords.edit.conflictBody")}
            </StatusMessage>
          ) : presented && presented.fieldKeys.length === 0 ? (
            <ErrorPanel error={update.error} />
          ) : null}
          {report ? (
            <StatusMessage tone={unresolved.length > 0 || report.sectionConflicts.length > 0 || report.withheld.length > 0 || report.withheldSections.length > 0 ? "warning" : "info"} title={unresolved.length > 0 ? t("formRecords.edit.chooseTitle", { count: unresolved.length }) : t("formRecords.edit.reappliedTitle")}>
              <p>
                {report.reapplied === 0 ? t("formRecords.edit.reappliedNone") : t("formRecords.edit.reappliedCount", { count: report.reapplied })} {t("formRecords.edit.reviewThenSave")}
              </p>
              {report.withheld.length > 0 || report.withheldSections.length > 0 ? (
                <div className="mt-1">
                  <p>{t("formRecords.edit.withheldBody")}</p>
                  <ul className="mt-1 flex list-disc flex-col gap-1 pl-5" aria-label={t("formRecords.edit.withheldList")}>
                    {report.withheld.map((item) => (
                      <li key={item.label}>
                        {t("formRecords.edit.withheldItemBefore", { label: item.label })}
                        <UserValue>{item.mine}</UserValue>
                        {t("formRecords.edit.withheldItemAfter")}
                      </li>
                    ))}
                    {report.withheldSections.map((title) => (
                      <li key={`section-${title}`}>{t("formRecords.edit.withheldSection", { title })}</li>
                    ))}
                  </ul>
                </div>
              ) : null}
              {report.sectionConflicts.length > 0 ? <p className="mt-1">{t("formRecords.edit.sectionConflicts", { sections: report.sectionConflicts.map((key) => sectionTitle(layout, infos, key)).join(", ") })}</p> : null}
              {unresolved.length > 0 ? (
                <ul className="mt-2 flex flex-col gap-2">
                  {unresolved.map((item) => (
                    <li key={item.fieldKey} className="rounded-control border border-line bg-surface p-2">
                      <p className="font-medium">{labelForKey(layout, fields, item.fieldKey)}</p>
                      <p>{withFragment(t("formRecords.edit.yourValue", { value: sentinel() }), shownValue(layout, fields, item.fieldKey, item.mine))}</p>
                      <p>{withFragment(t("formRecords.edit.theirValue", { value: sentinel() }), shownValue(layout, fields, item.fieldKey, item.theirs))}</p>
                      <div className="mt-1 flex flex-wrap gap-2">
                        <Button size="sm" variant="secondary" onClick={() => resolve(item, "mine")}>
                          {t("formRecords.edit.keepMine")}
                        </Button>
                        <Button size="sm" variant="secondary" onClick={() => resolve(item, "theirs")}>
                          {t("formRecords.edit.useTheirs")}
                        </Button>
                      </div>
                    </li>
                  ))}
                </ul>
              ) : null}
            </StatusMessage>
          ) : null}
          {nothingToSave && !dirty ? <StatusMessage tone="info" title={t("formRecords.edit.nothingToSave")} /> : null}
          {errorEntries.length > 0 ? (
            <StatusMessage tone="danger" title={t("formRecords.edit.problems", { count: errorEntries.length })}>
              <ul className="flex flex-col gap-1">
                {errorEntries.map(([key, message]) => (
                  <li key={key}>
                    <button type="button" className="text-left underline underline-offset-4" onClick={() => focusField(key)}>
                      {/* Outside the form region: a validation message carries the form display language itself (C14 M1). */}
                      {interfaceErrorKeys.has(key) ? message : <span {...langAttributes(display.language)}>{message}</span>}
                    </button>
                  </li>
                ))}
              </ul>
            </StatusMessage>
          ) : null}
        </div>
        <FormRenderer
          catalog={catalog}
          layout={layout}
          fields={fields}
          values={values}
          errors={shownErrors}
          interfaceErrorKeys={interfaceErrorKeys}
          displayLanguage={display.language}
          applyRules={applyRules}
          groups={groups}
          groupInfos={infos}
          onGroupsChange={setGroups}
          onChange={(key, value) => setValues((current) => ({ ...current, [key]: value }))}
          renderRelatedList={(element, formText) => (
            <p className="text-sm text-muted">
              <RegionMessage message={t("formRecords.edit.relatedElsewhere", { label: FORM_NAME_SLOT })} label={formText.label(element)} fallbackLabel={t("formRecords.common.relatedRecords")} text={formText} />
            </p>
          )}
          renderDocumentCollection={(element, _field, formText) => (
            <p className="text-sm text-muted">
              <RegionMessage message={t("formRecords.edit.documentsElsewhere", { label: FORM_NAME_SLOT })} label={formText.label(element)} fallbackLabel={t("formRecords.common.documents")} text={formText} />
            </p>
          )}
        />
        <div className="flex flex-wrap items-center gap-2">
          <Button type="submit" icon={ActionIcons.save} busy={update.isPending} disabled={conflict}>
            {t("formRecords.edit.save")}
          </Button>
          <Button
            variant="secondary"
            disabled={!dirty || update.isPending}
            onClick={() => {
              setValues(base.snapshot.values);
              setGroups(base.snapshot.groups);
              setErrors({});
              setServerFieldKeys([]);
              setReport(null);
              update.reset();
            }}
          >
            {t("formRecords.edit.discard")}
          </Button>
          <Link to="/app/records/$formRecordId" params={{ formRecordId }}>
            <Button variant="ghost">{t("formRecords.common.cancel")}</Button>
          </Link>
          <span className="text-sm text-muted" aria-live="polite">
            {dirty ? t("formRecords.edit.unsaved") : t("formRecords.edit.noUnsaved")}
          </span>
        </div>
      </form>
      <Dialog
        open={blocker.status === "blocked"}
        onOpenChange={(open) => (open ? undefined : blocker.reset?.())}
        title={t("formRecords.edit.leaveTitle")}
        description={t("formRecords.edit.leaveBody")}
        footer={
          <>
            <Button variant="secondary" onClick={() => blocker.reset?.()}>
              {t("formRecords.edit.stay")}
            </Button>
            <Button variant="danger" onClick={() => blocker.proceed?.()}>
              {t("formRecords.edit.leave")}
            </Button>
          </>
        }
      >
        {null}
      </Dialog>
    </>
  );
}

function elementFor(layout: FormLayout, fields: readonly RendererField[], fieldKey: string) {
  const field = fields.find((candidate) => candidate.fieldKey === fieldKey);
  const element = field ? layout.sections.flatMap((section) => section.elements).find((candidate) => candidate.kind === "field" && candidate.fieldDefinitionId === field.fieldDefinitionId) : undefined;
  return { field, element: element?.kind === "field" ? element : undefined };
}

/** Human label for an error-map key: a field key, or `groupKey[n].fieldKey` for entry n of a repeating section. */
function labelForKey(layout: FormLayout, fields: readonly RendererField[], key: string): string {
  const match = /^(.+)\[(\d+)\]\.(.+)$/.exec(key);
  const fieldKey = match ? match[3]! : key;
  const { field, element } = elementFor(layout, fields, fieldKey);
  const label = element?.label || field?.fieldDisplayName || fieldKey;
  return match ? text("formRecords.edit.entry", { label, entry: match[2]! }) : label;
}

function shown(layout: FormLayout, fields: readonly RendererField[], fieldKey: string, value: string): string {
  const { field, element } = elementFor(layout, fields, fieldKey);
  const shownText = field ? displayValue(field, value, element) : value;
  return shownText === "" ? text("formRecords.edit.emptyValue") : shownText;
}

/** A conflicting value: stored data shown with language unknown and bidi-isolated (C14 M2); "empty" is interface text. */
function shownValue(layout: FormLayout, fields: readonly RendererField[], fieldKey: string, value: string) {
  const { field, element } = elementFor(layout, fields, fieldKey);
  if (field?.fieldDataType === "Option" && value !== "") {
    // Option labels are form content (the layout's source texts), each marked; a "no longer available" notice is interface text.
    return <SelectionText element={element} field={field} value={value} contentLanguage={sourceLanguageOf(layout)} />;
  }
  const shownText = field ? displayValue(field, value, element) : value;
  return shownText === "" ? text("formRecords.edit.emptyValue") : <UserValue>{shownText}</UserValue>;
}

function sectionTitle(layout: FormLayout, infos: ReadonlyArray<{ groupDefinitionId: string; groupKey: string }>, groupKey: string): string {
  const groupId = infos.find((info) => info.groupKey === groupKey)?.groupDefinitionId;
  return layout.sections.find((section) => section.repeat?.groupDefinitionId === groupId)?.title ?? groupKey;
}
