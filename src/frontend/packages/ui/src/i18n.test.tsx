import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { Pager } from "./Collections";
import { RequiredMarker } from "./Field";
import { FormattingPreview } from "./FormattingPreview";
import { FALLBACK_SETTINGS } from "./formatting";
import { PresenceIndicator } from "./PresenceIndicator";
import { LoadingBlock, StatusMessage } from "./Surfaces";

/** Phase C14: the shared controls render their own text from the shared catalog in the rendered interface language. */
const french = () => setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });

afterEach(() => resetLanguageSource());

describe("packages/ui interface text", () => {
  it("renders English by default and French when the interface is French", () => {
    const { unmount } = render(<StatusMessage tone="warning" title="T" />);
    expect(screen.getByText("(Warning)")).toBeInTheDocument();
    unmount();
    french();
    render(
      <>
        <StatusMessage tone="danger" />
        <LoadingBlock />
        <RequiredMarker />
        <PresenceIndicator state="Unknown" />
        <Pager pageStart={1} itemCount={2} totalCount={12} pageSize={2} hasPrevious={false} hasNext onPrevious={() => undefined} onNext={() => undefined} label="Pages" />
      </>,
    );
    expect(screen.getByText("Erreur")).toBeInTheDocument();
    expect(screen.getByText("Chargement…")).toBeInTheDocument();
    expect(screen.getByText("(obligatoire)")).toBeInTheDocument();
    expect(screen.getByText("Présence inconnue")).toBeInTheDocument();
    expect(screen.getByText("1 à 2 sur 12 résultats")).toBeInTheDocument();
    expect(screen.getByText("Page 1 sur 6")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Suivant" })).toBeEnabled();
  });

  it("shows the preview language by its native name with its own lang and dir (AC-C14-26)", () => {
    french();
    render(<FormattingPreview settings={{ ...FALLBACK_SETTINGS, language: "ar" }} />);
    const language = screen.getByTestId("preview-language");
    expect(language).toHaveTextContent("العربية");
    expect(language).toHaveAttribute("lang", "ar");
    expect(language).toHaveAttribute("dir", "rtl");
    expect(screen.getByText("Langue")).toBeInTheDocument();
  });
});

describe("Pager summary (R-CONSOLE-1)", () => {
  it("lets the caller render the whole position text from its own catalog", () => {
    french();
    render(<Pager pageStart={11} itemCount={5} totalCount={15} pageSize={10} hasPrevious hasNext={false} onPrevious={() => undefined} onNext={() => undefined} label="Pages" summary={(r) => `${r.first}–${r.last} / ${r.total} demandes · ${r.page}/${r.pages}`} />);
    expect(screen.getByText("11–15 / 15 demandes · 2/2")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Précédent" })).toBeEnabled();
  });
});

describe("text props that carry a form name (R-WEB1-1)", () => {
  it("PageHeader, StatusMessage, DataTable and Dialog accept nodes and keep their accessible names", async () => {
    const { PageHeader } = await import("./PageHeader");
    const { DataTable } = await import("./DataTable");
    const { Dialog } = await import("./Dialog");
    const name = (
      <span lang="es" dir="ltr">
        Acusado
      </span>
    );
    render(
      <>
        <PageHeader title={name} />
        <StatusMessage title={name} />
        <DataTable caption={<>Records of {name}</>} columns={[{ key: "a", header: name, render: () => "x" }]} rows={[{}]} rowKey={() => "r"} />
      </>,
    );
    expect(screen.getByRole("heading", { level: 1, name: "Acusado" }).querySelector("[lang=es]")).not.toBeNull();
    expect(screen.getByRole("region", { name: "Records of Acusado" })).toBeInTheDocument();
    expect(screen.getByRole("columnheader", { name: "Acusado" })).toBeInTheDocument();
    // A modal dialog hides the rest of the page from assistive technology, so it is checked last.
    render(
      <Dialog open onOpenChange={() => undefined} title={name}>
        <p>body</p>
      </Dialog>,
    );
    expect(screen.getByRole("dialog", { name: "Acusado" })).toBeInTheDocument();
  });
});
