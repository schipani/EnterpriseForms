import { initTheme } from "@enterpriseforms/app-runtime";
import { setLanguageSource } from "@enterpriseforms/i18n";
import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import "./app/styles.css";
import { GalleryPage } from "./features/support/pages/GalleryPage";
import { galleryLanguageSource } from "./features/support/galleryLanguage";

/**
 * Standalone, development-only entry of the PG-069 component gallery: no API, no session, no router. `gallery.html` is not an input of
 * the production build (only `index.html` is), so production bundles never contain this entry; the Playwright gallery matrix opens it.
 */
const container = document.getElementById("root");
if (!container) {
  throw new Error("Root element #root is missing from gallery.html");
}
setLanguageSource(galleryLanguageSource);
initTheme();
createRoot(container).render(
  <StrictMode>
    <main id="main" className="mx-auto w-full max-w-7xl p-4 sm:p-6">
      <GalleryPage standalone />
    </main>
  </StrictMode>,
);
