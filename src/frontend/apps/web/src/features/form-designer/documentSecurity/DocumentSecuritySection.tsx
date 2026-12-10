import { useApi } from "@enterpriseforms/app-runtime";
import { CheckboxGroup, Select, StatusMessage } from "@enterpriseforms/ui";
import { DOCUMENT_SECURITY_LEVELS, type DocumentSecurityLevel, type DocumentSecuritySettings } from "@enterpriseforms/form-renderer";
import { useQuery } from "@tanstack/react-query";
import { useText } from "./i18n";

const DEFAULT_SETTINGS: DocumentSecuritySettings = { permittedDocumentSecurityLevels: ["Secured", "Protected"], minimumDocumentSecurityLevel: "Secured", defaultDocumentSecurityLevel: "Secured" };
const rank = (level: DocumentSecurityLevel) => DOCUMENT_SECURITY_LEVELS.indexOf(level);

/** Keeps the three settings consistent the way the server validates them: every permitted level is at or above the minimum, and the default is permitted. */
export function normalizeDocumentSecurity(settings: DocumentSecuritySettings): DocumentSecuritySettings {
  const permitted = DOCUMENT_SECURITY_LEVELS.filter((level) => settings.permittedDocumentSecurityLevels.includes(level) && rank(level) >= rank(settings.minimumDocumentSecurityLevel));
  const safe = permitted.length > 0 ? permitted : [settings.minimumDocumentSecurityLevel];
  return {
    permittedDocumentSecurityLevels: safe,
    minimumDocumentSecurityLevel: settings.minimumDocumentSecurityLevel,
    defaultDocumentSecurityLevel: safe.includes(settings.defaultDocumentSecurityLevel) ? settings.defaultDocumentSecurityLevel : (safe[0] as DocumentSecurityLevel),
  };
}

/**
 * BL-DOCSEC-01 DS-2b: the Designer's per-field document security settings (permitted levels, minimum, default) of a File field. They are
 * part of the draft layout and are published with the form version; the Authority alone decides the effective level. Protected is shown
 * as unavailable (with the reason) when the organization's policy does not offer it, but a level already permitted can still be cleared.
 */
export function DocumentSecuritySection({ settings, canDesign, onChange }: { settings: DocumentSecuritySettings | undefined; canDesign: boolean; onChange: (next: DocumentSecuritySettings) => void }) {
  const t = useText();
  const api = useApi();
  const policy = useQuery({ queryKey: ["organization", "document-security-policy"], queryFn: () => api.organization.documentSecurityPolicy().then((r) => r.result), retry: false });
  // When the policy cannot be read (a designer without organization access) the server still validates at publish, so no level is hidden.
  const available = policy.data ? (policy.data.availableDocumentSecurityLevels as string[]) : [...DOCUMENT_SECURITY_LEVELS];
  const current = settings ?? DEFAULT_SETTINGS;
  const update = (next: DocumentSecuritySettings) => onChange(normalizeDocumentSecurity(next));
  return (
    <div className="flex flex-col gap-3">
      <p className="text-sm font-semibold">{t("designerDocSec.settings.title")}</p>
      <p className="text-sm text-muted">{t("designerDocSec.settings.intro")}</p>
      <CheckboxGroup
        legend={t("designerDocSec.settings.permitted")}
        columns={1}
        options={DOCUMENT_SECURITY_LEVELS.map((level) => {
          const permitted = current.permittedDocumentSecurityLevels.includes(level);
          const offered = available.includes(level);
          return {
            value: level,
            label: t(`designerDocSec.level.${level}`),
            checked: permitted,
            disabled: !canDesign || (!offered && !permitted) || rank(level) < rank(current.minimumDocumentSecurityLevel),
            helpText: !offered ? t("designerDocSec.settings.protectedUnavailable") : t(`designerDocSec.levelHelp.${level}`),
          };
        })}
        onCheckedChange={(value, checked) => {
          const level = value as DocumentSecurityLevel;
          const levels = checked ? [...current.permittedDocumentSecurityLevels.filter((l) => l !== level), level] : current.permittedDocumentSecurityLevels.filter((l) => l !== level);
          update({ ...current, permittedDocumentSecurityLevels: levels });
        }}
      />
      <Select
        label={t("designerDocSec.settings.minimum")}
        value={current.minimumDocumentSecurityLevel}
        disabled={!canDesign}
        options={DOCUMENT_SECURITY_LEVELS.filter((level) => available.includes(level) || level === current.minimumDocumentSecurityLevel).map((level) => ({ value: level, label: t(`designerDocSec.level.${level}`) }))}
        onValueChange={(value) => update({ ...current, minimumDocumentSecurityLevel: value as DocumentSecurityLevel })}
        helpText={t("designerDocSec.settings.minimumHelp")}
      />
      <Select
        label={t("designerDocSec.settings.default")}
        value={current.defaultDocumentSecurityLevel}
        disabled={!canDesign}
        options={current.permittedDocumentSecurityLevels.map((level) => ({ value: level, label: t(`designerDocSec.level.${level}`) }))}
        onValueChange={(value) => update({ ...current, defaultDocumentSecurityLevel: value as DocumentSecurityLevel })}
        helpText={t("designerDocSec.settings.defaultHelp")}
      />
      <StatusMessage tone="info" announce={false} title={t("designerDocSec.settings.existingNote")}>
        <p className="text-sm">{t("designerDocSec.settings.looseningNote")}</p>
      </StatusMessage>
    </div>
  );
}
