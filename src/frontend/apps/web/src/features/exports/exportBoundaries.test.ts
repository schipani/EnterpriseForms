// @vitest-environment node
import { ESLint } from "eslint";
import { describe, expect, it } from "vitest";

/**
 * Phase C12 ESLint import boundaries (CLAUDE.md §4U.5 item 2): another feature imports `exports` only through its public entrypoints,
 * the app shell mounts the runner through `exports/runner`, and no export code reaches the network outside the coordinator. Each case is
 * linted as a file at the given path with the repository's own configuration (Vitest runs from src/frontend).
 */
const eslint = new ESLint();

async function rules(code: string, filePath: string): Promise<string[]> {
  const [result] = await eslint.lintText(code, { filePath });
  return (result?.messages ?? []).map((message) => message.ruleId ?? "parse-error");
}

describe("exports feature import boundaries", () => {
  it("another feature may import the public index but never the pages, components or model folders", async () => {
    expect(await rules('import { NewExportPage } from "../../exports";\nvoid NewExportPage;\n', "apps/web/src/features/jobs/pages/__boundary__.ts")).toEqual([]);
    for (const target of ["../../exports/pages/NewExportPage", "../../exports/components/ExportRunnerProvider", "../../exports/model/exportRunner"]) {
      expect(await rules(`import * as x from "${target}";\nvoid x;\n`, "apps/web/src/features/jobs/pages/__boundary__.ts")).toContain("no-restricted-imports");
    }
  }, 30_000);

  it("the app shell may mount the runner entrypoint but not import feature folders", async () => {
    expect(await rules('import { ExportRunnerProvider } from "../features/exports/runner";\nvoid ExportRunnerProvider;\n', "apps/web/src/app/__boundary__.tsx")).toEqual([]);
    expect(await rules('import * as x from "../features/exports/components/ExportRunnerProvider";\nvoid x;\n', "apps/web/src/app/__boundary__.tsx")).toContain("no-restricted-imports");
  }, 30_000);

  it("deeper relative forms are caught too: a nested feature file cannot reach another feature's implementation folders (review finding 12)", async () => {
    const nested = "apps/web/src/features/jobs/pages/sections/__boundary__.ts";
    for (const target of ["../../../exports/model/exportRunner", "../../../exports/components/ExportRunnerProvider", "../../../exports/pages/NewExportPage", "../../../../features/exports/model/exportText"]) {
      expect(await rules(`import * as x from "${target}";\nvoid x;\n`, nested)).toContain("no-restricted-imports");
    }
    expect(await rules('import * as x from "../../../exports";\nvoid x;\n', nested)).toEqual([]);
    // A nested file of the same feature still reaches its own folders.
    expect(await rules('import * as x from "../../components/ExportJobCard";\nvoid x;\n', nested)).toEqual([]);
    // A nested app-shell file cannot reach feature folders either.
    expect(await rules('import * as x from "../../features/exports/model/exportRunner";\nvoid x;\n', "apps/web/src/app/shell/__boundary__.tsx")).toContain("no-restricted-imports");
  }, 30_000);

  it("only the app shell imports the runner entrypoint; features use the runner hooks from the exports index (review finding 12)", async () => {
    for (const [target, file] of [
      ["../../exports/runner", "apps/web/src/features/jobs/pages/__boundary__.ts"],
      ["../../../exports/runner", "apps/web/src/features/jobs/pages/sections/__boundary__.ts"],
      ["../exports/runner", "apps/web/src/features/__boundary__.ts"],
    ] as const) {
      expect(await rules(`import * as x from "${target}";\nvoid x;\n`, file)).toContain("no-restricted-imports");
    }
    expect(await rules('import { useExportRunner } from "../../exports";\nvoid useExportRunner;\n', "apps/web/src/features/jobs/pages/__boundary__.ts")).toEqual([]);
    expect(await rules('import { ExportRunnerProvider } from "../features/exports/runner";\nvoid ExportRunnerProvider;\n', "apps/web/src/app/__boundary__.tsx")).toEqual([]);
  }, 30_000);

  it("export code has no transport of its own", async () => {
    expect(await rules('export const go = () => fetch("/api/v1/exports");\n', "apps/web/src/features/exports/model/__boundary__.ts")).toContain("no-restricted-globals");
    expect(await rules('import axios from "axios";\nvoid axios;\n', "apps/web/src/features/exports/model/__boundary__.ts")).toContain("no-restricted-imports");
  }, 30_000);
});
