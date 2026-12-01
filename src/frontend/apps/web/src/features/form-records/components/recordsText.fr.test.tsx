import type { RecordProjectionResponse } from "@enterpriseforms/api-client";
import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { render, screen } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it } from "vitest";
import { TRANSITIONS } from "./LifecycleActions";
import { parseRecordTabSearch } from "./recordTabs";
import { RECORD_STATUSES, SORT_CHOICES, recordStatusLabel, sortChoiceLabel } from "./recordList";
import { exclusions, restoreEligibility } from "./restoreModel";
import { EditLayoutNotice, ViewLayoutNotice, layoutBadgeText } from "./VersionLayoutNotice";

/** Phase C14: record interface text follows the rendered interface language; codes are the only classification. */

beforeEach(() => setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined }));
afterEach(() => resetLanguageSource());

type VersionInfo = Parameters<typeof layoutBadgeText>[0];
const info = (over: Partial<VersionInfo>): VersionInfo => ({ layoutVersion: { versionNumber: 3 }, versionBehavior: "Hybrid", createdFormVersionNumber: 1, editLayoutVersionId: "v4", editLayoutVersionNumber: 4, layoutPurpose: "View", ...over }) as VersionInfo;

describe("record text in French", () => {
  it("labels record statuses and sort choices by code, unknown codes as themselves", () => {
    expect(RECORD_STATUSES.map(recordStatusLabel)).toEqual(["Brouillon", "Soumise", "Archivée"]);
    expect(recordStatusLabel("Future")).toBe("Future");
    expect(sortChoiceLabel(SORT_CHOICES[0]!)).toBe("Dernière modification (plus récente d'abord)");
    resetLanguageSource();
    expect(recordStatusLabel("Submitted")).toBe("Submitted");
  });

  it("reads lifecycle confirmations in the current language", () => {
    expect(TRANSITIONS.map((copy) => copy.title)).toEqual(["Soumettre cette fiche ?", "Rouvrir cette fiche comme brouillon ?", "Archiver cette fiche ?", "Désarchiver cette fiche ?"]);
    resetLanguageSource();
    expect(TRANSITIONS[0]!.title).toBe("Submit this record?");
  });

  it("explains layout versions in French", () => {
    expect(layoutBadgeText(info({}))).toBe("Disposition v3 (créée avec la v1)");
    render(
      <>
        <ViewLayoutNotice projection={info({})} canEdit />
        <EditLayoutNotice projection={info({ versionBehavior: "Historical" })} />
      </>,
    );
    expect(screen.getByText("Affichée avec la disposition v3 ; les modifications utilisent la disposition v4", { normalizer: (text) => text })).toBeInTheDocument();
    expect(screen.getByText(/Ce formulaire conserve chaque fiche/)).toBeInTheDocument();
  });

  it("states what a restore keeps, with French plurals", () => {
    expect(exclusions({ unchangedDocumentCount: 2, formHasRelatedRecords: true })[0]).toBe("Les 2 documents actuels de la fiche restent tels quels.");
    const projection = { permissions: { canTransferOwnership: true, isCompleteProjection: true, canEdit: true }, lifecycle: { status: "Submitted", contentEditable: false }, record: { recordStatus: "Submitted" } } as unknown as RecordProjectionResponse;
    const explained = restoreEligibility(false, projection);
    expect(explained.kind === "explain" ? explained.title : "").toBe("Cette version ne peut pas être restaurée tant que la fiche est soumise");
  });

  it("keeps only a well-formed form display language in the record URL (formLang)", () => {
    expect(parseRecordTabSearch({ formLang: "fr" }).formLang).toBe("fr");
    expect(parseRecordTabSearch({ formLang: "zh-Hans" }).formLang).toBe("zh-Hans");
    expect(parseRecordTabSearch({ formLang: "<script>" }).formLang).toBeUndefined();
  });
});
