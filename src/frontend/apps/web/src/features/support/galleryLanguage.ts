import type { LanguageSource } from "@enterpriseforms/i18n";

/**
 * Language source of the standalone component gallery (`gallery.html`, development only): no session and no API, so the gallery
 * keeps its own `en`/`fr` choice and relays it to the i18n package. The application itself never uses this module.
 */
let language: "en" | "fr" = "en";
const listeners = new Set<() => void>();

export const galleryLanguageSource: LanguageSource = {
  getLanguage: () => language,
  subscribe(listener) {
    listeners.add(listener);
    return () => listeners.delete(listener);
  },
};

export function setGalleryLanguage(next: "en" | "fr"): void {
  language = next;
  document.documentElement.lang = next;
  for (const listener of [...listeners]) listener();
}

export function getGalleryLanguage(): "en" | "fr" {
  return language;
}
