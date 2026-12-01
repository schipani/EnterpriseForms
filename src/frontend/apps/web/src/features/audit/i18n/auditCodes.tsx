import type { ReactNode } from "react";
import { humanizeKey } from "../components/securityCommandTimelineModel";
import { lookup, t } from "./index";

/**
 * Code-based audit presentation (Phase C14 §3.3, AC-C14-06): the single switch point for every audit text that comes from the
 * server. Nothing is ever classified by display text; components pass codes (action, metadata key, policy, statement, relation,
 * kind, state) and the deprecated English server text only as a fallback.
 *
 * Two sources:
 * - Codes of this feature's own vocabulary (categories, outcomes, actor types, timeline kinds, command states, archive states,
 *   receipt states, related-link relations) are rendered from the audit feature catalog (`audit.<area>.<Code>`); an unknown code is
 *   shown as the code itself (version skew), never as invented prose.
 * - Audit action names and descriptions, metadata-key labels, withheld policies, explorer/timeline statements and the record
 *   activity trust note belong to the SHARED audit catalog written by L-I18N from L-BE-TEXT's handoff rows (action code, metadata
 *   `key`, withheld `key` + `policyCode`, `descriptionSource`, statement codes). Until that catalog is published and the client is
 *   regenerated, these functions show the deprecated server English text as a labelled fallback marked `lang="en"` (bidi-isolated
 *   inline). When it lands, only this file changes: look the code up in the shared catalog first, keep the server text as the
 *   fallback for a code the client does not know.
 * - Original stored evidence (an event's stored description when `descriptionSource` is `StoredEvidence`, the record-activity
 *   `eventDescription`) is immutable evidence in its source language: shown unaltered and marked `lang="en"` forever.
 */

/** A placeholder value for `interleave`: put it in a message parameter, then split the rendered text around it. */
export const SLOT = "\u0000";

/** Renders `text` (a catalog message rendered with `SLOT` as one parameter) with `node` in place of the slot. */
export function interleave(text: string, node: ReactNode): ReactNode {
  const index = text.indexOf(SLOT);
  if (index < 0) {
    return text;
  }
  return (
    <>
      {text.slice(0, index)}
      {node}
      {text.slice(index + SLOT.length)}
    </>
  );
}

/** Server text shown until the shared catalog has an entry: marked as English, isolated so it never reorders the sentence around it. */
export function ServerFallback({ text }: { text: string }) {
  return (
    <bdi lang="en" dir="auto">
      {text}
    </bdi>
  );
}

/** Original stored evidence text: shown exactly as stored, marked as English (its source language). */
export function AuditEvidenceText({ text }: { text: string }) {
  return (
    <bdi lang="en" dir="auto">
      {text}
    </bdi>
  );
}

/** A directory display name (user, team): user data, isolated, never translated. */
export function DirectoryName({ name }: { name: string }) {
  return <bdi dir="auto">{name}</bdi>;
}

/** "RECORD_ACCESS_GRANTED" → "record access granted": only used as the English fallback for a response without a server label. */
function spacedAction(action: string): string {
  return action.replaceAll("_", " ").toLowerCase();
}

/** The action's name as plain text (aria-labels, titles). Shared catalog by `action` once available; today the server label. */
export function auditActionText(action: string, serverLabel?: string | null): string {
  return serverLabel ?? spacedAction(action);
}

/** The action's name for display. Shared catalog by `action` once available; today the server label, marked English. */
export function AuditActionName({ action, serverLabel }: { action: string; serverLabel?: string | null }) {
  return <ServerFallback text={auditActionText(action, serverLabel)} />;
}

/**
 * The event description by its `descriptionSource` code. `StoredEvidence`: the original stored text, unaltered and marked English,
 * under a catalog label saying so. `Catalog` (or an absent/unknown source): the action's catalog sentence, which comes from the
 * shared catalog by `action` once it exists; today the server sentence as the deprecated English fallback.
 */
export function AuditActionDescription({ text, source }: { text: string; source?: string | null | undefined }) {
  if (source === "StoredEvidence") {
    return (
      <>
        <span className="text-muted">{t("audit.event.storedEvidenceLabel")}</span> <AuditEvidenceText text={text} />
      </>
    );
  }
  return <ServerFallback text={text} />;
}

/**
 * A metadata item's label as plain text (description-list terms take text only, so the English fallback cannot carry `lang` there).
 * Shared catalog by metadata `key` (per-action row first) once available; today the server label.
 */
export function auditMetadataLabelText(_metadataKey: string, serverLabel: string): string {
  return serverLabel;
}

/**
 * A metadata item's value. A boolean (`booleanValue`) is rendered from the catalog; identifiers, counts, codes and directory names
 * are data and shown as they are; any other `Status` value is server-formatted text, so it is marked English.
 */
export function AuditMetadataValue({ kind, value, booleanValue }: { kind: string; value: string; booleanValue?: boolean | null | undefined }) {
  if (booleanValue === true || booleanValue === false) {
    return <>{booleanValue ? t("audit.metadata.booleanTrue") : t("audit.metadata.booleanFalse")}</>;
  }
  if (kind === "Status") {
    return <ServerFallback text={value} />;
  }
  return <bdi dir="auto">{value}</bdi>;
}

/** A withheld item's label. Shared catalog by withheld `key` once available; today the server label. */
export function AuditWithheldLabel({ serverLabel }: { serverLabel: string }) {
  return <ServerFallback text={serverLabel} />;
}

/** A withheld item's policy by its `policyCode` (`audit.withheldPolicy.<CODE>`); an absent or unknown code keeps the server sentence, marked English. */
export function AuditWithheldPolicy({ policyCode, serverPolicy }: { policyCode?: string | null | undefined; serverPolicy: string }) {
  const known = policyCode ? lookup(`audit.withheldPolicy.${policyCode}`) : undefined;
  return known !== undefined ? <>{known}</> : <ServerFallback text={serverPolicy} />;
}

/**
 * A server statement by its code (`orderingStatementCode`, `evidenceStatementCode`, `accessEvidence.statementCode`), rendered from
 * `audit.statement.<CODE>`. An absent or unknown code (the record-activity trust note has none yet) keeps the server sentence,
 * marked English.
 */
export function AuditStatement({ code, text }: { code?: string | null | undefined; text: string }) {
  const known = code ? lookup(`audit.statement.${code}`) : undefined;
  return known !== undefined ? <>{known}</> : <ServerFallback text={text} />;
}

/**
 * An audit explorer actor's name by `displayNameKind`: `FormerMember` from the catalog; `Directory` (or an absent kind with a name)
 * is the directory display name, shown as given and isolated; no name falls back to the actor type.
 */
export function AuditActorName({ actor }: { actor: { displayName: string | null; displayNameKind?: string | null | undefined; actorType: string } }) {
  if (actor.displayNameKind === "FormerMember") {
    return <>{t("audit.actorName.FormerMember")}</>;
  }
  if (actor.displayName) {
    return <DirectoryName name={actor.displayName} />;
  }
  return <>{codeText("actorType", actor.actorType)}</>;
}

/** A security-command timeline detail key (Authority snake_case code); no catalog exists yet, so its spaced form, marked English. */
export function TimelineDetailKey({ detailKey }: { detailKey: string }) {
  return <ServerFallback text={humanizeKey(detailKey)} />;
}

/** Plain-text form of `TimelineDetailKey` (lists joined into one sentence parameter). */
export function timelineDetailKeyText(detailKey: string): string {
  return humanizeKey(detailKey);
}

// ---- this feature's own codes ----

const codeText = (area: string, code: string | null | undefined): string => (code ? (lookup(`audit.${area}.${code}`) ?? code) : "—");

export const categoryLabel = (category: string): string => codeText("category", category);
export const outcomeLabel = (outcome: string): string => codeText("outcome", outcome);
export const actorTypeLabel = (actorType: string): string => codeText("actorType", actorType);
export const timelineKindLabel = (kind: string): string => codeText("timelineKind", kind);
export const commandStateLabel = (state: string | null | undefined): string => codeText("commandState", state);
export const archiveStateLabel = (state: string): string => codeText("archiveState", state);
export const receiptStateLabel = (state: string): string => codeText("receipt", state);

/** A related link's text by its relation code; an unknown relation keeps the server label, marked English. */
export function AuditLinkLabel({ relation, serverLabel }: { relation: string; serverLabel: string }) {
  const known = lookup(`audit.link.${relation}`);
  return known !== undefined ? <>{known}</> : <ServerFallback text={serverLabel} />;
}
