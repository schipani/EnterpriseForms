/// <reference lib="webworker" />
import { DigestHost, type DigestCommand, type DigestEnvelope, type DigestEvent } from "./digestService";

/**
 * The upload manager's dedicated digest worker (BL-DOCSEC-01 DS-1 §5.2 step 4): the incremental SHA-256 of each upload's chunks, in index
 * order. It receives chunk copies only (never a token, a session or a URL) and answers with the hexadecimal digest.
 */
declare const self: DedicatedWorkerGlobalScope;

const host = new DigestHost((event: DigestEvent) => self.postMessage({ v: 1, message: event } satisfies DigestEnvelope<DigestEvent>));

self.onmessage = (message: MessageEvent<DigestEnvelope<DigestCommand>>) => {
  if (message.data?.v !== 1) {
    return;
  }
  host.handle(message.data.message);
};
