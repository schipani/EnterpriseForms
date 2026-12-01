import type { AuditEventResponse } from "@enterpriseforms/api-client";
import { Badge, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useText } from "../i18n";
import { AuditActionName, AuditEvidenceText, DirectoryName, SLOT, interleave, outcomeLabel } from "../i18n/auditCodes";

/** Chronological activity list (event time + sequence ordering is server-side; this is a local projection, B-06). */
export function ActivityTimeline({ events }: { events: readonly AuditEventResponse[] }) {
  useFormatter();
  const t = useText();
  if (events.length === 0) {
    return <p className="text-muted">{t("audit.activity.empty")}</p>;
  }
  return (
    <ol className="flex flex-col divide-y divide-line">
      {events.map((event) => (
        <li key={event.auditEventId} className="flex flex-col gap-1 py-2 sm:flex-row sm:items-start sm:gap-4">
          <time dateTime={event.eventOccurredOn} className="shrink-0 text-sm text-muted sm:w-44">
            {getActiveFormatter().instant(event.eventOccurredOn)}
          </time>
          <div className="min-w-0 flex-1">
            <p className="font-medium">
              <AuditActionName action={event.eventAction} /> <Badge tone={event.eventOutcome === "Success" ? "success" : event.eventOutcome === "Denied" ? "danger" : "neutral"}>{outcomeLabel(event.eventOutcome)}</Badge>
            </p>
            <p className="text-sm text-muted">
              <AuditEvidenceText text={event.eventDescription} />
              {event.actorDisplayName ? <> · {interleave(t("audit.activity.byActor", { actor: SLOT }), <DirectoryName name={event.actorDisplayName} />)}</> : null}
            </p>
          </div>
        </li>
      ))}
    </ol>
  );
}
