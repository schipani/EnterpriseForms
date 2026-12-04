/**
 * C16 colour theme preference: Light, Dark or System. It is a presentation choice, not sensitive, so it is kept only in this browser's
 * localStorage (the user-preferences service has no theme field). `data-theme` on the root element selects the token set; System
 * follows `prefers-color-scheme`. Storage can be unavailable (private window), in which case the choice simply is not remembered.
 */
export type ThemePreference = "light" | "dark" | "system";
export type ResolvedTheme = "light" | "dark";

export const THEME_STORAGE_KEY = "ef.theme";
export const THEME_CHANGED_EVENT = "ef-theme-changed";

export function readThemePreference(): ThemePreference {
  try {
    const stored = window.localStorage.getItem(THEME_STORAGE_KEY);
    return stored === "light" || stored === "dark" ? stored : "system";
  } catch {
    return "system";
  }
}

export function resolveTheme(preference: ThemePreference): ResolvedTheme {
  if (preference !== "system") {
    return preference;
  }
  return typeof window !== "undefined" && typeof window.matchMedia === "function" && window.matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light";
}

/** Sets `data-theme` and tells listeners (the session re-applies organization branding for the new theme). */
export function applyTheme(preference: ThemePreference = readThemePreference(), root: HTMLElement = document.documentElement): ResolvedTheme {
  const resolved = resolveTheme(preference);
  root.dataset.theme = resolved;
  root.dispatchEvent(new CustomEvent(THEME_CHANGED_EVENT, { detail: resolved }));
  return resolved;
}

export function setThemePreference(preference: ThemePreference, root: HTMLElement = document.documentElement): ResolvedTheme {
  try {
    if (preference === "system") {
      window.localStorage.removeItem(THEME_STORAGE_KEY);
    } else {
      window.localStorage.setItem(THEME_STORAGE_KEY, preference);
    }
  } catch {
    // Not remembered; still applied for this page.
  }
  return applyTheme(preference, root);
}

/** Applies the stored preference now and follows the system setting while the preference is System. Returns the unsubscribe. */
export function initTheme(root: HTMLElement = document.documentElement): () => void {
  applyTheme(readThemePreference(), root);
  if (typeof window.matchMedia !== "function") {
    return () => undefined;
  }
  const query = window.matchMedia("(prefers-color-scheme: dark)");
  const onChange = () => {
    if (readThemePreference() === "system") {
      applyTheme("system", root);
    }
  };
  query.addEventListener("change", onChange);
  return () => query.removeEventListener("change", onChange);
}
