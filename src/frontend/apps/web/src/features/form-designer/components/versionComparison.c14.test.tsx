import type { FormVersionResponse, LayoutComparisonResponse } from "@enterpriseforms/api-client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import type { ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";

/**
 * Phase C14 AC-C14-09 (client part) for the version comparison page (PG-039, D9-9a): the page renders the server's semantic
 * comparison as given. The translation changes shown are exactly those of the comparison — each translated text in the language the
 * comparison states (`languageCode`), bidi-isolated — and nothing is added: no other language, no other element's translation, no
 * count other than the server's counts, no `sourceDigest`, and no read of the draft, the versions' layouts or translation maps (the
 * comparison is the only request).
 */

const GIVEN = "0199a2b3-c4d5-7e6f-8123-456789abc201";
const STATUS = "0199a2b3-c4d5-7e6f-8123-456789abc202";

const detail = (aspect: string, extra: Partial<{ significance: string; before: string | null; after: string | null; subject: string | null; languageCode: string | null }> = {}) => ({ aspect, significance: "Presentation", before: null, after: null, subject: null, tightened: false, ...extra });

/** The server's comparison of v1 → v2 for this caller: one translation added in French, one option-label translation changed in Arabic. */
const comparison: LayoutComparisonResponse = {
  addedCount: 0,
  removedCount: 0,
  behaviourChangeCount: 0,
  presentationChangeCount: 2,
  hasChanges: true,
  changes: [
    { target: "Field", elementId: GIVEN, changeType: "Modified", significance: "Presentation", label: "Given name", sectionTitle: "Identity", labelMissing: false, details: [detail("LabelTranslation", { languageCode: "fr", after: "Prénom" })] },
    { target: "Field", elementId: STATUS, changeType: "Modified", significance: "Presentation", label: "Case status", sectionTitle: "Identity", labelMissing: false, details: [detail("OptionLabelTranslation", { languageCode: "ar", subject: "Open", before: "مفتوح", after: "مفتوحة" })] },
  ],
};

const calls: string[] = [];
const compareVersions = vi.fn(async () => ({ result: { formDefinitionId: "form", from: { kind: "Version" }, to: { kind: "Version" }, comparison } }));
const api = new Proxy({} as Record<string, unknown>, {
  get(_target, namespace: string) {
    return new Proxy(
      {},
      {
        get(_inner, method: string) {
          calls.push(`${namespace}.${method}`);
          if (namespace === "forms" && method === "compareVersions") {
            return compareVersions;
          }
          return () => Promise.reject(new Error("not part of this test"));
        },
      },
    );
  },
});

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
}));
vi.mock("@tanstack/react-router", () => ({ Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={to}>{children}</a> }));

const { VersionComparePanel } = await import("./VersionComparePanel");
const { comparisonSummary } = await import("./comparisonText");

const version = (n: number) => ({ formVersionId: `v${n}`, versionNumber: n }) as unknown as FormVersionResponse;

beforeEach(() => {
  calls.length = 0;
  compareVersions.mockClear();
});

describe("version comparison page shows only the server's comparison (AC-C14-09)", () => {
  it("shows exactly the comparison's translation changes, each in its stated language, and the server's counts", async () => {
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const { container } = render(
      <QueryClientProvider client={client}>
        <VersionComparePanel formDefinitionId="form" versions={[version(1), version(2)]} draftRevision={null} />
      </QueryClientProvider>,
    );
    const view = await screen.findByText(comparisonSummary(comparison));
    const root = view.closest("[data-layout-comparison]") as HTMLElement;
    expect(root).not.toBeNull();

    // The translated texts are exactly the comparison's before/after values, each marked with the language the comparison states.
    const quoted = [...root.querySelectorAll("q")].map((element) => [element.textContent, element.getAttribute("lang"), element.getAttribute("dir")]);
    expect(quoted).toEqual([
      ["Prénom", "fr", "ltr"],
      ["مفتوح", "ar", "rtl"],
      ["مفتوحة", "ar", "rtl"],
    ]);

    // Languages: only those the comparison names (plus the interface language for interface text).
    const languages = new Set([...root.querySelectorAll("[lang]")].map((element) => element.getAttribute("lang")));
    expect([...languages].filter((lang) => lang !== "en").sort()).toEqual(["ar", "fr"]);
    for (const name of ["Deutsch", "Español", "Italiano", "Português", "Русский", "हिन्दी", "简体中文"]) {
      expect(root.textContent, `no language the comparison does not name (${name})`).not.toContain(name);
    }

    // Elements: exactly the two the comparison lists, by the labels it gives; counts are the server's.
    expect([...root.querySelectorAll("li > div > span.break-words")].map((element) => element.textContent)).toEqual(["Given name", "Case status"]);
    expect(root.textContent).toContain(comparisonSummary(comparison));
    expect(container.innerHTML).not.toMatch(/sourceDigest|[0-9a-f]{64}/);

    // The comparison is the only thing read: no draft, layout, translation map or version detail.
    expect(compareVersions).toHaveBeenCalledWith("form", "v1", "v2", expect.anything());
    expect(calls.filter((call) => call !== "forms.compareVersions")).toEqual([]);
  });
});
