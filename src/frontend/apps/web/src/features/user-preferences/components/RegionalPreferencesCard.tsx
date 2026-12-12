import { OperationError, presentError, useApi } from "@enterpriseforms/app-runtime";
import type { UserPreferencesResponse } from "@enterpriseforms/api-client";
import { unavailableOptionsOf } from "@enterpriseforms/form-renderer";
import { Button, CatalogOptionPicker, Card, FormattingPreview, LinkButton, LoadingBlock, RadioGroup, Section, StatusMessage, availabilityStatusText, readBrowserEnvironment, resolveFormatting, resolveFormattingWithNotices, useToast, type FormattingNotice, type FormattingSetting, type RegionalPreferenceInput } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { renderedInterfaceLanguage, useRenderedLanguage } from "@enterpriseforms/i18n";
import { useEffect, useMemo, useState } from "react";
import { ErrorPanel } from "../../support";
import { formattingAvailability, pickerOptions, storedKeyStatus, useCatalog } from "../catalog/effectiveCatalog";
import { lookup, useText } from "../i18n";
import { LanguageName, presetLabel, sentenceWith, sortedLanguages, timeZoneName, timeZoneOptionLabel } from "./regionalNames";

type Mode = "OrganizationDefault" | "BrowserDefault" | "Explicit";
type Draft = { timeZone: Mode; zone: string; date: Mode; dateKey: string; number: Mode; numberKey: string; language: Mode; languageCode: string };

const toDraft = (p: UserPreferencesResponse): Draft => ({
  timeZone: p.timeZonePreferenceMode as Mode,
  zone: p.ianaTimeZoneId ?? p.organizationDefaults.defaultIanaTimeZoneId,
  date: p.dateFormatPreferenceMode as Mode,
  dateKey: p.dateFormatPresetKey ?? p.organizationDefaults.defaultDateFormatPresetKey,
  number: p.numberFormatPreferenceMode as Mode,
  numberKey: p.numberFormatPresetKey ?? p.organizationDefaults.defaultNumberFormatPresetKey,
  language: p.languagePreferenceMode as Mode,
  languageCode: p.languageCode ?? p.organizationDefaults.defaultLanguageCode,
});

const toInput = (d: Draft): RegionalPreferenceInput => ({
  timeZonePreferenceMode: d.timeZone,
  ianaTimeZoneId: d.timeZone === "Explicit" ? d.zone : null,
  dateFormatPreferenceMode: d.date,
  dateFormatPresetKey: d.date === "Explicit" ? d.dateKey : null,
  numberFormatPreferenceMode: d.number,
  numberFormatPresetKey: d.number === "Explicit" ? d.numberKey : null,
  languagePreferenceMode: d.language,
  languageCode: d.language === "Explicit" ? d.languageCode : null,
});

/** The setting a server field path names (`ianaTimeZoneId`, `dateFormatPresetKey`, …), for the per-setting refusal (§4G). */
function settingOfPath(path: string): FormattingSetting | undefined {
  const lower = path.toLowerCase();
  return lower.includes("timezone") ? "timeZone" : lower.includes("dateformat") ? "dateFormat" : lower.includes("numberformat") ? "numberFormat" : lower.includes("language") ? "language" : undefined;
}

/**
 * Personal regional preferences (PG-007): time zone, date format, number format and language, each independently
 * "organization default", "browser settings" or an explicit choice. Presentation only (nothing stored changes); only the
 * signed-in user's own row is written. Browser values are shown for transparency and are never saved.
 *
 * Phase C14b (§4G, WP-0 §3.6): explicit choices are offered from the organization's enabled options only, in the server's order.
 * A saved Explicit value the organization has since disabled stays saved and is shown as "Disabled by organization" while the
 * organization default formats meanwhile; it blocks the next save of that area until it is replaced (also when only another
 * setting changed). A BrowserDefault that resolves to a disabled value shows a notice and uses the organization default.
 *
 * UX modernization P1 (G7): the post-save confirmation is a toast from the app shell's single queue (standard section 11). The
 * refusals and the "not yet saved" notices stay inline because they ask for an action; errors never toast.
 */
export function RegionalPreferencesCard({ area = "regional" }: { area?: "regional" | "language" }) {
  const api = useApi();
  const t = useText();
  const toast = useToast();
  const language = useRenderedLanguage();
  const queryClient = useQueryClient();
  const prefs = useQuery({ queryKey: ["regional-preferences"], queryFn: () => api.regional.preferences().then((r) => r.result), staleTime: 60_000 });
  const zones = useCatalog("timeZones");
  const languages = useCatalog("languages");
  const dates = useCatalog("dateFormats");
  const numbers = useCatalog("numberFormats");
  const [draft, setDraft] = useState<Draft | null>(null);
  const [blocked, setBlocked] = useState<Partial<Record<FormattingSetting, true>>>({});
  const browser = useMemo(() => readBrowserEnvironment(), []);
  useEffect(() => {
    if (prefs.data && !draft) {
      setDraft(toDraft(prefs.data));
    }
  }, [prefs.data, draft]);

  const save = useMutation({
    mutationFn: () => {
      // Each area saves on its own: this area's choices come from the form, the other area's from what was last saved.
      const saved = toInput(toDraft(prefs.data!));
      const edited = toInput(draft!);
      const input =
        area === "regional"
          ? { ...saved, timeZonePreferenceMode: edited.timeZonePreferenceMode, ianaTimeZoneId: edited.ianaTimeZoneId, dateFormatPreferenceMode: edited.dateFormatPreferenceMode, dateFormatPresetKey: edited.dateFormatPresetKey, numberFormatPreferenceMode: edited.numberFormatPreferenceMode, numberFormatPresetKey: edited.numberFormatPresetKey }
          : { ...saved, languagePreferenceMode: edited.languagePreferenceMode, languageCode: edited.languageCode };
      return api.regional
        .updatePreferences(
          {
            timeZonePreferenceMode: input.timeZonePreferenceMode,
            ianaTimeZoneId: input.ianaTimeZoneId ?? null,
            dateFormatPreferenceMode: input.dateFormatPreferenceMode,
            dateFormatPresetKey: input.dateFormatPresetKey ?? null,
            numberFormatPreferenceMode: input.numberFormatPreferenceMode,
            numberFormatPresetKey: input.numberFormatPresetKey ?? null,
            languagePreferenceMode: input.languagePreferenceMode,
            languageCode: input.languageCode ?? null,
          },
          Number(prefs.data!.preferenceRevision),
        )
        .then((r) => r.result);
    },
    onSuccess: (result) => {
      // The confirmation is read in the language that applies AFTER this save (a saved language change confirms in the new language,
      // as the inline message did when it re-rendered); the shell applies the saved language to the formatting store only on its
      // next render, so the toast resolves it from the saved result itself.
      const nextLanguage = dates.data && numbers.data ? resolveFormatting({ preferences: toInput(toDraft(result)), organization: result.organizationDefaults, catalogs: { datePresets: dates.data.presets, numberPresets: numbers.data.presets }, browser }).language : undefined;
      toast.show({ tone: "success", text: lookup("userPreferences.regional.saved", undefined, renderedInterfaceLanguage(nextLanguage)) ?? t("userPreferences.regional.saved") });
      setBlocked({});
      queryClient.setQueryData(["regional-preferences"], result);
      setDraft(toDraft(result));
    },
    onError: (error) => {
      // PREFERENCE_VALUE_DISABLED (§4G): the refusal names each setting whose saved value the organization disabled.
      const presented = presentError(error);
      if (presented.code !== "ORGANIZATION_OPTION_DISABLED") {
        return;
      }
      const problem = error instanceof OperationError ? error.problem : undefined;
      const next: Partial<Record<FormattingSetting, true>> = {};
      for (const path of [...unavailableOptionsOf(problem).map((entry) => entry.fieldPath), ...presented.fieldKeys]) {
        const setting = settingOfPath(path);
        if (setting) {
          next[setting] = true;
        }
      }
      setBlocked(next);
      // The refused value may have been disabled after this page loaded: refresh what is offered and the saved statuses.
      void queryClient.invalidateQueries({ queryKey: ["catalog"] });
      void queryClient.invalidateQueries({ queryKey: ["regional-preferences"] });
    },
  });

  const resolved = useMemo(() => {
    if (!draft || !prefs.data || !dates.data || !numbers.data) {
      return null;
    }
    const savedInput = toInput(toDraft(prefs.data));
    const draftInput = toInput(draft);
    // A server status describes the SAVED value only: it applies while the draft still holds that value.
    const explicitStatuses = {
      timeZone: draftInput.ianaTimeZoneId === savedInput.ianaTimeZoneId ? prefs.data.timeZoneAvailabilityStatus : undefined,
      dateFormat: draftInput.dateFormatPresetKey === savedInput.dateFormatPresetKey ? prefs.data.dateFormatAvailabilityStatus : undefined,
      numberFormat: draftInput.numberFormatPresetKey === savedInput.numberFormatPresetKey ? prefs.data.numberFormatAvailabilityStatus : undefined,
      language: draftInput.languageCode === savedInput.languageCode ? prefs.data.languageAvailabilityStatus : undefined,
    };
    return resolveFormattingWithNotices({
      preferences: draftInput,
      organization: prefs.data.organizationDefaults,
      catalogs: { datePresets: dates.data.presets, numberPresets: numbers.data.presets },
      browser,
      availability: formattingAvailability({ timeZones: zones.data, dateFormats: dates.data, numberFormats: numbers.data, languages: languages.data }, explicitStatuses),
    });
  }, [draft, prefs.data, dates.data, numbers.data, zones.data, languages.data, browser]);

  const queries = [prefs, zones, languages, dates, numbers];
  const failed = queries.find((q) => q.isError);
  if (failed?.isError) {
    return <ErrorPanel error={failed.error} onRetry={() => void failed.refetch()} />;
  }
  const zoneList = zones.data;
  const languageList = languages.data;
  const dateList = dates.data;
  const numberList = numbers.data;
  if (queries.some((q) => q.isPending) || !draft || !resolved || !prefs.data || !zoneList || !languageList || !dateList || !numberList) {
    return <LoadingBlock label={t("userPreferences.regional.loading")} />;
  }
  const preview = resolved.settings;
  const regional = area === "regional";
  const areaSettings: FormattingSetting[] = regional ? ["timeZone", "dateFormat", "numberFormat"] : ["language"];
  const notices = resolved.notices.filter((notice) => areaSettings.includes(notice.setting));
  const org = prefs.data.organizationDefaults;
  const zoneServerName = (id: string) => zoneList.timeZones.find((z) => z.ianaTimeZoneId === id)?.timeZoneDisplayName;
  const zoneName = (id: string) => timeZoneName(id, zoneServerName(id), language);
  const datePreset = (key: string) => presetLabel("date", key, dateList.presets.find((p) => p.dateFormatPresetKey === key)?.presetDisplayName, language);
  const numberPreset = (key: string) => presetLabel("number", key, numberList.presets.find((p) => p.numberFormatPresetKey === key)?.presetDisplayName, language);
  const languageEntries = sortedLanguages(languageList.languages);
  const nativeName = (code: string) => languageEntries.find((l) => l.languageCode === code)?.nativeLanguageName ?? code;
  const set = (patch: Partial<Draft>) => {
    setBlocked({});
    setDraft({ ...draft, ...patch });
  };
  const notAvailable = t("userPreferences.regional.notAvailable");
  const browserLocale = browser.languages[0] ?? notAvailable;
  const settingName = (setting: FormattingSetting) => t(`userPreferences.availability.setting.${setting}`);
  // The status of the draft's Explicit value: the server's for the saved value, else whether the organization enables it now.
  const statusOf = (setting: FormattingSetting): string | undefined => resolved.notices.find((notice) => notice.setting === setting && notice.source === "Explicit")?.status;
  const zoneStatus = draft.timeZone === "Explicit" ? (statusOf("timeZone") ?? storedKeyStatus(zoneList, draft.zone)) : undefined;
  const dateStatus = draft.date === "Explicit" ? (statusOf("dateFormat") ?? storedKeyStatus(dateList, draft.dateKey)) : undefined;
  const numberStatus = draft.number === "Explicit" ? (statusOf("numberFormat") ?? storedKeyStatus(numberList, draft.numberKey)) : undefined;
  const languageStatus = draft.language === "Explicit" ? (statusOf("language") ?? storedKeyStatus(languageList, draft.languageCode)) : undefined;
  const errorFor = (setting: FormattingSetting, status: string | undefined) => (status || blocked[setting] ? t("userPreferences.availability.blocked") : undefined);
  // Review M-1: every save rewrites all four settings, so a disabled value held on the OTHER page blocks this page's save too. It is
  // checked here as well and shown with the setting named and a link to the page that holds it — never a silent failure.
  const held: Array<[FormattingSetting, string | undefined]> = [["timeZone", zoneStatus], ["dateFormat", dateStatus], ["numberFormat", numberStatus], ["language", languageStatus]];
  const onThisPage = (setting: FormattingSetting) => areaSettings.includes(setting);
  const otherPageSettings = held.filter(([setting, status]) => !onThisPage(setting) && (status !== undefined || blocked[setting] === true)).map(([setting]) => setting);
  const presented = save.isError ? presentError(save.error) : null;
  const pending = presented?.code === "CATALOG_POLICY_PENDING";
  // The refusal is shown by the fields that hold it (this page) or by the other-page message; the generic panel otherwise.
  const refusedForAvailability = presented?.code === "ORGANIZATION_OPTION_DISABLED" && Object.keys(blocked).length > 0;
  // The organization's language is shown by its native name, in its own language and direction (AC-C14-26).
  const organizationLanguage = sentenceWith((slot) => t("userPreferences.regional.mode.organization", { value: slot }), <LanguageName code={org.defaultLanguageCode} nativeName={nativeName(org.defaultLanguageCode)} withInterfaceName={false} />);
  const zoneOptions = pickerOptions(
    zoneList,
    zoneList.timeZones.map((z) => ({ key: z.ianaTimeZoneId, serverLabel: z.timeZoneDisplayName, contextPriority: z.contextPriority })),
    (key) => timeZoneOptionLabel(key, zoneServerName(key), language),
  );
  const dateOptions = pickerOptions(dateList, dateList.presets.map((p) => ({ key: p.dateFormatPresetKey, serverLabel: p.presetDisplayName })), (key) => datePreset(key));
  const numberOptions = pickerOptions(numberList, numberList.presets.map((p) => ({ key: p.numberFormatPresetKey, serverLabel: p.presetDisplayName })), (key) => numberPreset(key));
  const enabledLanguages = new Set(pickerOptions(languageList, languageEntries.map((l) => ({ key: l.languageCode, serverLabel: l.nativeLanguageName })), (key) => key).map((option) => option.value));
  // Review N-4: the server's order (`effectiveOptions`), never a client re-sort; a saved disabled language is kept after them, marked.
  const languageOrder = pickerOptions(languageList, languageEntries.map((l) => ({ key: l.languageCode, serverLabel: l.nativeLanguageName })), (key) => key).map((option) => option.value);
  const languageChoices = [
    ...languageOrder.map((code) => languageEntries.find((l) => l.languageCode === code)).filter((entry): entry is (typeof languageEntries)[number] => entry !== undefined),
    ...languageEntries.filter((l) => !enabledLanguages.has(l.languageCode) && draft.language === "Explicit" && l.languageCode === draft.languageCode),
  ];
  const noticeText = (notice: FormattingNotice) => (notice.source === "Explicit" ? t("userPreferences.availability.explicitDisabled", { setting: settingName(notice.setting) }) : t("userPreferences.availability.browserDisabled", { setting: settingName(notice.setting) }));

  return (
    <div className={regional ? "grid min-w-0 grid-cols-1 items-start gap-4 xl:grid-cols-[minmax(0,1fr)_28rem]" : "grid min-w-0 grid-cols-1 items-start gap-4"}>
      <Card variant="form" title={<span id="regional-preferences-heading">{regional ? t("userPreferences.regional.title") : t("userPreferences.language.title")}</span>} aria-labelledby="regional-preferences-heading">
        <p className="text-body-copy text-muted">{regional ? t("userPreferences.regional.intro") : t("userPreferences.language.intro")}</p>
        {otherPageSettings.length > 0 ? (
          <StatusMessage
            tone="warning"
            title={t("userPreferences.availability.blocked")}
            actions={
              <LinkButton as={Link} to={regional ? "/app/user/language" : "/app/user/regional"} size="sm" variant="secondary">
                {t("userPreferences.availability.otherPageLink", { page: regional ? t("userPreferences.language.title") : t("userPreferences.regional.title") })}
              </LinkButton>
            }
          >
            {otherPageSettings.map((setting) => (
              <p key={setting} className="m-0">
                {t("userPreferences.availability.otherPage", { setting: settingName(setting) })}
              </p>
            ))}
          </StatusMessage>
        ) : null}
        {notices.map((notice) => (
          <StatusMessage key={`${notice.setting}-${notice.source}`} tone="warning" announce={false}>
            {noticeText(notice)}
          </StatusMessage>
        ))}
        <form
          className="flex w-full min-w-0 max-w-xl flex-col gap-6"
          onSubmit={(event) => {
            event.preventDefault();
            const stillHeld = held.filter(([, status]) => status !== undefined);
            if (stillHeld.length > 0) {
              // §4G: a held disabled Explicit value blocks the save of its area, even when only another setting changed.
              setBlocked(Object.fromEntries(stillHeld.map(([setting]) => [setting, true])));
              return;
            }
            save.mutate();
          }}
        >
          {regional ? (
            <>
              <RadioGroup
                legend={t("userPreferences.regional.timeZone.legend")}
                value={draft.timeZone}
                onValueChange={(v) => set({ timeZone: v as Mode })}
                options={[
                  { value: "OrganizationDefault", label: t("userPreferences.regional.mode.organization", { value: zoneName(org.defaultIanaTimeZoneId) }) },
                  { value: "BrowserDefault", label: t("userPreferences.regional.mode.browser", { value: browser.timeZone ?? notAvailable }) },
                  {
                    value: "Explicit",
                    label: t("userPreferences.regional.mode.explicit"),
                    details: (
                      <CatalogOptionPicker
                        label={t("userPreferences.regional.timeZone.mine")}
                        filterLabel={t("userPreferences.regional.timeZone.filter")}
                        noMatchText={t("userPreferences.regional.timeZone.noMatch")}
                        value={draft.zone}
                        onValueChange={(zone) => set({ zone })}
                        options={zoneOptions}
                        historical={zoneStatus ? { label: timeZoneOptionLabel(draft.zone, zoneServerName(draft.zone), language), status: zoneStatus } : undefined}
                        error={errorFor("timeZone", zoneStatus)}
                      />
                    ),
                  },
                ]}
              />
              <RadioGroup
                legend={t("userPreferences.regional.date.legend")}
                value={draft.date}
                onValueChange={(v) => set({ date: v as Mode })}
                options={[
                  { value: "OrganizationDefault", label: t("userPreferences.regional.mode.organization", { value: datePreset(org.defaultDateFormatPresetKey) }) },
                  { value: "BrowserDefault", label: t("userPreferences.regional.mode.browser", { value: browserLocale }) },
                  {
                    value: "Explicit",
                    label: t("userPreferences.regional.mode.explicit"),
                    details: <CatalogOptionPicker label={t("userPreferences.regional.date.mine")} value={draft.dateKey} onValueChange={(dateKey) => set({ dateKey })} options={dateOptions} historical={dateStatus ? { label: datePreset(draft.dateKey), status: dateStatus } : undefined} error={errorFor("dateFormat", dateStatus)} />,
                  },
                ]}
              />
              <RadioGroup
                legend={t("userPreferences.regional.number.legend")}
                value={draft.number}
                onValueChange={(v) => set({ number: v as Mode })}
                options={[
                  { value: "OrganizationDefault", label: t("userPreferences.regional.mode.organization", { value: numberPreset(org.defaultNumberFormatPresetKey) }) },
                  { value: "BrowserDefault", label: t("userPreferences.regional.mode.browser", { value: browserLocale }) },
                  {
                    value: "Explicit",
                    label: t("userPreferences.regional.mode.explicit"),
                    details: <CatalogOptionPicker label={t("userPreferences.regional.number.mine")} value={draft.numberKey} onValueChange={(numberKey) => set({ numberKey })} options={numberOptions} historical={numberStatus ? { label: numberPreset(draft.numberKey), status: numberStatus } : undefined} error={errorFor("numberFormat", numberStatus)} />,
                  },
                ]}
              />
            </>
          ) : null}
          {!regional ? (
            <RadioGroup
              legend={t("userPreferences.language.legend")}
              value={draft.language}
              onValueChange={(v) => set({ language: v as Mode })}
              helpText={t("userPreferences.language.help")}
              options={[
                { value: "OrganizationDefault", label: organizationLanguage },
                { value: "BrowserDefault", label: t("userPreferences.regional.mode.browserPlain") },
                {
                  value: "Explicit",
                  label: t("userPreferences.regional.mode.explicit"),
                  // Every language picker lists the enabled languages in the catalog's sort order by native name (AC-C14-26); a saved
                  // language the organization disabled stays visible, marked, and cannot be chosen again (§4G).
                  details: (
                    <RadioGroup
                      legend={t("userPreferences.language.mine")}
                      value={draft.languageCode}
                      onValueChange={(languageCode) => set({ languageCode })}
                      error={errorFor("language", languageStatus)}
                      options={languageChoices.map((l) => {
                        const disabled = !enabledLanguages.has(l.languageCode);
                        return {
                          value: l.languageCode,
                          disabled,
                          label: disabled ? (
                            <>
                              <LanguageName code={l.languageCode} nativeName={l.nativeLanguageName} /> ({availabilityStatusText(languageStatus ?? "DisabledByOrganization")})
                            </>
                          ) : (
                            <LanguageName code={l.languageCode} nativeName={l.nativeLanguageName} />
                          ),
                        };
                      })}
                    />
                  ),
                },
              ]}
            />
          ) : null}
          {pending ? (
            <StatusMessage
              tone="warning"
              title={t("userPreferences.availability.pending")}
              actions={
                <Button type="button" size="sm" variant="secondary" onClick={() => save.mutate()}>
                  {t("userPreferences.availability.retry")}
                </Button>
              }
            />
          ) : save.isError && !refusedForAvailability ? (
            <ErrorPanel error={save.error} />
          ) : null}
          <div className="flex flex-wrap gap-2">
            <Button type="submit" busy={save.isPending}>
              {t("userPreferences.regional.save")}
            </Button>
            <Button
              type="button"
              variant="secondary"
              onClick={() => set(regional ? { timeZone: "OrganizationDefault", date: "OrganizationDefault", number: "OrganizationDefault" } : { language: "OrganizationDefault" })}
            >
              {t("userPreferences.regional.reset")}
            </Button>
          </div>
        </form>
      </Card>
      {regional ? (
        <Section title={t("userPreferences.regional.preview.title")} summary={t("userPreferences.regional.preview.intro")} rule={false}>
          <FormattingPreview settings={preview} />
        </Section>
      ) : null}
    </div>
  );
}
