// Frontend architecture fitness functions (CLAUDE.md §4U.5 item 2). A violation fails CI.
import globals from "globals";
import tseslint from "typescript-eslint";

const transportMessage =
  "All server I/O goes through the app-shell request coordinator (ADR-PB-007). No raw fetch/axios in features or UI packages.";

export default tseslint.config(
  {
    ignores: ["**/dist/**", "**/node_modules/**", "packages/api-client/src/generated/**", "**/*.config.*"],
  },
  ...tseslint.configs.recommended,
  {
    languageOptions: {
      globals: { ...globals.browser, ...globals.es2023 },
    },
  },
  {
    // Features: public-entrypoint imports only, no standalone transport, no direct package internals.
    files: ["apps/web/src/features/**/*.{ts,tsx}"],
    rules: {
      "no-restricted-globals": ["error", { name: "fetch", message: transportMessage }, { name: "XMLHttpRequest", message: transportMessage }],
      "no-restricted-imports": [
        "error",
        {
          patterns: [
            { group: ["axios", "ky", "got", "node-fetch", "undici"], message: transportMessage },
            { group: ["**/features/*/internal/**", "**/features/*/internal"], message: "Cross-feature imports use the owning feature's index.ts public exports only (ADR-ARCH-001)." },
            { group: ["**/features/*/{components,hooks,api,schemas,types,pages}/**"], message: "Import another feature's public index.ts, never its implementation folders." },
            // Phase C12: the same rule for the relative form a feature actually writes: `../../<feature>/<folder>/…` from a file one folder
            // deep, and `../../../<feature>/<folder>/…`, `../../../../features/<feature>/<folder>/…` (or deeper) from files further down
            // (review finding 12). A nested file of the same feature writes `../../<folder>/…`, which this does not match.
            { regex: "^([.][.]/){2,}(features/)?[^/.][^/]*/(components|hooks|api|schemas|types|pages|model|internal)(/|$)", message: "Import another feature's public index.ts, never its implementation folders." },
            // Phase C12 (review finding 12): `exports/runner` mounts the tab's export runner and belongs to the app shell alone; features use
            // the runner hooks from the `exports` public index.
            { regex: "^([.][.]/)+(features/)?exports/runner(/|[.]tsx?)?$", message: "Only the app shell mounts the export runner (features/exports/runner); features import the runner hooks from the exports index." },
            { group: ["**/features/exports/runner", "**/features/exports/runner.*"], message: "Only the app shell mounts the export runner (features/exports/runner); features import the runner hooks from the exports index." },
            // Phase C13: the same rule for the import runner (`imports/runner`).
            { regex: "^([.][.]/)+(features/)?imports/runner(/|[.]tsx?)?$", message: "Only the app shell mounts the import runner (features/imports/runner); features import the runner hooks from the imports index." },
            { group: ["**/features/imports/runner", "**/features/imports/runner.*"], message: "Only the app shell mounts the import runner (features/imports/runner); features import the runner hooks from the imports index." },
            { group: ["@enterpriseforms/*/src/*"], message: "Import package public entrypoints, not src paths." },
          ],
        },
      ],
    },
  },
  {
    // Shared UI/design packages have zero business or API dependencies (ADR-ARCH-001 §4U.4).
    files: ["packages/ui/**/*.{ts,tsx}", "packages/design-tokens/**/*.{ts,tsx}", "packages/form-renderer/**/*.{ts,tsx}", "packages/form-designer/**/*.{ts,tsx}"],
    rules: {
      "no-restricted-globals": ["error", { name: "fetch", message: transportMessage }],
      "no-restricted-imports": [
        "error",
        {
          patterns: [
            { group: ["@enterpriseforms/api-client", "**/features/**", "**/apps/**"], message: "UI packages must not depend on business features or the API client." },
          ],
        },
      ],
    },
  },
  {
    // Platform Console (C8 M2 Stage 4): a separate website. It may use the shared UI and design tokens only; no business
    // packages, no request coordinator, and network access exists in exactly one module (src/api/client.ts).
    files: ["apps/platform-console/src/**/*.{ts,tsx}"],
    rules: {
      "no-restricted-globals": ["error", { name: "fetch", message: "Only apps/platform-console/src/api/client.ts talks to the network." }, { name: "XMLHttpRequest", message: transportMessage }, { name: "localStorage", message: "The console stores nothing in the browser (no tokens, CSRF secrets or evidence)." }, { name: "sessionStorage", message: "The console stores nothing in the browser (no tokens, CSRF secrets or evidence)." }],
      "no-restricted-imports": [
        "error",
        {
          patterns: [
            { group: ["axios", "ky", "got", "node-fetch", "undici"], message: transportMessage },
            { group: ["@enterpriseforms/api-client", "@enterpriseforms/app-runtime", "@enterpriseforms/work-queue", "@enterpriseforms/upload-manager", "@enterpriseforms/form-designer", "@enterpriseforms/form-renderer", "**/apps/web/**"], message: "The Platform Console is a separate site: shared UI and design tokens only, never business packages." },
          ],
        },
      ],
    },
  },
  {
    files: ["apps/platform-console/src/api/client.ts"],
    rules: { "no-restricted-globals": ["error", { name: "localStorage", message: "No browser storage." }, { name: "sessionStorage", message: "No browser storage." }] },
  },
  {
    // C8 M3: one formatting resolver. Dates, times and numbers are shown only through packages/ui/src/formatting.ts, which resolves
    // explicit > organization > browser per setting. Ad-hoc toLocale*String or Intl formatters would ignore the user's choices.
    files: ["apps/web/src/**/*.{ts,tsx}", "packages/*/src/**/*.{ts,tsx}"],
    ignores: ["packages/ui/src/formatting.ts", "**/*.test.{ts,tsx}"],
    rules: {
      "no-restricted-syntax": [
        "error",
        { selector: "CallExpression[callee.property.name=/^toLocale(Date|Time)?String$/]", message: "Format dates and numbers with useFormatter()/getActiveFormatter() from @enterpriseforms/ui, never toLocale*String (C8 M3)." },
        { selector: "MemberExpression[object.name='Intl'][property.name=/^(DateTimeFormat|NumberFormat)$/]", message: "Use the shared formatter in packages/ui/src/formatting.ts, never Intl.DateTimeFormat/NumberFormat directly (C8 M3)." },
      ],
    },
  },
  {
    // App shell composes feature public exports only.
    files: ["apps/web/src/app/**/*.{ts,tsx}"],
    rules: {
      "no-restricted-imports": [
        "error",
        {
          patterns: [
            { group: ["**/features/*/{components,hooks,api,schemas,types,internal}/**"], message: "The app shell imports feature public entrypoints only." },
            // Phase C12: the same rule for the relative form the shell actually writes (`../features/<feature>/<folder>/…`, or deeper
            // `../../features/…` from a nested shell file; review finding 12), which the glob above does not match.
            { regex: "^([.][.]/)+features/[^/]+/(components|hooks|api|schemas|types|internal|pages|model)(/|$)", message: "The app shell imports feature public entrypoints only." },
          ],
        },
      ],
    },
  },
);
