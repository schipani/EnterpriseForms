import type { Catalog } from "@enterpriseforms/i18n";

/** BL-DOCSEC-01 DS-2b: Designer document security settings text. */
export const en = {
  "designerDocSec.settings.title": "Document security",
  "designerDocSec.settings.intro": "Which security levels people may choose when they upload a document to this field. The organization's policy still applies and cannot be weakened here.",
  "designerDocSec.settings.permitted": "Permitted levels",
  "designerDocSec.level.Secured": "Secured",
  "designerDocSec.level.Protected": "Protected",
  "designerDocSec.levelHelp.Secured": "Encrypted. Anyone with access to the record can open it.",
  "designerDocSec.levelHelp.Protected": "Encrypted and locked with a PIN each person enters to open it.",
  "designerDocSec.settings.protectedUnavailable": "Not available: the organization does not offer Protected documents right now.",
  "designerDocSec.settings.minimum": "Minimum level",
  "designerDocSec.settings.minimumHelp": "No document can be uploaded below this level.",
  "designerDocSec.settings.default": "Default level",
  "designerDocSec.settings.defaultHelp": "Preselected when someone uploads. They can choose another permitted level.",
  "designerDocSec.settings.looseningNote": "Permitting a lower level or lowering the minimum asks for a fresh confirmation when you publish.",
  "designerDocSec.settings.existingNote": "Documents already uploaded keep their level.",
} as const satisfies Catalog;
