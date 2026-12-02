import { render } from "@testing-library/react";
import { readdirSync, readFileSync, statSync } from "node:fs";
import { dirname, join, relative, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { describe, expect, it } from "vitest";
import { FormRenderer } from "./FormRenderer";
import type { FormLayout } from "./layout";
import type { RendererField } from "./validation";

/**
 * Phase C14 AC-C14-09 / §4 ("`sourceDigest` values are designer metadata: they appear only in designer draft and PG-036 responses
 * under design authority and are stripped from every record, user preview, export, search-builder, history, sharing and comparison
 * projection"), client part:
 *  - only the designer feature (`features/form-designer`), the designer package and the layout codec of the renderer package refer to
 *    `sourceDigest` (or the form-name `translationSourceDigest`); no other feature, page or the Platform Console does;
 *  - the renderer never puts a digest into the DOM, even when given a draft layout that carries them (designer previews).
 */

const here = dirname(fileURLToPath(import.meta.url));
const frontendRoot = resolve(here, "../../..");

/** Where a source digest may legitimately be read or written (paths relative to src/frontend, prefix match). */
const DESIGNER_OWNED = [
  "apps/web/src/features/form-designer/",
  "packages/form-designer/src/",
  // The v3 codec (strict schema, NFC + SHA-256 of the source text) and its public exports; the renderer itself never reads them.
  "packages/form-renderer/src/layout.ts",
  "packages/form-renderer/src/sha256.ts",
  "packages/form-renderer/src/index.ts",
  // Generated from the OpenAPI contract (designer and PG-036 response types).
  "packages/api-client/src/generated/",
];

function sources(): string[] {
  const files: string[] = [];
  const walk = (directory: string) => {
    for (const entry of readdirSync(directory)) {
      const path = join(directory, entry);
      if (statSync(path).isDirectory()) {
        if (entry !== "node_modules" && entry !== "dist") {
          walk(path);
        }
      } else if (/\.tsx?$/.test(entry) && !/\.test\.tsx?$/.test(entry)) {
        files.push(relative(frontendRoot, path).replaceAll("\\", "/"));
      }
    }
  };
  for (const top of ["apps", "packages"]) {
    for (const name of readdirSync(join(frontendRoot, top))) {
      const src = join(frontendRoot, top, name, "src");
      try {
        if (statSync(src).isDirectory()) {
          walk(src);
        }
      } catch {
        // a workspace without src
      }
    }
  }
  return files;
}

const DIGEST = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
const GIVEN = "0199a2b3-c4d5-7e6f-8123-456789abc401";

describe("sourceDigest stays designer metadata (AC-C14-09)", () => {
  it("only the designer feature, the designer package and the layout codec refer to a source digest", () => {
    const files = sources();
    expect(files.length).toBeGreaterThan(100);
    const outside = files.filter((file) => !DESIGNER_OWNED.some((owned) => file.startsWith(owned))).filter((file) => /sourceDigest|SourceDigest|source_digest/.test(readFileSync(join(frontendRoot, file), "utf8")));
    expect(outside, "files outside the designer that read or render a source digest").toEqual([]);
  });

  it("the renderer never puts a digest into the DOM, even for a draft layout that carries digests", () => {
    const layout: FormLayout = {
      layoutSchemaVersion: 3,
      sourceLanguage: "en",
      title: "Intake",
      titleTranslations: { fr: { text: "Accueil", sourceDigest: DIGEST } },
      sections: [
        {
          sectionKey: "main",
          title: "Identity",
          gridColumns: 4,
          translations: { fr: { title: { text: "Identité", sourceDigest: DIGEST } } },
          elements: [{ kind: "field", fieldDefinitionId: GIVEN, control: "text", label: "Given name", required: false, layout: { columnSpan: 4, startOnNewRow: false }, translations: { fr: { label: { text: "Prénom", sourceDigest: DIGEST } } } }],
        },
      ],
    };
    const fields: RendererField[] = [{ fieldDefinitionId: GIVEN, fieldKey: "given_name", fieldDisplayName: "Given name", fieldDataType: "String", options: [] }];
    for (const language of ["fr", "en"]) {
      const { container, unmount } = render(<FormRenderer layout={layout} fields={fields} values={{ given_name: "Zoë" }} displayLanguage={language} breakpoint="desktop" />);
      expect(container.innerHTML).not.toContain(DIGEST);
      expect(container.innerHTML).not.toMatch(/sourceDigest/i);
      unmount();
    }
  });
});
