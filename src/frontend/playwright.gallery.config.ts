import { defineConfig, devices } from "@playwright/test";

/**
 * Component gallery matrix (UX modernization P0). It opens the standalone, development-only `gallery.html` entry, so it needs no API,
 * no session and no data. It starts its own Vite dev server on a dedicated port (never 5173, never an already running server) and
 * writes screenshots to artifacts/ux-p0/gallery. Run: `npx playwright test -c playwright.gallery.config.ts`.
 */
const port = 5198;
const url = `http://127.0.0.1:${port}`;

export default defineConfig({
  testDir: "./e2e-gallery",
  testMatch: /.*\.spec\.ts$/,
  timeout: 180_000,
  expect: { timeout: 15_000 },
  fullyParallel: false,
  workers: 1,
  retries: 0,
  reporter: [["list"]],
  use: { baseURL: url, trace: "retain-on-failure" },
  webServer: {
    command: `npm run dev -w apps/web -- --host 127.0.0.1 --port ${port} --strictPort`,
    url,
    reuseExistingServer: false,
    timeout: 120_000,
  },
  projects: [
    { name: "w320", use: { ...devices["Desktop Chrome"], viewport: { width: 320, height: 720 } } },
    { name: "w768", use: { ...devices["Desktop Chrome"], viewport: { width: 768, height: 1024 } } },
    { name: "w1440", use: { ...devices["Desktop Chrome"], viewport: { width: 1440, height: 900 } } },
  ],
});
