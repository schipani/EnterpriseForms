import { readThemePreference, resolveTheme, setThemePreference, type ThemePreference } from "@enterpriseforms/app-runtime";
import { Card, RadioGroup } from "@enterpriseforms/ui";
import { useState } from "react";
import { useText } from "../i18n";

/** C16: Light / Dark / System, stored only in this browser (presentation, not sensitive); applied at once through data-theme. */
export function ThemePreferenceCard() {
  const t = useText();
  const [preference, setPreference] = useState<ThemePreference>(() => readThemePreference());
  const resolved = resolveTheme(preference);
  return (
    <Card title={t("userPreferences.theme.title")}>
      <p className="mb-3 text-sm text-muted">{t("userPreferences.theme.intro")}</p>
      <RadioGroup
        legend={t("userPreferences.theme.legend")}
        value={preference}
        onValueChange={(value) => {
          const next = value as ThemePreference;
          setPreference(next);
          setThemePreference(next);
        }}
        options={[
          { value: "light", label: t("userPreferences.theme.light") },
          { value: "dark", label: t("userPreferences.theme.dark") },
          { value: "system", label: t("userPreferences.theme.system") },
        ]}
        helpText={t("userPreferences.theme.brandingNote")}
      />
      <p role="status" className="mt-3 text-sm text-muted">
        {t("userPreferences.theme.current", { theme: t(resolved === "dark" ? "userPreferences.theme.currentDark" : "userPreferences.theme.currentLight") })}
      </p>
    </Card>
  );
}
