import { fireEvent, render, screen, within } from "@testing-library/react";
import { setLanguageSource, resetLanguageSource } from "@enterpriseforms/i18n";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { ReactNode } from "react";

let currentSearch: { article?: string; release?: string } = {};
const navigate = vi.fn();
const setLanguage = (next: string) => {
  setLanguageSource({ getLanguage: () => next, subscribe: () => () => undefined });
};

let sessionStatus = "anonymous";
vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({ ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()), useSession: () => ({ status: sessionStatus }) }));
vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, className, id, search, to }: { children: ReactNode; className?: string; id?: string; search?: { article?: string }; to: string }) => (
    <a id={id} className={className} href={`${to}${search?.article ? `?article=${search.article}` : ""}`}>
      {children}
    </a>
  ),
  useSearch: () => currentSearch,
  useNavigate: () => navigate,
}));

const { HelpPage, PublicHelpPage } = await import("./HelpPages");

describe("Help Centre pages (C18)", () => {
  beforeEach(() => {
    currentSearch = {};
    setLanguage("en");
    navigate.mockReset();
    sessionStatus = "anonymous";
  });

  afterEach(() => resetLanguageSource());

  it("lists every area as a labelled section with headings and a labelled search", () => {
    render(<HelpPage />);
    expect(screen.getByRole("heading", { level: 1, name: "Help Centre" })).toBeTruthy();
    expect(screen.getByRole("navigation", { name: "Help contents by area" })).toBeTruthy();
    expect(screen.getByLabelText("Search the help articles")).toBeTruthy();
    expect(screen.getAllByRole("heading", { level: 2 }).length).toBeGreaterThanOrEqual(9);
    expect(screen.getByRole("link", { name: "Share a record, in whole or in part" })).toBeTruthy();
  });

  it("searches as you type and announces the count; an unmatched search says so", () => {
    render(<HelpPage />);
    const box = screen.getByLabelText("Search the help articles");
    fireEvent.change(box, { target: { value: "passphrase" } });
    expect(screen.getByText(/articles? found/)).toBeTruthy();
    fireEvent.change(box, { target: { value: "zzzzqq" } });
    expect(screen.getByText(/No article matches/)).toBeTruthy();
  });

  it("opens an article with its release stamp, all sections in order, and moves focus to its heading", () => {
    currentSearch = { article: "share-record" };
    render(<HelpPage />);
    const heading = screen.getByRole("heading", { level: 2, name: "Share a record, in whole or in part" });
    expect(document.activeElement).toBe(heading);
    expect(screen.getByText(/Describes release 2026\.12/)).toBeTruthy();
    const sections = screen.getAllByRole("heading", { level: 3 }).map((node) => node.textContent);
    expect(sections).toEqual(["Purpose", "What you need first", "What it depends on and affects", "Steps", "What happens", "Which option should I choose", "What the system will refuse, and why"]);
    fireEvent.click(screen.getByRole("button", { name: "Back to the contents" }));
    expect(navigate).toHaveBeenCalled();
  });

  it("an unknown article id shows a notice and the contents, not a blank page", () => {
    currentSearch = { article: "does-not-exist" };
    render(<HelpPage />);
    expect(screen.getByText(/not in this release's help/)).toBeTruthy();
    expect(screen.getByRole("navigation", { name: "Help contents by area" })).toBeTruthy();
  });

  it("renders in French with French section names and French search", () => {
    setLanguage("fr");
    currentSearch = { article: "share-record" };
    render(<HelpPage />);
    expect(screen.getByRole("heading", { level: 2, name: "Partager une fiche, en tout ou en partie" })).toBeTruthy();
    expect(screen.getByRole("heading", { level: 3, name: "Étapes" })).toBeTruthy();
  });

  it("the support report holds no record data and the keyboard table is accessible", () => {
    render(<HelpPage />);
    expect(screen.getByRole("table", { name: "Keyboard shortcuts" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Prepare the report" }));
    const report = (screen.getByLabelText("Support report") as HTMLTextAreaElement).value;
    expect(report).toContain("Release: 2026.12");
    expect(report.split("\n")).toHaveLength(5);
    expect(report).not.toMatch(/Page|app\/records/);
    expect(screen.getByRole("button", { name: "Copy the report" })).toBeTruthy();
  });

  it("back to the contents puts the focus on the closed article's link", () => {
    currentSearch = { article: "share-record" };
    const view = render(<HelpPage />);
    fireEvent.click(screen.getByRole("button", { name: "Back to the contents" }));
    currentSearch = {};
    view.rerender(<HelpPage />);
    expect(document.activeElement).toBe(document.getElementById("help-link-share-record"));
  });

  it("a signed-in reader of the public page is not offered a sign-in link", () => {
    sessionStatus = "authenticated";
    render(<PublicHelpPage />);
    expect(screen.queryByRole("link", { name: "Back to sign-in" })).toBeNull();
  });

  it("the public page serves the same articles without the support sections and offers a way back to sign-in", () => {
    render(<PublicHelpPage />);
    expect(screen.getByRole("link", { name: "Back to sign-in" }).getAttribute("href")).toBe("/login");
    const h1 = screen.getByRole("heading", { level: 1 });
    expect(h1.compareDocumentPosition(screen.getByText(/general guides/)) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Prepare the report" })).toBeNull();
    const nav = screen.getByRole("navigation", { name: "Help contents by area" });
    expect(within(nav).getAllByRole("link").length).toBeGreaterThanOrEqual(20);
  });
});
