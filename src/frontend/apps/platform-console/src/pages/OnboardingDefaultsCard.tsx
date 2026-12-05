import { Card, LoadingBlock, Select, SearchableSelect, StatusMessage } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { useEffect, useMemo } from "react";
import { consoleApi, type OnboardingDefaultsInput, type OnboardingDefaultsSuggestion, type ReferenceName } from "../api/client";
import { forcedLanguages, normalizeSelection } from "../app/languageEntitlement";
import { useConsoleSession } from "../app/session";
import { useText } from "../i18n";
import { getConsoleLanguage } from "../i18n/language";
import { ErrorStatus } from "./DecisionParts";
import { LanguageChecklist } from "./LanguageChecklist";

/** The form state of the regional defaults: the explicit country, an optional region and the editable proposal (C14b, OD-C14b-8 A). */
export interface DefaultsState {
  countryCode: string;
  regionId: string | null;
  ianaTimeZoneId: string;
  languageCode: string;
  dateFormatPresetKey: string;
  numberFormatPresetKey: string;
  /** BL-LANG-01: the languages available to the organization, in the catalogue's order (all of them until the operator narrows it). */
  permittedLanguageCodes: string[];
  /** The country the proposal below was derived for; a changed country re-derives it. */
  proposedFor: string;
}

export const emptyDefaults = (): DefaultsState => ({ countryCode: "", regionId: null, ianaTimeZoneId: "", languageCode: "", dateFormatPresetKey: "", numberFormatPresetKey: "", permittedLanguageCodes: [], proposedFor: "" });

export const defaultsComplete = (d: DefaultsState): boolean =>
  d.countryCode !== "" && d.proposedFor === d.countryCode && d.ianaTimeZoneId !== "" && d.languageCode !== "" && d.dateFormatPresetKey !== "" && d.numberFormatPresetKey !== "" && d.permittedLanguageCodes.includes("en") && d.permittedLanguageCodes.includes(d.languageCode);

export const toDefaultsInput = (d: DefaultsState): OnboardingDefaultsInput => ({
  countryCode: d.countryCode,
  regionId: d.regionId,
  ianaTimeZoneId: d.ianaTimeZoneId,
  languageCode: d.languageCode,
  dateFormatPresetKey: d.dateFormatPresetKey,
  numberFormatPresetKey: d.numberFormatPresetKey,
  permittedLanguageCodes: d.permittedLanguageCodes,
});

const NO_REGION = "none";
/** A fixed sample instant near a daylight-saving boundary (2026-03-08 12:30 UTC), so the preview shows the zone's rule at work. */
const SAMPLE_INSTANT = Date.UTC(2026, 2, 8, 12, 30);

const pick = (name: ReferenceName, language: "en" | "fr") => (language === "fr" ? name.french : name.english);

/**
 * PG-073: the regional defaults of the new organization. The operator chooses the country (required); the Console proposes the zone,
 * language, date and number presets from the verified reference catalogue; every proposal is editable and validated again by the
 * Console and recorded in the statement both approving operators sign. Changing the country proposes afresh.
 */
export function OnboardingDefaultsCard({ value, onChange, showErrors, disabled }: { value: DefaultsState; onChange: (next: DefaultsState) => void; showErrors: boolean; disabled: boolean }) {
  const t = useText();
  const language = getConsoleLanguage();
  const { touch, handleError } = useConsoleSession();
  const reference = useQuery({ queryKey: ["onboarding-defaults-reference"], queryFn: () => consoleApi.onboardingDefaultsReference(), staleTime: 300_000 });
  const suggestion = useQuery({
    queryKey: ["onboarding-defaults-suggestion", value.countryCode],
    queryFn: () => consoleApi.onboardingDefaultsSuggestion(value.countryCode),
    enabled: value.countryCode !== "",
    staleTime: 300_000,
  });

  useEffect(() => {
    if (reference.isSuccess) {
      touch();
    }
  }, [reference.isSuccess, reference.dataUpdatedAt, touch]);
  useEffect(() => {
    if (reference.isError) {
      handleError(reference.error);
    }
  }, [reference.isError, reference.error, handleError]);
  useEffect(() => {
    if (suggestion.isError) {
      handleError(suggestion.error);
    }
  }, [suggestion.isError, suggestion.error, handleError]);

  // Apply the proposal once per chosen country (the operator's later edits are kept until the country changes).
  const proposal: OnboardingDefaultsSuggestion | undefined = suggestion.data?.countryCode === value.countryCode ? suggestion.data : undefined;
  const data = reference.data;
  useEffect(() => {
    if (proposal && data && value.proposedFor !== value.countryCode) {
      // The permitted languages start as every supported language (kept when the country changes), plus the proposed default.
      const order = data.languages.map((l) => l.languageCode);
      onChange({
        countryCode: value.countryCode,
        regionId: null,
        ianaTimeZoneId: proposal.ianaTimeZoneId,
        languageCode: proposal.languageCode,
        dateFormatPresetKey: proposal.dateFormatPresetKey,
        numberFormatPresetKey: proposal.numberFormatPresetKey,
        permittedLanguageCodes: normalizeSelection(order, value.permittedLanguageCodes.length > 0 ? value.permittedLanguageCodes : order, forcedLanguages(proposal.languageCode)),
        proposedFor: value.countryCode,
      });
    }
  }, [proposal, data, value.countryCode, value.proposedFor, value.permittedLanguageCodes, onChange]);

  const countryOptions = useMemo(() => (data?.countries ?? []).map((c) => ({ value: c.countryCode, label: pick(c.name, language), textValue: pick(c.name, language) })), [data, language]);
  const country = data?.countries.find((c) => c.countryCode === value.countryCode);
  const region = data?.regions.find((r) => r.regionId === country?.regionId);
  const regionOptions = region ? [{ value: NO_REGION, label: t("console.onboardingNew.region.none") }, { value: region.regionId, label: pick(region.name, language) }] : [];
  const zoneNames = useMemo(() => new Map((data?.zones ?? []).map((z) => [z.ianaTimeZoneId, pick(z.name, language)])), [data, language]);
  const zoneOptions = (proposal?.zoneOrder ?? []).map((z) => {
    const label = `${zoneNames.get(z.ianaTimeZoneId) ?? z.ianaTimeZoneId} (${z.ianaTimeZoneId})`;
    return { value: z.ianaTimeZoneId, label, textValue: label };
  });
  const languageOptions = (data?.languages ?? []).map((l) => ({ value: l.languageCode, label: `${pick(l.name, language)} (${l.nativeName})`, textValue: pick(l.name, language) }));
  const dateOptions = (data?.datePresets ?? []).map((p) => ({ value: p.presetKey, label: pick(p.name, language), textValue: pick(p.name, language) }));
  const numberOptions = (data?.numberPresets ?? []).map((p) => ({ value: p.presetKey, label: `${pick(p.name, language)} — ${p.example ?? ""}`, textValue: pick(p.name, language) }));

  const ready = defaultsComplete(value) && data !== undefined;
  const preview = useMemo(() => {
    if (!ready || !data) {
      return null;
    }
    const datePreset = data.datePresets.find((p) => p.presetKey === value.dateFormatPresetKey);
    const numberPreset = data.numberPresets.find((p) => p.presetKey === value.numberFormatPresetKey);
    if (!datePreset || !numberPreset) {
      return null;
    }
    try {
      const date = new Intl.DateTimeFormat(datePreset.localeTag, {
        timeZone: value.ianaTimeZoneId,
        year: "numeric",
        month: value.dateFormatPresetKey.includes("text") ? "short" : "2-digit",
        day: "2-digit",
        hour: "2-digit",
        minute: "2-digit",
        hourCycle: value.dateFormatPresetKey.endsWith("12h") ? "h12" : "h23",
        timeZoneName: "short",
      }).format(SAMPLE_INSTANT);
      const number = new Intl.NumberFormat(numberPreset.localeTag, { minimumFractionDigits: 2 }).format(-1234.56);
      return { date, number };
    } catch {
      return null;
    }
  }, [ready, data, value.dateFormatPresetKey, value.numberFormatPresetKey, value.ianaTimeZoneId]);

  const countryError = showErrors && value.countryCode === "" ? t("console.onboardingNew.country.required") : undefined;
  return (
    <Card title={t("console.onboardingNew.defaults.title")}>
      <p className="text-sm text-muted">{t("console.onboardingNew.defaults.intro")}</p>
      {reference.isLoading ? <LoadingBlock label={t("console.onboardingNew.defaults.loading")} /> : null}
      {reference.isError ? <ErrorStatus error={reference.error} /> : null}
      {data ? (
        <>
          <p className="text-help">{t("console.onboardingNew.defaults.catalogue", { version: data.catalogVersion, tzdb: data.tzdbVersion })}</p>
          <div className="grid gap-3 sm:grid-cols-2">
            <Select
              label={t("console.onboardingNew.country")}
              required
              value={value.countryCode || undefined}
              onValueChange={(countryCode) => onChange({ ...emptyDefaults(), countryCode, permittedLanguageCodes: value.permittedLanguageCodes })}
              options={countryOptions}
              error={countryError}
              helpText={t("console.onboardingNew.country.help")}
              disabled={disabled}
            />
            {regionOptions.length > 0 ? (
              <Select
                label={t("console.onboardingNew.region")}
                value={value.regionId ?? NO_REGION}
                onValueChange={(next) => onChange({ ...value, regionId: next === NO_REGION ? null : next })}
                options={regionOptions}
                helpText={t("console.onboardingNew.region.help")}
                disabled={disabled}
              />
            ) : null}
          </div>
          {value.countryCode !== "" && !proposal && suggestion.isLoading ? <LoadingBlock label={t("console.onboardingNew.defaults.proposing")} /> : null}
          {suggestion.isError ? <ErrorStatus error={suggestion.error} /> : null}
          {proposal && value.proposedFor === value.countryCode ? (
            <>
              <p className="text-sm font-semibold">{t("console.onboardingNew.defaults.editable")}</p>
              <div className="grid gap-3 sm:grid-cols-2">
                <SearchableSelect
                  label={t("console.onboardingNew.zone")}
                  required
                  filterLabel={t("console.onboardingNew.zone.filter")}
                  value={value.ianaTimeZoneId}
                  onValueChange={(ianaTimeZoneId) => onChange({ ...value, ianaTimeZoneId })}
                  options={zoneOptions}
                  helpText={t("console.onboardingNew.zone.help")}
                  disabled={disabled}
                />
                <Select
                  label={t("console.onboardingNew.language")}
                  required
                  value={value.languageCode}
                  onValueChange={(languageCode) => onChange({ ...value, languageCode, permittedLanguageCodes: normalizeSelection(data.languages.map((l) => l.languageCode), value.permittedLanguageCodes, forcedLanguages(languageCode)) })}
                  options={languageOptions} helpText={t("console.onboardingNew.language.help")}
                  disabled={disabled}
                />
                <Select label={t("console.onboardingNew.datePreset")} required value={value.dateFormatPresetKey} onValueChange={(dateFormatPresetKey) => onChange({ ...value, dateFormatPresetKey })} options={dateOptions} disabled={disabled} />
                <Select label={t("console.onboardingNew.numberPreset")} required value={value.numberFormatPresetKey} onValueChange={(numberFormatPresetKey) => onChange({ ...value, numberFormatPresetKey })} options={numberOptions} disabled={disabled} />
              </div>
              <LanguageChecklist
                choices={data.languages}
                selected={value.permittedLanguageCodes}
                defaultLanguageCode={value.languageCode}
                onChange={(permittedLanguageCodes) => onChange({ ...value, permittedLanguageCodes })}
                helpText={t("console.languages.onboardingHelp")}
                disabled={disabled}
              />
              {preview ? (
                <StatusMessage tone="info" title={t("console.onboardingNew.preview.title")}>
                  <span className="block">{t("console.onboardingNew.preview.date", { sample: preview.date })}</span>
                  <span className="block">{t("console.onboardingNew.preview.number", { sample: preview.number })}</span>
                </StatusMessage>
              ) : null}
            </>
          ) : null}
        </>
      ) : null}
    </Card>
  );
}
