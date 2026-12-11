import { describe, expect, it } from "vitest";
import { ImportRunner } from "../model/importRunner";
import type { MigrationImportApi, MigrationImportJob } from "./migrationImportApi";
import { migrationOf, migrationRunnerApi, toRunnerJob } from "./migrationRunnerAdapter";

/** Phase C17 (ADR-PB-007): the app-shell runner sends a migration package and advances an approved migration import through the adapter. */
const ORG = "0190a000-0000-7000-8000-000000000001";

function job(state: MigrationImportJob["migrationJobState"], extra: Partial<MigrationImportJob> = {}): MigrationImportJob {
  return { migrationImportJobId: "0190a000-0000-7000-8000-0000000000aa", migrationJobState: state, migrationJobRevision: 1, eTag: '"x:1"', packageBytes: 10, receivedChunkCount: 0, receivedChunkNumbers: [],
    isCrossOrganization: false, formCount: 0, versionCount: 0, recordCount: 0, historyRevisionCount: 0, documentCount: 0, identityClaimCount: 0, mappingSaved: false, importedFormCount: 0,
    publishedVersionCount: 0, importedRecordCount: 0, importedRevisionCount: 0, appliedOwnerCount: 0, ignoredClaimCount: 0, failedItemCount: 0, skippedDocumentCount: 0, skippedValueCount: 0,
    excludedChallengedRecordCount: 0, withheldDocumentCount: 0, partialPackage: false, createdOn: new Date().toISOString(), issues: [], sourceOrganizationId: null, packageIntent: null, mappingApprovedOn: null,
    lastErrorCode: null, terminalOn: null, ...extra };
}

describe("migration runner adapter", () => {
  it("maps the migration states onto the runner's (only approved and running jobs are advanced)", () => {
    expect(toRunnerJob(job("Created"), ORG).importJobState).toBe("Created");
    expect(toRunnerJob(job("Verified"), ORG).importJobState).toBe("Validated");
    expect(toRunnerJob(job("MappingApproved"), ORG).importJobState).toBe("Approved");
    expect(toRunnerJob(job("Running"), ORG).importJobState).toBe("Processing");
    expect(migrationOf(toRunnerJob(job("Completed"), ORG))?.migrationJobState).toBe("Completed");
  });

  it("sends every package chunk, then completes, from the app-shell runner", async () => {
    const calls: string[] = [];
    const api = {
      list: () => Promise.resolve({ jobs: [] }),
      get: () => Promise.resolve(job("Created")),
      chunk: (_id: string, n: number) => {
        calls.push(`chunk:${n}`);
        return Promise.resolve({});
      },
      complete: (_id: string, count: number, bytes: number) => {
        calls.push(`complete:${count}:${bytes}`);
        return Promise.resolve(job("Verified", { migrationJobRevision: 2 }));
      },
      advance: () => Promise.resolve(job("Completed")),
    } as unknown as MigrationImportApi;
    const runner = new ImportRunner(migrationRunnerApi(api, () => ORG), { locks: null, readChunk: (blob) => Promise.resolve(new ArrayBuffer(blob.size)) });
    await runner.start(ORG, "user");
    const file = new File([new Uint8Array(10)], "package.zip");
    expect(runner.upload(toRunnerJob(job("Created"), ORG), file)).toBe(true);
    await expect.poll(() => runner.entry(job("Created").migrationImportJobId)?.transfer?.phase).toBe("done");
    expect(calls).toEqual(["chunk:1", "complete:1:10"]);
    expect(migrationOf(runner.entry(job("Created").migrationImportJobId)?.job)?.migrationJobState).toBe("Verified");
  });
});
