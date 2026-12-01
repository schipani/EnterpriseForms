import type { Catalog } from "@enterpriseforms/i18n";

/** Interface text of the user-preferences feature (PG-007; Phase C14 §3.1). English is the catalog source. */
export const en = {
  // Navigation of the signed-in person's own area
  "userPreferences.nav.label": "User",
  "userPreferences.nav.user": "User",
  "userPreferences.nav.myProfile": "My Profile",
  "userPreferences.nav.experience": "Experience & Preferences",
  "userPreferences.nav.regional": "Regional Settings",
  "userPreferences.nav.language": "Language",
  "userPreferences.nav.textSize": "Text Size",

  // Pages
  "userPreferences.pages.regional.title": "Regional settings",
  "userPreferences.pages.regional.lead": "How you see dates, times and numbers. These choices apply to you only.",
  "userPreferences.pages.language.title": "Language",
  "userPreferences.pages.language.lead": "The language you use. This choice applies to you only.",
  "userPreferences.pages.textSize.title": "Text size",
  "userPreferences.pages.textSize.lead": "The base text size you see. This choice applies to you only.",

  // Text size
  "userPreferences.textSize.loading": "Loading preferences",
  "userPreferences.textSize.title": "Text size",
  "userPreferences.textSize.intro": "Choose a larger base text size for the whole application. Layouts reflow; nothing is clipped at 200% or 400% zoom.",
  "userPreferences.textSize.select": "Text size preference",
  "userPreferences.textSize.useOrganizationDefault": "Use organization default ({value})",
  "userPreferences.textSize.organizationSetting": "organization setting",
  "userPreferences.textSize.chooseOwn": "Choose my own",
  "userPreferences.textSize.mine": "My text size",
  "userPreferences.textSize.percent": "{percent}%",
  "userPreferences.textSize.effective": "Currently effective: {percent}%",
  "userPreferences.textSize.saved": "Preference saved and applied",
  "userPreferences.textSize.save": "Save preference",

  // Regional settings and language
  "userPreferences.regional.loading": "Loading regional preferences",
  "userPreferences.regional.title": "Regional settings",
  "userPreferences.regional.intro": "These choices change only how dates, times and numbers are shown to you. Stored values, permissions and the audit history are never changed. Each setting is independent.",
  "userPreferences.regional.mode.organization": "Use organization default ({value})",
  "userPreferences.regional.mode.browser": "Use browser settings ({value})",
  "userPreferences.regional.mode.browserPlain": "Use browser settings",
  "userPreferences.regional.mode.explicit": "Choose my own",
  "userPreferences.regional.notAvailable": "not available",
  "userPreferences.regional.timeZone.legend": "Time zone",
  "userPreferences.regional.timeZone.mine": "My time zone",
  "userPreferences.regional.timeZone.filter": "Filter time zones",
  "userPreferences.regional.timeZone.noMatch": "No match. Clear the filter to see every option.",
  "userPreferences.regional.date.legend": "Date and time format",
  "userPreferences.regional.date.mine": "My date and time format",
  "userPreferences.regional.number.legend": "Number format",
  "userPreferences.regional.number.mine": "My number format",
  "userPreferences.regional.saved": "Preferences saved and applied",
  "userPreferences.regional.save": "Save preferences",
  "userPreferences.regional.reset": "Reset to organization defaults",
  "userPreferences.regional.preview.title": "Preview",
  "userPreferences.regional.preview.intro": "How a fixed sample, just after the March daylight-saving change, will look with the choices above.",
  "userPreferences.language.title": "Language",
  "userPreferences.language.intro": "Your language choice is saved with your other preferences and applies as soon as you save. It changes nothing that is stored.",
  "userPreferences.language.legend": "Language",
  "userPreferences.language.help": "The application is available in English and French; with any other language it is shown in English. Forms appear in your language when they provide it, otherwise in English or in their original language. Anything people enter and uploaded documents are never translated. English remains the fallback.",
  "userPreferences.language.mine": "My language",

  // Regional names
  "userPreferences.regionalNames.europeanCountry": "{country} (Europe)",
  "userPreferences.regionalNames.zoneWithId": "{zone} · {id}",
  "userPreferences.regionalNames.zoneWithOffset": "{id} ({offset})",
  "userPreferences.regionalNames.languageInInterface": "({name})",

  // Date and number presets, keyed by the server's stable preset key (the samples are fixed examples, not formatted values)
  "userPreferences.preset.date.iso-24h": "2026-11-03, 24-hour clock",
  "userPreferences.preset.date.iso-12h": "2026-11-03, 12-hour clock",
  "userPreferences.preset.date.dmy-24h": "03/11/2026, 24-hour clock",
  "userPreferences.preset.date.mdy-12h": "11/03/2026, 12-hour clock",
  "userPreferences.preset.date.dmy-text-24h": "03 Nov 2026, 24-hour clock",
  "userPreferences.preset.date.mdy-text-12h": "Nov 3, 2026, 12-hour clock",
  "userPreferences.preset.number.en-ca": "1,234.56 (Canada, English)",
  "userPreferences.preset.number.fr-ca": "1 234,56 (Canada, French)",
  "userPreferences.preset.number.en-us": "1,234.56 (United States)",
  "userPreferences.preset.number.es-mx": "1,234.56 (Mexico)",
  "userPreferences.preset.number.de-de": "1.234,56 (Germany)",
  "userPreferences.preset.number.fr-fr": "1 234,56 (France)",
  "userPreferences.preset.number.en-in": "1,23,456.78 (India grouping)",
} as const satisfies Catalog;
