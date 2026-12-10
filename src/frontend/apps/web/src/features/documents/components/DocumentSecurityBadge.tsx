import { Badge, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useEffect } from "react";
import { useText } from "../i18n";
import type { DocumentSecurityView } from "../model/documentSecurity";

/**
 * BL-DOCSEC-01 DS-2b: the document security level as text (never colour alone): Secured, or Protected with its lock state. A Protected
 * document's unlock is time-limited, so the badge asks its owner to re-read the document when the unlock expires.
 */
export function DocumentSecurityBadge({ view, onUnlockExpired }: { view: DocumentSecurityView; onUnlockExpired?: (() => void) | undefined }) {
  useFormatter();
  const t = useText();
  const expiresOn = view.level === "Protected" && view.unlocked ? view.unlockExpiresOn : null;
  useEffect(() => {
    if (!expiresOn || !onUnlockExpired) {
      return undefined;
    }
    const remaining = Date.parse(expiresOn) - Date.now();
    if (Number.isNaN(remaining)) {
      return undefined;
    }
    const timer = setTimeout(onUnlockExpired, Math.max(0, Math.min(remaining, 2_147_000_000)) + 250);
    return () => clearTimeout(timer);
  }, [expiresOn, onUnlockExpired]);
  if (view.level !== "Protected") {
    return <Badge tone="neutral">{t("documents.security.level.Secured")}</Badge>;
  }
  if (view.pinProtectionState === "PinResetRequired") {
    return <Badge tone="danger">{t("documents.security.badge.protectedReset")}</Badge>;
  }
  if (view.unlocked) {
    return <Badge tone="success">{expiresOn ? t("documents.security.badge.protectedUnlocked", { time: getActiveFormatter().instant(expiresOn) }) : t("documents.security.badge.protectedUnknown")}</Badge>;
  }
  return <Badge tone="warning">{t("documents.security.badge.protectedLocked")}</Badge>;
}
