import type { Translation } from "@enterpriseforms/i18n";
import type { en } from "./en";

/** Canadian French interface text of the shared catalogue controls (Phase C14b). */
export const fr = {
  "uiCatalogue.picker.unavailableGroup": "N'est plus disponible",
  "uiCatalogue.picker.organizationDefault": "Valeur par défaut de l'organisation",
  "uiCatalogue.picker.loadMore": "Afficher plus de choix",
  "uiCatalogue.picker.loadingMore": "Chargement d'autres choix",
  "uiCatalogue.picker.loaded": { one: "{count} choix chargé ; d'autres sont offerts.", other: "{count} choix chargés ; d'autres sont offerts." },
  "uiCatalogue.picker.historicalOption": "{label} ({status})",
  "uiCatalogue.instruction.DisabledByOrganization": "Votre organisation a désactivé ce choix. La valeur enregistrée est conservée ; choisissez une option disponible avant d'enregistrer des modifications.",
  "uiCatalogue.instruction.DeactivatedByDesigner": "Ce choix n'est plus disponible. La valeur enregistrée est conservée ; choisissez une option disponible avant d'enregistrer des modifications.",
  "uiCatalogue.instruction.IncompatibleWithParent": "Ce choix ne correspond pas à la valeur parente sélectionnée. La valeur enregistrée est conservée ; choisissez une option compatible avant d'enregistrer des modifications.",
  "uiCatalogue.number.ambiguous": "Ce nombre peut être lu de deux façons. Écrivez-le sans séparateur des milliers, ou avec un chiffre de plus après le séparateur décimal.",
  "uiCatalogue.number.invalid": "Écrivez un nombre comme {example}.",
} as const satisfies Translation<typeof en>;
