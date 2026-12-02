import type { Catalog } from "@enterpriseforms/i18n";

/**
 * Interface text of the `form-catalog` feature (PG-012 form catalog, PG-013 new form). English is the catalog source (Phase C14
 * §3.1); `fr.ts` has exactly these keys and placeholders. Form names and descriptions are user content and never catalog text.
 */
export const en = {
  "formCatalog.list.title": "Forms",
  "formCatalog.list.lead": "Templates are designed and published here; records are created from a published version.",
  "formCatalog.list.refresh": "Refresh",
  "formCatalog.list.newForm": "New form",
  "formCatalog.list.loading": "Loading forms",
  "formCatalog.list.caption": "Form definitions",
  "formCatalog.list.empty": "No forms are visible to you.",
  "formCatalog.column.form": "Form",
  "formCatalog.column.published": "Published",
  "formCatalog.column.draft": "Draft",
  "formCatalog.column.modified": "Modified",
  "formCatalog.column.actions": "Actions",
  "formCatalog.status.notPublished": "Not published",
  "formCatalog.status.publishedVersion": "v{version}",
  "formCatalog.status.draftPending": "Draft pending",
  "formCatalog.status.noDraft": "None",
  "formCatalog.actions.more": "More actions for {name}",
  "formCatalog.actions.design": "Design",
  "formCatalog.actions.newRecord": "New record",
  "formCatalog.actions.rename": "Rename",
  "formCatalog.actions.records": "Records using this form",
  "formCatalog.renamed.title": "Form renamed",
  "formCatalog.renamed.dismiss": "Dismiss",
  "formCatalog.renamed.bodyBefore": "The form is now called “",
  "formCatalog.renamed.bodyAfter": "”. Its versions, records and permissions are unchanged.",

  "formCatalog.new.title": "New form",
  "formCatalog.new.lead": "Create the template, then add fields and publish a version before records can be created.",
  "formCatalog.new.name": "Form name",
  "formCatalog.new.description": "Description",
  "formCatalog.new.sourceLanguage": "Form language",
  "formCatalog.new.sourceLanguageHelp": "The language the form's name, labels and help are written in. Translations into other languages can be added later; stored values are never translated.",
  "formCatalog.new.usersLegend": "Who may create records with this form",
  "formCatalog.new.usersHelp": "Designing a form never grants access to its records; record access follows ownership and explicit shares.",
  "formCatalog.new.loadingUsers": "Loading users",
  "formCatalog.new.create": "Create form",
  "formCatalog.new.cancel": "Cancel",
} as const satisfies Catalog;
