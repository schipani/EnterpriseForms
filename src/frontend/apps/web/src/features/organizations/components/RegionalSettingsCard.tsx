import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { useRenderedLanguage } from "@enterpriseforms/i18n";
import { Badge, Button, Card, FormattingPreview, LoadingBlock, RadioGroup, Select, StatusMessage, SearchableSelect, resolveFormatting, useFormatter, type FormattingSettings } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useMemo, useState } from "react";
import { ErrorPanel } from "../../support";
import { LanguageName, countryLabel, presetLabel, sortedLanguages, timeZoneOptionLabel } from "../../user-preferences";
import { useText } from "../i18n";

type Draft = { country: string; zone: string; language: string; date: string; number: string };

/**
 * Organization regional defaults (PG-043): the country, IANA time zone, language, date and number presets that members use
 * unless they choose their own. Presentation only: nothing here changes stored instants, dates, numbers, permissions,
 * encryption or search. The Authority decides who may save (manage_configuration); Security Administrators and others read.
 * The list of zones puts the selected country's zones first, then the persisted order; every zone appears once.
 */
export function RegionalSettingsCard({ area = "regional" }: { area?: "regional" | "language" }) {
  const api = useApi();
  const t = useText();
  const language = useRenderedLanguage();
  const formatter = useFormatter();
  const session = useSession();
  const queryClient = useQueryClient();
  const canManage = session.hasCapability("organization.manage");
  const settings = useQuery({ queryKey: ["organization", "settings"], queryFn: () => api.regional.settings().then((r) => r.result) });
  const countries = useQuery({ queryKey: ["catalog", "countries"], queryFn: () => api.regional.countries().then((r) => r.result), staleTime: Infinity });
  const zones = useQuery({ queryKey: ["catalog", "time-zones"], queryFn: () => api.regional.timeZones(false).then((r) => r.result), staleTime: Infinity });
  const languages = useQuery({ queryKey: ["catalog", "languages"], queryFn: () => api.regional.languages().then((r) => r.result), staleTime: Infinity });
  const dates = useQuery({ queryKey: ["catalog", "date-formats"], queryFn: () => api.regional.dateFormats().then((r) => r.result), staleTime: Infinity });
  const numbers = useQuery({ queryKey: ["catalog", "number-formats"], queryFn: () => api.regional.numberFormats().then((r) => r.result), staleTime: Infinity });
  const [draft, setDraft] = useState<Draft | null>(null);
  const [saved, setSaved] = useState(false);
  useEffect(() => {
    if (settings.data && !draft) {
      setDraft({ country: settings.data.defaultCountryCode, zone: settings.data.defaultIanaTimeZoneId, language: settings.data.defaultLanguageCode, date: settings.data.defaultDateFormatPresetKey, number: settings.data.defaultNumberFormatPresetKey });
    }
  }, [settings.data, draft]);

  const save = useMutation({
    // Each area saves on its own: this area's choices come from the form, the other area's from what was last saved.
    mutationFn: () => {
      const s = settings.data!;
      const d = draft!;
      const request =
        area === "regional"
          ? { defaultCountryCode: d.country, defaultIanaTimeZoneId: d.zone, defaultLanguageCode: s.defaultLanguageCode, defaultDateFormatPresetKey: d.date, defaultNumberFormatPresetKey: d.number }
          : { defaultCountryCode: s.defaultCountryCode, defaultIanaTimeZoneId: s.defaultIanaTimeZoneId, defaultLanguageCode: d.language, defaultDateFormatPresetKey: s.defaultDateFormatPresetKey, defaultNumberFormatPresetKey: s.defaultNumberFormatPresetKey };
      return api.regional.updateSettings(request, Number(s.organizationSettingRevision)).then((r) => r.result);
    },
    onSuccess: async () => {
      setSaved(true);
      setDraft(null);
      await Promise.all([queryClient.invalidateQueries({ queryKey: ["organization", "settings"] }), queryClient.invalidateQueries({ queryKey: ["regional-preferences"] })]);
    },
  });

  const orderedZones = useMemo(() => {
    const list = zones.data?.timeZones ?? [];
    const country = draft?.country;
    return [...list].sort((a, b) => {
      const pa = country && a.countryCodes.includes(country) ? 0 : 1;
      const pb = country && b.countryCodes.includes(country) ? 0 : 1;
      return pa - pb || Number(a.timeZoneSortOrder) - Number(b.timeZoneSortOrder) || a.ianaTimeZoneId.localeCompare(b.ianaTimeZoneId, "en");
    });
  }, [zones.data, draft?.country]);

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
  const languageList = languages.data;
  const dateList = dates.data;
  const numberList = numbers.data;
  if (queries.some((q) => q.isPending) || !draft || !preview || !settings.data || !countryList || !languageList || !dateList || !numberList) {
    return <LoadingBlock label={t("organizations.regional.loading")} />;
  }
  const valid = draft.country && draft.zone && draft.language && draft.date && draft.number;
  const set = (patch: Partial<Draft>) => {
    setSaved(false);
    setDraft({ ...draft, ...patch });
  };
  const readOnly = !canManage;
  const regional = area === "regional";

  const languageEntries = sortedLanguages(languageList.languages);

  return (
    <div className={regional ? "grid min-w-0 grid-cols-1 items-start gap-4 xl:grid-cols-[minmax(0,1fr)_28rem]" : "grid min-w-0 grid-cols-1 items-start gap-4"}>
      <Card title={<span id="regional-defaults-heading">{regional ? t("organizations.regional.title") : t("organizations.language.title")}</span>} aria-labelledby="regional-defaults-heading">
        <p className="text-sm text-muted">
          {regional ? t("organizations.regional.intro") : t("organizations.language.intro")}{" "}
          {settings.data.isSystemDefault ? <Badge tone="warning">{t("organizations.regional.notSaved")}</Badge> : <Badge tone="success">{t("organizations.regional.revision", { revision: formatter.number(settings.data.organizationSettingRevision) })}</Badge>}
        </p>
        {readOnly ? (
          <StatusMessage tone="info" title={t("organizations.regional.readOnlyTitle")}>
            {regional ? t("organizations.regional.readOnlyBody") : t("organizations.language.readOnlyBody")}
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
            <Select
              label={t("organizations.regional.country")}
              value={draft.country}
              disabled={readOnly}
              helpText={t("organizations.regional.countryHelp")}
              onValueChange={(country) => set({ country })}
              options={countryList.countries.map((c) => ({ value: c.countryCode, label: countryLabel(c.countryCode, c.countryDisplayName, c.geographicRegionCode, language) }))}
            />
            <SearchableSelect
              label={t("organizations.regional.timeZone")}
              filterLabel={t("organizations.regional.timeZoneFilter")}
              noMatchText={t("organizations.regional.timeZoneNoMatch")}
              value={draft.zone}
              disabled={readOnly}
              helpText={t("organizations.regional.timeZoneHelp")}
              onValueChange={(zone) => set({ zone })}
              options={orderedZones.map((z) => ({ value: z.ianaTimeZoneId, label: timeZoneOptionLabel(z.ianaTimeZoneId, z.timeZoneDisplayName, language) }))}
            />
            <Select label={t("organizations.regional.dateFormat")} value={draft.date} disabled={readOnly} onValueChange={(date) => set({ date })} options={dateList.presets.map((p) => ({ value: p.dateFormatPresetKey, label: presetLabel("date", p.dateFormatPresetKey, p.presetDisplayName, language) }))} />
            <Select label={t("organizations.regional.numberFormat")} value={draft.number} disabled={readOnly} onValueChange={(number) => set({ number })} options={numberList.presets.map((p) => ({ value: p.numberFormatPresetKey, label: presetLabel("number", p.numberFormatPresetKey, p.presetDisplayName, language) }))} />
            </>
          ) : (
            // Every language picker lists the ten languages in the catalog's sort order by native name, each marked with its own
            // language and direction (AC-C14-26); radio buttons rather than a list box so that each name can carry its `lang`.
            <RadioGroup
              legend={t("organizations.language.legend")}
              helpText={t("organizations.language.help")}
              value={draft.language}
              onValueChange={(language) => set({ language })}
              options={languageEntries.map((l) => ({ value: l.languageCode, disabled: readOnly, label: <LanguageName code={l.languageCode} nativeName={l.nativeLanguageName} /> }))}
            />
          )}
          {readOnly ? null : (
            <>
              {save.isError ? <ErrorPanel error={save.error} /> : null}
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
        <Card title={<span id="regional-preview-heading">{t("organizations.regional.previewTitle")}</span>} aria-labelledby="regional-preview-heading">
          <p className="text-sm text-muted">{t("organizations.regional.previewIntro")}</p>
          <FormattingPreview settings={preview} />
        </Card>
      ) : null}
    </div>
  );
}
