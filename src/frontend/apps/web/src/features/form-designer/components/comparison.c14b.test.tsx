import type { LayoutChangeDetailResponse, LayoutComparisonResponse, PublishImpactNoticeResponse } from "@enterpriseforms/api-client";
import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { describeDetail, noticeText } from "./comparisonText";
import { LayoutComparisonView } from "./LayoutComparisonView";

/**
 * D9-9b (WP-0 §3.9, AC-C14b-16): comparisons annotate the CURRENT organization availability of the compared versions' options
 * (aspect OptionDisabledByOrganization, change type Annotated) and publish impact names organization-disabled options, unavailable
 * defaults and required fields without an available option. The client renders exactly what the server sent (partial readers
 * receive no annotation outside their projection).
 */

afterEach(() => resetLanguageSource());

const detail = { aspect: "OptionDisabledByOrganization", significance: "Behaviour", before: null, after: null, subject: "Quebec", tightened: false, valueKind: "AVAILABILITY" } as unknown as LayoutChangeDetailResponse;
const notice = (code: string) => ({ code, severity: "Attention", elementLabels: ["Province"] }) as unknown as PublishImpactNoticeResponse;

describe("D9-9b comparison and publish-impact annotations", () => {
  it("words the aspect and the three notices in English and Canadian French", () => {
    expect(describeDetail(detail)).toMatch(/Quebec.*currently disabled by the organization/);
    expect(noticeText(notice("OPTIONS_DISABLED_BY_ORGANIZATION")).title).toBe("Options disabled by the organization");
    expect(noticeText(notice("DEFAULT_OPTION_UNAVAILABLE")).title).toBe("Default options not available");
    expect(noticeText(notice("REQUIRED_WITHOUT_AVAILABLE_OPTION")).title).toBe("Required fields without an available option");
    setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
    expect(describeDetail(detail)).toMatch(/Quebec.*actuellement désactivée par l'organisation/);
    expect(noticeText(notice("OPTIONS_DISABLED_BY_ORGANIZATION")).title).toBe("Options désactivées par l'organisation");
  });

  it("renders an Annotated (unchanged) element with its availability annotation", () => {
    const comparison = {
      addedCount: 0,
      removedCount: 0,
      behaviourChangeCount: 1,
      presentationChangeCount: 0,
      hasChanges: true,
      changes: [{ target: "Field", elementId: "0199a2b3-c4d5-7e6f-8123-456789abc211", changeType: "Annotated", significance: "Behaviour", label: "Province", sectionTitle: "Address", labelMissing: false, details: [detail] }],
    } as unknown as LayoutComparisonResponse;
    render(<LayoutComparisonView comparison={comparison} />);
    expect(screen.getByText("Current organization availability")).toBeInTheDocument();
    expect(screen.getByText(/Quebec.*currently disabled by the organization/)).toBeInTheDocument();
  });
});
