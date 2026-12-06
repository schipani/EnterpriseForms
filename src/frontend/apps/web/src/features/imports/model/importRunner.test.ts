import type { ImportJobResponse } from "@enterpriseforms/api-client";
import { OperationError } from "@enterpriseforms/app-runtime";
import { describe, expect, it, vi } from "vitest";
import { IMPORT_CHUNK_BYTES, ImportRunner, backoffSeconds, classifyAdvanceFailure, type ImportRunnerApi, type ImportRunnerOptions, type LockManagerLike } from "./importRunner";

/**
 * Phase C13 import runner (WP-0 §3.3, §3.6; OD-C13-1 A): the source transfer in acknowledged 1-based 4 MiB chunks that skips what the
 * server already holds, one advance loop per approved job with backoff on outages, a brief pause while another step holds the lease, a stop
 * on IMPORT_RESUME_REQUIRED (Resume here rebinds with step-up), Pause and Continue here in this tab, terminal states, and a reset on sign-out
 * or tenant switch that forgets every job and file. Time is virtual: `sleep` records each wait and resolves at once.
 */

const ORG = "0199a2b3-c4d5-7e6f-8123-456789abc000";
const OTHER_ORG = "0199a2b3-c4d5-7e6f-8123-456789abc999";
const JOB = "0199a2b3-c4d5-7e6f-8123-456789abc001";

function importJob(state: string, revision: number, overrides: Partial<ImportJobResponse> = {}): ImportJobResponse {
  return {
    importJobId: JOB,
    organizationId: ORG,
    targetFormDefinitionId: "0199a2b3-c4d5-7e6f-8123-456789abcf00",
    targetFormVersionId: null,
    sourceFormat: "Csv",
    importJobState: state,
    importJobRevision: revision,
    eTag: `"${JOB}:${revision}"`,
    sourceBytes: 0,
    receivedChunkNumbers: [],
    itemCount: 4,
    validItemCount: 3,
    errorItemCount: 1,
    excludedItemCount: 0,
    documentEntryCount: 0,
    committedItemCount: 0,
    registeredOnlyItemCount: 0,
    notStartedItemCount: 3,
    rejectedDocumentCount: 0,
    sourceWithheldDocumentCount: 0,
    partialSource: false,
    committedDocumentVersionCount: 0,
    ownerSubjectKind: "User",
    ownerTeamId: null,
    duplicateDetectionEnabled: false,
    mappingConfigured: false,
    lastErrorCode: null,
    stateReasonCode: null,
    retryable: false,
    createdOn: new Date().toISOString(),
    dryRunCompletedOn: null,
    approvedOn: null,
    expiresOn: null,
    terminalOn: null,
    processingPausesWhenTabsClosed: true,
    availableReports: [],
    collisionGroups: [],
    rowIssues: [],
    outcomesProvisional: false,
    outcomesCorrectionStopped: false,
    ...overrides,
  };
}

const failure = (status: number, errorCode: string, retryable = false) => new OperationError({ type: "failed", operationId: "op", status, errorCode, retryable });

function harness(extra: Partial<ImportRunnerApi> = {}, locks: LockManagerLike | null = null, options: Partial<ImportRunnerOptions> = {}) {
  const waits: number[] = [];
  const api: ImportRunnerApi = {
    mine: vi.fn(async () => ({ result: { jobs: [], nextCursor: null } })),
    get: vi.fn(async () => ({ result: importJob("Processing", 50) })),
    advance: vi.fn(async () => ({ result: importJob("Completed", 99) })),
    rebind: vi.fn(async () => ({ result: importJob("Processing", 60) })),
    sourceChunk: vi.fn(async (_id: string, chunkNumber: number) => ({ result: { importJobId: JOB, chunkNumber, chunkBytes: 1, receivedChunkNumbers: [chunkNumber], alreadyReceived: false } })),
    completeSource: vi.fn(async () => ({ result: importJob("Uploaded", 5, { sourceFormat: "Csv" }) })),
    ...extra,
  };
  const runner = new ImportRunner(api, {
    locks,
    stepPauseMs: 0,
    busyPauseMs: 2000,
    readChunk: async (blob) => new ArrayBuffer(blob.size),
    sleep: async (ms) => {
      waits.push(ms);
      await Promise.resolve();
    },
    ...options,
  });
  return { api, runner, waits };
}

async function flush(rounds = 40): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    await Promise.resolve();
  }
}

function fileOf(bytes: number, name = "people.csv"): File {
  return new File([new Uint8Array(bytes)], name, { type: "text/csv" });
}

describe("import runner classification", () => {
  it("backs off min(300, 10·2^n) seconds", () => {
    expect([0, 1, 2, 3, 4, 5, 9].map(backoffSeconds)).toEqual([10, 20, 40, 80, 160, 300, 300]);
  });

  it("classifies the server's answers", () => {
    expect(classifyAdvanceFailure(failure(409, "IMPORT_RESUME_REQUIRED")).outcome).toBe("resume");
    expect(classifyAdvanceFailure(failure(409, "IMPORT_SESSION_INVALID")).outcome).toBe("resume");
    expect(classifyAdvanceFailure(failure(409, "IMPORT_STEP_IN_PROGRESS")).outcome).toBe("busy");
    expect(classifyAdvanceFailure(failure(409, "IMPORT_STEP_CONFLICT")).outcome).toBe("conflict");
    expect(classifyAdvanceFailure(failure(503, "AUTHORITY_UNAVAILABLE", true)).outcome).toBe("transient");
    expect(classifyAdvanceFailure(failure(401, "UNAUTHORIZED")).outcome).toBe("session");
    expect(classifyAdvanceFailure(failure(0, "CANCELLED")).outcome).toBe("session");
    expect(classifyAdvanceFailure(failure(0, "CANCELLED"), { interrupted: true }).outcome).toBe("transient");
    expect(classifyAdvanceFailure(failure(423, "INTEGRITY_VERIFICATION_FAILED")).outcome).toBe("final");
    expect(classifyAdvanceFailure(failure(409, "IMPORT_FORM_VERSION_CHANGED")).outcome).toBe("final");
    expect(classifyAdvanceFailure(new Error("offline")).outcome).toBe("transient");
  });
});

describe("import source transfer", () => {
  it("sends 1-based 4 MiB chunks, skips chunks the server already holds and completes with the count and size", async () => {
    const size = 2 * IMPORT_CHUNK_BYTES + 10;
    const { api, runner } = harness({ get: vi.fn(async () => ({ result: importJob("Created", 2, { receivedChunkNumbers: [1] }) })) });
    await runner.start(ORG);
    runner.upload(importJob("Created", 1), fileOf(size));
    await flush();
    const calls = vi.mocked(api.sourceChunk).mock.calls;
    expect(calls.map(([, n, bytes]) => [n, bytes.byteLength])).toEqual([
      [2, IMPORT_CHUNK_BYTES],
      [3, 10],
    ]);
    expect(api.completeSource).toHaveBeenCalledWith(JOB, { chunkCount: 3, sourceBytes: size });
    const entry = runner.entry(JOB)!;
    expect(entry.transfer).toMatchObject({ phase: "done", sentBytes: size, totalBytes: size, localFileName: "people.csv" });
    expect(entry.job?.importJobState).toBe("Uploaded");
    // The file stays in this tab for the mapping step (headers are read locally).
    expect(runner.file(JOB)?.name).toBe("people.csv");
  });

  it("reports a failed chunk and resends only what is missing on retry", async () => {
    let fail = true;
    const { api, runner } = harness({
      get: vi.fn(async () => ({ result: importJob("Created", 2) })),
      sourceChunk: vi.fn(async (_id: string, chunkNumber: number) => {
        if (fail) {
          fail = false;
          throw failure(503, "STORAGE_UNAVAILABLE", true);
        }
        return { result: { importJobId: JOB, chunkNumber, chunkBytes: 5, receivedChunkNumbers: [chunkNumber], alreadyReceived: false } };
      }),
    });
    await runner.start(ORG);
    runner.upload(importJob("Created", 1), fileOf(5));
    await flush();
    expect(runner.entry(JOB)?.transfer).toMatchObject({ phase: "failed", errorCode: "STORAGE_UNAVAILABLE" });
    expect(api.completeSource).not.toHaveBeenCalled();
    runner.retryUpload(JOB);
    await flush();
    expect(api.completeSource).toHaveBeenCalledWith(JOB, { chunkCount: 1, sourceBytes: 5 });
    expect(runner.entry(JOB)?.transfer?.phase).toBe("done");
  });

  it("refuses an empty file locally and never sends a job of another organization", async () => {
    const { api, runner } = harness({ get: vi.fn(async () => ({ result: importJob("Created", 2) })) });
    await runner.start(ORG);
    runner.upload(importJob("Created", 1), fileOf(0));
    await flush();
    expect(runner.entry(JOB)?.transfer).toMatchObject({ phase: "failed", errorCode: "IMPORT_SOURCE_EMPTY" });
    runner.upload(importJob("Created", 1, { importJobId: "0199a2b3-c4d5-7e6f-8123-456789abc777", organizationId: OTHER_ORG }), fileOf(5));
    await flush();
    expect(api.sourceChunk).not.toHaveBeenCalled();
  });

  it("accepts a file chosen again after a reload only when its size matches the uploaded source", async () => {
    const { runner } = harness();
    await runner.start(ORG);
    const uploaded = importJob("Uploaded", 4, { sourceBytes: 12 });
    expect(runner.attachFile(uploaded, fileOf(11))).toBe(false);
    expect(runner.file(JOB)).toBeUndefined();
    expect(runner.attachFile(uploaded, fileOf(12))).toBe(true);
    expect(runner.file(JOB)?.size).toBe(12);
  });
});

describe("import advance loop", () => {
  it("advances an approved job step by step until it ends, and never advances a job before approval", async () => {
    let step = 0;
    const { api, runner } = harness({ advance: vi.fn(async () => ({ result: ++step < 3 ? importJob("Processing", 10 + step, { committedItemCount: step }) : importJob("Completed", 20, { committedItemCount: 3 }) })) });
    await runner.start(ORG);
    runner.track(importJob("Validated", 3));
    await flush();
    expect(api.advance).not.toHaveBeenCalled();
    expect(runner.entry(JOB)?.phase).toBe("idle");
    runner.track(importJob("Approved", 5));
    await flush();
    expect(api.advance).toHaveBeenCalledTimes(3);
    expect(runner.entry(JOB)?.phase).toBe("finished");
    expect(runner.entry(JOB)?.job?.committedItemCount).toBe(3);
  });

  it("waits 2 s, doubling, while another step holds the lease, and backs off on an outage before reading the job again", async () => {
    let call = 0;
    const answers = [failure(409, "IMPORT_STEP_IN_PROGRESS"), failure(409, "IMPORT_STEP_IN_PROGRESS"), failure(503, "AUTHORITY_UNAVAILABLE", true)];
    const { api, runner, waits } = harness({
      advance: vi.fn(async () => {
        const answer = answers[call++];
        if (answer) throw answer;
        return { result: importJob("Completed", 30) };
      }),
    });
    await runner.start(ORG);
    runner.track(importJob("Processing", 5));
    await flush(80);
    expect(waits.filter((ms) => ms > 0)).toEqual([2000, 4000, 10_000]);
    expect(api.get).toHaveBeenCalled();
    expect(runner.entry(JOB)?.phase).toBe("finished");
  });

  it("stops with resume-required when the approval belongs to another session; Resume here rebinds with step-up and continues", async () => {
    let first = true;
    const { api, runner } = harness({
      advance: vi.fn(async () => {
        if (first) {
          first = false;
          throw failure(409, "IMPORT_RESUME_REQUIRED");
        }
        return { result: importJob("Completed", 70) };
      }),
    });
    await runner.start(ORG);
    runner.track(importJob("Paused", 5));
    await flush();
    expect(runner.entry(JOB)?.phase).toBe("resume-required");
    // Reading the job again does not restart it.
    runner.track(importJob("Paused", 6));
    await flush();
    expect(api.advance).toHaveBeenCalledTimes(1);
    await runner.resumeHere(JOB, true);
    await flush();
    expect(api.rebind).toHaveBeenCalledWith(JOB, { useDevelopmentStepUp: true });
    expect(runner.entry(JOB)?.phase).toBe("finished");
  });

  it("Pause stops this tab's loop until Continue here; a list re-read does not restart it", async () => {
    let release: () => void = () => undefined;
    const { api, runner } = harness({
      advance: vi.fn(
        () =>
          new Promise<{ result: ImportJobResponse }>((resolve) => {
            release = () => resolve({ result: importJob("Processing", 40) });
          }),
      ),
    });
    await runner.start(ORG);
    runner.track(importJob("Processing", 5));
    await flush();
    runner.pauseHere(JOB);
    release();
    await flush();
    expect(runner.entry(JOB)?.phase).toBe("paused-here");
    runner.track(importJob("Processing", 41));
    await flush();
    expect(api.advance).toHaveBeenCalledTimes(1);
    vi.mocked(api.advance).mockResolvedValue({ result: importJob("Completed", 50) });
    runner.continueHere(JOB);
    await flush();
    expect(runner.entry(JOB)?.phase).toBe("finished");
  });

  it("a final refusal reads the job once more and stops (a Failed or Stale job is finished)", async () => {
    const { api, runner } = harness({
      advance: vi.fn(async () => {
        throw failure(423, "INTEGRITY_VERIFICATION_FAILED");
      }),
      get: vi.fn(async () => ({ result: importJob("Failed", 90, { lastErrorCode: "INTEGRITY_VERIFICATION_FAILED" }) })),
    });
    await runner.start(ORG);
    runner.track(importJob("Processing", 5));
    await flush();
    expect(api.get).toHaveBeenCalledTimes(1);
    expect(runner.entry(JOB)).toMatchObject({ phase: "finished", lastErrorCode: "INTEGRITY_VERIFICATION_FAILED" });
  });

  it("discovers the person's approved imports on start and forgets everything on a tenant switch", async () => {
    const { api, runner } = harness({
      mine: vi.fn(async () => ({ result: { jobs: [importJob("Processing", 5), importJob("Validated", 2, { importJobId: "0199a2b3-c4d5-7e6f-8123-456789abc002" })], nextCursor: null } })),
      advance: vi.fn(() => new Promise<{ result: ImportJobResponse }>(() => undefined)),
    });
    await runner.start(ORG);
    await flush();
    expect(api.advance).toHaveBeenCalledTimes(1);
    expect(runner.entry("0199a2b3-c4d5-7e6f-8123-456789abc002")).toBeUndefined();
    runner.upload(importJob("Created", 1, { importJobId: "0199a2b3-c4d5-7e6f-8123-456789abc003" }), fileOf(3));
    await runner.start(OTHER_ORG);
    expect(runner.snapshot().size).toBe(0);
    expect(runner.file("0199a2b3-c4d5-7e6f-8123-456789abc003")).toBeUndefined();
    // A job of the previous organization is never tracked again.
    runner.track(importJob("Processing", 6));
    expect(runner.entry(JOB)).toBeUndefined();
  });

  it("uses one Web Lock per job and organization, so a second tab of the browser waits instead of advancing", async () => {
    const names: string[] = [];
    const locks: LockManagerLike = {
      request: vi.fn(async (name: string, _options: { signal?: AbortSignal }, callback: () => Promise<void>) => {
        names.push(name);
        await callback();
      }),
    };
    const { runner } = harness({}, locks);
    await runner.start(ORG);
    runner.track(importJob("Approved", 5));
    await flush();
    expect(names).toEqual([`enterpriseforms-import:${ORG}:${JOB}`]);
  });
});

describe("second AI review (B6, f6, f10)", () => {
  it("waits for the server's pacing hint after a step the organization's budget held back, at most 10 s", async () => {
    const answers = [importJob("Processing", 6, { retryAfterMilliseconds: 1200 }), importJob("Processing", 7, { retryAfterMilliseconds: 60_000 }), importJob("Processing", 8), importJob("Completed", 9)];
    let call = 0;
    const { runner, waits } = harness({ advance: vi.fn(async () => ({ result: answers[call++]! })) }, null, { stepPauseMs: 200 });
    await runner.start(ORG);
    runner.track(importJob("Processing", 5));
    await flush(80);
    expect(waits).toEqual([1200, 10_000, 200]);
    expect(runner.entry(JOB)?.phase).toBe("finished");
  });

  it("backs off while revision conflicts follow one another, and starts again from the step pause after a success", async () => {
    const answers: (ImportJobResponse | OperationError)[] = [failure(409, "IMPORT_STEP_CONFLICT"), failure(409, "IMPORT_STEP_CONFLICT"), failure(409, "IMPORT_STEP_CONFLICT"), importJob("Processing", 9), failure(409, "IMPORT_STEP_CONFLICT"), importJob("Completed", 10)];
    let call = 0;
    const { api, runner, waits } = harness(
      {
        advance: vi.fn(async () => {
          const answer = answers[call++]!;
          if (answer instanceof OperationError) throw answer;
          return { result: answer };
        }),
      },
      null,
      { stepPauseMs: 200 },
    );
    await runner.start(ORG);
    runner.track(importJob("Processing", 5));
    await flush(120);
    expect(waits).toEqual([200, 400, 800, 200, 200]);
    expect(api.get).toHaveBeenCalledTimes(4);
    expect(runner.entry(JOB)?.phase).toBe("finished");
  });

  it("refuses a file chosen again that has fewer chunks than the server already holds", async () => {
    const { api, runner } = harness({ get: vi.fn(async () => ({ result: importJob("Created", 3, { receivedChunkNumbers: [1, 2, 3] }) })) });
    await runner.start(ORG);
    const job = importJob("Created", 3, { receivedChunkNumbers: [1, 2, 3] });
    expect(runner.upload(job, fileOf(IMPORT_CHUNK_BYTES + 1))).toBe(false);
    await flush();
    expect(runner.entry(JOB)).toBeUndefined();
    expect(runner.file(JOB)).toBeUndefined();
    expect(api.sourceChunk).not.toHaveBeenCalled();
    expect(runner.upload(job, fileOf(2 * IMPORT_CHUNK_BYTES + 1))).toBe(true);
    expect(runner.file(JOB)?.size).toBe(2 * IMPORT_CHUNK_BYTES + 1);
  });

  it("another person signing in within the same organization resets the runner", async () => {
    const { runner } = harness({ advance: vi.fn(() => new Promise<{ result: ImportJobResponse }>(() => undefined)) });
    await runner.start(ORG, "user-a");
    runner.track(importJob("Processing", 5));
    runner.upload(importJob("Created", 1, { importJobId: "0199a2b3-c4d5-7e6f-8123-456789abc003" }), fileOf(3));
    await flush();
    expect(runner.snapshot().size).toBe(2);
    await runner.start(ORG, "user-a");
    expect(runner.snapshot().size).toBe(2); // the same person: nothing is reset
    await runner.start(ORG, "user-b");
    expect(runner.snapshot().size).toBe(0);
    expect(runner.file("0199a2b3-c4d5-7e6f-8123-456789abc003")).toBeUndefined();
    expect(runner.scope).toBe(ORG);
  });
});
