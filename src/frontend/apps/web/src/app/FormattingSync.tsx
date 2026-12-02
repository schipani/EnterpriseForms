import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { useDocumentLanguage, usePreferenceSync } from "@enterpriseforms/i18n";
import { browserFallbackSettings, resolveFormatting, setActiveFormatting } from "@enterpriseforms/ui";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useLayoutEffect } from "react";

/** Query keys shared with the user-preferences feature (the shell may not import a feature implementation, only its public entry). */
export const REGIONAL_PREFERENCES_KEY = ["regional-preferences"] as const;
export const DATE_FORMATS_KEY = ["catalog", "date-formats"] as const;
export const NUMBER_FORMATS_KEY = ["catalog", "number-formats"] as const;

/**
 * Feeds the single client formatter (C8 M3): the signed-in user's regional preferences, the active organization's defaults
 * and the server catalog are resolved by `resolveFormatting` (explicit > organization > browser, per setting) and published
 * to the shared formatter every screen reads. The same store is the interface-language source of `packages/i18n` (C14 §3.1),
 * so the rendered interface language follows the same resolution; `<html lang dir>` is kept equal to it. Renders nothing.
 *
 * - Before the user's preferences are known (anonymous, loading, a failed read) the store holds the invariant fallback with
 *   the browser's first supported language, so pre-sign-in pages follow the browser and no screen ever waits on it.
 * - Active organization (§11 #52, AC-C14-25): OrganizationDefault always resolves the active session's organization. When the
 *   active organization changes the store is reset before paint (`useLayoutEffect`) and re-resolved from that organization's
 *   preferences; the session provider clears the query cache on an organization change or sign-out, so no preference of the
 *   previous organization is reused. MO-2 (in-session organization switching) must reuse this hook.
 * - Cross-tab and cross-device (OD-C14-14 A): a new preference revision is announced on the organization-scoped
 *   `ef-preferences:<organizationId>` channel; another tab of the same organization that announces a revision this tab does not
 *   have makes it refetch. The preferences also refetch on window focus, so other devices catch up at their next focus.
 */
export function FormattingSync() {
  const api = useApi();
  const queryClient = useQueryClient();
  const session = useSession();
  const enabled = session.status === "authenticated";
  const organizationId = enabled ? (session.session?.organizationId ?? null) : null;
  const preferences = useQuery({ queryKey: REGIONAL_PREFERENCES_KEY, queryFn: () => api.regional.preferences().then((r) => r.result), enabled, staleTime: 60_000, refetchOnWindowFocus: "always" });
  const dateFormats = useQuery({ queryKey: DATE_FORMATS_KEY, queryFn: () => api.regional.dateFormats().then((r) => r.result), enabled, staleTime: Infinity });
  const numberFormats = useQuery({ queryKey: NUMBER_FORMATS_KEY, queryFn: () => api.regional.numberFormats().then((r) => r.result), enabled, staleTime: Infinity });

  const prefs = enabled ? preferences.data : undefined;
  const dates = dateFormats.data;
  const numbers = numberFormats.data;
  useLayoutEffect(() => {
    if (!organizationId || !prefs || !dates || !numbers) {
      setActiveFormatting(browserFallbackSettings());
      return;
    }
    setActiveFormatting(resolveFormatting({ preferences: prefs, organization: prefs.organizationDefaults, catalogs: { datePresets: dates.presets, numberPresets: numbers.presets } }));
  }, [organizationId, prefs, dates, numbers]);

  useDocumentLanguage();

  const revision = prefs ? `${prefs.preferenceRevision}.${prefs.organizationDefaults.organizationSettingRevision}` : null;
  usePreferenceSync({ organizationId, revision, onRemoteChange: () => void queryClient.invalidateQueries({ queryKey: REGIONAL_PREFERENCES_KEY }) });

  return null;
}
