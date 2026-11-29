// @vitest-environment node
import { ESLint } from "eslint";
import { describe, expect, it } from "vitest";

/**
 * Phase C13 ESLint import boundaries (CLAUDE.md §4U.5 item 2), as for C12 exports: another feature imports `imports` only through its
 * public index, only the app shell mounts the runner through `imports/runner`, and no import code reaches the network outside the
 * coordinator. Each case is linted as a file at the given path with the repository's own configuration (Vitest runs from src/frontend).
 */
const eslint = new ESLint();

async function rules(code: string, filePath: string): Promise<string[]> {
  const [result] = await eslint.lintText(code, { filePath });
  return (result?.messages ?? []).map((message) => message.ruleId ?? "parse-error");
}

describe("imports feature import boundaries", () => {
  it("another feature may import the public index but never the pages, components or model folders", async () => {
    expect(await rules('import { ImportCenterPage } from "../../imports";\nvoid ImportCenterPage;\n', "apps/web/src/features/jobs/components/__boundary__.ts")).toEqual([]);
    for (const target of ["../../imports/pages/ImportCenterPage", "../../imports/components/ImportRunnerProvider", "../../imports/model/importRunner", "../../../imports/model/importText"]) {
      const file = target.startsWith("../../../") ? "apps/web/src/features/jobs/components/nested/__boundary__.ts" : "apps/web/src/features/jobs/components/__boundary__.ts";
      expect(await rules(`import * as x from "${target}";\nvoid x;\n`, file)).toContain("no-restricted-imports");
    }
  }, 30_000);

  it("only the app shell imports the runner entrypoint", async () => {
    expect(await rules('import { ImportRunnerProvider } from "../features/imports/runner";\nvoid ImportRunnerProvider;\n', "apps/web/src/app/__boundary__.tsx")).toEqual([]);
    expect(await rules('import * as x from "../features/imports/components/ImportRunnerProvider";\nvoid x;\n', "apps/web/src/app/__boundary__.tsx")).toContain("no-restricted-imports");
    for (const [target, file] of [
      ["../../imports/runner", "apps/web/src/features/jobs/pages/__boundary__.ts"],
      ["../../../imports/runner", "apps/web/src/features/jobs/pages/sections/__boundary__.ts"],
    ] as const) {
      expect(await rules(`import * as x from "${target}";\nvoid x;\n`, file)).toContain("no-restricted-imports");
    }
    expect(await rules('import { useImportRunner } from "../../imports";\nvoid useImportRunner;\n', "apps/web/src/features/jobs/pages/__boundary__.ts")).toEqual([]);
  }, 30_000);

  it("import code has no transport of its own", async () => {
    expect(await rules('export const go = () => fetch("/api/v1/imports");\n', "apps/web/src/features/imports/model/__boundary__.ts")).toContain("no-restricted-globals");
    expect(await rules('import axios from "axios";\nvoid axios;\n', "apps/web/src/features/imports/model/__boundary__.ts")).toContain("no-restricted-imports");
  }, 30_000);
});
