import { Card, DescriptionList, LoadingBlock } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { consoleApi, type ReferenceName } from "../api/client";
import { formatList } from "../app/format";
import { useText } from "../i18n";
import { getConsoleLanguage } from "../i18n/language";
import { languageName } from "./LanguageChecklist";

/** The confirmed regional defaults frozen in an onboarding statement (snake_case canonical JSON); `null` when the request carries none. */
export interface StatementDefaults {
  countryCode: string;
  regionId: string | null;
  ianaTimeZoneId: string;
  languageCode: string;
  dateFormatPresetKey: string;
  numberFormatPresetKey: string;
  /** BL-LANG-01: the languages permitted for the organization; `null` when the statement carries none (unrestricted). */
  permittedLanguageCodes: string[] | null;
}

const text = (value: unknown): string | null => (typeof value === "string" && value !== "" ? value : null);

/** Reads `initial_organization_defaults` from the Authority's statement JSON; malformed or absent input yields `null` (never throws). */
export function parseStatementDefaults(statementJson: string): StatementDefaults | null {
  try {
    const raw = (JSON.parse(statementJson) as { initial_organization_defaults?: Record<string, unknown> | null }).initial_organization_defaults;
    if (!raw || typeof raw !== "object") {
      return null;
    }
    const countryCode = text(raw.default_country_code);
    const ianaTimeZoneId = text(raw.default_iana_time_zone_id);
    const languageCode = text(raw.default_language_code);
    const dateFormatPresetKey = text(raw.default_date_format_preset_key);
    const numberFormatPresetKey = text(raw.default_number_format_preset_key);
    if (!countryCode || !ianaTimeZoneId || !languageCode || !dateFormatPresetKey || !numberFormatPresetKey) {
      return null;
    }
    const permitted = Array.isArray(raw.permitted_language_codes) ? raw.permitted_language_codes.filter((code): code is string => typeof code === "string" && code !== "") : null;
    return { countryCode, regionId: text(raw.default_region_id), ianaTimeZoneId, languageCode, dateFormatPresetKey, numberFormatPresetKey, permittedLanguageCodes: permitted && permitted.length > 0 ? permitted : null };
  } catch {
    return null;
  }
}

const pick = (name: ReferenceName | undefined, language: "en" | "fr", fallback: string) => (name ? (language === "fr" ? name.french : name.english) : fallback);

/**
 * PG-074: what the approvers are approving — the explicit country and confirmed regional defaults of the new organization, read from the
 * statement both operators sign. Names come from the Console's verified reference data; a code is shown as is when it is not listed.
 */
export function OnboardingRequestDefaults({ statementJson }: { statementJson: string }) {
  const t = useText();
  const language = getConsoleLanguage();
  const defaults = parseStatementDefaults(statementJson);
  const reference = useQuery({ queryKey: ["onboarding-defaults-reference"], queryFn: () => consoleApi.onboardingDefaultsReference(), staleTime: 300_000, enabled: defaults !== null });
  if (!defaults) {
    return (
      <Card title={t("console.onboardingNew.defaults.title")}>
        <p className="text-sm">{t("console.onboardingDetail.defaults.none")}</p>
      </Card>
    );
  }
  const data = reference.data;
  const country = data?.countries.find((c) => c.countryCode === defaults.countryCode);
  const region = data?.regions.find((r) => r.regionId === (defaults.regionId ?? country?.regionId));
  const zone = data?.zones.find((z) => z.ianaTimeZoneId === defaults.ianaTimeZoneId);
  const lang = data?.languages.find((l) => l.languageCode === defaults.languageCode);
  const date = data?.datePresets.find((p) => p.presetKey === defaults.dateFormatPresetKey);
  const number = data?.numberPresets.find((p) => p.presetKey === defaults.numberFormatPresetKey);
  const code = (name: string, id: string) => (name === id ? id : `${name} (${id})`);
  return (
    <Card title={t("console.onboardingNew.defaults.title")}>
      <p className="text-sm text-muted">{t("console.onboardingDetail.defaults.note")}</p>
      {reference.isLoading ? <LoadingBlock label={t("console.onboardingNew.defaults.loading")} /> : null}
      <DescriptionList
        items={[
          { term: t("console.onboardingNew.country"), detail: code(pick(country?.name, language, defaults.countryCode), defaults.countryCode) },
          ...(defaults.regionId && region ? [{ term: t("console.onboardingDetail.defaults.region"), detail: pick(region.name, language, defaults.regionId) }] : []),
          { term: t("console.onboardingNew.zone"), detail: code(pick(zone?.name, language, defaults.ianaTimeZoneId), defaults.ianaTimeZoneId) },
          { term: t("console.onboardingNew.language"), detail: lang ? `${pick(lang.name, language, defaults.languageCode)} (${lang.nativeName})` : defaults.languageCode },
          {
            term: t("console.languages.permitted"),
            detail: defaults.permittedLanguageCodes ? formatList(defaults.permittedLanguageCodes.map((languageCode) => languageName(data?.languages ?? [], languageCode))) : t("console.languages.unrestricted"),
          },
          { term: t("console.onboardingNew.datePreset"), detail: pick(date?.name, language, defaults.dateFormatPresetKey) },
          { term: t("console.onboardingNew.numberPreset"), detail: number ? `${pick(number.name, language, defaults.numberFormatPresetKey)}${number.example ? ` — ${number.example}` : ""}` : defaults.numberFormatPresetKey },
        ]}
      />
    </Card>
  );
}
