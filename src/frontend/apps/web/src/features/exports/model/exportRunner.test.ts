import type { ExportJobResponse } from "@enterpriseforms/api-client";
import { OperationError } from "@enterpriseforms/app-runtime";
import { describe, expect, it, vi } from "vitest";
import { ExportRunner, backoffSeconds, classifyAdvanceFailure, newerJob, type ExportRunnerApi, type LockManagerLike } from "./exportRunner";

/**
 * Phase C12 export runner (WP-0 §3.5, §3.6): one loop per job, backoff min(300, 10·2^n) s on retryable failures, a brief pause (not a
 * failure) while another step holds the lease, a re-read on a revision conflict, a stop on EXPORT_RESUME_REQUIRED, terminal states,
 * sign-out and tenant switch. Time is virtual: `sleep` records each wait and resolves at once (or when the loop is aborted).
 */

const ORG = "0199a2b3-c4d5-7e6f-8123-456789abc000";
const OTHER_ORG = "0199a2b3-c4d5-7e6f-8123-456789abc999";
const JOB = "0199a2b3-c4d5-7e6f-8123-456789abc001";

function job(state: string, revision: number, overrides: Partial<ExportJobResponse> = {}): ExportJobResponse {
  return {
    exportJobId: JOB,
    organizationId: ORG,
    exportIntent: "AuthorizedProjection",
    exportFormat: "JsonArchive",
    scopeKind: "RecordList",
    formDefinitionId: null,
    documentsIncluded: false,
    relatedRecordsIncluded: false,
    presentationIanaTimeZoneId: "America/Toronto",
    exportJobState: state,
    jobRevision: revision,
    totalRecordCount: 2,
    processedRecordCount: 0,
    publishedRecordCount: 0,
    committedPartCount: 0,
    exportedDocumentCount: 0,
    artifactPlaintextBytes: 0,
    manifestSha256: null,
    lastErrorCode: null,
    retryable: false,
    invalidationReasonCode: null,
    createdOn: new Date().toISOString(),
    generationDeadlineOn: null,
    scopeExpiresOn: null,
    readyOn: null,
    expiresOn: null,
    terminalOn: null,
    lossy: false,
    recordHistoryIncluded: false,
    excludedChallengedRecordCount: 0,
    withheldDocumentCount: 0,
    fullFidelity: false,
    withheldDocumentsTruncated: false,
    ...overrides,
  };
}

const failure = (status: number, errorCode: string, retryable = false) => new OperationError({ type: "failed", operationId: "op", status, errorCode, retryable });

function harness(advance: ExportRunnerApi["advance"], extra: Partial<ExportRunnerApi> = {}, locks: LockManagerLike | null = null, contextKey?: () => string | null) {
  const waits: number[] = [];
  const api: ExportRunnerApi = {
    mine: vi.fn(async () => ({ result: { items: [], nextCursor: null } })),
    get: vi.fn(async () => ({ result: job("Generating", 50) })),
    advance: vi.fn(advance),
    ...extra,
  };
  const runner = new ExportRunner(api, {
    locks,
    stepPauseMs: 0,
    busyPauseMs: 2000,
    ...(contextKey ? { contextKey } : {}),
    sleep: async (ms) => {
      waits.push(ms);
      await Promise.resolve();
    },
  });
  return { api, runner, waits };
}

/** Lets the runner's promise chain settle. */
async function flush(rounds = 30): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    await Promise.resolve();
  }
}

describe("export runner backoff and classification", () => {
  it("waits min(300, 10·2^n) seconds after the n-th consecutive retryable failure", () => {
    expect([0, 1, 2, 3, 4, 5, 6].map(backoffSeconds)).toEqual([10, 20, 40, 80, 160, 300, 300]);
  });

  it("classifies the server's export codes", () => {
    expect(classifyAdvanceFailure(failure(409, "EXPORT_RESUME_REQUIRED")).outcome).toBe("resume");
    expect(classifyAdvanceFailure(failure(409, "EXPORT_STEP_IN_PROGRESS")).outcome).toBe("busy");
    expect(classifyAdvanceFailure(failure(409, "EXPORT_STEP_CONFLICT")).outcome).toBe("conflict");
    expect(classifyAdvanceFailure(failure(503, "AUTHORITY_UNAVAILABLE", true)).outcome).toBe("transient");
    expect(classifyAdvanceFailure(failure(0, "NETWORK_ERROR", true)).outcome).toBe("transient");
    expect(classifyAdvanceFailure(failure(503, "EXPORT_NOT_RETRYABLE", true)).outcome).toBe("final");
    expect(classifyAdvanceFailure(failure(409, "EXPORT_INVALIDATED")).outcome).toBe("final");
    expect(classifyAdvanceFailure(failure(0, "TENANT_SWITCH")).outcome).toBe("session");
    expect(classifyAdvanceFailure(failure(0, "SESSION_CLEARED")).outcome).toBe("session");
    expect(classifyAdvanceFailure(failure(401, "UNAUTHORIZED")).outcome).toBe("session");
  });

  it("CANCELLED is the end of the session unless the transport interrupted a live loop in an unchanged context (review finding 2)", () => {
    expect(classifyAdvanceFailure(failure(0, "CANCELLED")).outcome).toBe("session");
    expect(classifyAdvanceFailure(failure(0, "CANCELLED"), { interrupted: false }).outcome).toBe("session");
    expect(classifyAdvanceFailure(failure(0, "CANCELLED"), { interrupted: true }).outcome).toBe("transient");
    // Only CANCELLED is affected: a tenant switch stays the end of the session.
    expect(classifyAdvanceFailure(failure(0, "TENANT_SWITCH"), { interrupted: true }).outcome).toBe("session");
  });
});

describe("export runner loop", () => {
  it("advances step by step on the file-transfer endpoint until the job is Ready, then stops", async () => {
    const steps = [job("Generating", 2), job("Publishing", 3), job("Ready", 4)];
    const { api, runner } = harness(async () => ({ result: steps.shift()! }));
    await runner.start(ORG);
    runner.track(job("Admitted", 1));
    await flush();
    expect(api.advance).toHaveBeenCalledTimes(3);
    expect(vi.mocked(api.advance).mock.calls[0]![1]).toEqual({ resumeInThisSession: false, useDevelopmentStepUp: false });
    expect(runner.entry(JOB)?.phase).toBe("finished");
    expect(runner.entry(JOB)?.job?.exportJobState).toBe("Ready");
  });

  it("never runs two loops for one job in a tab", async () => {
    let release: (value: { result: ExportJobResponse }) => void = () => undefined;
    const { api, runner } = harness(() => new Promise((resolve) => (release = resolve)));
    await runner.start(ORG);
    runner.track(job("Generating", 1));
    runner.track(job("Generating", 1));
    runner.track(job("Generating", 2));
    await flush();
    expect(api.advance).toHaveBeenCalledTimes(1);
    release({ result: job("Ready", 3) });
    await flush();
    expect(api.advance).toHaveBeenCalledTimes(1);
  });

  it("backs off 10, 20 then 40 seconds on transient failures and resets the count after a successful step", async () => {
    const outcomes: Array<() => Promise<{ result: ExportJobResponse }>> = [
      () => Promise.reject(failure(503, "AUTHORITY_UNAVAILABLE", true)),
      () => Promise.reject(failure(503, "STORAGE_UNAVAILABLE", true)),
      () => Promise.reject(failure(0, "NETWORK_ERROR", true)),
      async () => ({ result: job("Generating", 5) }),
      () => Promise.reject(failure(503, "AUTHORITY_UNAVAILABLE", true)),
      async () => ({ result: job("Ready", 6) }),
    ];
    const { runner, waits } = harness(() => outcomes.shift()!());
    await runner.start(ORG);
    runner.track(job("Generating", 1));
    await flush(60);
    expect(waits.filter((ms) => ms > 0)).toEqual([10_000, 20_000, 40_000, 10_000]);
    expect(runner.entry(JOB)?.phase).toBe("finished");
  });

  it("pauses while another step holds the lease, doubling from 2 s to at most 30 s, without counting a failure (review finding 11c)", async () => {
    const busy = () => Promise.reject(failure(409, "EXPORT_STEP_IN_PROGRESS"));
    const outcomes: Array<() => Promise<{ result: ExportJobResponse }>> = [busy, busy, busy, busy, busy, busy, async () => ({ result: job("Generating", 3) }), busy, async () => ({ result: job("Ready", 4) })];
    const { runner, waits } = harness(() => outcomes.shift()!());
    await runner.start(ORG);
    runner.track(job("Generating", 1));
    await flush(200);
    // After a successful step the next busy answer starts again at 2 s.
    expect(waits.filter((ms) => ms > 0)).toEqual([2000, 4000, 8000, 16000, 30000, 30000, 2000]);
    expect(runner.entry(JOB)?.consecutiveFailures).toBe(0);
    expect(runner.entry(JOB)?.phase).toBe("finished");
  });

  it("retries with backoff when the transport's own timeout cancels a step in an unchanged context (review finding 2)", async () => {
    const outcomes: Array<() => Promise<{ result: ExportJobResponse }>> = [() => Promise.reject(failure(0, "CANCELLED")), () => Promise.reject(failure(0, "CANCELLED")), async () => ({ result: job("Ready", 4) })];
    const { api, runner, waits } = harness(() => outcomes.shift()!(), {}, null, () => "authenticated:org:user:1");
    await runner.start(ORG);
    runner.track(job("Generating", 1));
    await flush(80);
    expect(api.advance).toHaveBeenCalledTimes(3);
    expect(waits.filter((ms) => ms > 0)).toEqual([10_000, 20_000]);
    expect(runner.entry(JOB)?.phase).toBe("finished");
  });

  it("stops quietly when a step is cancelled because the coordinator context changed (sign-out, session end)", async () => {
    let context = "authenticated:org:user:1";
    const { api, runner } = harness(
      () => {
        context = "expired:org:user:1";
        return Promise.reject(failure(0, "CANCELLED"));
      },
      {},
      null,
      () => context,
    );
    await runner.start(ORG);
    runner.track(job("Generating", 1));
    await flush(60);
    expect(api.advance).toHaveBeenCalledTimes(1);
    expect(runner.entry(JOB)?.phase).toBe("stopped");
  });

  it("an answer it cannot act on stops the loop with its code for a still-open job, and track() continues it here (review finding 2)", async () => {
    const advance = vi.fn<ExportRunnerApi["advance"]>().mockRejectedValueOnce(failure(409, "EXPORT_SCOPE_CHANGED"));
    const { runner } = harness(advance, { get: vi.fn(async () => ({ result: job("Generating", 2) })) });
    await runner.start(ORG);
    runner.track(job("Generating", 1));
    await flush(60);
    expect(runner.entry(JOB)?.phase).toBe("stopped");
    expect(runner.entry(JOB)?.lastErrorCode).toBe("EXPORT_SCOPE_CHANGED");
    advance.mockResolvedValueOnce({ result: job("Ready", 3) });
    runner.track(job("Generating", 2)); // "Continue here"
    await flush(60);
    expect(advance).toHaveBeenCalledTimes(2);
    expect(runner.entry(JOB)?.phase).toBe("finished");
  });

  it("re-reads the job after a revision conflict and continues", async () => {
    const outcomes: Array<() => Promise<{ result: ExportJobResponse }>> = [() => Promise.reject(failure(409, "EXPORT_STEP_CONFLICT")), async () => ({ result: job("Ready", 9) })];
    const { api, runner } = harness(() => outcomes.shift()!());
    await runner.start(ORG);
    runner.track(job("Generating", 1));
    await flush(60);
    expect(api.get).toHaveBeenCalledTimes(1);
    expect(api.advance).toHaveBeenCalledTimes(2);
    expect(runner.entry(JOB)?.phase).toBe("finished");
  });

  it("stops on EXPORT_RESUME_REQUIRED and continues only after Resume here, which rebinds with step-up", async () => {
    const advance = vi.fn<ExportRunnerApi["advance"]>().mockRejectedValueOnce(failure(409, "EXPORT_RESUME_REQUIRED"));
    const { api, runner } = harness(advance);
    await runner.start(ORG);
    runner.track(job("Generating", 1));
    await flush();
    expect(runner.entry(JOB)?.phase).toBe("resume-required");
    expect(api.advance).toHaveBeenCalledTimes(1);
    // Reading the job again does not restart it.
    runner.track(job("Generating", 2));
    runner.observe(job("Generating", 3));
    await flush();
    expect(api.advance).toHaveBeenCalledTimes(1);

    advance.mockResolvedValueOnce({ result: job("Generating", 4) }).mockResolvedValueOnce({ result: job("Ready", 5) });
    await runner.resumeHere(JOB, true);
    await flush();
    expect(advance.mock.calls[1]![1]).toEqual({ resumeInThisSession: true, useDevelopmentStepUp: true });
    expect(advance.mock.calls[2]![1]).toEqual({ resumeInThisSession: false, useDevelopmentStepUp: false });
    expect(runner.entry(JOB)?.phase).toBe("finished");
  });

  it("stops on a final refusal after reading the job's terminal state", async () => {
    const { api, runner } = harness(() => Promise.reject(failure(409, "EXPORT_INVALIDATED")), { get: vi.fn(async () => ({ result: job("Invalidated", 7, { invalidationReasonCode: "AUTHORIZATION_CHANGED" }) })) });
    await runner.start(ORG);
    runner.track(job("Generating", 1));
    await flush();
    expect(api.advance).toHaveBeenCalledTimes(1);
    expect(runner.entry(JOB)?.phase).toBe("finished");
    expect(runner.entry(JOB)?.job?.exportJobState).toBe("Invalidated");
  });

  it("sign-out or a tenant switch stops the in-flight loop and forgets every job", async () => {
    const pending: Array<{ signal: AbortSignal | undefined }> = [];
    const { api, runner } = harness((_id, _request, signal) => {
      pending.push({ signal });
      return new Promise((_resolve, reject) => signal?.addEventListener("abort", () => reject(failure(0, "CANCELLED"))));
    });
    await runner.start(ORG);
    runner.track(job("Generating", 1));
    await flush();
    expect(api.advance).toHaveBeenCalledTimes(1);
    await runner.start(OTHER_ORG); // tenant switch: reset, then the other organization
    await flush();
    expect(pending[0]!.signal?.aborted).toBe(true);
    expect(runner.entry(JOB)).toBeUndefined();
    // A job of the previous organization is never advanced in the new context.
    runner.track(job("Generating", 2));
    await flush();
    expect(api.advance).toHaveBeenCalledTimes(1);
    runner.reset(); // sign-out
    expect(runner.scope).toBeNull();
    expect(runner.snapshot().size).toBe(0);
  });

  it("discovers the person's open exports at start and leaves Ready and terminal ones alone", async () => {
    const other = "0199a2b3-c4d5-7e6f-8123-456789abc002";
    const { api, runner } = harness(async (id) => ({ result: { ...job("Ready", 9), exportJobId: id } }), {
      mine: vi.fn(async () => ({ result: { items: [job("Generating", 1), { ...job("Ready", 3), exportJobId: other }], nextCursor: null } })),
    });
    await runner.start(ORG);
    await flush();
    expect(api.advance).toHaveBeenCalledTimes(1);
    expect(vi.mocked(api.advance).mock.calls[0]![0]).toBe(JOB);
  });

  it("takes a per-job Web Lock named for the organization, so a second tab waits instead of polling", async () => {
    const requested: string[] = [];
    const locks: LockManagerLike = { request: vi.fn(async (name: string, _options, callback: () => Promise<void>) => { requested.push(name); return callback(); }) };
    const { runner } = harness(async () => ({ result: job("Ready", 2) }), {}, locks);
    await runner.start(ORG);
    runner.track(job("Generating", 1));
    await flush();
    expect(requested).toEqual([`enterpriseforms-export:${ORG}:${JOB}`]);
    expect(runner.entry(JOB)?.phase).toBe("finished");
  });
});

describe("newerJob (DS-2b withheld list)", () => {
  it("at the same revision keeps the single-read withheld-document list that a list item lacks", () => {
    const listItem = { jobRevision: 4, withheldDocumentCount: 1 } as unknown as ExportJobResponse;
    const single = { jobRevision: 4, withheldDocumentCount: 1, withheldDocuments: [{ formRecordId: "r", fileAttachmentId: "f", versionNumber: 1, withheldReasonCode: "DOCUMENT_PIN_REQUIRED" }] } as unknown as ExportJobResponse;
    expect(newerJob(listItem, single)).toBe(single);
    expect(newerJob(single, listItem)).toBe(single);
  });
});
