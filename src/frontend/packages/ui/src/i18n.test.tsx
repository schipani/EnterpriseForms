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
