import type { ImportJobPageResponse, ImportJobResponse } from "@enterpriseforms/api-client";
import type { ImportRunnerApi } from "../model/importRunner";
import type { MigrationImportApi, MigrationImportJob, MigrationImportState } from "./migrationImportApi";

/**
 * Phase C17 (ADR-PB-007): the app-shell import runner drives migration imports too — the package transfer (acknowledged 4 MiB chunks on the
 * file-transfer lane, then `package/complete`) and the bounded advance loop — so moving around the application stops neither. This adapter
 * presents a migration job in the runner's job shape; the original job travels along as `migration`. States: Created → Created; Verified →
 * Validated (waits for the mapping, never advanced); MappingApproved → Approved and Running → Processing (advanced); the four terminal states
 * keep their names.
 */
export type MigrationRunnerJob = ImportJobResponse & { migration: MigrationImportJob };

const STATES: Record<MigrationImportState, string> = {
  Created: "Created",
  Verified: "Validated",
  MappingApproved: "Approved",
  Running: "Processing",
  Completed: "Completed",
  PartiallyCompleted: "PartiallyCompleted",
  Failed: "Failed",
  Cancelled: "Cancelled",
};

export function toRunnerJob(job: MigrationImportJob, organizationId: string | null): MigrationRunnerJob {
  return {
    importJobId: job.migrationImportJobId,
    organizationId: organizationId ?? "",
    importJobState: STATES[job.migrationJobState] ?? job.migrationJobState,
    importJobRevision: job.migrationJobRevision,
    sourceBytes: job.packageBytes,
    receivedChunkNumbers: job.receivedChunkNumbers ?? [],
    createdOn: job.createdOn,
    migration: job,
  } as unknown as MigrationRunnerJob;
}

export function migrationOf(job: ImportJobResponse | null | undefined): MigrationImportJob | null {
  return (job as MigrationRunnerJob | null | undefined)?.migration ?? null;
}

export function migrationRunnerApi(api: MigrationImportApi, organizationId: () => string | null): ImportRunnerApi {
  const wrap = async (job: Promise<MigrationImportJob>) => ({ result: toRunnerJob(await job, organizationId()) as ImportJobResponse });
  return {
    // Discovery: the person's own migration imports (at most 50, newest first); the runner advances the approved and running ones.
    mine: async (_cursor, signal) => ({ result: { jobs: (await api.list(signal)).jobs.map((job) => toRunnerJob(job, organizationId())), nextCursor: null } as unknown as ImportJobPageResponse }),
    get: (id, signal) => wrap(api.get(id, signal)),
    advance: (id, signal) => wrap(api.advance(id, signal)),
    // A migration import is not bound to a session: there is nothing to rebind; the job is read again.
    rebind: (id) => wrap(api.get(id)),
    sourceChunk: async (id, chunkNumber, bytes, signal) => ({ result: (await api.chunk(id, chunkNumber, bytes, signal)) as never }),
    completeSource: (id, request) => wrap(api.complete(id, Number(request.chunkCount), Number(request.sourceBytes))),
  };
}
