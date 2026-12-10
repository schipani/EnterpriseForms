import { Checkbox, StatusMessage, useFormatter } from "@enterpriseforms/ui";
import { useId } from "react";
import { useText } from "../i18n";

/**
 * BL-DOCSEC-01 DS-2b (owner decision C-255, review M1): a package whose signed manifest lists withheld documents is a partial package. The
 * approval must acknowledge it explicitly; the acknowledgement is the manifest digest the package carries (sent by the caller), so it is
 * bound to exactly that package. Without `onAcknowledgedChange` the notice is read only (run step, results). The count and digest are display
 * hints; the server and the Authority decide from the verified package.
 */
export function PartialSourceNotice({
  withheldCount,
  manifestDigest,
  acknowledged,
  onAcknowledgedChange,
  subject,
}: {
  withheldCount: number;
  manifestDigest: string | null | undefined;
  acknowledged?: boolean | undefined;
  onAcknowledgedChange?: ((value: boolean) => void) | undefined;
  subject: "archive" | "package";
}) {
  const t = useText();
  const formatter = useFormatter();
  const digestId = useId();
  if (withheldCount <= 0) {
    return null;
  }
  return (
    <div className="flex flex-col gap-2">
      <StatusMessage announce={false} tone="warning" title={t("imports.partial.title", { count: withheldCount })}>
        <p>{subject === "package" ? t("imports.partial.bodyPackage", { count: formatter.number(withheldCount) }) : t("imports.partial.bodyArchive", { count: formatter.number(withheldCount) })}</p>
        <p className="mt-1">{t("imports.partial.neverComplete")}</p>
        {manifestDigest ? (
          <p className="mt-1 text-xs">
            <span id={digestId}>{t("imports.partial.digest")}</span> <span aria-labelledby={digestId} className="break-all font-mono">{manifestDigest}</span>
          </p>
        ) : null}
      </StatusMessage>
      {onAcknowledgedChange ? (
        <Checkbox
          label={t("imports.partial.acknowledge")}
          checked={acknowledged === true}
          onCheckedChange={onAcknowledgedChange}
          helpText={t("imports.partial.acknowledgeHelp")}
        />
      ) : null}
    </div>
  );
}
