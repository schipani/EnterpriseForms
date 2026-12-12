import type { OrganizationSettingsResponse, UpdateOrganizationSettingsRequest } from "@enterpriseforms/api-client";
import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { useRenderedLanguage } from "@enterpriseforms/i18n";
import { Badge, Button, Card, CatalogOptionPicker, FormattingPreview, InfoPopover, LoadingBlock, RadioGroup, Section, StatusMessage, TextArea, resolveFormatting, useFormatter, type CatalogPickerOption, type FormattingSettings } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useMemo, useState } from "react";
import { ErrorPanel } from "../../support";
import { CATALOG_STALE_TIME, LanguageName, countryLabel, pickerOptions, presetLabel, sortedLanguages, storedKeyStatus, timeZoneOptionLabel, useCatalog } from "../../user-preferences";
import { ORGANIZATION_DEFAULTS_HEAD, useCatalogueApi } from "../api/catalogueApi";
import { useText } from "../i18n";
import { CatalogWriteProblem } from "./catalogues/CatalogWriteProblem";
import { availabilityText, useOrganizationKey } from "./catalogues/catalogText";

type Draft = { country: string; zone: string; language: string; date: string; number: string; region: string | null };

const NO_REGION = "none";

/** The heads an organization settings save validates against (WP-0 §3.6, multi-head CAS M6). */
const SETTINGS_HEADS = [ORGANIZATION_DEFAULTS_HEAD, "REGION", "COUNTRY", "TIME_ZONE", "LANGUAGE", "DATE_FORMAT", "NUMBER_FORMAT"] as const;
type SettingsHead = (typeof SETTINGS_HEADS)[number];

/**
 * Organization regional defaults (PG-043): the region, country, IANA time zone, language, date and number presets that members use
 * unless they choose their own. Presentation only: nothing here changes stored instants, dates, numbers, permissions, encryption or
 * search. Phase C14b: every picker is the shared `CatalogOptionPicker` over the server's `effectiveOptions` (only options the
 * organization enabled, in the server's order; the client never re-sorts, WP-0 §3.5). The time zone, language, date and number
 * catalogues are read through the shared `useCatalog` (one fetch path for every reader of those keys, review M-7); countries and regions
 * through the shared typed client, keyed by organization. A default the organization has since disabled stays visible as a selected,
 * non-selectable value with its status and must be replaced (the server refuses it, `ORGANIZATION_DEFAULT_DISABLED`). The save is a head
 * command carrying the expected revisions of the heads it was validated against and an optional, audited reason. Older responses
 * without these fields keep the earlier behaviour. The Authority decides who may save; Security Administrators and others read.
 */
export function RegionalSettingsCard({ area = "regional" }: { area?: "regional" | "language" }) {
  const api = useApi();
  const catalogueApi = useCatalogueApi();
  const t = useText();
  const language = useRenderedLanguage();
  const formatter = useFormatter();
  const session = useSession();
  const organization = useOrganizationKey();
  const queryClient = useQueryClient();
  const canManage = session.hasCapability("organization.manage");
  const settings = useQuery({ queryKey: ["organization", organization, "settings"], queryFn: ({ signal }) => api.regional.settings(signal).then((r) => r.result) });
  // Review M-7: one query path per catalogue key (whole catalogue, organization in the key, finite freshness), shared with every
  // other reader. The server orders zones by the organization's country tier (organizationContext); the client never re-sorts.
  const countries = useCatalog("countries");
  const zones = useCatalog("timeZones");
  const languages = useCatalog("languages");
  const dates = useCatalog("dateFormats");
  const numbers = useCatalog("numberFormats");
  // Regions are new in C14b: an older server or a failure leaves the card usable without the region picker.
  const regions = useQuery({ queryKey: ["catalog", organization, "regions", language], queryFn: ({ signal }) => catalogueApi.lookup("REGION", { languageCode: language }, signal), staleTime: CATALOG_STALE_TIME, retry: false, enabled: area === "regional" });
  const [draft, setDraft] = useState<Draft | null>(null);
  const [reason, setReason] = useState("");
  const [saved, setSaved] = useState(false);
  useEffect(() => {
    if (settings.data && !draft) {
      const s = settings.data;
      setDraft({ country: s.defaultCountryCode, zone: s.defaultIanaTimeZoneId, language: s.defaultLanguageCode, date: s.defaultDateFormatPresetKey, number: s.defaultNumberFormatPresetKey, region: s.defaultRegionId ?? null });
    }
  }, [settings.data, draft]);

  const regionGoverned = area === "regional" && regions.isSuccess && regions.data.effectiveOptions !== null;

  const save = useMutation({
    // Each area saves on its own: this area's choices come from the form, the other area's from what was last saved.
    mutationFn: () => {
      const s = settings.data!;
      const d = draft!;
      const values =
        area === "regional"
          ? { defaultCountryCode: d.country, defaultIanaTimeZoneId: d.zone, defaultLanguageCode: s.defaultLanguageCode, defaultDateFormatPresetKey: d.date, defaultNumberFormatPresetKey: d.number }
          : { defaultCountryCode: s.defaultCountryCode, defaultIanaTimeZoneId: s.defaultIanaTimeZoneId, defaultLanguageCode: d.language, defaultDateFormatPresetKey: s.defaultDateFormatPresetKey, defaultNumberFormatPresetKey: s.defaultNumberFormatPresetKey };
      const region = area === "regional" && regionGoverned ? d.region : (s.defaultRegionId ?? null);
      const heads = expectedHeads(s, {
        REGION: regions.data?.policyRevision,
        COUNTRY: countries.data?.policyRevision,
        TIME_ZONE: zones.data?.policyRevision,
        LANGUAGE: languages.data?.policyRevision,
        DATE_FORMAT: dates.data?.policyRevision,
        NUMBER_FORMAT: numbers.data?.policyRevision,
      });
      const request: UpdateOrganizationSettingsRequest = {
        ...values,
        ...(regionGoverned || s.defaultRegionId !== undefined ? { defaultRegionId: region } : {}),
        ...(reason.trim() ? { reasonText: reason.trim() } : {}),
        ...(heads ? { expectedHeadRevisions: heads } : {}),
      };
      // The server's If-Match is the ORGANIZATION_DEFAULTS head revision (the GET's ETag), not the settings revision.
      const head = defaultsHeadRevision(s);
      if (head === undefined) {
        return Promise.reject(new Error("ORGANIZATION_DEFAULTS_HEAD_UNVERIFIED"));
      }
      return api.regional.updateSettings(request, head).then((r) => r.result);
    },
    onSuccess: async () => {
      setSaved(true);
      setDraft(null);
      setReason("");
      await Promise.all([queryClient.invalidateQueries({ queryKey: ["organization", organization, "settings"] }), queryClient.invalidateQueries({ queryKey: ["regional-preferences"] }), queryClient.invalidateQueries({ queryKey: ["catalog"] })]);
    },
  });

  const preview: FormattingSettings | null = useMemo(() => {
    if (!draft || !dates.data || !numbers.data) {
      return null;
    }
    return resolveFormatting({
      preferences: null,
      organization: { defaultIanaTimeZoneId: draft.zone, defaultLanguageCode: draft.language, defaultDateFormatPresetKey: draft.date, defaultNumberFormatPresetKey: draft.number },
      catalogs: { datePresets: dates.data.presets, numberPresets: numbers.data.presets },
    });
  }, [draft, dates.data, numbers.data]);

  const queries = [settings, countries, zones, languages, dates, numbers];
  const failed = queries.find((q) => q.isError);
  if (failed?.isError) {
    return <ErrorPanel error={failed.error} onRetry={() => void failed.refetch()} />;
  }
  const countryList = countries.data;
  const zoneList = zones.data;
  const languageList = languages.data;
  const dateList = dates.data;
  const numberList = numbers.data;
  if (queries.some((q) => q.isPending) || !draft || !preview || !settings.data || !countryList || !zoneList || !languageList || !dateList || !numberList) {
    return <LoadingBlock label={t("organizations.regional.loading")} />;
  }
  const headMissing = defaultsHeadRevision(settings.data) === undefined;
  const valid = !headMissing && draft.country && draft.zone && draft.language && draft.date && draft.number;
  const set = (patch: Partial<Draft>) => {
    setSaved(false);
    setDraft({ ...draft, ...patch });
  };
  const readOnly = !canManage;
  const regional = area === "regional";
  const disabledStatus = availabilityText("DisabledByOrganization", language);

  const countryLabelOf = (key: string, serverLabel: string) => countryLabel(key, serverLabel, countryList.effectiveOptions?.find((o) => o.key === key)?.parentKey ?? countryList.countries.find((c) => c.countryCode === key)?.geographicRegionCode, language);
  const countryOptions = pickerOptions(countryList, countryList.countries.map((c) => ({ key: c.countryCode, serverLabel: c.countryDisplayName })), countryLabelOf);
  const zoneOptions = pickerOptions(zoneList, zoneList.timeZones.map((z) => ({ key: z.ianaTimeZoneId, serverLabel: z.timeZoneDisplayName, contextPriority: z.contextPriority })), (key, serverLabel) => timeZoneOptionLabel(key, serverLabel, language));
  const dateOptions = pickerOptions(dateList, dateList.presets.map((p) => ({ key: p.dateFormatPresetKey, serverLabel: p.presetDisplayName })), (key, serverLabel) => presetLabel("date", key, serverLabel, language));
  const numberOptions = pickerOptions(numberList, numberList.presets.map((p) => ({ key: p.numberFormatPresetKey, serverLabel: p.presetDisplayName })), (key, serverLabel) => presetLabel("number", key, serverLabel, language));

  // A saved value the organization has since disabled: shown by the shared picker as a selected, non-selectable value with its status.
  const historical = (options: CatalogPickerOption[], response: Parameters<typeof storedKeyStatus>[0], value: string, label: string) =>
    options.some((o) => o.value === value) ? undefined : { label, textValue: label, status: storedKeyStatus(response, value) ?? "DisabledByOrganization" };
  const countryHistorical = historical(countryOptions, countryList, draft.country, countryLabel(draft.country, undefined, undefined, language));
  const zoneHistorical = historical(zoneOptions, zoneList, draft.zone, draft.zone);
  const dateHistorical = historical(dateOptions, dateList, draft.date, presetLabel("date", draft.date, undefined, language));
  const numberHistorical = historical(numberOptions, numberList, draft.number, presetLabel("number", draft.number, undefined, language));

  const regionOptions: CatalogPickerOption[] | null = regionGoverned
    ? [{ value: NO_REGION, label: t("organizations.regional.noRegion") }, ...(regions.data?.effectiveOptions ?? []).filter((o) => o.availabilityStatus === "Available").map((o) => ({ value: o.id, label: o.label, textValue: o.label, contextReason: o.contextReason, isDefault: o.isDefault }))]
    : null;
  const regionValue = draft.region ?? NO_REGION;
  const regionHistorical = regionOptions && !regionOptions.some((o) => o.value === regionValue) ? { label: t("organizations.regional.unknownRegion"), status: "DisabledByOrganization" } : undefined;

  // Languages: the server's order of the enabled languages (no client sort), or the legacy catalogue order for an older server.
  const languageEntries: { languageCode: string; nativeLanguageName: string; disabled: boolean }[] = Array.isArray(languageList.effectiveOptions)
    ? languageList.effectiveOptions.filter((o) => o.availabilityStatus === "Available").map((o) => ({ languageCode: o.key, nativeLanguageName: o.nativeName ?? o.label, disabled: false }))
    : sortedLanguages(languageList.languages).map((l) => ({ languageCode: l.languageCode, nativeLanguageName: l.nativeLanguageName, disabled: false }));
  const languageStale = Array.isArray(languageList.effectiveOptions) && !languageEntries.some((l) => l.languageCode === draft.language);
  if (languageStale) {
    const known = languageList.languages.find((l) => l.languageCode === draft.language);
    languageEntries.push({ languageCode: draft.language, nativeLanguageName: known?.nativeLanguageName ?? draft.language, disabled: true });
  }
  const stale = regional ? Boolean(countryHistorical || zoneHistorical || dateHistorical || numberHistorical || regionHistorical) : languageStale;

  const resetFromServer = () => {
    save.reset();
    setDraft(null);
    void Promise.all([queryClient.invalidateQueries({ queryKey: ["organization", organization, "settings"] }), queryClient.invalidateQueries({ queryKey: ["catalog"] })]);
  };

  return (
    <div className={regional ? "grid min-w-0 grid-cols-1 items-start gap-4 xl:grid-cols-[minmax(0,1fr)_28rem]" : "grid min-w-0 grid-cols-1 items-start gap-4"}>
      <Card variant="form" title={<span id="regional-defaults-heading">{regional ? t("organizations.regional.title") : t("organizations.language.title")}</span>} aria-labelledby="regional-defaults-heading">
        <p className="text-help text-muted">
          {regional ? t("organizations.regional.intro") : t("organizations.language.intro")}{" "}
          {/* G1 (G0 row 5): the long explanation of the default language sits behind an info popover instead of a permanent paragraph. */}
          {regional ? null : <InfoPopover label={t("organizations.language.helpLabel")}>{t("organizations.language.help")}</InfoPopover>}{" "}
          {settings.data.isSystemDefault ? <Badge tone="warning">{t("organizations.regional.notSaved")}</Badge> : <Badge tone="success">{t("organizations.regional.revision", { revision: formatter.number(settings.data.organizationSettingRevision) })}</Badge>}
        </p>
        {readOnly ? (
          <StatusMessage tone="info" title={t("organizations.regional.readOnlyTitle")}>
            {regional ? t("organizations.regional.readOnlyBody") : t("organizations.language.readOnlyBody")}
          </StatusMessage>
        ) : null}
        {headMissing && !readOnly ? (
          <StatusMessage tone="warning" title={t("organizations.regional.headMissingTitle")}>
            <p className="m-0">{t("organizations.regional.headMissingBody")}</p>
          </StatusMessage>
        ) : null}
        {stale ? (
          <StatusMessage tone="warning" title={t("organizations.regional.staleTitle")}>
            <p className="m-0">{t("organizations.regional.staleBody")}</p>
          </StatusMessage>
        ) : null}
        <form
          className="flex w-full min-w-0 max-w-xl flex-col gap-4"
          onSubmit={(event) => {
            event.preventDefault();
            if (valid && !readOnly) {
              save.mutate();
            }
          }}
        >
          {regional ? (
            <>
              {regionOptions ? (
                <CatalogOptionPicker
                  label={t("organizations.regional.region")}
                  value={regionValue}
                  disabled={readOnly}
                  helpText={t("organizations.regional.regionHelp")}
                  onValueChange={(value) => set({ region: value === NO_REGION ? null : value })}
                  options={regionOptions}
                  historical={regionHistorical}
                />
              ) : null}
              <CatalogOptionPicker label={t("organizations.regional.country")} value={draft.country} disabled={readOnly} helpText={t("organizations.regional.countryHelp")} onValueChange={(country) => set({ country })} options={countryOptions} historical={countryHistorical} />
              <CatalogOptionPicker
                label={t("organizations.regional.timeZone")}
                filterLabel={t("organizations.regional.timeZoneFilter")}
                noMatchText={t("organizations.regional.timeZoneNoMatch")}
                value={draft.zone}
                disabled={readOnly}
                helpText={t("organizations.regional.timeZoneHelp")}
                onValueChange={(zone) => set({ zone })}
                options={zoneOptions}
                historical={zoneHistorical}
              />
              <CatalogOptionPicker label={t("organizations.regional.dateFormat")} value={draft.date} disabled={readOnly} onValueChange={(date) => set({ date })} options={dateOptions} historical={dateHistorical} />
              <CatalogOptionPicker label={t("organizations.regional.numberFormat")} value={draft.number} disabled={readOnly} onValueChange={(number) => set({ number })} options={numberOptions} historical={numberHistorical} />
            </>
          ) : (
            // Every language picker lists the languages in the server's order by native name, each marked with its own
            // language and direction (AC-C14-26); radio buttons rather than a list box so that each name can carry its `lang`.
            <RadioGroup
              legend={t("organizations.language.legend")}
              value={draft.language}
              onValueChange={(value) => set({ language: value })}
              options={languageEntries.map((l) => ({
                value: l.languageCode,
                disabled: readOnly || l.disabled,
                label: l.disabled ? (
                  <>
                    <LanguageName code={l.languageCode} nativeName={l.nativeLanguageName} /> {t("organizations.regional.disabledMarker", { status: disabledStatus })}
                  </>
                ) : (
                  <LanguageName code={l.languageCode} nativeName={l.nativeLanguageName} />
                ),
              }))}
            />
          )}
          {readOnly ? null : (
            <>
              <TextArea label={t("organizations.regional.reason")} helpText={t("organizations.regional.reasonHelp")} rows={2} maxLength={500} value={reason} onChange={(event) => setReason(event.target.value)} />
              {save.isError ? <CatalogWriteProblem error={save.error} onReload={resetFromServer} onRetry={() => save.mutate()} /> : null}
              {saved ? <StatusMessage tone="success" title={regional ? t("organizations.regional.saved") : t("organizations.language.saved")} /> : null}
              <div>
                <Button type="submit" busy={save.isPending} disabled={!valid}>
                  {regional ? t("organizations.regional.save") : t("organizations.language.save")}
                </Button>
              </div>
            </>
          )}
        </form>
      </Card>
      {regional ? (
        <Section id="regional-preview" title={t("organizations.regional.previewTitle")} summary={t("organizations.regional.previewIntro")} rule={false}>
          <FormattingPreview settings={preview} />
        </Section>
      ) : null}
    </div>
  );
}

/** The ORGANIZATION_DEFAULTS head revision the save's If-Match carries; undefined when the server did not verify it. */
export function defaultsHeadRevision(settings: OrganizationSettingsResponse): number | undefined {
  const value = settings.headRevisions?.[ORGANIZATION_DEFAULTS_HEAD];
  return value !== undefined && value !== null && Number.isFinite(Number(value)) ? Number(value) : undefined;
}

/**
 * The expected revisions of every head the save validates against (multi-head CAS, M6): the defaults head from the settings response,
 * each catalogue head from the lookup the picker was built from (else from the settings response). Undefined for an older server.
 */
export function expectedHeads(settings: OrganizationSettingsResponse, lookups: Partial<Record<SettingsHead, number | string | null | undefined>>): Record<string, number> | undefined {
  const heads: Record<string, number> = {};
  for (const head of SETTINGS_HEADS) {
    const fromLookup = head === ORGANIZATION_DEFAULTS_HEAD ? undefined : lookups[head];
    const value = fromLookup ?? settings.headRevisions?.[head];
    if (value !== undefined && value !== null && Number.isFinite(Number(value))) {
      heads[head] = Number(value);
    }
  }
  return Object.keys(heads).length > 0 ? heads : undefined;
}
