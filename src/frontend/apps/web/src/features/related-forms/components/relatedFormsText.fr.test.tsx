import type { RelationshipDefinitionResponse } from "@enterpriseforms/api-client";
import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, describe, expect, it, vi } from "vitest";

/** Phase C14: a child record list renders in French with the child form's translated name; summary values stay as stored. */

const list = {
  items: [{ formRecordId: "c1", listSortOrder: 1, summaryValues: [{ fieldKey: "street", stringValue: "12 rue Principale" }], recordStatus: "Draft", integrityStatus: "Verified" }],
};

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ related: { list: vi.fn(async () => ({ result: list })), unlink: vi.fn() } }),
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children }: { children: ReactNode }) => <span>{children}</span>,
}));

const { ChildRecordList } = await import("./ChildRecordList");

const relationship = {
  formRelationshipDefinitionId: "rel1",
  parentFormDefinitionId: "p1",
  childFormDefinitionId: "c-form",
  childFormDefinitionName: "Address",
  relationshipDefinitionKey: "addresses",
  relationshipDisplayName: "Addresses",
  minimumChildCount: 0,
  maximumChildCount: 5,
  lifecycleStatus: "Active",
  childFormNameSourceLanguage: "en",
  childFormNameTranslations: { fr: { formDefinitionName: "Adresse", formDefinitionDescription: null } },
} as RelationshipDefinitionResponse;

afterEach(() => resetLanguageSource());

describe("child record list in French", () => {
  it("renders the interface and the child form name in French, statuses by code and values as stored", async () => {
    setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <ChildRecordList parentFormRecordId="p-rec" relationship={relationship} label="Adresses connues" labelAttributes={{ lang: "fr", dir: "ltr" }} canEdit summaryFieldKeys={[]} />
      </QueryClientProvider>,
    );
    expect(await screen.findByText("12 rue Principale")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Ajouter : Adresse" })).toBeInTheDocument();
    for (const name of screen.getAllByText("Adresse", { selector: "bdi" })) expect(name).toHaveAttribute("lang", "fr");
    expect(screen.getByText("Brouillon")).toBeInTheDocument();
    expect(screen.getByText("Vérifiée")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Actualiser" })).toBeInTheDocument();
  });
});
