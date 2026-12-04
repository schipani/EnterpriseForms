import type { FieldDefinitionResponse, FieldValueResponse } from "@enterpriseforms/api-client";
import type { FormLayout } from "@enterpriseforms/form-renderer";
import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { describe, expect, it } from "vitest";
import { actorText, changeText, importedText, otherRecordedValues, placedFieldIds, type VersionItem } from "./historyModel";

describe("record history presentation (Phase C6 M2)", () => {
  it("renders the change from its changeKind code, activity-log changes with their source, and never invents one", () => {
    expect(changeText({ changeKind: "Created", actionSource: "Authority" })).toEqual({ text: "Created" });
    expect(changeText({ changeKind: "Submitted", actionSource: "ActivityLog" })).toEqual({ text: "Submitted", note: "from the activity log" });
    expect(changeText({ changeKind: "Restored", restoredFromVersion: 3, actionSource: "ActivityLog" }).text).toBe("Restored version 3");
    // Phase C16 AC-3: an Authority-recorded intent is labelled as the application's statement, never as the unverified activity log.
    expect(changeText({ changeKind: "Restored", restoredFromVersion: 2, actionSource: "RecordedIntent" })).toEqual({ text: "Restored version 2", note: "recorded by the application" });
    expect(changeText({ changeKind: null, actionSource: "None" })).toEqual({ text: "Not recorded", notRecorded: true });
    expect(changeText({ changeKind: "Edited", actionSource: "None" })).toEqual({ text: "Not recorded", notRecorded: true });
    // An unknown code is shown as itself; English display text is never an input.
    expect(changeText({ changeKind: "FutureKind", actionSource: "Authority" }).text).toBe("FutureKind");
  });

  it("names the person by actorNameKind, the system migration or 'Not known'", () => {
    expect(actorText({ actorKind: "User", actorNameKind: "Directory", actorDisplayName: "Avery Owner" })).toBe("Avery Owner");
    expect(actorText({ actorKind: "User", actorNameKind: "UnknownUser", actorDisplayName: null })).toBe("Unknown user");
    expect(actorText({ actorKind: "ProtectionMigration", actorNameKind: "ProtectionMigrationSystem", actorDisplayName: "System (field protection update)" })).toBe("System (field protection update)");
    expect(actorText({ actorKind: "User", actorDisplayName: null })).toBe("Unknown user");
    expect(actorText({ actorKind: "ProtectionMigration", actorDisplayName: null })).toBe("System (field protection update)");
    expect(actorText({ actorKind: "Unknown", actorDisplayName: null })).toBe("Not known");
  });

  it("renders history in French from the same codes", () => {
    setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
    try {
      expect(changeText({ changeKind: "Submitted", actionSource: "ActivityLog" })).toEqual({ text: "Soumise", note: "selon le journal d'activité" });
      expect(changeText({ changeKind: null, actionSource: "None" }).text).toBe("Non consignée");
      expect(actorText({ actorKind: "User", actorNameKind: "UnknownUser", actorDisplayName: null })).toBe("Utilisateur inconnu");
      // A person's name is user content: never translated.
      expect(actorText({ actorKind: "User", actorNameKind: "Directory", actorDisplayName: "Avery Owner" })).toBe("Avery Owner");
    } finally {
      resetLanguageSource();
    }
  });

  it("lists values of fields the current form no longer places, with their current name", () => {
    const layout = {
      layoutSchemaVersion: 2,
      title: "Case",
      sections: [
        { sectionKey: "main", title: "Main", gridColumns: 4, elements: [{ kind: "field", fieldDefinitionId: "f-title", control: "text", label: "Title", layout: { columnSpan: 2, startOnNewRow: false } }] },
        { sectionKey: "docs", title: "Docs", gridColumns: 4, elements: [{ kind: "documentCollection", fieldDefinitionId: "f-docs", label: "Docs", layout: { columnSpan: 4, startOnNewRow: true } }] },
      ],
    } as unknown as FormLayout;
    expect([...placedFieldIds(layout)].sort()).toEqual(["f-docs", "f-title"]);

    const values = [
      { fieldDefinitionId: "f-title", fieldKey: "title", stringValue: "A" },
      { fieldDefinitionId: "f-ref", fieldKey: "external_reference", stringValue: "0199" },
      { fieldDefinitionId: "f-old", fieldKey: "old_code", stringValue: "X1" },
    ] as unknown as FieldValueResponse[];
    const fields = [
      { fieldDefinitionId: "f-ref", fieldDisplayName: "External reference", lifecycleStatus: "Available" },
      { fieldDefinitionId: "f-old", fieldDisplayName: "Old code", lifecycleStatus: "Retired" },
    ] as unknown as FieldDefinitionResponse[];
    expect(otherRecordedValues(layout, values, fields)).toEqual([
      { fieldDefinitionId: "f-ref", label: "External reference", value: "0199", retired: false },
      { fieldDefinitionId: "f-old", label: "Old code", value: "X1", retired: true },
    ]);
  });
});

describe("imported version provenance (Phase C17, review C17-m13)", () => {
  const when = (value: string) => `[${value}]`;
  const item = (provenance: Partial<NonNullable<VersionItem["importedProvenance"]>> | null) =>
    ({
      importedProvenance: provenance
        ? { migrationImportJobId: "j", sourceOrganizationId: "o", sourceContentRevision: 2, sourceActorKind: "User", ...provenance }
        : null,
    }) as unknown as VersionItem;

  it("shows the source revision, the original time and the mapped person, and nothing on a native version", () => {
    expect(importedText(item(null), when)).toBeNull();
    expect(importedText(item({ sourceAcceptedOn: "2026-12-01T10:00:00Z", mappedActorDisplayName: "Avery Owner" }), when)).toBe(
      "Imported from a migration package: source version 2, originally saved [2026-12-01T10:00:00Z] by Avery Owner",
    );
    expect(importedText(item({ sourceAcceptedOn: null }), when)).toBe("Imported from a migration package: source version 2, originally by a person of the source organization");
    expect(importedText(item({ sourceActorKind: "Unknown" }), when)).toBe("Imported from a migration package: source version 2, originally by an unknown person");
  });

  it("renders the provenance in French with a non-breaking space before the colon", () => {
    setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
    try {
      expect(importedText(item({ sourceActorKind: "ProtectionMigration" }), when)).toBe(
        "Importée d'un paquet de migration : version source 2, à l'origine par le système (mise à jour de la protection d'un champ)",
      );
    } finally {
      resetLanguageSource();
    }
  });
});
