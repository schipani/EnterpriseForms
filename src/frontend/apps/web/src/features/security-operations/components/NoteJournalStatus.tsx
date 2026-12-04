import { Badge } from "@enterpriseforms/ui";
import { useText } from "../i18n";

/**
 * C16-AIR-13: whether the Authority's journal holds an incident note's id with the digest of exactly its text. True and false are
 * the Authority's answer; null means the journaled history could not be read, which is stated rather than shown as either.
 */
export function NoteJournalStatus({ journaled }: { journaled: boolean | null | undefined }) {
  const t = useText();
  if (journaled === true) {
    return <Badge tone="success">{t("securityOperations.notes.journaled")}</Badge>;
  }
  if (journaled === false) {
    return <Badge tone="warning">{t("securityOperations.notes.notJournaled")}</Badge>;
  }
  return <p className="text-help text-muted">{t("securityOperations.notes.journalUnknown")}</p>;
}
