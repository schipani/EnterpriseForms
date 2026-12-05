import { globalListText } from "@enterpriseforms/i18n";
import { statementText, useRenderedLanguage } from "@enterpriseforms/i18n";
import { Select, StatusMessage } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { useCallback, useState } from "react";
import { useText } from "../../i18n";
import { useCatalogueApi, type CatalogOptionPolicyResponse, type CatalogTypeKey } from "../../api/catalogueApi";
import { CataloguePolicyCard } from "./CataloguePolicyCard";
import { useOrganizationKey } from "./catalogText";

const ALL = "all";
const FILTER_PAGE_SIZE = 300;

/** Choices of a filter, read from a lookup with the organization-disabled group included (a disabled parent stays filterable). */
export function useFilterChoices(catalogTypeKey: CatalogTypeKey, enabled = true) {
  const api = useCatalogueApi();
  const language = useRenderedLanguage();
  const organization = useOrganizationKey();
  return useQuery({
    queryKey: ["catalog", "filter", organization, catalogTypeKey, language],
    queryFn: ({ signal }) => api.lookup(catalogTypeKey, { languageCode: language, includeUnavailable: true, pageSize: FILTER_PAGE_SIZE }, signal),
    enabled,
  });
}

/** PG-044 "Regions": regions as a whole (disabling a region does not cascade to its countries). */
export function RegionPolicyCard() {
  const t = useText();
  return <CataloguePolicyCard catalogTypeKey="REGION" description={t("organizations.catalogs.region.description")} />;
}

/** Countries, optionally filtered by region (the region → country association is a built-in fact; only availability changes). */
export function CountryPolicyCard({ title, requireRegion = false, embedded }: { title?: string; requireRegion?: boolean; embedded?: boolean }) {
  const t = useText();
  const regions = useFilterChoices("REGION");
  const [region, setRegion] = useState<string>(ALL);
  const choices = regions.data?.effectiveOptions ?? [];
  const control =
    regions.isSuccess && choices.length > 0 ? (
      <Select
        label={t("organizations.catalogs.filter.region")}
        value={region}
        onValueChange={setRegion}
        options={[...(requireRegion ? [] : [{ value: ALL, label: t("organizations.catalogs.filter.allRegions") }]), ...choices.map((o) => ({ value: o.key, label: o.label, textValue: o.label }))]}
      />
    ) : null;
  const chosen = region !== ALL ? region : undefined;
  return (
    <CataloguePolicyCard
      catalogTypeKey="COUNTRY"
      title={title}
      description={requireRegion ? t("organizations.dependencies.regionCountry.description") : t("organizations.catalogs.country.description")}
      filter={{ parentKey: chosen }}
      filterControl={control}
      filterPrompt={requireRegion && !chosen ? t("organizations.catalogs.filter.chooseRegion") : undefined}
      embedded={embedded}
    />
  );
}

/** Provinces, territories and states, filtered by country (the country → subdivision association is built in). */
export function SubdivisionPolicyCard({ title, requireCountry = false, embedded }: { title?: string; requireCountry?: boolean; embedded?: boolean }) {
  const t = useText();
  const countries = useFilterChoices("COUNTRY");
  const [country, setCountry] = useState<string>(ALL);
  const choices = countries.data?.effectiveOptions ?? [];
  const control =
    countries.isSuccess && choices.length > 0 ? (
      <Select
        label={t("organizations.catalogs.filter.country")}
        value={country}
        onValueChange={setCountry}
        options={[...(requireCountry ? [] : [{ value: ALL, label: t("organizations.catalogs.filter.allCountries") }]), ...choices.map((o) => ({ value: o.key, label: o.label, textValue: o.label }))]}
      />
    ) : null;
  const chosen = country !== ALL ? country : undefined;
  return (
    <CataloguePolicyCard
      catalogTypeKey="ADMINISTRATIVE_DIVISION"
      title={title}
      description={requireCountry ? t("organizations.dependencies.countrySubdivision.description") : t("organizations.catalogs.subdivision.description")}
      filter={{ parentKey: chosen }}
      filterControl={control}
      filterPrompt={requireCountry && !chosen ? t("organizations.catalogs.filter.chooseCountry") : undefined}
      preview={chosen ? { countryCode: chosen } : false}
      embedded={embedded}
    />
  );
}

export function TimeZonePolicyCard() {
  const t = useText();
  return <CataloguePolicyCard catalogTypeKey="TIME_ZONE" description={t("organizations.catalogs.timeZone.description")} />;
}

export function LanguagePolicyCard() {
  const t = useText();
  return <CataloguePolicyCard catalogTypeKey="LANGUAGE" description={t("organizations.catalogs.language.description")} />;
}

export function DateFormatPolicyCard() {
  const t = useText();
  return <CataloguePolicyCard catalogTypeKey="DATE_FORMAT" description={t("organizations.catalogs.dateFormat.description")} />;
}

export function NumberFormatPolicyCard() {
  const t = useText();
  return <CataloguePolicyCard catalogTypeKey="NUMBER_FORMAT" description={t("organizations.catalogs.numberFormat.description")} />;
}

/** The lists the OrganizationOwner governs (`GET /organization/catalog-lists`): global and organization lists with their configuration. */
export function useCatalogLists(enabled = true) {
  const api = useCatalogueApi();
  const organization = useOrganizationKey();
  return useQuery({ queryKey: ["organization", organization, "catalog-lists"], queryFn: ({ signal }) => api.catalogLists(signal), enabled });
}

/** Items of one organization or global list (`LIST_OPTION`): the list is chosen first. */
export function ListOptionPolicyCard() {
  const t = useText();
  const lists = useCatalogLists();
  const [listId, setListId] = useState<string | undefined>(undefined);
  const choices = lists.data?.lists ?? [];
  const control = (
    <Select
      label={t("organizations.catalogs.filter.list")}
      value={listId}
      onValueChange={setListId}
      placeholder={lists.isPending ? t("organizations.catalogs.filter.listsLoading") : t("organizations.catalogs.filter.chooseListPlaceholder")}
      disabled={choices.length === 0}
      options={choices.map((l) => ({ value: l.optionListId, label: globalListText(l.globalListKey, "name", l.optionListName), textValue: globalListText(l.globalListKey, "name", l.optionListName) }))}
    />
  );
  return (
    <CataloguePolicyCard
      catalogTypeKey="LIST_OPTION"
      description={t("organizations.catalogs.list.description")}
      filter={{ optionListId: listId }}
      filterControl={control}
      filterPrompt={listId ? undefined : lists.isPending ? t("organizations.catalogs.filter.listsLoading") : choices.length === 0 ? t("organizations.catalogs.filter.noLists") : t("organizations.catalogs.filter.chooseList")}
      preview={listId ? { optionListId: listId } : false}
    />
  );
}

/** The label of a field shown to the owner: the server's field label, else its key, else a neutral placeholder. */
function fieldText(entry: CatalogOptionPolicyResponse, unnamed: string): string {
  return entry.fieldLabel || entry.fieldKey || unnamed;
}

/**
 * Field-bound dropdown options (`FIELD_OPTION`, OD-C14b-9 C): an organization overlay that can only narrow, listed only for forms the
 * caller may already read (as returned by the server). Rows are grouped by form and field (server `formName` and `fieldLabel`), in the
 * server's order, so options with the same label in different dropdowns are told apart; a form filter narrows the list to one form
 * (`formDefinitionId`). Restrictions on forms the caller cannot read are shown as a count only, with guidance; never their forms,
 * fields or options.
 */
export function FieldOptionPolicyCard() {
  const t = useText();
  const [formId, setFormId] = useState<string>(ALL);
  // The readable forms seen in the server's answers (the filter's choices; the server returns only forms the caller may read).
  const [forms, setForms] = useState<Map<string, string>>(new Map());
  const remember = useCallback((entries: CatalogOptionPolicyResponse[]) => {
    setForms((current) => {
      let next: Map<string, string> | null = null;
      for (const entry of entries) {
        if (entry.formDefinitionId && !current.has(entry.formDefinitionId)) {
          next ??= new Map(current);
          next.set(entry.formDefinitionId, entry.formName || t("organizations.catalogs.fieldOption.formUnnamed"));
        }
      }
      return next ?? current;
    });
  }, [t]);
  const formChoices = [...forms.entries()];
  const control =
    formChoices.length > 0 ? (
      <Select
        label={t("organizations.catalogs.fieldOption.formFilter")}
        value={formId}
        onValueChange={setFormId}
        options={[{ value: ALL, label: t("organizations.catalogs.fieldOption.allForms") }, ...formChoices.map(([id, name]) => ({ value: id, label: name, textValue: name }))]}
      />
    ) : null;
  const unnamedField = t("organizations.catalogs.fieldOption.fieldUnnamed");
  return (
    <CataloguePolicyCard
      catalogTypeKey="FIELD_OPTION"
      description={t("organizations.catalogs.fieldOption.description")}
      preview={false}
      filter={{ formDefinitionId: formId !== ALL ? formId : undefined }}
      filterControl={control}
      onEntries={remember}
      groupOf={(entry) => ({
        key: `${entry.formDefinitionId ?? ""}/${entry.fieldDefinitionId ?? ""}`,
        heading: t("organizations.catalogs.fieldOption.groupHeading", { form: entry.formName || t("organizations.catalogs.fieldOption.formUnnamed"), field: fieldText(entry, unnamedField) }),
      })}
      notices={({ unreadableFormRestrictionCount }) =>
        unreadableFormRestrictionCount !== null && unreadableFormRestrictionCount > 0 ? (
          <StatusMessage tone="info" title={t("organizations.catalogs.fieldOption.unreadableTitle", { count: unreadableFormRestrictionCount })}>
            <p className="m-0" data-testid="unreadable-restrictions">
              {statementText("FIELD_OPTION_RESTRICTIONS_ON_UNREADABLE_FORMS") ?? t("organizations.catalogs.fieldOption.unreadableFallback")}
            </p>
          </StatusMessage>
        ) : null
      }
    />
  );
}
