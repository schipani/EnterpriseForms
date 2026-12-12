// Frontend architecture fitness functions (CLAUDE.md §4U.5 item 2). A violation fails CI.
import globals from "globals";
import tseslint from "typescript-eslint";

/**
 * Phase C14 §3.1 (AC-C14-03): user-visible interface text comes from the typed catalogs of `@enterpriseforms/i18n`, never from
 * string literals in JSX. This in-repo rule (no dependency) reports
 * - JSX text and string-literal JSX children that contain a letter;
 * - string literals (also in template literals without expressions and in `?:` / `&&` / `||` branches) given to the text
 *   attributes `title`, `placeholder`, `alt`, `label` and the text-carrying ARIA attributes (`aria-label`, `aria-description`,
 *   `aria-roledescription`, `aria-valuetext`, `aria-placeholder`, `aria-braillelabel`, `aria-brailleroledescription`); token and
 *   id-reference ARIA attributes (`aria-live="polite"`, `aria-labelledby`, `aria-hidden`, …) carry no prose and are not checked.
 * Documented exceptions: tests and stories (excluded by file), the development-only internal gallery (excluded by file), and
 * technical identifiers — text without any letter, all-capital codes or format names (`CSV`, `FORM_TRANSLATIONS_PUBLISHED`),
 * and single dotted/dashed/slashed tokens (`feature.area.name`, `America/Toronto`, `en-CA`). Severity: `error` (§8).
 *
 * Second review (C14): the rule also covers `.ts` modules that return display strings (feature `model/` helpers and the like):
 * - custom JSX props that carry prose by convention (`header`, `lead`, `caption`, `description`, `retryLabel`, `emptyLabel`,
 *   `ariaLabel`), in addition to the attributes above;
 * - string literals assigned to object-literal properties with those display keys (`header`, `label`, `title`, `description`,
 *   `lead`, `caption`, `retryLabel`, `emptyLabel`, `placeholder`, `ariaLabel`), e.g. a column definition `{ header: "Name" }`.
 * Catalog files (`i18n/{en,fr}.ts`, `packages/i18n/src/catalogs/**`, the renderer's validation catalogs) are excluded by file.
 */
const TEXT_ATTRIBUTES = new Set(["title", "placeholder", "alt", "label", "aria-label", "aria-description", "aria-roledescription", "aria-valuetext", "aria-placeholder", "aria-braillelabel", "aria-brailleroledescription", "header", "lead", "caption", "description", "retryLabel", "emptyLabel", "ariaLabel"]);
const TEXT_PROPERTIES = new Set(["header", "label", "title", "description", "lead", "caption", "retryLabel", "emptyLabel", "placeholder", "ariaLabel"]);

function isInterfaceProse(raw) {
  const text = raw.trim();
  if (!/\p{L}/u.test(text)) {
    return false;
  }
  if (/^[A-Z0-9_]+$/.test(text)) {
    return false;
  }
  return !/^[A-Za-z0-9]+([._:/+-][A-Za-z0-9]+)+$/.test(text);
}

function literalTexts(node) {
  if (!node) {
    return [];
  }
  switch (node.type) {
    case "Literal":
      return typeof node.value === "string" ? [node.value] : [];
    case "TemplateLiteral":
      // The static text with each expression as a token, so a key built as `area.${code}` reads as an identifier, not prose.
      return [node.quasis.map((quasi) => quasi.value.cooked ?? "").join("0")];
    case "ConditionalExpression":
      return [...literalTexts(node.consequent), ...literalTexts(node.alternate)];
    case "LogicalExpression":
      return [...literalTexts(node.left), ...literalTexts(node.right)];
    case "JSXExpressionContainer":
      return literalTexts(node.expression);
    default:
      return [];
  }
}

const noLiteralInterfaceText = {
  meta: {
    type: "suggestion",
    docs: { description: "User-visible interface text must come from the i18n catalogs (Phase C14)." },
    schema: [],
    messages: {
      jsxText: "Interface text \"{{text}}\" is a literal. Move it to the feature's i18n/{en,fr}.ts catalog and render it with useText() (C14).",
      attribute: "The {{name}} text \"{{text}}\" is a literal. Move it to the feature's i18n/{en,fr}.ts catalog (C14).",
      property: "The display property {{name}}: \"{{text}}\" is a literal. Move it to the feature's i18n/{en,fr}.ts catalog (C14).",
    },
  },
  create(context) {
    const excerpt = (text) => (text.trim().length > 40 ? `${text.trim().slice(0, 37)}...` : text.trim());
    return {
      JSXText(node) {
        if (isInterfaceProse(node.value)) {
          context.report({ node, messageId: "jsxText", data: { text: excerpt(node.value) } });
        }
      },
      JSXExpressionContainer(node) {
        if (node.parent?.type !== "JSXElement" && node.parent?.type !== "JSXFragment") {
          return;
        }
        for (const text of literalTexts(node.expression)) {
          if (isInterfaceProse(text)) {
            context.report({ node, messageId: "jsxText", data: { text: excerpt(text) } });
            return;
          }
        }
      },
      Property(node) {
        const key = node.key?.type === "Identifier" ? node.key.name : node.key?.type === "Literal" ? String(node.key.value) : null;
        if (node.computed || !key || !TEXT_PROPERTIES.has(key) || node.parent?.type !== "ObjectExpression") {
          return;
        }
        for (const text of literalTexts(node.value)) {
          if (isInterfaceProse(text)) {
            context.report({ node, messageId: "property", data: { name: key, text: excerpt(text) } });
            return;
          }
        }
      },
      JSXAttribute(node) {
        const name = node.name.type === "JSXIdentifier" ? node.name.name : null;
        if (!name || !TEXT_ATTRIBUTES.has(name)) {
          return;
        }
        for (const text of literalTexts(node.value)) {
          if (isInterfaceProse(text)) {
            context.report({ node, messageId: "attribute", data: { name, text: excerpt(text) } });
            return;
          }
        }
      },
    };
  },
};

/**
 * UX modernization P0 (approved proposal revision 4, 03-visual-design-standard.md section 15): the shared-component standard as one
 * in-repo rule, reported as WARNINGS in P0 so the existing violations are inventoried without application-wide remediation. Each later
 * phase removes the violations of the features it adopts and the lead raises the matching check to an error for those folders. Checks:
 * - `lucideImport`: `lucide-react` is imported only inside packages/ui (icons live in actionIcons / navigationIcons / fileTypeIcons / securityIcons);
 * - `linkWrapsButton`: a router `Link` or an `a` never contains a `Button` (invalid HTML); use `LinkButton`;
 * - `hexColour`: no raw hex colour in `className` or `style` (tokens only);
 * - `textSizeUtility`: no `text-sm` / `text-xs` in the applications (use the role classes text-control / text-label / text-help / text-body-copy);
 * - `cardWithoutVariant`: `<Card>` without a `variant` is the grouping card the standard retires (use Section, or variant="form" / "interactive");
 * - `rawDetails`: a raw `<details>` outside the shared Disclosure.
 */
const sharedComponentStandard = {
  meta: {
    type: "suggestion",
    docs: { description: "Shared component standard of the UX modernization (P0: warnings; later phases: errors per adopted feature)." },
    schema: [],
    messages: {
      lucideImport: "Import icons from the shared icon sets of @enterpriseforms/ui (ActionIcons, NavigationIcons, FileTypeIcons, SecurityIcons), not lucide-react directly (standard section 15).",
      linkWrapsButton: "A link must not contain a Button (invalid HTML). Use LinkButton from @enterpriseforms/ui (standard section 6).",
      hexColour: "Raw colour {{text}} in {{name}}: use a design token class (standard section 2).",
      textSizeUtility: "{{text}} in an application file: use the type role classes text-control, text-label, text-help or text-body-copy (standard section 3).",
      cardWithoutVariant: "Card without a variant is a grouping card: use Section (h2 + hairline) or Card variant=\"form\" / \"interactive\" (standard section 8).",
      rawDetails: "Use the shared Disclosure from @enterpriseforms/ui instead of a raw <details> (standard section 12).",
    },
  },
  create(context) {
    const file = context.filename.replace(/\\/g, "/");
    const inUiPackage = /\/packages\/ui\//.test(file);
    const inApp = /\/apps\//.test(file);
    const hex = /#[0-9a-fA-F]{3,8}\b/;
    const textSize = /(^|\s|:)text-(sm|xs)(\s|$)/;
    const elementName = (node) => (node?.openingElement?.name?.type === "JSXIdentifier" ? node.openingElement.name.name : null);
    const checkClassText = (node, name, text) => {
      if (hex.test(text)) {
        context.report({ node, messageId: "hexColour", data: { name, text: text.match(hex)[0] } });
      }
      if (inApp && name === "className" && textSize.test(text)) {
        context.report({ node, messageId: "textSizeUtility", data: { text: text.match(textSize)[0].trim() } });
      }
    };
    return {
      ImportDeclaration(node) {
        if (!inUiPackage && node.source.value === "lucide-react") {
          context.report({ node, messageId: "lucideImport" });
        }
      },
      JSXElement(node) {
        const name = elementName(node);
        if ((name === "Link" || name === "a") && node.children.some((child) => child.type === "JSXElement" && ["Button", "IconButton"].includes(elementName(child)))) {
          context.report({ node: node.openingElement, messageId: "linkWrapsButton" });
        }
        if (name === "Card" && !inUiPackage && !node.openingElement.attributes.some((attribute) => attribute.type === "JSXAttribute" && attribute.name.name === "variant")) {
          context.report({ node: node.openingElement, messageId: "cardWithoutVariant" });
        }
        if (name === "details" && !inUiPackage) {
          context.report({ node: node.openingElement, messageId: "rawDetails" });
        }
      },
      JSXAttribute(node) {
        const name = node.name.type === "JSXIdentifier" ? node.name.name : null;
        if (name !== "className" && name !== "style") {
          return;
        }
        for (const text of literalTexts(node.value)) {
          checkClassText(node, name, text);
        }
        if (node.value?.type === "JSXExpressionContainer" && node.value.expression.type === "TemplateLiteral") {
          for (const quasi of node.value.expression.quasis) {
            checkClassText(node, name, quasi.value.cooked ?? "");
          }
        }
        if (name === "style" && node.value?.type === "JSXExpressionContainer" && node.value.expression.type === "ObjectExpression") {
          for (const property of node.value.expression.properties) {
            if (property.type === "Property" && property.value.type === "Literal" && typeof property.value.value === "string" && hex.test(property.value.value)) {
              context.report({ node: property, messageId: "hexColour", data: { name: "style", text: property.value.value.match(hex)[0] } });
            }
          }
        }
      },
    };
  },
};

const enterpriseFormsPlugin = { rules: { "no-literal-interface-text": noLiteralInterfaceText, "shared-component-standard": sharedComponentStandard } };

const transportMessage =
  "All server I/O goes through the app-shell request coordinator (ADR-PB-007). No raw fetch/axios in features or UI packages.";

/**
 * Shared-control consistency (docs/ui/FORM_CONTROL_LAYOUT_STANDARD.md §8, owner assignment 2026-12-04): applications and the form
 * renderer/designer packages build labelled
 * controls from @enterpriseforms/ui (TextInput, TextArea, Select, SearchableSelect, Checkbox, RadioGroup, ToggleButtonGroup,
 * FieldShell, FieldRow), never hand-styled native controls, the raw control classes or `items-end` rows. A genuine exception is
 * marked with `// eslint-disable-next-line no-restricted-syntax -- <reason>`.
 */
const controlStandard = "See docs/ui/FORM_CONTROL_LAYOUT_STANDARD.md.";
const sharedControlSyntax = [
  { selector: "JSXOpeningElement[name.name=/^(select|textarea)$/]", message: `Use the shared Select / SearchableSelect / TextArea from @enterpriseforms/ui, not a native <select>/<textarea>. ${controlStandard}` },
  { selector: "JSXOpeningElement[name.name='input']:not(:has(JSXAttribute[name.name='type'][value.value=/^(checkbox|radio|file|hidden)$/]))", message: `Use the shared TextInput (or FieldShell) from @enterpriseforms/ui, not a raw <input>; only visually hidden file inputs and checkbox/radio/hidden inputs are allowed. ${controlStandard}` },
  { selector: "JSXAttribute[name.name='className'] Literal[value=/items-end/]", message: `Do not align fields or a field and a button with items-end: use FieldRow (items-start) and the field's actions slot; headings and toolbars use items-start or items-center. ${controlStandard}` },
  { selector: "JSXAttribute[name.name='className'] TemplateElement[value.raw=/items-end/]", message: `Do not align fields or a field and a button with items-end: use FieldRow (items-start) and the field's actions slot; headings and toolbars use items-start or items-center. ${controlStandard}` },
];
const sharedControlImports = { name: "@enterpriseforms/ui", importNames: ["inputClass", "controlSurfaceClass"], message: `The raw control classes are internal to the shared components: use TextInput, TextArea, Select or FieldShell. ${controlStandard}` };
const dateFormattingSyntax = [
  { selector: "CallExpression[callee.property.name=/^toLocale(Date|Time)?String$/]", message: "Format dates and numbers with useFormatter()/getActiveFormatter() from @enterpriseforms/ui, never toLocale*String (C8 M3)." },
  { selector: "MemberExpression[object.name='Intl'][property.name=/^(DateTimeFormat|NumberFormat)$/]", message: "Use the shared formatter in packages/ui/src/formatting.ts, never Intl.DateTimeFormat/NumberFormat directly (C8 M3)." },
];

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
          paths: [sharedControlImports],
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
    // Phase C14 §3.1: one interface-text mechanism; literal user-visible text in JSX is reported (see the rule's comment above).
    files: ["apps/web/src/**/*.{ts,tsx}", "apps/platform-console/src/**/*.{ts,tsx}", "packages/*/src/**/*.{ts,tsx}"],
    ignores: [
      "**/*.test.{ts,tsx}",
      "**/*.stories.{ts,tsx}",
      "apps/web/src/features/support/pages/GalleryPage.tsx",
      "apps/web/src/features/support/developmentGallery.ts",
      // Catalogs are where interface text belongs.
      "**/i18n/en.ts",
      "**/i18n/fr.ts",
      "packages/i18n/src/catalogs/**",
      "packages/form-renderer/src/validationCatalog/**",
      // Generated API types (OpenAPI descriptions, not interface text).
      "packages/api-client/src/generated/**",
      "apps/platform-console/src/api/generated/**",
    ],
    plugins: { enterpriseforms: enterpriseFormsPlugin },
    rules: { "enterpriseforms/no-literal-interface-text": "error" },
  },
  {
    // UX modernization P0: the shared-component standard as warnings (inventory only; see docs/ui/UX_MODERNIZATION_P0_RECORD.md for the
    // adoption plan). Tests, catalogues, generated code and the development gallery are excluded.
    files: ["apps/web/src/**/*.{ts,tsx}", "apps/platform-console/src/**/*.{ts,tsx}", "packages/*/src/**/*.{ts,tsx}"],
    ignores: ["**/*.test.{ts,tsx}", "**/i18n/en.ts", "**/i18n/fr.ts", "packages/i18n/src/catalogs/**", "packages/api-client/src/generated/**", "apps/platform-console/src/api/generated/**", "apps/web/src/features/support/pages/GalleryPage.tsx", "apps/web/src/gallery-main.tsx"],
    plugins: { enterpriseforms: enterpriseFormsPlugin },
    rules: { "enterpriseforms/shared-component-standard": "warn" },
  },
  {
    // Phase C14: packages/i18n is a platform package. It depends on React only: never on business features, the API client,
    // the request coordinator, the UI package or an application (so the web app, the Platform Console and packages/ui can all
    // use it without a cycle), and it performs no network I/O.
    files: ["packages/i18n/**/*.{ts,tsx}"],
    rules: {
      "no-restricted-globals": ["error", { name: "fetch", message: transportMessage }, { name: "XMLHttpRequest", message: transportMessage }],
      "no-restricted-imports": [
        "error",
        {
          patterns: [
            { group: ["@enterpriseforms/*", "**/features/**", "**/apps/**", "**/packages/**"], message: "packages/i18n depends on React only (no business, API-client, UI or application imports)." },
            { group: ["axios", "ky", "got", "node-fetch", "undici"], message: transportMessage },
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
          paths: [sharedControlImports],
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
          paths: [sharedControlImports],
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
    // Phase C14 §3.1 (I-C14-8): the Console language choice is the one value the Console keeps in the browser — a non-sensitive
    // code accepted only when it is exactly "en" or "fr", read and written inside try/catch, in this single module.
    files: ["apps/platform-console/src/i18n/language.ts"],
    rules: { "no-restricted-globals": ["error", { name: "fetch", message: "Only apps/platform-console/src/api/client.ts talks to the network." }, { name: "XMLHttpRequest", message: transportMessage }, { name: "sessionStorage", message: "The console stores nothing else in the browser." }] },
  },
  {
    // C8 M3: one formatting resolver. Dates, times and numbers are shown only through packages/ui/src/formatting.ts, which resolves
    // explicit > organization > browser per setting. Ad-hoc toLocale*String or Intl formatters would ignore the user's choices.
    files: ["apps/web/src/**/*.{ts,tsx}", "packages/*/src/**/*.{ts,tsx}"],
    ignores: ["packages/ui/src/formatting.ts", "**/*.test.{ts,tsx}"],
    rules: { "no-restricted-syntax": ["error", ...dateFormattingSyntax] },
  },
  {
    // Shared-control consistency (see sharedControlSyntax). Flat config replaces a rule's options per file, so the web app's entry
    // repeats the C8 M3 formatting selectors above. The development-only gallery demonstrates raw states and is excluded.
    files: ["apps/web/src/**/*.{ts,tsx}"],
    ignores: ["**/*.test.{ts,tsx}", "apps/web/src/features/support/pages/GalleryPage.tsx"],
    rules: { "no-restricted-syntax": ["error", ...dateFormattingSyntax, ...sharedControlSyntax] },
  },
  {
    files: ["apps/platform-console/src/**/*.{ts,tsx}"],
    ignores: ["**/*.test.{ts,tsx}"],
    rules: { "no-restricted-syntax": ["error", ...sharedControlSyntax] },
  },
  {
    // The form renderer and designer packages build on the same shared controls (they are not themselves the control library).
    files: ["packages/form-renderer/src/**/*.{ts,tsx}", "packages/form-designer/src/**/*.{ts,tsx}"],
    ignores: ["**/*.test.{ts,tsx}"],
    rules: { "no-restricted-syntax": ["error", ...dateFormattingSyntax, ...sharedControlSyntax] },
  },
  {
    // App shell composes feature public exports only.
    files: ["apps/web/src/app/**/*.{ts,tsx}"],
    rules: {
      "no-restricted-imports": [
        "error",
        {
          paths: [sharedControlImports],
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
