import { useApi } from "@enterpriseforms/app-runtime";
import { statementText, useRenderedLanguage } from "@enterpriseforms/i18n";
import { Select, StatusMessage } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { useMemo, useState } from "react";
import { FormName, formNameOf } from "../../../support";
import { useText } from "../../i18n";
import { useCatalogueApi, type CatalogTypeKey } from "../../api/catalogueApi";
import { CataloguePolicyCard } from "./CataloguePolicyCard";
import { useOrganizationKey } from "./catalogText";

const ALL = "all";
const FILTER_PAGE_SIZE = 300;

/** Choices of a filter, read from a lookup with the organization-disabled group included (a disabled parent stays filterable). */
function useFilterChoices(catalogTypeKey: CatalogTypeKey) {
  const api = useCatalogueApi();
  const language = useRenderedLanguage();
  const organization = useOrganizationKey();
  return useQuery({
    queryKey: ["catalog", "filter", organization, catalogTypeKey, language],
    queryFn: ({ signal }) => api.lookup(catalogTypeKey, { languageCode: language, includeUnavailable: true, pageSize: FILTER_PAGE_SIZE }, signal),
  });
}

/** PG-044 "Regions": regions as a whole (disabling a region does not cascade to its countries). */
export function RegionPolicyCard() {
  const t = useText();
  return <CataloguePolicyCard catalogTypeKey="REGION" description={t("organizations.catalogs.region.description")} />;
}

/** Countries, optionally filtered by region (the region → country association is a built-in fact; only availability changes). */
export function CountryPolicyCard({ title, requireRegion = false }: { title?: string; requireRegion?: boolean }) {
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
    />
  );
}

/** Provinces, territories and states, filtered by country (the country → subdivision association is built in). */
export function SubdivisionPolicyCard({ title, requireCountry = false }: { title?: string; requireCountry?: boolean }) {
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

/**
 * The lists the OrganizationOwner can govern: the global and organization lists named by the dependency maps, plus the organization's
 * own lists when the caller may read them (designers). Neither source is required: a failure of one leaves the other.
 */
export function useGovernedLists() {
  const api = useCatalogueApi();
  const sharedApi = useApi();
  const organization = useOrganizationKey();
  const language = useRenderedLanguage();
  const maps = useQuery({ queryKey: ["organization", organization, "list-dependency-maps", language], queryFn: ({ signal }) => api.listDependencies({ languageCode: language }, signal) });
  const own = useQuery({ queryKey: ["organization", organization, "option-lists"], queryFn: () => sharedApi.optionLists.list().then((r) => r.result), retry: false });
  const lists = useMemo(() => {
    const byId = new Map<string, string>();
    for (const map of maps.data?.maps ?? []) {
      byId.set(map.parentOptionListId, map.parentListName);
      byId.set(map.childOptionListId, map.childListName);
    }
    for (const list of own.data ?? []) {
      if (!byId.has(list.optionListId)) {
        byId.set(list.optionListId, list.optionListName);
      }
    }
    return [...byId.entries()].map(([optionListId, name]) => ({ optionListId, name }));
  }, [maps.data, own.data]);
  return { lists, loading: maps.isPending && own.isPending };
}

/** Items of one organization or global list (`LIST_OPTION`): the list is chosen first. */
export function ListOptionPolicyCard() {
  const t = useText();
  const { lists, loading } = useGovernedLists();
  const [listId, setListId] = useState<string | undefined>(undefined);
  const control = (
    <Select
      label={t("organizations.catalogs.filter.list")}
      value={listId}
      onValueChange={setListId}
      placeholder={loading ? t("organizations.catalogs.filter.listsLoading") : t("organizations.catalogs.filter.chooseListPlaceholder")}
      disabled={lists.length === 0}
      options={lists.map((l) => ({ value: l.optionListId, label: l.name, textValue: l.name }))}
    />
  );
  return (
    <CataloguePolicyCard
      catalogTypeKey="LIST_OPTION"
      description={t("organizations.catalogs.list.description")}
      filter={{ optionListId: listId }}
      filterControl={control}
      filterPrompt={listId ? undefined : loading ? t("organizations.catalogs.filter.listsLoading") : lists.length === 0 ? t("organizations.catalogs.filter.noLists") : t("organizations.catalogs.filter.chooseList")}
      preview={listId ? { optionListId: listId } : false}
    />
  );
}

/**
 * Field-bound dropdown options (`FIELD_OPTION`, OD-C14b-9 C): an organization overlay that can only narrow, listed only for forms the
 * caller may already read (as returned by the server). Restrictions on forms the caller cannot read are shown as a count only, with
 * guidance; never their forms, fields or options.
 */
export function FieldOptionPolicyCard() {
  const t = useText();
  const sharedApi = useApi();
  const organization = useOrganizationKey();
  const forms = useQuery({ queryKey: ["organization", organization, "catalog-forms"], queryFn: () => sharedApi.forms.list().then((r) => r.result), retry: false });
  const formsById = useMemo(() => new Map((forms.data ?? []).map((f) => [f.formDefinitionId, f])), [forms.data]);
  return (
    <CataloguePolicyCard
      catalogTypeKey="FIELD_OPTION"
      description={t("organizations.catalogs.fieldOption.description")}
      preview={false}
      entryContext={(entry) => {
        const form = entry.formDefinitionId ? formsById.get(entry.formDefinitionId) : undefined;
        return form ? (
          <span>
            {t("organizations.catalogs.fieldOption.formPrefix")} <FormName source={formNameOf(form)} />
          </span>
        ) : (
          <span>{t("organizations.catalogs.fieldOption.formUnnamed")}</span>
        );
      }}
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
