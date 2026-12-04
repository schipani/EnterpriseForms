import { PRODUCT_RELEASE } from "@enterpriseforms/app-runtime";
import { areasEn, areasFr } from "./content/r2026_12";
import type { HelpLanguage, HelpReleaseSet } from "./types";

/**
 * Every release whose articles stay readable, newest first. A new release adds one set (its own content folder) here; the set for
 * `PRODUCT_RELEASE` is what the application shows by default. Earlier sets are never edited when a new release is cut.
 */
export const HELP_RELEASES: readonly HelpReleaseSet[] = [{ release: "2026.12", label: "2026.12", areas: { en: areasEn, fr: areasFr } }];

export function releaseSet(release: string | undefined): HelpReleaseSet {
  return HELP_RELEASES.find((set) => set.release === release) ?? HELP_RELEASES.find((set) => set.release === PRODUCT_RELEASE) ?? HELP_RELEASES[0]!;
}

export function areasFor(set: HelpReleaseSet, language: HelpLanguage) {
  return [...set.areas[language]].sort((a, b) => a.order - b.order);
}
