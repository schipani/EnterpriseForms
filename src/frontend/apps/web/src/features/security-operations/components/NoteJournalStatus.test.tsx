import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { NoteJournalStatus } from "./NoteJournalStatus";

describe("NoteJournalStatus (C16-AIR-13)", () => {
  afterEach(() => resetLanguageSource());

  it("states the Authority's answer, and says when the journal could not be read", () => {
    const { rerender } = render(<NoteJournalStatus journaled />);
    expect(screen.getByText("Recorded in the Authority journal")).toBeInTheDocument();
    rerender(<NoteJournalStatus journaled={false} />);
    expect(screen.getByText("No matching entry in the Authority journal")).toBeInTheDocument();
    rerender(<NoteJournalStatus journaled={null} />);
    expect(screen.getByText("The Authority journal could not be checked for this note")).toBeInTheDocument();
  });

  it("renders in Canadian French", () => {
    setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
    render(<NoteJournalStatus journaled={false} />);
    expect(screen.getByText("Aucune entrée correspondante dans le journal de l'Autorité")).toBeInTheDocument();
  });
});
