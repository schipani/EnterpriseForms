import type { ReactNode } from "react";
import { humanizeKey } from "../components/securityCommandTimelineModel";
import { auditText } from "@enterpriseforms/i18n";
import { lookup, t } from "./index";

/**
 * Code-based audit presentation (Phase C14 §3.3, AC-C14-06): the single switch point for every audit text that comes from the
 * server. Nothing is ever classified by display text; components pass codes (action, metadata key, policy, statement, relation,
 * kind, state) and the deprecated English server text only as a fallback for a code this client does not know (version skew),
 * shown marked `lang="en"` and bidi-isolated.
 *
 * Sources:
 * - The SHARED audit catalog of `@enterpriseforms/i18n` (`auditText`, written from the server's redaction catalog): action names
 *   and descriptions (`audit.action.<ACTION>.label|description`), metadata and withheld-item labels (`…metadata.<key>`, per
 *   action), withheld policies (`audit.policy.*`, mapped from `policyCode`), boolean values and the unrecognized-action envelope.
 * - This feature's catalog: its own vocabulary (categories, outcomes, actor types, timeline kinds, command, archive and receipt
 *   states, link relations) and the server statements by code (`audit.statement.<CODE>`, including the record-activity
 *   `trustNoteCode`).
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
  return recognized === false ? auditText.lookup("audit.unrecognized.label") : auditText.lookup(`audit.action.${action}.label`);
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
        <span className="text-muted">{t("audit.event.storedEvidenceLabel")}</span> <AuditEvidenceText text={text} />
      </>
    );
  }
  const known = recognized === false ? auditText.lookup("audit.unrecognized.description") : auditText.lookup(`audit.action.${action}.description`);
  return known !== undefined ? <>{known}</> : <ServerFallback text={text} />;
}

/**
 * A metadata item's label as plain text (description-list terms take text only): the shared catalog's per-action row by metadata
 * `key`; the server label for a key this client does not know.
 */
export function auditMetadataLabelText(action: string, metadataKey: string, serverLabel: string): string {
  return auditText.lookup(`audit.action.${action}.metadata.${metadataKey}`) ?? serverLabel;
}

/**
 * A metadata item's value. A boolean (`booleanValue`) is rendered from the shared catalog; identifiers, counts, codes and directory
 * names are data and shown as they are; any other `Status` value is server-formatted text, so it is marked English.
 */
export function AuditMetadataValue({ kind, value, booleanValue }: { kind: string; value: string; booleanValue?: boolean | null | undefined }) {
  if (booleanValue === true || booleanValue === false) {
    return <>{auditText.t(booleanValue ? "audit.value.yes" : "audit.value.no")}</>;
  }
  if (kind === "Status") {
    return <ServerFallback text={value} />;
  }
  return <bdi dir="auto">{value}</bdi>;
}

/** A withheld item's label: the shared catalog's per-action row by withheld `key`; the server label (marked English) otherwise. */
export function AuditWithheldLabel({ action, metadataKey, serverLabel }: { action: string; metadataKey?: string | null | undefined; serverLabel: string }) {
  const known = metadataKey ? auditText.lookup(`audit.action.${action}.metadata.${metadataKey}`) : undefined;
  return known !== undefined ? <>{known}</> : <ServerFallback text={serverLabel} />;
}

/** `policyCode` → the shared catalog's withholding notice. */
const POLICY_KEYS: Readonly<Record<string, string>> = {
  FREE_TEXT: "audit.policy.freeText",
  DESIGN_LABEL: "audit.policy.designLabel",
  DESIGN_DIFF: "audit.policy.designDiff",
  RECORD_SCOPE: "audit.policy.scope",
  UNEXPECTED_SHAPE: "audit.policy.shape",
};

/** A withheld item's policy by its `policyCode`; an absent or unknown code keeps the server sentence, marked English. */
export function AuditWithheldPolicy({ policyCode, serverPolicy }: { policyCode?: string | null | undefined; serverPolicy: string }) {
  const key = policyCode ? POLICY_KEYS[policyCode] : undefined;
  const known = key ? auditText.lookup(key) : undefined;
  return known !== undefined ? <>{known}</> : <ServerFallback text={serverPolicy} />;
}

/**
 * A server statement by its code (`orderingStatementCode`, `evidenceStatementCode`, `accessEvidence.statementCode`), rendered from
 * `audit.statement.<CODE>`. `trustNoteCode` is rendered the same way. An absent or unknown code keeps the server sentence,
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
