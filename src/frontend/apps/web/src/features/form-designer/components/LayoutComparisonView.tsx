import type { LayoutChangeResponse, LayoutComparisonResponse } from "@enterpriseforms/api-client";
import { Badge } from "@enterpriseforms/ui";
import { translationDetail } from "../translations/translationAspects";
import { useText } from "../i18n";
import { changeGroup, comparisonSummary, describeDetail, groupExplanation, groupHeading, targetName, type ChangeGroup } from "./comparisonText";

const ORDER: ChangeGroup[] = ["added", "removed", "behaviour", "presentation"];

/**
 * Phase C9 M2 (WP-3/WP-5): an accessible rendering of a semantic layout comparison. Changes are grouped as additions,
 * removals (stored values kept), behaviour changes and presentation-only changes; presentation-only changes are collapsed
 * under a disclosure so they are never presented as destructive. Text labels carry the meaning (never colour alone).
 */
export function LayoutComparisonView({ comparison, headingLevel = 3, fromLabel, toLabel }: { comparison: LayoutComparisonResponse; headingLevel?: 3 | 4; fromLabel?: string; toLabel?: string }) {
  const t = useText();
  const Heading = headingLevel === 3 ? "h3" : "h4";
  const groups = new Map<ChangeGroup, LayoutChangeResponse[]>(ORDER.map((group) => [group, []]));
  for (const change of comparison.changes) {
    groups.get(changeGroup(change))!.push(change);
  }
  return (
    <div className="flex flex-col gap-4" data-layout-comparison>
      <p className="m-0 text-sm" aria-live="polite">
        {fromLabel && toLabel ? (
          <>
            <span className="font-medium">{t("designer.compare.fromTo", { from: fromLabel, to: toLabel })}</span>{" "}
          </>
        ) : null}
        {comparisonSummary(comparison, t)}
      </p>
      {ORDER.map((group) => {
        const items = groups.get(group)!;
        if (items.length === 0) {
          return null;
        }
        const list = (
          <ul className="m-0 flex list-none flex-col gap-3 p-0" aria-label={groupHeading(group, t)}>
            {items.map((change) => (
              <ChangeItem key={`${change.target}:${change.elementId}:${change.changeType}`} change={change} />
            ))}
          </ul>
        );
        return (
          <section key={group} className="flex flex-col gap-2" aria-label={groupHeading(group, t)}>
            {group === "presentation" ? (
              <details>
                <summary className="cursor-pointer">
                  <Heading className="m-0 inline text-base font-semibold">
                    {t("designer.compare.groupCount", { heading: groupHeading(group, t), count: items.length })}
                  </Heading>
                </summary>
                <p className="mb-2 mt-1 text-sm text-muted">{groupExplanation(group, t)}</p>
                {list}
              </details>
            ) : (
              <>
                <Heading className="m-0 text-base font-semibold">
                  {t("designer.compare.groupCount", { heading: groupHeading(group, t), count: items.length })}
                </Heading>
                <p className="m-0 text-sm text-muted">{groupExplanation(group, t)}</p>
                {list}
              </>
            )}
          </section>
        );
      })}
    </div>
  );
}

function ChangeItem({ change }: { change: LayoutChangeResponse }) {
  const t = useText();
  return (
    <li className="rounded-control border border-line p-3">
      <div className="flex flex-wrap items-center gap-2">
        <span className="break-words font-medium">{change.label}</span>
        <Badge tone="neutral">{targetName(change.target, t)}</Badge>
        {change.changeType === "Moved" ? <Badge tone="neutral">{t("designer.compare.moved")}</Badge> : null}
        {change.changeType === "Annotated" ? <Badge tone="warning">{t("designer.compare.annotated")}</Badge> : null}
        {change.sectionTitle && change.target !== "Section" ? <span className="text-sm text-muted">{t("designer.compare.inSection", { section: change.sectionTitle })}</span> : null}
      </div>
      {change.details.length > 0 ? (
        <ul className="mb-0 mt-2 flex list-disc flex-col gap-1 pl-5 text-sm">
          {change.details.map((detail, index) => (
            <li key={`${detail.aspect}:${detail.subject ?? ""}:${detail.languageCode ?? ""}:${index}`}>{translationDetail(detail) ?? describeDetail(detail, t)}</li>
          ))}
        </ul>
      ) : null}
    </li>
  );
}
