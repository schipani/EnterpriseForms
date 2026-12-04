import { presentError, useApi, useSession } from "@enterpriseforms/app-runtime";
import type { SecurityIncidentDetailResponse, UpdateSecurityIncidentRequest } from "@enterpriseforms/api-client";
import { Badge, Button, Card, DataTable, DescriptionList, LoadingBlock, PageHeader, Select, StatusMessage, TextArea, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link, useParams } from "@tanstack/react-router";
import { useEffect, useState } from "react";
import { ErrorPanel } from "../../support";
import { INCIDENT_STATUSES, detectionSourceLabel, formatInstant, incidentTypeLabel, isClosedStatus, severityOf, statusOf } from "../components/incidentModel";
import { AuditActionName, AuditEvidenceText } from "../../audit";
import { NoteJournalStatus } from "../components/NoteJournalStatus";
import { Statement } from "../components/Statement";
import type { SecurityIncidentDetail } from "../api/securityOperationsApi";
import { useText } from "../i18n";

const UNASSIGNED = "unassigned";

/**
 * Incident detail (PG-056): metadata, detection history, safe technical evidence, notes, investigator, status and audit
 * trail. No record content is ever shown, and no action here repairs, re-signs or releases a record.
 * Phase C16: Security Auditors read the incident without the investigation and note controls (SD-3, the server refuses their
 * changes too); every change is journaled by the Authority and the journaled dispositions are listed (SD-1).
 */
export function SecurityIncidentPage() {
  useFormatter();
  const t = useText();
  const { securityIncidentId } = useParams({ strict: false }) as { securityIncidentId: string };
  const api = useApi();
  const session = useSession();
  const client = useQueryClient();
  const canRead = session.hasCapability("security.administer") || session.hasCapability("security.incidents.view");
  const detail = useQuery({ queryKey: ["security", "incident", securityIncidentId], queryFn: ({ signal }) => api.security.incident(securityIncidentId, signal).then((r) => r.result as SecurityIncidentDetail), enabled: canRead });
  const store = (result: SecurityIncidentDetailResponse) => {
    client.setQueryData(["security", "incident", securityIncidentId], result);
    void client.invalidateQueries({ queryKey: ["security", "incidents"] });
    void client.invalidateQueries({ queryKey: ["security", "incident-summary"] });
  };

  if (!canRead) {
    return (
      <>
        <PageHeader title={t("securityOperations.incident.pageTitle")} />
        <StatusMessage tone="info" title={t("securityOperations.common.noPermission")}>
          {t("securityOperations.incident.noPermissionBody")}
        </StatusMessage>
      </>
    );
  }
  if (detail.isPending) {
    return <LoadingBlock label={t("securityOperations.incident.loading")} />;
  }
  if (detail.isError) {
    return (
      <>
        <PageHeader title={t("securityOperations.incident.pageTitle")} />
        <ErrorPanel error={detail.error} onRetry={() => void detail.refetch()} />
      </>
    );
  }
  const data = detail.data;
  const canManage = data.canManageIncident ?? false;
  const incident = data.incident;
  const severity = severityOf(incident.incidentSeverityName);
  const status = statusOf(incident.incidentStatusName);
  return (
    <>
      <PageHeader
        title={t("securityOperations.incident.title", { reference: incident.incidentReference })}
        lead={incidentTypeLabel(incident.incidentTypeName)}
        actions={
          <Link to="/app/security/incidents" className="inline-flex min-h-control items-center underline underline-offset-4">
            {t("securityOperations.common.allIncidents")}
          </Link>
        }
      />
      <div className="flex flex-col gap-4">
        <StatusMessage tone="info" title={t("securityOperations.incident.evidenceOnly")}>
          <Statement code={data.evidenceStatementCode} fallback={data.evidenceStatement} />
        </StatusMessage>
        <div className="grid grid-cols-1 gap-4 xl:grid-cols-[minmax(0,3fr)_minmax(0,2fr)]">
          <Card title={t("securityOperations.incident.details")}>
            <DescriptionList
              items={[
                { term: t("securityOperations.incident.status"), detail: <Badge tone={status.tone}>{status.label}</Badge> },
                { term: t("securityOperations.incident.severity"), detail: <Badge tone={severity.tone}>{severity.label}</Badge> },
                { term: t("securityOperations.incident.type"), detail: incidentTypeLabel(incident.incidentTypeName) },
                {
                  term: t("securityOperations.incident.record"),
                  detail: !incident.recordScoped ? (
                    t("securityOperations.incident.notRecordSpecific")
                  ) : incident.recordWithheld || !incident.formRecordId ? (
                    <span className="text-muted">{t("securityOperations.incident.withheld")}</span>
                  ) : (
                    <span className="flex flex-col">
                      <span className="font-mono">{incident.recordReference}</span>
                      <span className="text-help text-muted">{t("securityOperations.incident.staysQuarantined")}</span>
                    </span>
                  ),
                },
                { term: t("securityOperations.incident.firstDetected"), detail: formatInstant(incident.firstDetectedOn) },
                { term: t("securityOperations.incident.lastDetected"), detail: formatInstant(incident.lastDetectedOn) },
                { term: t("securityOperations.incident.detections"), detail: getActiveFormatter().number(incident.occurrenceCount) },
                { term: t("securityOperations.incident.detectedBy"), detail: detectionSourceLabel(data.detectionSourceName) },
                { term: t("securityOperations.incident.verificationCode"), detail: <code className="break-all">{data.verificationErrorCode || "—"}</code> },
                { term: t("securityOperations.incident.correlationId"), detail: <code className="break-all">{data.firstCorrelationIdentifier}</code> },
                { term: t("securityOperations.incident.investigator"), detail: incident.assignedToDisplayName ?? <span className="text-muted">{t("securityOperations.common.unassigned")}</span> },
                ...(data.resolvedOn ? [{ term: t("securityOperations.incident.closed"), detail: t("securityOperations.incident.closedBy", { time: formatInstant(data.resolvedOn), name: data.resolvedByDisplayName ?? t("securityOperations.common.unknownPerson") }) }, { term: t("securityOperations.incident.resolution"), detail: <p className="whitespace-pre-wrap">{data.resolutionExplanationText}</p> }] : []),
              ]}
            />
          </Card>
          {canManage ? (
            <InvestigationCard key={String(data.incidentRevision)} data={data} onSaved={store} update={(request) => api.security.updateIncident(securityIncidentId, request).then((r) => r.result)} />
          ) : (
            <Card title={t("securityOperations.investigation.title")}>
              <p className="text-sm text-muted">{t("securityOperations.incident.readOnly")}</p>
            </Card>
          )}
        </div>
        <NotesCard data={data} canAdd={canManage} onSaved={store} add={(note) => api.security.addIncidentNote(securityIncidentId, { investigationNote: note }).then((r) => r.result)} />
        <DispositionsCard data={data} />
        <Card title={t("securityOperations.incident.historyTitle")}>
          <p className="text-help text-muted">{t("securityOperations.incident.historyHelp")}</p>
          <DataTable
            caption={t("securityOperations.incident.historyTitle")}
            rows={[...data.occurrences]}
            rowKey={(row) => row.securityIncidentOccurrenceId}
            emptyMessage={t("securityOperations.incident.historyEmpty")}
            columns={[
              { key: "when", header: t("securityOperations.incident.detected"), isRowHeader: true, render: (row) => <span className="whitespace-nowrap">{formatInstant(row.occurrenceDetectedOn)}</span> },
              { key: "type", header: t("securityOperations.incident.observation"), render: (row) => incidentTypeLabel(row.observedIncidentTypeName) },
              { key: "source", header: t("securityOperations.incident.source"), render: (row) => detectionSourceLabel(row.detectionSourceName) },
              { key: "code", header: t("securityOperations.incident.code"), render: (row) => <code>{row.verificationErrorCode || "—"}</code> },
              { key: "revision", header: t("securityOperations.incident.revision"), render: (row) => (row.committedContentRevision === null || row.committedContentRevision === undefined ? "—" : String(row.committedContentRevision)) },
              { key: "by", header: t("securityOperations.incident.observedDuring"), render: (row) => (row.observedByDisplayName ? t("securityOperations.incident.observedDuringRequest", { name: row.observedByDisplayName }) : "—") },
              { key: "correlation", header: t("securityOperations.incident.correlationId"), render: (row) => <code className="break-all text-help">{row.requestCorrelationIdentifier}</code> },
            ]}
          />
        </Card>
        <Card title={t("securityOperations.incident.auditTitle")}>
          <DataTable
            caption={t("securityOperations.incident.auditCaption")}
            rows={[...data.auditTrail]}
            rowKey={(row) => row.auditEventId}
            emptyMessage={t("securityOperations.incident.auditEmpty")}
            columns={[
              { key: "when", header: t("securityOperations.incident.when"), isRowHeader: true, render: (row) => <span className="whitespace-nowrap">{formatInstant(row.eventOccurredOn)}</span> },
              { key: "action", header: t("securityOperations.incident.action"), render: (row) => <AuditActionName action={row.eventAction} /> },
              { key: "description", header: t("securityOperations.incident.description"), render: (row) => <AuditEvidenceText text={row.eventDescription} /> },
              { key: "actor", header: t("securityOperations.incident.by"), render: (row) => (row.actorDisplayName ? <bdi dir="auto">{row.actorDisplayName}</bdi> : t("securityOperations.common.system")) },
            ]}
          />
        </Card>
      </div>
    </>
  );
}

function InvestigationCard({ data, update, onSaved }: { data: SecurityIncidentDetailResponse; update: (request: UpdateSecurityIncidentRequest) => Promise<SecurityIncidentDetailResponse>; onSaved: (result: SecurityIncidentDetailResponse) => void }) {
  const t = useText();
  const incident = data.incident;
  const [status, setStatus] = useState(incident.incidentStatusName);
  const [assignee, setAssignee] = useState(incident.assignedToUserId ?? UNASSIGNED);
  const [explanation, setExplanation] = useState("");
  const [validation, setValidation] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);
  useEffect(() => setSaved(false), [status, assignee, explanation]);
  const closing = status !== incident.incidentStatusName && isClosedStatus(status);
  const save = useMutation({
    mutationFn: () => {
      const request: UpdateSecurityIncidentRequest = { expectedIncidentRevision: data.incidentRevision, clearAssignment: false };
      if (status !== incident.incidentStatusName) {
        request.incidentStatusName = status;
      }
      if (closing) {
        request.resolutionExplanation = explanation.trim();
      }
      const current = incident.assignedToUserId ?? UNASSIGNED;
      if (assignee !== current) {
        if (assignee === UNASSIGNED) {
          request.clearAssignment = true;
        } else {
          request.assignedToUserId = assignee;
        }
      }
      return update(request);
    },
    onSuccess: (result) => {
      setSaved(true);
      onSaved(result);
    },
  });
  const changed = status !== incident.incidentStatusName || assignee !== (incident.assignedToUserId ?? UNASSIGNED);
  const submit = () => {
    if (closing && explanation.trim().length === 0) {
      setValidation(t("securityOperations.investigation.resolutionRequired"));
      return;
    }
    setValidation(null);
    save.mutate();
  };
  const conflict = save.isError && presentError(save.error).code === "INCIDENT_MODIFIED_CONCURRENTLY";
  return (
    <Card title={t("securityOperations.investigation.title")}>
      <div className="flex flex-col gap-3">
        <Select label={t("securityOperations.investigation.status")} value={status} options={INCIDENT_STATUSES.map((s) => ({ value: s.value, label: statusOf(s.value).label }))} onValueChange={setStatus} />
        {closing ? (
          <TextArea
            label={t("securityOperations.investigation.resolution")}
            required
            maxLength={2000}
            helpText={t("securityOperations.investigation.resolutionHelp")}
            value={explanation}
            error={validation ?? undefined}
            onChange={(event) => setExplanation(event.target.value)}
          />
        ) : null}
        <Select
          label={t("securityOperations.investigation.investigator")}
          value={assignee}
          helpText={t("securityOperations.investigation.investigatorHelp")}
          options={[{ value: UNASSIGNED, label: t("securityOperations.common.unassigned") }, ...data.assignableInvestigators.map((i) => ({ value: i.userId, label: i.displayName }))]}
          onValueChange={setAssignee}
        />
        <p className="text-help text-muted">{t("securityOperations.investigation.statusNote")}</p>
        {conflict ? (
          <StatusMessage tone="warning" title={t("securityOperations.investigation.conflictTitle")}>
            {t("securityOperations.investigation.conflictBody")}
          </StatusMessage>
        ) : save.isError ? (
          <ErrorPanel error={save.error} />
        ) : null}
        {saved && !changed ? <StatusMessage tone="success" title={t("securityOperations.investigation.updated")} /> : null}
        <div>
          <Button onClick={submit} busy={save.isPending} disabled={!changed}>
            {t("securityOperations.investigation.save")}
          </Button>
        </div>
      </div>
    </Card>
  );
}

/** SD-1: the investigation history as journaled by the Authority (hash-chained, archived), compared by revision with this copy. */
function DispositionsCard({ data }: { data: SecurityIncidentDetail }) {
  useFormatter();
  const t = useText();
  const items = data.journaledDispositions ?? [];
  return (
    <Card title={t("securityOperations.dispositions.title")}>
      <p className="text-help text-muted">{t("securityOperations.dispositions.help")}</p>
      {!data.dispositionHistoryAvailable ? (
        <StatusMessage tone="warning" title={t("securityOperations.dispositions.unavailableTitle")}>
          {t("securityOperations.dispositions.unavailableBody")}
        </StatusMessage>
      ) : (
        <DataTable
          caption={t("securityOperations.dispositions.title")}
          rows={[...items]}
          rowKey={(row) => String(row.journalStreamRevision)}
          emptyMessage={t("securityOperations.dispositions.empty")}
          columns={[
            { key: "when", header: t("securityOperations.incident.when"), isRowHeader: true, render: (row) => <span className="whitespace-nowrap">{formatInstant(row.recordedOn)}</span> },
            { key: "status", header: t("securityOperations.incident.status"), render: (row) => statusOf(row.incidentStatusName).label },
            { key: "investigator", header: t("securityOperations.incident.investigator"), render: (row) => (row.assignedToUserId ? (row.assignedToDisplayName ?? t("securityOperations.common.unknownPerson")) : t("securityOperations.common.unassigned")) },
            {
              key: "resolution",
              header: t("securityOperations.dispositions.resolution"),
              render: (row) => (!row.resolutionDigestPresent ? "—" : row.resolutionDigestMatchesCurrent ? t("securityOperations.dispositions.resolutionMatches") : <Badge tone="warning">{t("securityOperations.dispositions.resolutionDiffers")}</Badge>),
            },
            { key: "revision", header: t("securityOperations.dispositions.incidentRevision"), render: (row) => String(row.incidentRevision) },
            { key: "by", header: t("securityOperations.incident.by"), render: (row) => <bdi dir="auto">{row.actorDisplayName}</bdi> },
            { key: "journal", header: t("securityOperations.dispositions.journalEntry"), render: (row) => <code className="break-all text-help">{`#${row.journalStreamRevision} · ${row.journalEntryDigestHex.slice(0, 12)}…`}</code> },
          ]}
        />
      )}
    </Card>
  );
}

function NotesCard({ data, canAdd, add, onSaved }: { data: SecurityIncidentDetailResponse; canAdd: boolean; add: (note: string) => Promise<SecurityIncidentDetailResponse>; onSaved: (result: SecurityIncidentDetailResponse) => void }) {
  useFormatter();
  const t = useText();
  const [note, setNote] = useState("");
  const [validation, setValidation] = useState<string | null>(null);
  const save = useMutation({
    mutationFn: () => add(note.trim()),
    onSuccess: (result) => {
      setNote("");
      onSaved(result);
    },
  });
  return (
    <Card title={t("securityOperations.notes.title")}>
      {data.notes.length === 0 ? <p className="text-help text-muted">{t("securityOperations.notes.empty")}</p> : null}
      <ol className="flex flex-col gap-3">
        {data.notes.map((n) => (
          <li key={n.securityIncidentNoteId} className="rounded-control border border-line bg-page p-3">
            <p className="text-help text-muted">
              {n.authorDisplayName} · {formatInstant(n.noteCreatedOn)}
            </p>
            <NoteJournalStatus journaled={n.noteJournaled} />
            <p className="mt-1 whitespace-pre-wrap break-words">{n.investigationNoteText}</p>
          </li>
        ))}
      </ol>
      <p className="text-help text-muted">{t("securityOperations.notes.disclosure")}</p>
      {canAdd ? (
      <form
        className="flex flex-col gap-2"
        onSubmit={(event) => {
          event.preventDefault();
          if (note.trim().length === 0) {
            setValidation(t("securityOperations.notes.required"));
            return;
          }
          setValidation(null);
          save.mutate();
        }}
      >
        <TextArea label={t("securityOperations.notes.add")} maxLength={2000} helpText={t("securityOperations.notes.help")} value={note} error={validation ?? undefined} onChange={(event) => setNote(event.target.value)} />
        {save.isError ? <ErrorPanel error={save.error} /> : null}
        <div>
          <Button type="submit" variant="secondary" busy={save.isPending}>
            {t("securityOperations.notes.submit")}
          </Button>
        </div>
      </form>
      ) : null}
    </Card>
  );
}
