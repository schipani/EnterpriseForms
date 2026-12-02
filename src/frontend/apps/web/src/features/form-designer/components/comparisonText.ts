import type { LayoutChangeDetailResponse, LayoutChangeResponse, PublishImpactNoticeResponse } from "@enterpriseforms/api-client";
import { comparisonValueText } from "@enterpriseforms/i18n";
import { has, t, type DesignerPageText } from "../i18n";
import { codeLabel, type PlainTextKey } from "./AddFieldDialog";

/*
 * Phase C9 M2: plain-language wording of the server's semantic layout comparison and publish-impact notices. The server
 * decides what changed (by stable ids); this module only words it. Nothing here says data is deleted, because publishing
 * never deletes or changes stored values.
 *
 * Phase C14: every sentence is catalog text (`designer.compare.*`, `designer.publish.notice.*`) chosen by the server's stable
 * codes (target, aspect, notice code); an unknown code is shown as itself. Each helper takes an optional text function (a
 * component passes its `useText()` result); it defaults to the text of the interface language rendered now. Designer content
 * (`before`, `after`, `subject`) is inserted unchanged.
 */

const TARGET_KEYS: Readonly<Record<string, PlainTextKey>> = {
  Form: "designer.compare.target.Form",
  Section: "designer.compare.target.Section",
  Field: "designer.compare.target.Field",
  DocumentCollection: "designer.compare.target.DocumentCollection",
  RelatedFormList: "designer.compare.target.RelatedFormList",
};

export function targetName(target: string, text: DesignerPageText = t): string {
  return codeLabel(text, TARGET_KEYS, target);
}

const ASPECT_KEYS: Readonly<Record<string, PlainTextKey>> = {
  Title: "designer.compare.aspect.Title",
  Description: "designer.compare.aspect.Description",
  Label: "designer.compare.aspect.Label",
  HelpText: "designer.compare.aspect.HelpText",
  Placeholder: "designer.compare.aspect.Placeholder",
  Control: "designer.compare.aspect.Control",
  Placement: "designer.compare.aspect.Placement",
  MinLength: "designer.compare.aspect.MinLength",
  MaxLength: "designer.compare.aspect.MaxLength",
  Pattern: "designer.compare.aspect.Pattern",
  Minimum: "designer.compare.aspect.Minimum",
  Maximum: "designer.compare.aspect.Maximum",
  MinDate: "designer.compare.aspect.MinDate",
  MaxDate: "designer.compare.aspect.MaxDate",
  DefaultOptions: "designer.compare.aspect.DefaultOptions",
  Protection: "designer.compare.aspect.Protection",
  UploadPolicy: "designer.compare.aspect.UploadPolicy",
  SummaryFields: "designer.compare.aspect.SummaryFields",
  RepeatLimits: "designer.compare.aspect.RepeatLimits",
  OptionRelabelled: "designer.compare.aspect.OptionRelabelled",
};

/** A designer-content value in quotes, or the word for "none". */
function quote(text: DesignerPageText, value: string | null | undefined): string {
  return value === null || value === undefined || value === "" ? text("designer.compare.none") : text("designer.compare.quoted", { value });
}

type RuleSentenceKeys = { added: PlainTextKey; removed: PlainTextKey; changed: PlainTextKey };

const RULE_SENTENCES: Readonly<Record<"VisibleWhen" | "RequiredWhen" | "OptionFilter", RuleSentenceKeys>> = {
  VisibleWhen: { added: "designer.compare.detail.visibleWhenAdded", removed: "designer.compare.detail.visibleWhenRemoved", changed: "designer.compare.detail.visibleWhenChanged" },
  RequiredWhen: { added: "designer.compare.detail.requiredWhenAdded", removed: "designer.compare.detail.requiredWhenRemoved", changed: "designer.compare.detail.requiredWhenChanged" },
  OptionFilter: { added: "designer.compare.detail.optionFilterAdded", removed: "designer.compare.detail.optionFilterRemoved", changed: "designer.compare.detail.optionFilterChanged" },
};

/** One sentence per changed aspect. */
export function describeDetail(detail: LayoutChangeDetailResponse, text: DesignerPageText = t): string {
  const q = (value: string | null | undefined) => quote(text, value);
  // Phase C14 (R-WEB1-2): a value with a `valueKind` (placement, repeat, upload policy, yes/no, …) is worded from its structured
  // values in the interface language; otherwise the designer's own before/after value is inserted unchanged.
  const before = sideText(detail, "before");
  const after = sideText(detail, "after");
  switch (detail.aspect) {
    case "Position":
      return text("designer.compare.detail.position");
    case "Section":
      return text("designer.compare.detail.section", { before: q(before), after: q(after) });
    case "Required":
      return text(detail.after === "yes" ? "designer.compare.detail.nowRequired" : "designer.compare.detail.noLongerRequired");
    case "ReadOnly":
      return text(detail.after === "yes" ? "designer.compare.detail.nowReadOnly" : "designer.compare.detail.noLongerReadOnly");
    case "ShowInForm":
      return text(detail.after === "yes" ? "designer.compare.detail.nowShown" : "designer.compare.detail.noLongerShown");
    case "ClearWhenHidden":
      return text(detail.after === "yes" ? "designer.compare.detail.nowCleared" : "designer.compare.detail.noLongerCleared");
    case "VisibleWhen":
    case "RequiredWhen":
    case "OptionFilter":
      return ruleSentence(text, RULE_SENTENCES[detail.aspect], detail);
    case "OptionAdded":
      return text("designer.compare.detail.optionAdded", { option: q(detail.subject) });
    case "OptionRemoved":
      return text("designer.compare.detail.optionRemoved", { option: q(detail.subject) });
    case "OptionDeactivated":
      return text("designer.compare.detail.optionDeactivated", { option: q(detail.subject) });
    case "OptionDisabledByOrganization":
      // D9-9b: current organization availability of an option of the compared versions (snapshots are unchanged).
      return text("designer.compare.detail.optionDisabledByOrganization", { option: q(detail.subject) });
    case "OptionReactivated":
      return text("designer.compare.detail.optionReactivated", { option: q(detail.subject) });
    case "OptionOrder":
      return text("designer.compare.detail.optionOrder");
    case "Repeat":
      return detail.after ? text("designer.compare.detail.repeatOn", { limits: after ?? "" }) : text("designer.compare.detail.repeatOff");
    case "RepeatGroup":
      return text("designer.compare.detail.repeatGroup");
    case "Kind":
      return text("designer.compare.detail.kind", { before: q(before), after: q(after) });
    case "Protection":
      return detail.before === null || detail.before === undefined
        ? text("designer.compare.detail.protectionRecorded", { after: q(after) })
        : detail.after === null || detail.after === undefined
          ? text("designer.compare.detail.protectionNotRecorded")
          : text("designer.compare.detail.protectionChanged", { before: q(before), after: q(after) });
    case "UploadPolicy":
      if (detail.before === null || detail.before === undefined || detail.after === null || detail.after === undefined) {
        return detail.after ? text("designer.compare.detail.uploadSet", { after: q(after) }) : text("designer.compare.detail.uploadUnset");
      }
      return text(detail.tightened ? "designer.compare.detail.uploadChangedStricter" : "designer.compare.detail.uploadChanged", { before: q(before), after: q(after) });
    default: {
      const aspect = codeLabel(text, ASPECT_KEYS, detail.aspect);
      return text(detail.tightened ? "designer.compare.detail.changedStricter" : "designer.compare.detail.changed", { aspect, before: q(before), after: q(after) });
    }
  }
}

/** One side of a changed aspect: the structured values worded by the shared catalog when the server sent a value kind, else the raw value. */
function sideText(detail: LayoutChangeDetailResponse, side: "before" | "after"): string | null | undefined {
  const values = side === "before" ? detail.beforeValues : detail.afterValues;
  const worded = detail.valueKind ? comparisonValueText(detail.valueKind, values as Readonly<Record<string, string | number | boolean | null>> | null | undefined) : undefined;
  return worded ?? (side === "before" ? detail.before : detail.after);
}

function ruleSentence(text: DesignerPageText, keys: RuleSentenceKeys, detail: LayoutChangeDetailResponse): string {
  if (detail.before === "none") {
    return text(keys.added);
  }
  if (detail.after === "none") {
    return text(keys.removed);
  }
  return text(keys.changed);
}

export type ChangeGroup = "added" | "removed" | "behaviour" | "presentation";

/** Where a change is listed: additions, removals (values kept), behaviour changes, presentation-only changes. */
export function changeGroup(change: LayoutChangeResponse): ChangeGroup {
  if (change.changeType === "Added") {
    return "added";
  }
  if (change.changeType === "Removed") {
    return "removed";
  }
  return change.significance === "Presentation" ? "presentation" : "behaviour";
}

const GROUP_HEADING_KEYS: Readonly<Record<ChangeGroup, PlainTextKey>> = {
  added: "designer.compare.group.added",
  removed: "designer.compare.group.removed",
  behaviour: "designer.compare.group.behaviour",
  presentation: "designer.compare.group.presentation",
};

const GROUP_EXPLANATION_KEYS: Readonly<Record<ChangeGroup, PlainTextKey>> = {
  added: "designer.compare.explain.added",
  removed: "designer.compare.explain.removed",
  behaviour: "designer.compare.explain.behaviour",
  presentation: "designer.compare.explain.presentation",
};

export function groupHeading(group: ChangeGroup, text: DesignerPageText = t): string {
  return text(GROUP_HEADING_KEYS[group]);
}

export function groupExplanation(group: ChangeGroup, text: DesignerPageText = t): string {
  return text(GROUP_EXPLANATION_KEYS[group]);
}

/** A record whose values are read from the catalog on each access (in the interface language rendered then). */
function textRecord(keys: Readonly<Record<ChangeGroup, PlainTextKey>>): Readonly<Record<ChangeGroup, string>> {
  const record = {} as Record<ChangeGroup, string>;
  for (const group of Object.keys(keys) as ChangeGroup[]) {
    Object.defineProperty(record, group, { enumerable: true, get: () => t(keys[group]) });
  }
  return record;
}

/** Group headings, read in the rendered interface language on access (kept for compatibility; prefer `groupHeading`). */
export const GROUP_HEADINGS: Readonly<Record<ChangeGroup, string>> = textRecord(GROUP_HEADING_KEYS);

/** Group explanations, read in the rendered interface language on access (kept for compatibility; prefer `groupExplanation`). */
export const GROUP_EXPLANATIONS: Readonly<Record<ChangeGroup, string>> = textRecord(GROUP_EXPLANATION_KEYS);

/** The title and explanation of a publish-impact notice, by its stable code; an unknown code is shown as itself. */
export function noticeText(notice: PublishImpactNoticeResponse, text: DesignerPageText = t): { title: string; body: string } {
  const titleKey = `designer.publish.notice.${notice.code}.title`;
  const bodyKey = `designer.publish.notice.${notice.code}.body`;
  if (!has(titleKey) || !has(bodyKey)) {
    return { title: notice.code, body: "" };
  }
  return { title: text(titleKey as PlainTextKey), body: text(bodyKey as PlainTextKey) };
}

type SummaryKey = "designer.compare.summaryAdded" | "designer.compare.summaryRemoved" | "designer.compare.summaryBehaviour" | "designer.compare.summaryPresentation";

export function comparisonSummary(counts: { addedCount: number | string; removedCount: number | string; behaviourChangeCount: number | string; presentationChangeCount: number | string; hasChanges: boolean }, text: DesignerPageText = t): string {
  if (!counts.hasChanges) {
    return text("designer.compare.noDifferences");
  }
  const parts: string[] = [];
  const add = (count: number, key: SummaryKey) => {
    if (count > 0) {
      parts.push(text(key, { count }));
    }
  };
  add(Number(counts.addedCount), "designer.compare.summaryAdded");
  add(Number(counts.removedCount), "designer.compare.summaryRemoved");
  add(Number(counts.behaviourChangeCount), "designer.compare.summaryBehaviour");
  add(Number(counts.presentationChangeCount), "designer.compare.summaryPresentation");
  return parts.length === 0 ? text("designer.compare.titleOnly") : text("designer.compare.summaryList", { list: parts.join(text("designer.compare.summarySeparator")) });
}
