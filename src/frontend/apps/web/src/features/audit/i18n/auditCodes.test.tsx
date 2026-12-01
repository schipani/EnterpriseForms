import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { AuditActionName, AuditStatement, auditActionText, auditMetadataLabelText } from "./auditCodes";

/** C14 §3.3 (AC-C14-06): audit texts by code — shared audit catalog for actions and metadata, feature catalog for statements. */

afterEach(() => resetLanguageSource());

describe("audit codes", () => {
  it("renders the record-activity trust note from trustNoteCode, and the server text marked English without a code", () => {
    setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
    render(<AuditStatement code="RECORD_ACTIVITY_LOCAL_PROJECTION" text="Local audit projection (server)." />);
    expect(screen.getByText(/^Projection locale de l'audit/)).toBeInTheDocument();
    render(<AuditStatement code={null} text="Local audit projection (server)." />);
    expect(screen.getByText("Local audit projection (server).").closest("[lang]")?.getAttribute("lang")).toBe("en");
  });

  it("names actions and metadata from the shared catalog in the rendered language, falling back to the server label", () => {
    setLanguageSource({ getLanguage: () => "fr-CA", subscribe: () => () => undefined });
    expect(auditActionText("RECORD_VIEWED", "Record viewed")).toBe("Fiche consultée");
    expect(auditActionText("FORGED", "Unrecognized action", false)).toBe("Action non reconnue");
    expect(auditActionText("FUTURE_ACTION", "Future action")).toBe("Future action");
    expect(auditMetadataLabelText("RECORD_ACCESS_GRANTED", "role", "Access role")).toBe("Rôle d'accès");
    setLanguageSource({ getLanguage: () => "en", subscribe: () => () => undefined });
    render(<AuditActionName action="RECORD_VIEWED" serverLabel="ignored" />);
    expect(screen.getByText("Record viewed").closest("[lang]")).toBeNull();
  });
});
