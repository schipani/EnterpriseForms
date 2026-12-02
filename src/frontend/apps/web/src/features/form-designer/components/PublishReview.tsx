import { useApi } from "@enterpriseforms/app-runtime";
import type { PublishImpactResponse } from "@enterpriseforms/api-client";
import { Button, Card, LoadingBlock, StatusMessage } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { publishStatementText } from "@enterpriseforms/i18n";
import { ErrorPanel } from "../../support";
import { has, t as textNow, useText, type DesignerPageText } from "../i18n";
import type { PlainTextKey } from "./AddFieldDialog";
import { LayoutComparisonView } from "./LayoutComparisonView";
import { noticeText } from "./comparisonText";
import { TranslationCompletenessSummary } from "../translations/translationAspects";

/**
 * Phase C9 M2 (WP-4, PG-038): before publishing, what the new version would change — the semantic comparison with the
 * current version, notices about potential impact on future edits, and approximate counts limited to records the designer
 * can see (D9-4). The comparison and the record counts refresh independently. It states plainly that publishing never
 * deletes or changes stored values. Publishing itself stays the same audited, revision-checked operation.
 */
export function usePublishImpact(formDefinitionId: string, draftRevision: number, enabled: boolean) {
  const api = useApi();
  return useQuery<PublishImpactResponse>({
    queryKey: ["forms", formDefinitionId, "publish-impact", draftRevision],
    queryFn: ({ signal }) => api.forms.publishImpact(formDefinitionId, draftRevision, signal).then((r) => r.result),
    enabled,
    retry: false,
    staleTime: 0,
  });
}

/** Why Publish is or is not available (Phase C9 M2 corrective review). */
export type PublishGateState = "ready" | "loading" | "refreshing" | "failed" | "stale" | "blocked";

export interface PublishGate {
  allowed: boolean;
  state: PublishGateState;
  message: string | null;
}

/**
 * Publish is allowed only when a review for exactly the draft revision about to be published has loaded, is not being
 * refreshed, did not fail, and says the draft can be published. The server still checks the draft revision, the current
 * version and the layout on publish (optimistic concurrency), so this gate never replaces those checks.
 */
export function publishGate(impact: { data?: PublishImpactResponse | undefined; isError: boolean; isFetching: boolean }, draftRevision: number, text: DesignerPageText = textNow): PublishGate {
  if (impact.isError) {
    return { allowed: false, state: "failed", message: text("designer.publish.gateFailed") };
  }
  if (!impact.data) {
    return { allowed: false, state: "loading", message: text("designer.publish.gateLoading") };
  }
  if (Number(impact.data.draftRevision) !== draftRevision) {
    return { allowed: false, state: "stale", message: text("designer.publish.gateStale") };
  }
  if (impact.isFetching) {
    return { allowed: false, state: "refreshing", message: text("designer.publish.gateRefreshing") };
  }
  if (!impact.data.canPublish) {
    return { allowed: false, state: "blocked", message: null };
  }
  return { allowed: true, state: "ready", message: null };
}

/** Says, next to the Publish action, why it is not available yet (the review itself explains a blocked draft). */
export function PublishGateNote({ gate }: { gate: PublishGate }) {
  return (
    <p className="m-0 text-sm" role="status" aria-live="polite" data-publish-gate={gate.state}>
      {gate.message ?? ""}
    </p>
  );
}

export function PublishReview({ impact, onRetry }: { impact: ReturnType<typeof usePublishImpact>; onRetry: () => void }) {
  const t = useText();
  if (impact.isError) {
    return <ErrorPanel error={impact.error} onRetry={onRetry} />;
  }
  if (!impact.data) {
    return <LoadingBlock label={t("designer.publish.loading")} />;
  }
  const data = impact.data;
  const records = data.records;
  const visible = Number(records.visibleRecordCount);
  const attention = data.notices.filter((notice) => notice.severity === "Attention");
  const information = data.notices.filter((notice) => notice.severity !== "Attention" && notice.code !== "NO_CHANGES");
  return (
    <div className="flex flex-col gap-4" data-publish-review>
      {!data.canPublish ? (
        <StatusMessage tone="warning" title={t(data.blockedReasonCode === "NO_DRAFT_CHANGES" ? "designer.publish.nothingTitle" : "designer.publish.blockedTitle")}>
          <BlockedReason code={data.blockedReasonCode} serverText={data.blockedReason} />
        </StatusMessage>
      ) : null}
      <StatusMessage tone="info" title={t("designer.publish.storedValuesTitle")}>
        {/* Phase C14: rendered from `dataStatementCode`; the server's English only for an unknown code, marked as English. */}
        {publishStatementText(data.dataStatementCode) ?? <span lang="en">{data.dataStatement}</span>}
      </StatusMessage>
      {attention.length > 0 ? (
        <StatusMessage tone="warning" title={t("designer.publish.attentionTitle")}>
          <ul className="m-0 flex list-disc flex-col gap-2 pl-5" aria-label={t("designer.publish.potentialImpact")}>
            {attention.map((notice) => (
              <li key={notice.code}>
                <span className="font-medium">{t("designer.publish.noticeTitle", { title: noticeText(notice, t).title })}</span> {notice.elementLabels.join(", ")}. {noticeText(notice, t).body}
              </li>
            ))}
          </ul>
        </StatusMessage>
      ) : null}
      {information.length > 0 ? (
        <ul className="m-0 flex list-disc flex-col gap-1 pl-5 text-sm" aria-label={t("designer.publish.otherEffects")}>
          {information.map((notice) => (
            <li key={notice.code}>
              <span className="font-medium">{noticeText(notice, t).title}</span>
              {notice.elementLabels.length > 0 ? t("designer.publish.noticeLabels", { labels: notice.elementLabels.join(", ") }) : ""}. {noticeText(notice, t).body}
            </li>
          ))}
        </ul>
      ) : null}
      <Card title={t("designer.publish.recordsTitle")}>
        <ul className="m-0 flex list-disc flex-col gap-1 pl-5 text-sm" aria-label={t("designer.publish.recordsAria")}>
          <li>{visible === 0 ? t("designer.publish.noneVisible") : t("designer.publish.visible", { count: visible })}</li>
          {visible > 0 ? <li>{t("designer.publish.shown", { count: Number(records.shownWithNewVersionCount) })}</li> : null}
          {visible > 0 ? <li>{t("designer.publish.edited", { count: Number(records.editedWithNewVersionCount) })}</li> : null}
          {Number(records.unavailableRecordCount) > 0 ? <li>{t("designer.publish.unavailable", { count: Number(records.unavailableRecordCount) })}</li> : null}
        </ul>
        <p className="mb-0 mt-2 text-sm text-muted">{publishStatementText(records.scopeStatementCode) ?? <span lang="en">{records.scopeStatement}</span>}</p>
      </Card>
      <Card title={data.currentVersionNumber === null || data.currentVersionNumber === undefined ? t("designer.publish.firstVersion") : t("designer.publish.changesFrom", { from: String(data.currentVersionNumber), to: String(data.nextVersionNumber) })}>
        <LayoutComparisonView comparison={data.comparison} headingLevel={4} />
      </Card>
      <TranslationCompletenessSummary impact={data} />
      <div>
        <Button size="sm" variant="ghost" onClick={onRetry}>
          {t("designer.publish.refresh")}
        </Button>
      </div>
    </div>
  );
}

/**
 * Why the server refuses to publish the draft (Phase C14): the catalog message of a known `blockedReasonCode`; for any other
 * code the server's English reason (which carries the details, e.g. which element is invalid), marked as English.
 */
function BlockedReason({ code, serverText }: { code: string | null | undefined; serverText: string | null | undefined }) {
  const t = useText();
  const key = code ? `designer.publish.blocked.${code}` : "";
  if (code && has(key)) {
    return <>{t(key as PlainTextKey)}</>;
  }
  return serverText ? <span lang="en">{serverText}</span> : null;
}
