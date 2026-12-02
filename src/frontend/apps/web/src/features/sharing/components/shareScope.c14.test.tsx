import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, within } from "@testing-library/react";
import type { ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";

/**
 * Phase C14 AC-C14-09 (client part) for the sharing-scope dialogs (PG-022 create, PG-023 edit): the field choices are exactly the
 * shareable fields of the caller's authorized record projection, named as the projection names them. Nothing else reaches the
 * dialog: no translation of a field, title or option, no language (a native language name, a `lang` the projection does not state),
 * no `sourceDigest`, no count of fields the projection does not offer for sharing, and no read of any other source (form, draft,
 * translations, versions) — only the share itself is read from the Authority by the edit dialog.
 */

const RECORD = "0199a2b3-c4d5-7e6f-8123-456789abcdef";
const SHARE = "0199a2b3-c4d5-7e6f-8123-456789abcd01";
const GIVEN = "0199a2b3-c4d5-7e6f-8123-456789abc101";
const FAMILY = "0199a2b3-c4d5-7e6f-8123-456789abc102";
const NOTES = "0199a2b3-c4d5-7e6f-8123-456789abc103";
const DIGEST = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";

/**
 * A complete projection of a v3 form with translations in three languages. `case_notes` has no stored value, so it cannot be shared;
 * its German translation exists only on it. (Server projections strip `sourceDigest`; one is left here to prove the dialog ignores the
 * layout's translation metadata altogether.)
 */
const layout = {
  layoutSchemaVersion: 3,
  sourceLanguage: "en",
  title: "Intake",
  titleTranslations: { fr: { text: "Accueil", sourceDigest: DIGEST } },
  sections: [
    {
      sectionKey: "main",
      title: "Identity",
      gridColumns: 4,
      translations: { fr: { title: { text: "Identité" } }, ar: { title: { text: "الهوية" } } },
      elements: [
        { kind: "field", fieldDefinitionId: GIVEN, control: "text", label: "Given name", required: false, layout: { columnSpan: 2, startOnNewRow: false }, translations: { fr: { label: { text: "Prénom", sourceDigest: DIGEST } }, ar: { label: { text: "الاسم الأول" } } } },
        { kind: "field", fieldDefinitionId: FAMILY, control: "text", label: "Family name", required: false, layout: { columnSpan: 2, startOnNewRow: false }, translations: { fr: { label: { text: "Nom de famille" } } } },
        { kind: "field", fieldDefinitionId: NOTES, control: "textarea", label: "Case notes", required: false, layout: { columnSpan: 4, startOnNewRow: true }, translations: { de: { label: { text: "Fallnotizen" } } } },
      ],
    },
  ],
};

const projection = {
  formRecordId: RECORD,
  formDefinitionId: "form-1",
  formDefinitionName: "Intake",
  record: {
    recordId: RECORD,
    recordStatus: "Draft",
    contentRevision: 3,
    authorizationRevision: 5,
    committedOperationId: "op-1",
    integrityStatus: "Verified",
    values: [
      { fieldKey: "given_name", stringValue: "Zoë", formRecordGroupId: null },
      { fieldKey: "family_name", stringValue: "Ångström", formRecordGroupId: null },
    ],
    groups: [],
  },
  fields: [
    { fieldDefinitionId: GIVEN, fieldKey: "given_name", fieldDisplayName: "Given name", fieldDataType: "String", options: [] },
    { fieldDefinitionId: FAMILY, fieldKey: "family_name", fieldDisplayName: "Family name", fieldDataType: "String", options: [] },
    { fieldDefinitionId: NOTES, fieldKey: "case_notes", fieldDisplayName: "Case notes", fieldDataType: "String", options: [] },
  ],
  layoutVersion: { formVersionId: "version-1", versionNumber: 1, layoutJson: JSON.stringify(layout) },
  editLayoutVersionId: "version-1",
  permissions: { canRead: true, canEdit: true, canManageAccess: true, canTransferOwnership: true, isCompleteProjection: true, contributorWritesEnabled: true, canEditSharedFields: false },
  lifecycle: { status: "Draft", contentEditable: true },
  relationships: [],
  documents: [],
  sharedFieldAccess: [],
  parentFormRecordId: null,
} as never;

const shareDetails = {
  recordShareId: SHARE,
  formRecordId: RECORD,
  shareStatus: "Active",
  recipientUserId: "bob",
  recipientTeamId: null,
  recipientDisplayName: "Bob",
  recipientRole: "Reader",
  fieldValueItemIds: ["item-1"],
  fieldKeys: ["given_name"],
  shareExpiresOn: null,
  effectiveExpiresOn: null,
  shareRevision: 2,
  parentRecordShareId: null,
  delegationDepth: 1,
  legacyLineageUnresolved: false,
  invalidationReasonCode: null,
  grantorUserId: "owner",
  grantorDisplayName: "Owner",
  authorizationRevision: 40,
};

/** Every API namespace the dialogs touch is recorded; only `shares.get` (the edit dialog's read of the share) may be used. */
const calls: string[] = [];
const sharesGet = vi.fn(async () => ({ result: shareDetails }));
const api = new Proxy({} as Record<string, unknown>, {
  get(_target, namespace: string) {
    return new Proxy(
      {},
      {
        get(_inner, method: string) {
          if (namespace === "shares" && method === "get") {
            calls.push("shares.get");
            return sharesGet;
          }
          return (...args: unknown[]) => {
            calls.push(`${namespace}.${method}`);
            void args;
            return Promise.reject(new Error("not part of this test"));
          };
        },
      },
    );
  },
});

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
  usePresence: () => ({}),
}));
vi.mock("@tanstack/react-router", () => ({ Link: ({ children }: { children: ReactNode }) => <a href="#">{children}</a> }));

const { CreateShareDialog } = await import("./RecordAccessPanel");
const { EditShareDialog } = await import("./EditShareDialog");

const FOREIGN = ["Accueil", "Identité", "الهوية", "Prénom", "الاسم الأول", "Nom de famille", "Fallnotizen", "Case notes", "Français", "Deutsch", "العربية", DIGEST, "sourceDigest"];
const FORM_LANGUAGES = ["fr", "es", "it", "zh-Hans", "de", "pt", "ar", "hi", "ru"];

function expectOnlyProjectionTexts(dialog: HTMLElement) {
  for (const foreign of FOREIGN) {
    expect(dialog.innerHTML, `"${foreign}" must not reach the sharing-scope dialog`).not.toContain(foreign);
  }
  const marked = [...dialog.querySelectorAll("[lang]")].map((element) => element.getAttribute("lang") ?? "");
  expect(marked.filter((lang) => FORM_LANGUAGES.includes(lang)), "form-language marking the projection does not state").toEqual([]);
  // No count of fields: the only numbers are those of the share itself (its revision, delegation level) or none at all.
  expect(dialog.textContent ?? "").not.toMatch(/\b3\s+(?:fields?|champs?)\b/i);
}

function wrap(children: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}>{children}</QueryClientProvider>);
}

const fieldChoices = (dialog: HTMLElement) =>
  within(dialog)
    .getAllByRole("checkbox")
    .map((checkbox) => checkbox.getAttribute("aria-label") ?? (checkbox.id ? (dialog.querySelector(`label[for="${checkbox.id}"]`)?.textContent ?? "") : ""))
    .filter((name) => ["Given name", "Family name", "Case notes", "Prénom", "Nom de famille"].includes(name));

beforeEach(() => {
  calls.length = 0;
  sharesGet.mockClear();
  Element.prototype.hasPointerCapture = () => false;
  Element.prototype.setPointerCapture = () => undefined;
  Element.prototype.releasePointerCapture = () => undefined;
  Element.prototype.scrollIntoView = () => undefined;
});

describe("sharing-scope dialogs show only the authorized projection (AC-C14-09)", () => {
  it("create: the field choices are exactly the shareable fields of the projection, by the projection's names; nothing else is read", async () => {
    wrap(<CreateShareDialog formRecordId={RECORD} projection={projection} contributorWritesEnabled={false} onClose={() => undefined} fixedRecipient={{ userId: "bob", displayName: "Bob" }} />);
    const dialog = await screen.findByRole("dialog");
    expect(fieldChoices(dialog)).toEqual(["Family name", "Given name"]);
    expect(within(dialog).getByRole("checkbox", { name: "Given name" })).toBeInTheDocument();
    expect(within(dialog).queryByRole("checkbox", { name: "Case notes" })).toBeNull();
    expectOnlyProjectionTexts(dialog);
    expect(calls, "the create dialog reads nothing beyond the projection it was given").toEqual([]);
  });

  it("create, contributor role: the view-only preview is advisory and still names fields only by the projection", async () => {
    wrap(<CreateShareDialog formRecordId={RECORD} projection={projection} contributorWritesEnabled onClose={() => undefined} fixedRecipient={{ userId: "bob", displayName: "Bob" }} initialRole="Contributor" />);
    const dialog = await screen.findByRole("dialog");
    within(dialog).getByRole("checkbox", { name: "Given name" }).click();
    expect(fieldChoices(dialog)).toEqual(["Family name", "Given name"]);
    expectOnlyProjectionTexts(dialog);
    expect(calls).toEqual([]);
  });

  it("edit: the share is read from the Authority; the choices are the projection's shareable fields with the share's own selection", async () => {
    wrap(<EditShareDialog formRecordId={RECORD} share={{ recordShareId: SHARE, formRecordId: RECORD, recipientUserId: "bob", recipientTeamId: null, recipientDisplayName: "Bob", recipientRole: "Reader", shareStatus: "Active", shareRevision: 1, fieldKeys: ["given_name"] } as never} projection={projection} onClose={() => undefined} />);
    const dialog = await screen.findByRole("dialog");
    const given = await within(dialog).findByRole("checkbox", { name: "Given name" });
    expect(given).toBeChecked();
    expect(within(dialog).getByRole("checkbox", { name: "Family name" })).not.toBeChecked();
    expect(fieldChoices(dialog)).toEqual(["Family name", "Given name"]);
    expectOnlyProjectionTexts(dialog);
    expect(calls, "only the share itself is read").toEqual(["shares.get"]);
  });
});
