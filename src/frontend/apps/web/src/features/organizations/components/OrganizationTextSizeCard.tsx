import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { Button, Card, LoadingBlock, Select, StatusMessage, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { useText } from "../i18n";

/** The offered scales (stable values); their labels are formatted in the rendered language at render time. */
const SCALES = ["100", "112.5", "125", "150"] as const;
const DEFAULT_SCALE = "100";

/**
 * The organization's default text size: what members see unless they choose their own on their Preferences page. It is stored
 * with the organization's branding, so saving sends the branding exactly as last saved with only the text size changed
 * (same revision check, same Authority decision, same contrast validation on the server). Owners edit; others read.
 */
export function OrganizationTextSizeCard() {
  const api = useApi();
  const session = useSession();
  const t = useText();
  const formatter = useFormatter();
  const queryClient = useQueryClient();
  const canManage = session.hasCapability("organization.manage");
  const branding = useQuery({ queryKey: ["organization", "branding"], queryFn: () => api.organization.branding().then((r) => r.result) });
  const [choice, setChoice] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);

  const save = useMutation({
    mutationFn: (scale: string) => {
      const b = branding.data!;
      return api.organization
        .updateBranding({
          expectedBrandingRevision: b.brandingRevision,
          organizationDisplayName: b.organizationDisplayName,
          logoAlternativeText: b.logoAlternativeText ?? null,
          primaryButtonBackgroundColor: b.primaryButtonBackgroundColor,
          primaryButtonForegroundColor: b.primaryButtonForegroundColor,
          secondaryButtonBackgroundColor: b.secondaryButtonBackgroundColor,
          secondaryButtonForegroundColor: b.secondaryButtonForegroundColor,
          secondaryButtonBorderColor: b.secondaryButtonBorderColor,
          organizationDefaultTextScalePercent: Number(scale),
          organizationColorMode: b.organizationColorMode,
        })
        .then((r) => r.result);
    },
    onSuccess: async () => {
      setSaved(true);
      setChoice(null);
      await queryClient.invalidateQueries({ queryKey: ["organization", "branding"] });
      await session.refresh();
    },
  });

  if (branding.isError) {
    return <ErrorPanel error={branding.error} onRetry={() => void branding.refetch()} />;
  }
  if (!branding.data) {
    return <LoadingBlock label={t("organizations.textSize.loading")} />;
  }
  const current = String(branding.data.organizationDefaultTextScalePercent);
  const value = choice ?? current;
  const scaleOptions = SCALES.map((scale) => {
    const percent = formatter.number(Number(scale), { maximumFractionDigits: 1 });
    return { value: scale, label: scale === DEFAULT_SCALE ? t("organizations.textSize.percentDefault", { percent }) : t("organizations.textSize.percent", { percent }) };
  });
  return (
    <Card variant="form" title={<span id="organization-text-size-heading">{t("organizations.textSize.title")}</span>} aria-labelledby="organization-text-size-heading">
      <p className="text-help text-muted">{t("organizations.textSize.intro")}</p>
      {canManage ? null : (
        <StatusMessage tone="info" title={t("organizations.textSize.readOnlyTitle")}>
          {t("organizations.textSize.readOnlyBody")}
        </StatusMessage>
      )}
      <form
        className="flex w-full min-w-0 max-w-xl flex-col gap-4"
        onSubmit={(event) => {
          event.preventDefault();
          if (canManage) {
            setSaved(false);
            save.mutate(value);
          }
        }}
      >
        <Select label={t("organizations.textSize.select")} value={value} disabled={!canManage} options={scaleOptions} onValueChange={(next) => { setSaved(false); setChoice(next); }} />
        {save.isError ? <ErrorPanel error={save.error} /> : null}
        {saved ? <StatusMessage tone="success" title={t("organizations.textSize.saved")} /> : null}
        {canManage ? (
          <div>
            <Button type="submit" busy={save.isPending} disabled={value === current}>
              {t("organizations.textSize.save")}
            </Button>
          </div>
        ) : null}
      </form>
    </Card>
  );
}
