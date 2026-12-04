import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import type { ReactNode } from "react";
import { describe, expect, it, vi } from "vitest";

let projection: { relationships: Array<{ formRelationshipDefinitionId: string; relationshipDisplayName: string }>; permissions: { canEdit: boolean }; lifecycle?: { contentEditable: boolean } };
const listProps = vi.fn();
const api = { records: { projection: vi.fn(async () => ({ result: projection })) } };

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({ ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()), useApi: () => api }));
vi.mock("@tanstack/react-router", () => ({
  Link: ({ children }: { children: ReactNode }) => <span>{children}</span>,
  useParams: () => ({ formRecordId: "r1", formRelationshipDefinitionId: "rel1" }),
}));
vi.mock("../components/ChildRecordList", () => ({ ChildRecordList: (props: unknown) => (listProps(props), <p>list</p>) }));

const { RelatedCollectionPage } = await import("./RelatedCollectionPage");
const renderPage = () => render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><RelatedCollectionPage /></QueryClientProvider>);

describe("PG-018 related collection page", () => {
  it("reuses the child list with paging and the parent's edit permission", async () => {
    projection = { relationships: [{ formRelationshipDefinitionId: "rel1", relationshipDisplayName: "Addresses" }], permissions: { canEdit: true }, lifecycle: { contentEditable: false } };
    renderPage();
    expect(await screen.findByText("list")).toBeInTheDocument();
    // A locked (submitted) record cannot be edited even by its editor.
    expect(listProps).toHaveBeenCalledWith(expect.objectContaining({ pageSize: 25, canEdit: false, parentFormRecordId: "r1" }));
  });

  it("says the list is unavailable when the projection has no such relationship", async () => {
    projection = { relationships: [], permissions: { canEdit: true } };
    renderPage();
    expect(await screen.findByText("This list is not available to you on this record.")).toBeInTheDocument();
  });
});
