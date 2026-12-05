import { useSession } from "@enterpriseforms/app-runtime";
import { useRenderedLanguage } from "@enterpriseforms/i18n";
import { Button, Dialog, Select, StatusMessage, TextArea } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { Outlet, useBlocker } from "@tanstack/react-router";
import { useEffect, useRef, useState } from "react";
import { ErrorPanel } from "../../../../support";
import { useCatalogueApi, type CatalogOptionPolicyResponse, type CatalogTypeKey } from "../../../api/catalogueApi";
import { useText } from "../../../i18n";
import { OrganizationLayout } from "../../OrganizationLayout";
import { CatalogWriteProblem } from "../CatalogWriteProblem";
import { catalogTypeText, classifyWriteFailure, useOrganizationKey } from "../catalogText";
import { OwnerOnly, canManageCatalogues } from "../OwnerOnly";
import { CatalogueWorkspaceProvider, useCatalogueWorkspace, useOrganizationSettings, type StagedChange, type StagedType } from "./catalogueWorkspace";
import { isCatalogueSectionPath } from "./catalogueSections";

/**
 * PG-044 Organization Catalogues and Availability, the workspace (BL-UX-02): the Organization navigation with the catalogue sections
 * beneath Catalogues and Availability, the selected section in the content, and one save bar for the unsaved changes of every section.
 * Only the selected catalogue is shown; the owner moves between sections without losing what was chosen, and is asked before leaving
 * the workspace with unsaved changes.
 */
export function CatalogueWorkspaceLayout() {
  const t = useText();
  const session = useSession();
  const allowed = canManageCatalogues(session.hasCapability);
  return (
    <OrganizationLayout title={t("organizations.pages.catalogs.title")} lead={allowed ? undefined : t("organizations.pages.catalogs.lead")} showPageHeader={!allowed}>
      <OwnerOnly>
        <CatalogueWorkspaceProvider>
          <WorkspaceFrame />
        </CatalogueWorkspaceProvider>
      </OwnerOnly>
    </OrganizationLayout>
  );
}

function WorkspaceFrame() {
  const t = useText();
  const ws = useCatalogueWorkspace();
  const [reviewOpen, setReviewOpen] = useState(false);
  const appliedRef = useRef<HTMLDivElement>(null);

  // Unsaved changes block leaving the workspace (another page, or closing the tab) until the owner confirms; moving between the
  // workspace's own sections keeps them.
  const dirtyRef = useRef(false);
  dirtyRef.current = ws.pendingCount > 0;
  const blocker = useBlocker({
    shouldBlockFn: ({ next }) => dirtyRef.current && !isCatalogueSectionPath(next.pathname),
    enableBeforeUnload: () => dirtyRef.current,
    withResolver: true,
  });

  useEffect(() => {
    if (ws.pendingCount === 0) {
      setReviewOpen(false);
    }
  }, [ws.pendingCount]);
  const applied = ws.applied;
  useEffect(() => {
    if (applied !== null) {
      appliedRef.current?.focus();
    }
  }, [applied]);

  return (
    <div className="flex min-w-0 flex-col gap-4">
      {applied !== null && ws.pendingCount === 0 ? (
        <div ref={appliedRef} tabIndex={-1} className="outline-none" data-testid="catalog-applied">
          <StatusMessage tone="success" title={t("organizations.catalogs.write.applied", { count: applied })} />
        </div>
      ) : null}
      {/* A refused save keeps its explanation on the page when the review is no longer open: a stale refusal is followed by a fresh read, which
          clears the outdated changes (and so closes the review) while the owner still needs to be told what happened. */}
      {ws.save.error && !(reviewOpen && ws.pendingCount > 0) ? <CatalogWriteProblem error={ws.save.error} onReload={ws.discardAll} onRetry={ws.save.reset} /> : null}
      <Outlet />
      {ws.pendingCount > 0 ? <SaveBar onReview={() => setReviewOpen(true)} /> : null}
      {reviewOpen && ws.pendingCount > 0 ? <ReviewDialog onClose={() => setReviewOpen(false)} /> : null}
      <Dialog
        open={blocker.status === "blocked"}
        onOpenChange={(open) => (open ? undefined : blocker.reset?.())}
        title={t("organizations.catalogs.workspace.leave.title")}
        description={t("organizations.catalogs.workspace.leave.body", { count: ws.pendingCount })}
        footer={
          <>
            <Button variant="secondary" onClick={() => blocker.reset?.()}>
              {t("organizations.catalogs.workspace.leave.stay")}
            </Button>
            <Button variant="danger" onClick={() => blocker.proceed?.()}>
              {t("organizations.catalogs.workspace.leave.leave")}
            </Button>
          </>
        }
      >
        <p className="m-0 text-control text-muted">{t("organizations.catalogs.workspace.leave.detail")}</p>
      </Dialog>
    </div>
  );
}

/** The unsaved-change bar: the count, in which catalogues, and the way to review and save or discard them. Sticks to the bottom of the view. */
function SaveBar({ onReview }: { onReview: () => void }) {
  const t = useText();
  const language = useRenderedLanguage();
  const ws = useCatalogueWorkspace();
  const names = [...ws.staged.keys()].map((type) => catalogTypeText(type, language)).join(", ");
  return (
    <section aria-label={t("organizations.catalogs.workspace.bar.label")} className="sticky bottom-3 z-10 flex flex-wrap items-center justify-between gap-3 rounded-panel border border-line bg-surface p-3 shadow-lg" data-testid="catalog-save-bar">
      <div className="min-w-0">
        <p className="m-0 text-control font-semibold" aria-live="polite" data-testid="catalog-pending">
          {t("organizations.catalogs.workspace.bar.summary", { count: ws.pendingCount })}
        </p>
        <p className="m-0 text-help text-muted">{t("organizations.catalogs.workspace.bar.in", { names })}</p>
      </div>
      <div className="flex flex-wrap gap-2">
        <Button variant="secondary" onClick={ws.discardAll}>
          {t("organizations.catalogs.review.discard")}
        </Button>
        <Button onClick={onReview}>{t("organizations.catalogs.workspace.bar.review")}</Button>
      </div>
    </section>
  );
}

/** The staged changes of one catalogue type within one list (list items have a default per list), where a default may be disabled. */
interface DefaultGroup {
  key: string;
  type: CatalogTypeKey;
  optionListId: string | undefined;
  changes: StagedChange[];
}

/**
 * The groups that need a replacement default: those disabling an option that was a default or, after the server asked, any group that
 * disables something. Each list of list items has its own default, so groups are per type and list, never per type alone.
 */
export function groupsNeedingReplacement(staged: ReadonlyMap<CatalogTypeKey, StagedType>, serverAsked: boolean): DefaultGroup[] {
  const groups = new Map<string, DefaultGroup>();
  for (const [type, state] of staged) {
    if (type === "FIELD_OPTION") {
      continue;
    }
    for (const change of state.changes.values()) {
      const optionListId = change.entry.optionListId ?? undefined;
      const key = `${type}|${optionListId ?? ""}`;
      const group = groups.get(key) ?? { key, type, optionListId, changes: [] };
      group.changes.push(change);
      groups.set(key, group);
    }
  }
  return [...groups.values()].filter((group) => group.changes.some((change) => !change.enabled && (change.entry.isDefault || serverAsked)));
}

/**
 * Review and save: every unsaved change by catalogue, the required audit reason and, where an organization default is being disabled, its
 * replacement; saving sends all of it as the one atomic bulk command. A refusal leaves every change in place to correct or retry.
 */
function ReviewDialog({ onClose }: { onClose: () => void }) {
  const t = useText();
  const language = useRenderedLanguage();
  const ws = useCatalogueWorkspace();
  const [reason, setReason] = useState("");
  const [reasonMissing, setReasonMissing] = useState(false);
  const [replacements, setReplacements] = useState<Readonly<Record<string, CatalogOptionPolicyResponse>>>({});
  const [replacementMissing, setReplacementMissing] = useState<ReadonlySet<string>>(new Set());

  const types = [...ws.staged.entries()];
  const needing = groupsNeedingReplacement(ws.staged, ws.serverAskedForReplacement);
  const needsReplacement = needing.length > 0;
  const settings = useOrganizationSettings(needsReplacement);
  const defaultsHead = settings.data?.headRevisions?.ORGANIZATION_DEFAULTS;
  const defaultsRevision = defaultsHead === undefined || defaultsHead === null || !Number.isFinite(Number(defaultsHead)) ? null : Number(defaultsHead);
  const defaultsUnknown = needsReplacement && defaultsRevision === null;
  const includesLanguage = ws.staged.has("LANGUAGE");

  const submit = () => {
    const missing = needing.filter((group) => replacements[group.key] === undefined).map((group) => group.key);
    setReasonMissing(reason.trim().length === 0);
    setReplacementMissing(new Set(missing));
    if (reason.trim().length > 0 && missing.length === 0 && !defaultsUnknown) {
      ws.save.run({ reason, replacements: needing.map((group) => ({ type: group.type, optionListId: group.optionListId, entry: replacements[group.key]! })), defaultsRevision });
    }
  };

  const failure = ws.save.error ? classifyWriteFailure(ws.save.error) : null;
  const reloadAll = () => {
    ws.discardAll();
  };

  return (
    <Dialog
      open
      onOpenChange={(open) => {
        if (!open) {
          ws.save.reset();
          onClose();
        }
      }}
      locked={ws.save.isPending}
      title={t("organizations.catalogs.review.title")}
      description={t("organizations.catalogs.review.pending", { count: ws.pendingCount })}
      footer={
        <>
          <Button
            variant="secondary"
            disabled={ws.save.isPending}
            onClick={() => {
              ws.save.reset();
              onClose();
            }}
          >
            {t("organizations.catalogs.workspace.review.back")}
          </Button>
          <Button busy={ws.save.isPending || (needsReplacement && settings.isFetching)} disabled={defaultsUnknown && !settings.isFetching} onClick={submit}>
            {t("organizations.catalogs.review.apply", { count: ws.pendingCount })}
          </Button>
        </>
      }
    >
      <div className="flex flex-col gap-4">
        <p className="m-0 text-control text-muted">{t("organizations.catalogs.review.unchanged")}</p>
        {/* A long list scrolls inside the dialog; it is reachable by keyboard (WCAG 2.1.1). */}
        <div role="region" aria-label={t("organizations.catalogs.workspace.review.listLabel")} tabIndex={0} className="max-h-[40vh] overflow-y-auto rounded-control border border-line p-3 focus-visible:outline focus-visible:outline-2 focus-visible:outline-focus" data-testid="catalog-review-list">
          <div className="flex flex-col gap-3">
            {types.map(([type, state]) => (
              <section key={type} aria-label={catalogTypeText(type, language)}>
                <h3 className="m-0 text-control font-semibold">{t("organizations.catalogs.workspace.review.group", { catalogue: catalogTypeText(type, language), count: state.changes.size })}</h3>
                <ul className="m-0 mt-1 flex list-none flex-col gap-1 p-0">
                  {[...state.changes.values()].map((change) => (
                    <li key={change.entry.catalogOptionId} className="flex flex-wrap items-baseline justify-between gap-x-3 text-control">
                      <span>
                        {change.entry.label} <code className="text-help text-muted" dir="ltr">{change.entry.optionKey}</code>
                      </span>
                      <span className="text-muted">{change.enabled ? t("organizations.catalogs.row.willEnable") : t("organizations.catalogs.row.willDisable")}</span>
                    </li>
                  ))}
                </ul>
              </section>
            ))}
          </div>
        </div>

        {needing.map((group) => (
          <ReplacementPicker
            key={group.key}
            group={group}
            qualified={needing.filter((other) => other.type === group.type).length > 1}
            state={ws.staged.get(group.type)!}
            value={replacements[group.key]?.catalogOptionId}
            error={replacementMissing.has(group.key)}
            onChange={(entry) => {
              setReplacements((current) => ({ ...current, [group.key]: entry }));
              setReplacementMissing((current) => new Set([...current].filter((k) => k !== group.key)));
            }}
          />
        ))}

        <TextArea
          label={t("organizations.catalogs.review.reason")}
          helpText={t("organizations.catalogs.review.reasonHelp")}
          required
          rows={2}
          maxLength={500}
          value={reason}
          error={reasonMissing ? t("organizations.catalogs.review.reasonMissing") : undefined}
          onChange={(event) => {
            setReason(event.target.value);
            setReasonMissing(false);
          }}
        />

        {includesLanguage ? <p className="m-0 text-help text-muted">{t("organizations.catalogs.workspace.review.languageNote")}</p> : null}
        {defaultsUnknown && settings.isError ? <ErrorPanel error={settings.error} onRetry={() => void settings.refetch()} /> : null}
        {defaultsUnknown && !settings.isFetching ? (
          <StatusMessage tone="warning" title={t("organizations.catalogs.review.defaultsUnknownTitle")}>
            <p className="m-0">{t("organizations.catalogs.review.defaultsUnknownBody")}</p>
          </StatusMessage>
        ) : null}
        {ws.save.error ? (
          <div className="flex flex-col gap-2">
            <CatalogWriteProblem error={ws.save.error} onReload={reloadAll} onRetry={submit} />
            {failure === "other" || failure === "integrity" ? <p className="m-0 text-help text-muted">{t("organizations.catalogs.workspace.review.keptNote")}</p> : null}
          </div>
        ) : null}
      </div>
    </Dialog>
  );
}

/** Chooses the option that replaces a default being disabled: any other option of that catalogue that stays enabled. */
function ReplacementPicker({ group, qualified, state, value, error, onChange }: { group: DefaultGroup; qualified: boolean; state: StagedType; value: string | undefined; error: boolean; onChange: (entry: CatalogOptionPolicyResponse) => void }) {
  const { type, optionListId } = group;
  const t = useText();
  const api = useCatalogueApi();
  const language = useRenderedLanguage();
  const organization = useOrganizationKey();
  const candidates = useQuery({
    queryKey: ["organization", organization, "catalog-policies", type, "replacement", optionListId, language],
    queryFn: ({ signal }) => api.policies(type, { optionListId, languageCode: language, pageSize: 1000 }, signal),
  });
  const options = (candidates.data?.policies ?? []).filter((entry) => entry.isGloballyActive && !entry.isDefault && (state.changes.get(entry.catalogOptionId)?.enabled ?? entry.isOptionEnabled));
  return (
    <Select
      label={t("organizations.catalogs.workspace.review.replacementFor", { catalogue: qualified ? `${catalogTypeText(type, language)} (${group.changes.find((change) => !change.enabled && change.entry.isDefault)?.entry.label ?? ""})` : catalogTypeText(type, language) })}
      helpText={t("organizations.catalogs.review.replacementHelp")}
      value={value}
      onValueChange={(id) => {
        const entry = options.find((option) => option.catalogOptionId === id);
        if (entry) {
          onChange(entry);
        }
      }}
      required
      error={error ? t("organizations.catalogs.review.replacementMissing") : undefined}
      options={options.map((entry) => ({ value: entry.catalogOptionId, label: entry.label, textValue: entry.label }))}
    />
  );
}
