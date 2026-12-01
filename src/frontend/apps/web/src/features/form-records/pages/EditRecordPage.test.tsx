import { OperationError } from "@enterpriseforms/app-runtime";
import type { RecordProjectionResponse } from "@enterpriseforms/api-client";
import { emptyLayout } from "@enterpriseforms/form-renderer";
import { QueryClient, QueryClientProvider, useQuery } from "@tanstack/react-query";
import { act, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";

/**
 * C12-VF1 F2: after the editor learns that someone else saved a newer revision (a 409 on save, then "Review and reapply my changes"),
 * the record overview must show that authoritative revision when the user goes back to it, not the older one it had cached. The
 * editor's unsaved changes and its If-Match base revision must be untouched by that refresh, and nothing may poll.
 */

const RECORD = "0199a2b3-c4d5-7e6f-8123-456789abc201";
const SUBJECT = "0199a2b3-c4d5-7e6f-8123-456789abc202";
const VERSION = "0199a2b3-c4d5-7e6f-8123-456789abc203";
const overviewKey = ["records", "projection", RECORD] as const;
const editKey = ["records", "projection", RECORD, "edit"] as const;

const layout = { ...emptyLayout("Case"), sections: [{ sectionKey: "main", title: "Case", gridColumns: 4 as const, elements: [{ kind: "field" as const, fieldDefinitionId: SUBJECT, control: "text" as const, label: "Subject", required: false, layout: { columnSpan: 4 as const, startOnNewRow: false } }] }] };

function projectionAt(revision: number, subject: string): RecordProjectionResponse {
  return {
    formDefinitionName: "Case",
    versionBehavior: "Latest",
    createdFormVersionNumber: 1,
    layoutVersion: { formVersionId: VERSION, versionNumber: 1, layoutJson: JSON.stringify(layout) },
    fields: [{ fieldDefinitionId: SUBJECT, fieldKey: "subject_line", fieldDisplayName: "Subject", fieldDataType: "String", fieldProtectionMode: "Standard", groupDefinitionId: null, options: [] }],
    record: { formRecordId: RECORD, contentRevision: revision, values: [{ fieldKey: "subject_line", stringValue: subject, formRecordGroupId: null }], groups: [] },
    permissions: { isCompleteProjection: true, canEdit: true },
    lifecycle: { status: "Draft", contentEditable: true },
  } as unknown as RecordProjectionResponse;
}

/** What the server holds now; another person's save moves it on. */
let server = projectionAt(3, "Mine");
const api = {
  records: {
    // Called as (formRecordId, signal, purpose); the purpose ("edit" for the editor) is read from the recorded calls.
    projection: vi.fn<(formRecordId: string, signal?: AbortSignal, purpose?: string) => Promise<{ result: RecordProjectionResponse }>>(async () => ({ result: server })),
    update: vi.fn(async (): Promise<never> => {
      throw new OperationError({ type: "failed", operationId: "op", status: 409, errorCode: "CONTENT_REVISION_CONFLICT", retryable: false, problem: { title: "Someone else saved", detail: "stale revision" } });
    }),
  },
};

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
}));
vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={to}>{children}</a>,
  useBlocker: () => ({ status: "idle" }),
  useNavigate: () => vi.fn(),
  useParams: () => ({ formRecordId: RECORD }),
  useSearch: () => ({}),
}));

const { EditRecordPage } = await import("./EditRecordPage");

/** The record overview's read (RecordPage uses this exact key and read), reduced to what F2 is about. */
function Overview() {
  const projection = useQuery({ queryKey: overviewKey, queryFn: () => api.records.projection(RECORD).then((r) => r.result) });
  if (!projection.data) {
    return <p>Loading overview</p>;
  }
  const subject = projection.data.record.values.find((value) => value.fieldKey === "subject_line")?.stringValue;
  return <p>{`Overview revision ${String(projection.data.record.contentRevision)}: ${subject ?? ""}`}</p>;
}

/** The application's own read defaults (App.tsx): a 15 s staleTime and no refetch on focus, so a cached overview is reused on return. */
const newClient = () => new QueryClient({ defaultOptions: { queries: { retry: false, refetchOnWindowFocus: false, staleTime: 15_000 }, mutations: { retry: false } } });

const viewReads = () => api.records.projection.mock.calls.filter((call) => call[2] !== "edit").length;

beforeEach(() => {
  vi.clearAllMocks();
  server = projectionAt(3, "Mine");
});

describe("C12-VF1 F2: the overview after the editor learned a newer revision", () => {
  it("reproduces the cause: a freshly cached overview is shown again as it was, with no new read", async () => {
    const client = newClient();
    client.setQueryData(overviewKey, projectionAt(3, "Mine"));
    server = projectionAt(4, "Theirs"); // someone else saved; nobody told the cache
    render(
      <QueryClientProvider client={client}>
        <Overview />
      </QueryClientProvider>,
    );
    expect(screen.getByText("Overview revision 3: Mine")).toBeInTheDocument();
    await act(async () => undefined);
    expect(viewReads()).toBe(0); // within staleTime and refetchOnWindowFocus off: it would stay at revision 3 until a manual refresh
  });

  it("refreshes the overview once the editor learns of the newer revision, without touching the editor's unsaved changes", async () => {
    const user = userEvent.setup();
    const client = newClient();
    // The user saw revision 3 on the overview a moment ago, then opened the editor.
    client.setQueryData(overviewKey, projectionAt(3, "Mine"));
    const page = render(
      <QueryClientProvider client={client}>
        <EditRecordPage />
      </QueryClientProvider>,
    );
    const subject = await screen.findByLabelText(/^Subject/);
    expect(subject).toHaveValue("Mine");
    expect(screen.getByText("Editing content revision 3 with layout v1.")).toBeInTheDocument();

    // Someone else saves revision 4 while this person types their own change.
    server = projectionAt(4, "Theirs");
    await user.clear(subject);
    await user.type(subject, "Mine again");
    const editReadsBefore = api.records.projection.mock.calls.length;
    await user.click(screen.getByRole("button", { name: "Save changes" }));
    expect(await screen.findByText("Someone else saved this record while you were editing")).toBeInTheDocument();
    // The save was checked against revision 3 (If-Match), never against anything fetched later.
    expect(api.records.update).toHaveBeenCalledWith(RECORD, expect.objectContaining({ expectedContentRevision: 3 }));

    // The 409 tells the application the saved record has moved on: the overview is marked stale, the editor's own read is not.
    await waitFor(() => expect(client.getQueryState(overviewKey)?.isInvalidated).toBe(true));
    expect(client.getQueryState(editKey)?.isInvalidated).toBe(false);
    expect(api.records.projection.mock.calls.length).toBe(editReadsBefore); // nothing was fetched underneath the editor
    expect(screen.getByLabelText(/^Subject/)).toHaveValue("Mine again"); // the unsaved change is kept

    // Something read the overview again before the reload (it was fresh again); reloading still marks it stale.
    client.setQueryData(overviewKey, projectionAt(3, "Mine"));
    expect(client.getQueryState(overviewKey)?.isInvalidated).toBe(false);
    await user.click(screen.getByRole("button", { name: "Review and reapply my changes" }));
    // C14: the stored value is its own element (language unknown, bidi-isolated) inside the sentence.
    expect(await screen.findByText((_, element) => element?.tagName === "P" && element.textContent === "Their saved value: Theirs")).toBeInTheDocument();
    expect(screen.getByText("Theirs", { selector: "bdi" })).toHaveAttribute("lang", "");
    expect(screen.getByLabelText(/^Subject/)).toHaveValue("Mine again"); // reapplied, not replaced, until the user chooses
    expect(client.getQueryState(overviewKey)?.isInvalidated).toBe(true);
    await user.click(screen.getByRole("button", { name: "Use their value" }));
    expect(screen.getByLabelText(/^Subject/)).toHaveValue("Theirs");

    // Back to the overview (Cancel): it reads the record again and shows the authoritative revision, not the cached one.
    page.unmount();
    render(
      <QueryClientProvider client={client}>
        <Overview />
      </QueryClientProvider>,
    );
    expect(await screen.findByText("Overview revision 4: Theirs")).toBeInTheDocument();
    expect(viewReads()).toBe(1); // exactly one read on return: no polling
  });

  it("marks the record's activity stale with the overview on a conflict (review m3)", async () => {
    const user = userEvent.setup();
    const client = newClient();
    client.setQueryData(overviewKey, projectionAt(3, "Mine"));
    client.setQueryData(["audit", "record", RECORD], { events: [] });
    render(
      <QueryClientProvider client={client}>
        <EditRecordPage />
      </QueryClientProvider>,
    );
    const subject = await screen.findByLabelText(/^Subject/);
    await user.type(subject, "!");
    await user.click(screen.getByRole("button", { name: "Save changes" }));
    expect(await screen.findByText("Someone else saved this record while you were editing")).toBeInTheDocument();
    await waitFor(() => expect(client.getQueryState(["audit", "record", RECORD])?.isInvalidated).toBe(true));
  });

  it("marks the overview stale when the editor's own load is already newer, and drops its projection when it closes (review m1, m2)", async () => {
    const client = newClient();
    client.setQueryData(overviewKey, projectionAt(3, "Mine"));
    server = projectionAt(4, "Theirs"); // saved by someone else after the overview was read
    const page = render(
      <QueryClientProvider client={client}>
        <EditRecordPage />
      </QueryClientProvider>,
    );
    expect(await screen.findByText("Editing content revision 4 with layout v1.")).toBeInTheDocument();
    await waitFor(() => expect(client.getQueryState(overviewKey)?.isInvalidated).toBe(true));
    expect(client.getQueryState(editKey)?.isInvalidated).toBe(false);

    page.unmount();
    // A later visit starts from a fresh read, never from the cached base of this one.
    expect(client.getQueryState(editKey)).toBeUndefined();
  });
});
