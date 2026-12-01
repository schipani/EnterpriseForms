import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { validateThemePairs, defaultTheme, type OpaqueHex } from "@enterpriseforms/design-tokens";
import { Button, Card, LoadingBlock, Select, StatusMessage, TextInput, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useRef, useState } from "react";
import { ErrorPanel } from "../../support";
import { OrganizationLayout } from "../components/OrganizationLayout";
import { useText, type OrganizationsTextKey } from "../i18n";

/**
 * The contrast pairs `validateThemePairs` reports (design tokens), mapped to their catalog entries. A pair the catalog does not
 * know is shown with the design tokens' own name; nothing is decided by this text (display lookup only).
 */
const PAIR_KEYS: Readonly<Record<string, Extract<OrganizationsTextKey, `organizations.branding.pair.${string}`>>> = {
  "primary button label": "organizations.branding.pair.primaryButtonLabel",
  "secondary button label": "organizations.branding.pair.secondaryButtonLabel",
  "secondary button border vs surface": "organizations.branding.pair.secondaryButtonBorder",
  "body text on page": "organizations.branding.pair.bodyTextOnPage",
  "body text on surface": "organizations.branding.pair.bodyTextOnSurface",
  "muted text on surface": "organizations.branding.pair.mutedTextOnSurface",
  "muted text on page": "organizations.branding.pair.mutedTextOnPage",
  "input border vs surface": "organizations.branding.pair.inputBorderSurface",
  "input border vs page": "organizations.branding.pair.inputBorderPage",
  "focus ring vs surface": "organizations.branding.pair.focusRingSurface",
  "focus ring vs page": "organizations.branding.pair.focusRingPage",
};

type Draft = { organizationDisplayName: string; logoAlternativeText: string; primary: string; primaryText: string; secondary: string; secondaryText: string; secondaryBorder: string; textScale: string; colorMode: string };

/** PG-04x organization branding: logo, button colours (validated against the WCAG floor on both client and server). The default text size has its own page. */
export function BrandingPage() {
  const api = useApi();
  const session = useSession();
  const t = useText();
  const formatter = useFormatter();
  const queryClient = useQueryClient();
  const branding = useQuery({ queryKey: ["organization", "branding"], queryFn: () => api.organization.branding().then((r) => r.result) });
  const [draft, setDraft] = useState<Draft | null>(null);
  const logoInput = useRef<HTMLInputElement>(null);
  useEffect(() => {
    if (branding.data && !draft) {
      setDraft({ organizationDisplayName: branding.data.organizationDisplayName, logoAlternativeText: branding.data.logoAlternativeText ?? "", primary: branding.data.primaryButtonBackgroundColor, primaryText: branding.data.primaryButtonForegroundColor, secondary: branding.data.secondaryButtonBackgroundColor, secondaryText: branding.data.secondaryButtonForegroundColor, secondaryBorder: branding.data.secondaryButtonBorderColor, textScale: String(branding.data.organizationDefaultTextScalePercent), colorMode: branding.data.organizationColorMode });
    }
  }, [branding.data, draft]);

  const save = useMutation({
    mutationFn: (current: Draft) =>
      api.organization.updateBranding({ expectedBrandingRevision: branding.data!.brandingRevision, organizationDisplayName: current.organizationDisplayName, logoAlternativeText: current.logoAlternativeText || null, primaryButtonBackgroundColor: current.primary, primaryButtonForegroundColor: current.primaryText, secondaryButtonBackgroundColor: current.secondary, secondaryButtonForegroundColor: current.secondaryText, secondaryButtonBorderColor: current.secondaryBorder, organizationDefaultTextScalePercent: Number(current.textScale), organizationColorMode: current.colorMode }).then((r) => r.result),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ["organization", "branding"] });
      setDraft(null);
      await session.refresh();
    },
  });
  const uploadLogo = useMutation({
    mutationFn: (file: File) => file.arrayBuffer().then((bytes) => api.organization.uploadLogo(bytes)).then((r) => r.result),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ["organization", "branding"] });
      await session.refresh();
    },
  });

  if (!session.hasCapability("organization.manage")) {
    // Phase C8 M1: a Security Administrator who is not an owner has the overview, people, teams, data protection and
    // Security Administrators pages; branding itself is owner-only.
    return (
      <OrganizationLayout title={t("organizations.branding.title")}>
        <StatusMessage tone="info" title={t("organizations.branding.ownersOnlyTitle")}>
          {t("organizations.branding.ownersOnlyBody")}
        </StatusMessage>
      </OrganizationLayout>
    );
  }
  const current = branding.data;
  if (!current || !draft) {
    return <OrganizationLayout title={t("organizations.branding.title")}>{branding.isError ? <ErrorPanel error={branding.error} onRetry={() => void branding.refetch()} /> : <LoadingBlock label={t("organizations.branding.loading")} />}</OrganizationLayout>;
  }
  const hex = (value: string): OpaqueHex => (/^#[0-9a-fA-F]{6}$/.test(value) ? (value.toLowerCase() as OpaqueHex) : "#000000");
  const failures = validateThemePairs({ ...defaultTheme, primaryBackground: hex(draft.primary), primaryForeground: hex(draft.primaryText), secondaryBackground: hex(draft.secondary), secondaryForeground: hex(draft.secondaryText), secondaryBorder: hex(draft.secondaryBorder) });
  const colorField = (label: string, key: keyof Draft) => <TextInput label={label} value={draft[key]} pattern="#[0-9a-fA-F]{6}" helpText={t("organizations.branding.hexHelp")} onChange={(event) => setDraft({ ...draft, [key]: event.target.value })} />;

  return (
    <OrganizationLayout title={t("organizations.branding.title")} lead={t("organizations.branding.lead")}>
      <div className="grid grid-cols-1 gap-6 xl:grid-cols-2">
        <Card title={t("organizations.branding.identity")}>
          <TextInput label={t("organizations.branding.displayName")} value={draft.organizationDisplayName} maxLength={200} onChange={(event) => setDraft({ ...draft, organizationDisplayName: event.target.value })} />
          <TextInput label={t("organizations.branding.logoAlternativeText")} value={draft.logoAlternativeText} maxLength={200} onChange={(event) => setDraft({ ...draft, logoAlternativeText: event.target.value })} />
          <div className="flex flex-wrap items-center gap-3">
            <Button variant="secondary" busy={uploadLogo.isPending} onClick={() => logoInput.current?.click()}>
              {current.hasLogo ? t("organizations.branding.replaceLogo") : t("organizations.branding.uploadLogo")}
            </Button>
            <input ref={logoInput} type="file" accept="image/png" className="sr-only" aria-label={t("organizations.branding.chooseLogo")} onChange={(event) => { const file = event.target.files?.[0]; event.target.value = ""; if (file) { uploadLogo.mutate(file); } }} />
            <span className="text-sm text-muted">{current.hasLogo ? t("organizations.branding.logoSet") : t("organizations.branding.noLogo")}</span>
          </div>
          {uploadLogo.isError ? <ErrorPanel error={uploadLogo.error} /> : null}
          <Select label={t("organizations.branding.colorMode")} value={draft.colorMode} options={[{ value: "Light", label: t("organizations.branding.colorMode.Light") }]} onValueChange={(value) => setDraft({ ...draft, colorMode: value })} />
        </Card>
        <Card title={t("organizations.branding.buttonColours")}>
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
            {colorField(t("organizations.branding.primaryBackground"), "primary")}
            {colorField(t("organizations.branding.primaryText"), "primaryText")}
            {colorField(t("organizations.branding.secondaryBackground"), "secondary")}
            {colorField(t("organizations.branding.secondaryText"), "secondaryText")}
            {colorField(t("organizations.branding.secondaryBorder"), "secondaryBorder")}
          </div>
          {failures.length > 0 ? (
            <StatusMessage tone="warning" title={t("organizations.branding.contrastFailed")}>
              <ul className="list-disc pl-5">
                {failures.map((failure) => {
                  const pairKey = PAIR_KEYS[failure.pair];
                  const values = { ratio: formatter.number(failure.ratio, { minimumFractionDigits: 2, maximumFractionDigits: 2 }), required: formatter.number(failure.required) };
                  // A pair the catalog does not know is shown with the design tokens' own (English) name.
                  return <li key={failure.pair}>{t("organizations.branding.contrastFailure", { pair: pairKey ? t(pairKey) : failure.pair, ...values })}</li>;
                })}
              </ul>
            </StatusMessage>
          ) : (
            <StatusMessage tone="success" title={t("organizations.branding.contrastMet")} />
          )}
          <div className="flex flex-wrap gap-2" aria-label={t("organizations.branding.preview")}>
            <span className="inline-flex min-h-control items-center rounded-control border px-4 text-control font-medium" style={{ background: draft.primary, color: draft.primaryText, borderColor: draft.primary }}>
              {t("organizations.branding.primaryPreview")}
            </span>
            <span className="inline-flex min-h-control items-center rounded-control border px-4 text-control font-medium" style={{ background: draft.secondary, color: draft.secondaryText, borderColor: draft.secondaryBorder }}>
              {t("organizations.branding.secondaryPreview")}
            </span>
          </div>
        </Card>
      </div>
      {save.isError ? <div className="mt-4"><ErrorPanel error={save.error} /></div> : null}
      {save.isSuccess ? <div className="mt-4"><StatusMessage tone="success" title={t("organizations.branding.saved")} /></div> : null}
      <div className="mt-4 flex flex-wrap gap-2">
        <Button busy={save.isPending} disabled={failures.length > 0} onClick={() => save.mutate(draft)}>
          {t("organizations.branding.save")}
        </Button>
        <Button variant="secondary" onClick={() => setDraft(null)}>
          {t("organizations.branding.discard")}
        </Button>
      </div>
    </OrganizationLayout>
  );
}
