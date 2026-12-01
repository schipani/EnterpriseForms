import { createText, type TextFunction } from "../text";
import { en as auditEn } from "./audit/en";
import { fr as auditFr } from "./audit/fr";
import { en as errorsEn } from "./errors/en";
import { fr as errorsFr } from "./errors/fr";
import { en as historyEn } from "./history/en";
import { en as presentationEn } from "./presentation/en";
import { fr as presentationFr } from "./presentation/fr";
import { fr as historyFr } from "./history/fr";
import { en as shellEn } from "./shell/en";
import { en as timelineEn } from "./timeline/en";
import { fr as timelineFr } from "./timeline/fr";
import { fr as shellFr } from "./shell/fr";
import { en as uiEn } from "./ui/en";
import { fr as uiFr } from "./ui/fr";

/**
 * Shared catalogs (Phase C14 §3.1/§3.3): error codes and reasons (server, framework, client transport, upload), audit actions and
 * metadata labels, record history change kinds, the web app shell and the shared controls of `packages/ui`. Every lookup is by a
 * stable code; English display text is never an input.
 */
export const errorText = createText({ en: errorsEn, fr: errorsFr });
export const auditText = createText({ en: auditEn, fr: auditFr });
export const historyText = createText({ en: historyEn, fr: historyFr });
export const presentationText = createText({ en: presentationEn, fr: presentationFr });
export const shellText = createText({ en: shellEn, fr: shellFr });
export const timelineText = createText({ en: timelineEn, fr: timelineFr });
export const uiText = createText({ en: uiEn, fr: uiFr });

export type ShellText = TextFunction<typeof shellEn>;
export type UiText = TextFunction<typeof uiEn>;
export { REASON_PARAMETER_TYPES, type ReasonParameterType } from "./errors/parameters";
