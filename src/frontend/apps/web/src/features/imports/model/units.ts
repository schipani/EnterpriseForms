import { getActiveFormatter } from "@enterpriseforms/ui";
import { t } from "../i18n";

/** Binary byte units for file sizes (the same presentation as the C12 export copy); number and unit in the rendered language. */
export function formatBytesShort(bytes: number): string {
  const formatter = getActiveFormatter();
  if (bytes < 1024) return t("imports.size.bytes", { value: formatter.number(bytes) });
  const units = ["KiB", "MiB", "GiB"] as const;
  let value = bytes / 1024;
  let unit = 0;
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024;
    unit += 1;
  }
  const digits = value >= 10 ? 0 : 1;
  const shown = formatter.number(Number(value.toFixed(digits)), { minimumFractionDigits: 0, maximumFractionDigits: digits });
  return t(`imports.size.${units[unit]!}`, { value: shown });
}
