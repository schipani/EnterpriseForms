import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { Badge, Button, Card, DescriptionList, LoadingBlock, PageHeader, StatusMessage, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { Link, useParams } from "@tanstack/react-router";
import { useState } from "react";
import { formatInstant } from "../components/auditExplorerModel";
import { ErrorPanel } from "../../support";
import { useText } from "../i18n";
import {
  AuditActionDescription,
  AuditActorName,
  AuditLinkLabel,
  AuditMetadataValue,
  AuditStatement,
  AuditWithheldLabel,
  AuditWithheldPolicy,
  SLOT,
  actorTypeLabel,
  auditActionText,
  auditMetadataLabelText,
  categoryLabel,
  interleave,
  outcomeLabel,
  receiptStateLabel,
} from "../i18n/auditCodes";
import { FormName } from "../i18n/formName";

/**
 * PG-055 audit event detail (C8 M4-2). The server renders the event through its redaction catalog: allowlisted identifiers,
 * codes, counts and directory names only; free text, field keys and labels, option text, design diffs and record scopes are
 * listed as withheld (label only). Opening the event is authorized and recorded by the Authority; it grants nothing on the
 * record it names — the record link is authorized separately.
 */
export function AuditEventPage() {
  useFormatter();
  const t = useText();
  const { auditEventId } = useParams({ strict: false }) as { auditEventId: string };
  const api = useApi();
  const session = useSession();
  const allowed = session.hasCapability("audit.view");
  const detail = useQuery({ queryKey: ["audit", "event", auditEventId], queryFn: ({ signal }) => api.audit.event(auditEventId, signal).then((r) => r.result), enabled: allowed, staleTime: 0 });
  const [copied, setCopied] = useState(false);

  const back = (
    <Link to="/app/security/audit" className="inline-flex min-h-control items-center underline underline-offset-4">
      {t("audit.event.back")}
    </Link>
  );
  if (!allowed) {
    return (
      <>
        <PageHeader title={t("audit.event.title")} />
        <StatusMessage tone="info" title={t("audit.common.noPermission")}>
          {t("audit.event.noPermission")}
        </StatusMessage>
      </>
    );
  }
  if (detail.isPending) {
    return <LoadingBlock label={t("audit.event.loading")} />;
  }
  if (detail.isError) {
    return (
      <>
        <PageHeader title={t("audit.event.title")} actions={back} />
        <ErrorPanel error={detail.error} onRetry={() => void detail.refetch()} />
      </>
    );
  }
  const data = detail.data;
  const e = data.event;
  const copy = () => {
    void navigator.clipboard?.writeText(e.auditEventId).then(() => setCopied(true));
  };
  const actor =
    e.actor.displayName || e.actor.displayNameKind === "FormerMember"
      ? interleave(t("audit.event.actorWithType", { name: SLOT, type: actorTypeLabel(e.actor.actorType) }), <AuditActorName actor={e.actor} />)
      : actorTypeLabel(e.actor.actorType);
  return (
    <>
      <PageHeader title={auditActionText(e.action, e.actionLabel, e.recognized)} lead={formatInstant(e.occurredOn)} actions={back} />
      <div className="flex flex-col gap-4">
        <StatusMessage tone="warning" title={t("audit.event.unverifiedTitle")}>
          <AuditStatement code={data.evidenceStatementCode} text={data.evidenceStatement} />
        </StatusMessage>
        {!e.recognized ? (
          <StatusMessage tone="warning" title={t("audit.event.unrecognizedTitle")}>
            {t("audit.event.unrecognizedBody")}
          </StatusMessage>
        ) : null}
        <div className="grid grid-cols-1 gap-4 xl:grid-cols-[minmax(0,3fr)_minmax(0,2fr)]">
          <Card title={t("audit.event.eventCard")}>
            <div className="flex flex-col gap-3">
              <p>
                <AuditActionDescription action={e.action} recognized={e.recognized} text={data.description} source={data.descriptionSource} />
              </p>
              <DescriptionList
                items={[
                  { term: t("audit.event.action"), detail: <span className="font-mono">{e.action}</span> },
                  { term: t("audit.event.outcome"), detail: <Badge tone={e.outcome === "Success" ? "success" : "neutral"}>{outcomeLabel(e.outcome)}</Badge> },
                  { term: t("audit.event.category"), detail: categoryLabel(e.category) },
                  { term: t("audit.event.recordedLocal"), detail: formatInstant(e.occurredOn) },
                  { term: t("audit.event.recordedUtc"), detail: <span className="font-mono">{e.occurredOn}</span> },
                  { term: t("audit.event.sequence"), detail: <span className="font-mono">{String(e.sequence)}</span> },
                  { term: t("audit.event.actor"), detail: actor },
                  { term: t("audit.event.actorUserId"), detail: <span className="font-mono break-all">{e.actor.userId ?? "—"}</span> },
                  { term: t("audit.event.target"), detail: e.target.entityType ? <span className="font-mono break-all">{`${e.target.entityType} ${e.target.entityId ?? ""}`}</span> : "—" },
                  { term: t("audit.event.form"), detail: e.formDisplayName ? <FormName name={e.formDisplayName} sourceLanguage={e.formNameSourceLanguage} translations={e.formNameTranslations} /> : e.formDefinitionId ? <span className="font-mono break-all">{e.formDefinitionId}</span> : "—" },
                  { term: t("audit.event.recordId"), detail: <span className="font-mono break-all">{e.formRecordId ?? "—"}</span> },
                  { term: t("audit.event.fieldId"), detail: <span className="font-mono break-all">{e.fieldDefinitionId ?? "—"}</span> },
                  { term: t("audit.event.correlationId"), detail: <span className="font-mono break-all">{e.correlationId}</span> },
                  { term: t("audit.event.schema"), detail: String(e.schemaVersion) },
                  {
                    term: t("audit.event.eventId"),
                    detail: (
                      <span className="flex flex-wrap items-center gap-2">
                        <span className="font-mono break-all">{e.auditEventId}</span>
                        <Button variant="ghost" size="sm" onClick={copy}>
                          {copied ? t("audit.event.copied") : t("audit.event.copyId")}
                        </Button>
                      </span>
                    ),
                  },
                ]}
              />
            </div>
          </Card>
          <div className="flex flex-col gap-4">
            <Card title={t("audit.event.detailsCard")}>
              {data.metadata.length === 0 ? (
                <p className="text-muted">{t("audit.event.noDetails")}</p>
              ) : (
                <DescriptionList
                  items={data.metadata.map((m) => ({
                    term: auditMetadataLabelText(e.action, m.key, m.label),
                    detail: (
                      <span className={m.kind === "DirectoryName" ? "" : "font-mono break-all"}>
                        <AuditMetadataValue kind={m.kind} value={m.value} booleanValue={m.booleanValue} />
                      </span>
                    ),
                  }))}
                />
              )}
            </Card>
            <Card title={t("audit.event.withheldCard")}>
              {data.withheldMetadata.length === 0 ? (
                <p className="text-muted">{t("audit.event.nothingWithheld")}</p>
              ) : (
                <ul className="flex flex-col gap-1">
                  {data.withheldMetadata.map((w, index) => (
                    <li key={`${w.label}-${index}`}>
                      <span className="font-medium">
                        <AuditWithheldLabel action={e.action} metadataKey={w.key} serverLabel={w.label} />
                      </span>{" "}
                      — <span className="text-muted"><AuditWithheldPolicy policyCode={w.policyCode} serverPolicy={w.policy} /></span>
                    </li>
                  ))}
                </ul>
              )}
            </Card>
            <Card title={t("audit.event.evidenceCard")}>
              <DescriptionList
                items={[
                  {
                    term: t("audit.event.thisView"),
                    detail: (
                      <>
                        <AuditStatement code={data.accessEvidence.statementCode} text={data.accessEvidence.statement} /> {t("audit.event.auditStreamRevision", { revision: String(data.accessEvidence.authorityJournalRevision) })}
                      </>
                    ),
                  },
                  { term: t("audit.event.archiveReceipt"), detail: t("audit.event.receiptWithReason", { state: receiptStateLabel(data.receipt.state), reason: data.receipt.reason }) },
                  { term: t("audit.event.ordering"), detail: <AuditStatement code={data.orderingStatementCode} text={data.orderingStatement} /> },
                ]}
              />
            </Card>
            <Card title={t("audit.event.relatedCard")}>
              <ul className="flex flex-col gap-1">
                {data.links.map((l) => (
                  <li key={l.relation}>
                    <a href={l.href} className="underline underline-offset-4">
                      <AuditLinkLabel relation={l.relation} serverLabel={l.label} />
                    </a>
                  </li>
                ))}
              </ul>
            </Card>
          </div>
        </div>
      </div>
    </>
  );
}
