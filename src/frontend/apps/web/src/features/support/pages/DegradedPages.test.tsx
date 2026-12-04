import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { render, screen } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={to}>{children}</a>,
  useRouter: () => ({ history: { back: vi.fn() } }),
  useSearch: () => ({}),
}));

const { ConflictPage, UnavailablePage } = await import("./DegradedPages");

afterEach(() => resetLanguageSource());

describe("PG-062 service unavailable", () => {
  it("shows the code and identifier without any internal detail", () => {
    render(<UnavailablePage search={{ code: "RECORD_QUARANTINED", correlation: "abc-123" }} />);
    expect(screen.getByText("This item is protected while it is being checked")).toBeInTheDocument();
    expect(screen.getByText("Code RECORD_QUARANTINED")).toBeInTheDocument();
    expect(screen.getByText("Identifier abc-123")).toBeInTheDocument();
  });

  it("renders in French and states plainly when no reference was supplied", () => {
    setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
    render(<UnavailablePage search={{}} />);
    expect(screen.getByText("Cette partie du service est temporairement indisponible")).toBeInTheDocument();
    expect(screen.getByText("Aucune référence n'a été fournie.")).toBeInTheDocument();
  });
});

describe("PG-063 concurrent edit conflict", () => {
  it("offers to reload or reopen the editor for the record", () => {
    render(<ConflictPage search={{ record: "0199a2b3-c4d5-7e6f-8123-456789abcdef" }} />);
    expect(screen.getByText("Your changes were not saved")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Reload the record" })).toHaveAttribute("href", "/app/records/$formRecordId");
    expect(screen.getByRole("link", { name: "Open the editor" })).toBeInTheDocument();
  });

  it("falls back to the records list when no record was named", () => {
    render(<ConflictPage search={{}} />);
    expect(screen.getByRole("link", { name: "Go to my records" })).toBeInTheDocument();
  });
});
