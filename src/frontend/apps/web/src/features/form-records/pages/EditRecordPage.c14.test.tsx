import type { RecordProjectionResponse } from "@enterpriseforms/api-client";
import type { FormLayout } from "@enterpriseforms/form-renderer";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";

/**
 * C14 phase 3 (M1/M2): validation messages in the record editor's problem summary — outside the form region — carry the form
 * display language themselves, are worded again when the viewer switches language (never stale), and stored values carry no
 * form language (`lang=""`).
 */

const RECORD = "0199a2b3-c4d5-7e6f-8123-456789abc301";
const NAME = "0199a2b3-c4d5-7e6f-8123-456789abc302";
const VERSION = "0199a2b3-c4d5-7e6f-8123-456789abc303";

const layout: FormLayout = {
  layoutSchemaVersion: 3,
  sourceLanguage: "en",
  title: "Case",
  sections: [{ sectionKey: "main", title: "Case", gridColumns: 4, elements: [{ kind: "field", fieldDefinitionId: NAME, control: "text", label: "Name", required: true, layout: { columnSpan: 4, startOnNewRow: false }, translations: { ar: { label: { text: "الاسم" } }, fr: { label: { text: "Nom" } } } }] }],
};

function projection(value: string): RecordProjectionResponse {
  return {
    formDefinitionName: "Case",
    versionBehavior: "Latest",
    createdFormVersionNumber: 1,
    layoutVersion: { formVersionId: VERSION, versionNumber: 1, layoutJson: JSON.stringify(layout) },
    fields: [{ fieldDefinitionId: NAME, fieldKey: "person_name", fieldDisplayName: "Name", fieldDataType: "String", fieldProtectionMode: "Standard", groupDefinitionId: null, options: [] }],
    record: { formRecordId: RECORD, contentRevision: 2, values: value ? [{ fieldKey: "person_name", stringValue: value, formRecordGroupId: null }] : [], groups: [] },
    permissions: { isCompleteProjection: true, canEdit: true },
    lifecycle: { status: "Draft", contentEditable: true },
  } as unknown as RecordProjectionResponse;
}

let current = projection("Ada");
let search: { formLang?: string } = { formLang: "ar" };
const api = { records: { projection: vi.fn(async () => ({ result: current })), update: vi.fn() } };

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
}));
vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={to}>{children}</a>,
  useBlocker: () => ({ status: "idle" }),
  useNavigate: () => vi.fn(),
  useParams: () => ({ formRecordId: RECORD }),
  useSearch: () => search,
}));

const { EditRecordPage } = await import("./EditRecordPage");

function page(client: QueryClient) {
  return (
    <QueryClientProvider client={client}>
      <EditRecordPage />
    </QueryClientProvider>
  );
}

beforeEach(() => {
  vi.clearAllMocks();
  current = projection("Ada");
  search = { formLang: "ar" };
});

describe("record editor language marking (C14 phase 3)", () => {
  it("marks a validation message in the summary with the form language and re-words it after a language switch", async () => {
    const user = userEvent.setup();
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const view = render(page(client));
    const input = await screen.findByLabelText(/الاسم/);
    // A stored value is not in the form language: language unknown.
    expect(input).toHaveAttribute("lang", "");
    expect(input).toHaveAttribute("dir", "auto");
    await user.clear(input);
    await user.click(screen.getByRole("button", { name: "Save changes" }));
    const summaryEntry = await screen.findByRole("button", { name: "الحقل «الاسم» مطلوب" });
    const marked = summaryEntry.querySelector("[lang]")!;
    expect(marked).toHaveAttribute("lang", "ar");
    expect(marked).toHaveAttribute("dir", "rtl");

    // The viewer switches the form display language: the message is produced again in French, nothing Arabic is left.
    search = { formLang: "fr" };
    view.rerender(page(client));
    const french = await screen.findByRole("button", { name: "Nom est obligatoire" });
    expect(french.querySelector("[lang]")).toHaveAttribute("lang", "fr");
    expect(screen.queryByText("الحقل «الاسم» مطلوب")).toBeNull();
  });
});
