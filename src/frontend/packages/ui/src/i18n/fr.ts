import type { Translation } from "@enterpriseforms/i18n";
import type { en } from "./en";

/** Canadian French interface text of the shared catalogue controls (Phase C14b). */
export const fr = {
  "uiCatalogue.picker.unavailableGroup": "Options qui ne sont plus disponibles",
  "uiCatalogue.picker.organizationDefault": "Valeur par défaut de l'organisation",
  "uiCatalogue.picker.loadMore": "Afficher plus d'options",
  "uiCatalogue.picker.loadingMore": "Chargement d'autres options",
  "uiCatalogue.picker.loaded": { one: "{count} option chargée ; d'autres sont disponibles.", other: "{count} options chargées ; d'autres sont disponibles." },
  "uiCatalogue.instruction.DisabledByOrganization": "Votre organisation a désactivé cette option. La valeur enregistrée est conservée ; choisissez une option disponible avant d'enregistrer des modifications.",
  "uiCatalogue.instruction.DeactivatedByDesigner": "Cette option n'est plus disponible. La valeur enregistrée est conservée ; choisissez une option disponible avant d'enregistrer des modifications.",
  "uiCatalogue.instruction.IncompatibleWithParent": "Cette option ne correspond pas à la valeur parente sélectionnée. La valeur enregistrée est conservée ; choisissez une option compatible avant d'enregistrer des modifications.",
} as const satisfies Translation<typeof en>;
