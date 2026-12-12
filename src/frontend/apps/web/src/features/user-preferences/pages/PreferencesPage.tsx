import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { Button, Card, LoadingBlock, Select, useFormatter, useToast } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { UserLayout } from "../components/UserLayout";
import { ThemePreferenceCard } from "../components/ThemePreferenceCard";
import { RegionalPreferencesCard } from "../components/RegionalPreferencesCard";
import { useText } from "../i18n";

const SCALES = ["100", "112.5", "125", "150", "175", "200"];

/**
 * Accessible text size: organization default or an explicit percentage, applied immediately through the font-scale token (B-08).
 * UX modernization P1 (G7): the post-save confirmation is a toast from the app shell's single queue (standard section 11); a failed save
 * stays in place as an ErrorPanel, because errors never toast.
 */
function TextSizeCard() {
  const api = useApi();
  const session = useSession();
  const t = useText();
  const toast = useToast();
  const formatter = useFormatter();
  const percent = (value: number | string) => t("userPreferences.textSize.percent", { percent: formatter.number(value) });
  const queryClient = useQueryClient();
  const preferences = useQuery({ queryKey: ["preferences"], queryFn: () => api.preferences.get().then((r) => r.result) });
  const [mode, setMode] = useState<string | null>(null);
  const [scale, setScale] = useState<string | null>(null);
  const effectiveMode = mode ?? preferences.data?.textScalePreferenceMode ?? "OrganizationDefault";
  const effectiveScale = scale ?? String(preferences.data?.explicitTextScalePercent ?? 125);
  const save = useMutation({
    mutationFn: () => api.preferences.update({ textScalePreferenceMode: effectiveMode, explicitTextScalePercent: effectiveMode === "Explicit" ? Number(effectiveScale) : null }).then((r) => r.result),
    onSuccess: async (result) => {
      session.applyPreferences(Number(result.effectiveTextScalePercent));
      toast.show({ tone: "success", text: t("userPreferences.textSize.saved") });
      await queryClient.invalidateQueries({ queryKey: ["preferences"] });
    },
  });
  if (preferences.isPending) {
    return <LoadingBlock label={t("userPreferences.textSize.loading")} />;
  }
  if (preferences.isError) {
    return <ErrorPanel error={preferences.error} onRetry={() => void preferences.refetch()} />;
  }
  return (
    <Card variant="form" title={<span id="text-size-heading">{t("userPreferences.textSize.title")}</span>} aria-labelledby="text-size-heading">
      <p className="text-body-copy text-muted">{t("userPreferences.textSize.intro")}</p>
      <Select label={t("userPreferences.textSize.select")} value={effectiveMode} options={[{ value: "OrganizationDefault", label: t("userPreferences.textSize.useOrganizationDefault", { value: preferences.data.textScalePreferenceMode === "OrganizationDefault" ? percent(preferences.data.effectiveTextScalePercent) : t("userPreferences.textSize.organizationSetting") }) }, { value: "Explicit", label: t("userPreferences.textSize.chooseOwn") }]} onValueChange={setMode} />
      {effectiveMode === "Explicit" ? <Select label={t("userPreferences.textSize.mine")} value={effectiveScale} options={SCALES.map((value) => ({ value, label: percent(value) }))} onValueChange={setScale} /> : null}
      <p className="text-help text-muted">{t("userPreferences.textSize.effective", { percent: formatter.number(preferences.data.effectiveTextScalePercent) })}</p>
      {save.isError ? <ErrorPanel error={save.error} /> : null}
      <div>
        <Button busy={save.isPending} onClick={() => save.mutate()}>
          {t("userPreferences.textSize.save")}
        </Button>
      </div>
    </Card>
  );
}

/** PG-007 personal preferences: regional settings (time zone, date format, number format). */
export function PreferencesPage() {
  const t = useText();
  return (
    <UserLayout title={t("userPreferences.pages.regional.title")} lead={t("userPreferences.pages.regional.lead")}>
      <RegionalPreferencesCard area="regional" />
    </UserLayout>
  );
}

/** PG-007 personal preferences: language. */
export function LanguagePreferencePage() {
  const t = useText();
  return (
    <UserLayout title={t("userPreferences.pages.language.title")} lead={t("userPreferences.pages.language.lead")}>
      <RegionalPreferencesCard area="language" />
    </UserLayout>
  );
}

/** PG-007 personal preferences: text size. */
export function TextSizePreferencePage() {
  const t = useText();
  return (
    <UserLayout title={t("userPreferences.pages.textSize.title")} lead={t("userPreferences.pages.textSize.lead")}>
      <TextSizeCard />
      <ThemePreferenceCard />
    </UserLayout>
  );
}
