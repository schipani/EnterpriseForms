import type { ReactNode } from "react";
import {
  auditActionDescription,
  auditActionLabel,
  auditActorNameText,
  auditBooleanText,
  auditDescriptionSourceText,
  auditMetadataLabel,
  auditPolicyText,
  auditStatementText,
  auditUnrecognizedDescription,
  auditUnrecognizedLabel,
  auditWithheldLabel,
  statementText,
  timelineCodeText,
  type TimelineCodeKind,
} from "@enterpriseforms/i18n";
import { humanizeKey } from "../components/securityCommandTimelineModel";
import { lookup } from "./index";

/**
 * Code-based audit presentation (Phase C14 §3.3, AC-C14-06): the single switch point for every audit text that comes from the
 * server. Nothing is ever classified by display text; components pass codes (action, metadata key, policy, statement, relation,
 * kind, state) and the deprecated English server text only as a fallback for a code this client does not know (version skew),
 * shown marked `lang="en"` and bidi-isolated.
 *
 * Sources:
 * - The SHARED presentation API of `@enterpriseforms/i18n` (L-I18N): action names and descriptions, metadata and withheld-item
 *   labels (per action first), withheld policies by `policyCode`, boolean values, description sources, actor-name kinds, the
 *   audit/timeline statements (`auditStatementText`) and the other statements incl. the record-activity `trustNoteCode`
 *   (`statementText`), and every security-command timeline code (`timelineCodeText`: kinds, command/archive/receipt states,
 *   detail keys, withheld fields, sources, evidence bases, reporters).
 * - This feature's catalog: its own vocabulary only (categories, outcomes, actor types, related-link relations).
 * - Original stored evidence (an event's stored description when `descriptionSource` is `StoredEvidence`, the record-activity
 *   `eventDescription`) is immutable evidence in its source language: shown unaltered and marked `lang="en"`.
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

/** "RECORD_ACCESS_GRANTED" → "record access granted": only the last-resort English fallback for a response without a server label. */
function spacedAction(action: string): string {
  return action.replaceAll("_", " ").toLowerCase();
}

/** The shared catalog's name of an action, or of the unrecognized-action envelope when the server says it is not catalogued. */
function catalogActionLabel(action: string, recognized?: boolean | null): string | undefined {
  return recognized === false ? auditUnrecognizedLabel() : auditActionLabel(action);
}

/** The action's name as plain text (aria-labels, titles): shared catalog by `action`; else the server label; else the spaced code. */
export function auditActionText(action: string, serverLabel?: string | null, recognized?: boolean | null): string {
  return catalogActionLabel(action, recognized) ?? serverLabel ?? spacedAction(action);
}

/** The action's name for display: shared catalog by `action`; an action this client does not know keeps the server label, marked English. */
export function AuditActionName({ action, serverLabel, recognized }: { action: string; serverLabel?: string | null; recognized?: boolean | null }) {
  const known = catalogActionLabel(action, recognized);
  return known !== undefined ? <>{known}</> : <ServerFallback text={serverLabel ?? spacedAction(action)} />;
}

/**
 * The event description by its `descriptionSource` code. `StoredEvidence`: the original stored text, unaltered and marked English,
 * under a catalog label saying so. `Catalog` (or an absent/unknown source): the action's catalog sentence from the shared catalog;
 * the server sentence (marked English) only for an action this client does not know.
 */
export function AuditActionDescription({ action, recognized, text, source }: { action: string; recognized?: boolean | null; text: string; source?: string | null | undefined }) {
  if (source === "StoredEvidence") {
    return (
      <>
        <span className="text-muted">{auditDescriptionSourceText("StoredEvidence")}</span> <AuditEvidenceText text={text} />
      </>
    );
  }
  const known = recognized === false ? auditUnrecognizedDescription() : auditActionDescription(action);
  return known !== undefined ? <>{known}</> : <ServerFallback text={text} />;
}

/**
 * A metadata item's label as plain text (description-list terms take text only): the shared catalog's per-action row by metadata
 * `key`; the server label for a key this client does not know.
 */
export function auditMetadataLabelText(action: string, metadataKey: string, serverLabel: string): string {
  return auditMetadataLabel(metadataKey, action) ?? serverLabel;
}

/**
 * A metadata item's value. A boolean (`booleanValue`) is rendered from the shared catalog; identifiers, counts, codes and directory
 * names are data and shown as they are; any other `Status` value is server-formatted text, so it is marked English.
 */
export function AuditMetadataValue({ kind, value, booleanValue }: { kind: string; value: string; booleanValue?: boolean | null | undefined }) {
  if (booleanValue === true || booleanValue === false) {
    return <>{auditBooleanText(booleanValue)}</>;
  }
  if (kind === "Status") {
    return <ServerFallback text={value} />;
  }
  return <bdi dir="auto">{value}</bdi>;
}

/** A withheld item's label: the shared catalog's per-action row by withheld `key`; the server label (marked English) otherwise. */
export function AuditWithheldLabel({ action, metadataKey, serverLabel }: { action: string; metadataKey?: string | null | undefined; serverLabel: string }) {
  const known = metadataKey ? auditWithheldLabel(metadataKey, action) : undefined;
  return known !== undefined ? <>{known}</> : <ServerFallback text={serverLabel} />;
}

/** A withheld item's policy by its `policyCode`; an absent or unknown code keeps the server sentence, marked English. */
export function AuditWithheldPolicy({ policyCode, serverPolicy }: { policyCode?: string | null | undefined; serverPolicy: string }) {
  const known = policyCode ? auditPolicyText(policyCode) : undefined;
  return known !== undefined ? <>{known}</> : <ServerFallback text={serverPolicy} />;
}

/**
 * A server statement by its code (`orderingStatementCode`, `evidenceStatementCode`, `accessEvidence.statementCode`), rendered from
 * the shared `auditStatementText` (audit/timeline statements) or `statementText` (incl. the record-activity `trustNoteCode`). An absent or unknown code keeps the server sentence,
 * marked English.
 */
export function AuditStatement({ code, text }: { code?: string | null | undefined; text: string }) {
  const known = code ? (auditStatementText(code) ?? statementText(code)) : undefined;
  return known !== undefined ? <>{known}</> : <ServerFallback text={text} />;
}

/**
 * An audit explorer actor's name by `displayNameKind`: `FormerMember` from the catalog; `Directory` (or an absent kind with a name)
 * is the directory display name, shown as given and isolated; no name falls back to the actor type.
 */
export function AuditActorName({ actor }: { actor: { displayName: string | null; displayNameKind?: string | null | undefined; actorType: string } }) {
  const kindName = actor.displayNameKind ? auditActorNameText(actor.displayNameKind) : undefined;
  if (kindName !== undefined) {
    return <>{kindName}</>;
  }
  if (actor.displayName) {
    return <DirectoryName name={actor.displayName} />;
  }
  return <>{codeText("actorType", actor.actorType)}</>;
}

/** A security-command timeline code (`timelineCodeText`); an unknown code is shown as itself (version skew). */
export function timelineLabel(kind: TimelineCodeKind, code: string | null | undefined): string {
  return code ? (timelineCodeText(kind, code) ?? code) : "—";
}

/** A security-command timeline detail key (Authority snake_case code); an unknown key keeps its spaced form, marked English. */
export function TimelineDetailKey({ detailKey }: { detailKey: string }) {
  const known = timelineCodeText("detailKey", detailKey);
  return known !== undefined ? <>{known}</> : <ServerFallback text={humanizeKey(detailKey)} />;
}

/** A withheld timeline field's name; an unknown field keeps its spaced key form, marked English (version skew). */
export function TimelineWithheldField({ field }: { field: string }) {
  const known = timelineCodeText("withheldField", field);
  return known !== undefined ? <>{known}</> : <ServerFallback text={humanizeKey(field)} />;
}

// ---- this feature's own codes ----

const codeText = (area: string, code: string | null | undefined): string => (code ? (lookup(`audit.${area}.${code}`) ?? code) : "—");

export const categoryLabel = (category: string): string => codeText("category", category);
export const outcomeLabel = (outcome: string): string => codeText("outcome", outcome);
export const actorTypeLabel = (actorType: string): string => codeText("actorType", actorType);
export const timelineKindLabel = (kind: string): string => timelineLabel("kind", kind);
export const commandStateLabel = (state: string | null | undefined): string => timelineLabel("commandState", state);
export const archiveStateLabel = (state: string): string => timelineLabel("archiveState", state);
export const receiptStateLabel = (state: string): string => timelineLabel("receiptState", state);

/** A related link's text by its relation code; an unknown relation keeps the server label, marked English. */
export function AuditLinkLabel({ relation, serverLabel }: { relation: string; serverLabel: string }) {
  const known = lookup(`audit.link.${relation}`);
  return known !== undefined ? <>{known}</> : <ServerFallback text={serverLabel} />;
}
