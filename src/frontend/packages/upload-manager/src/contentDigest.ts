import { sha256 } from "@noble/hashes/sha2.js";
import { bytesToHex } from "@noble/hashes/utils.js";

/**
 * BL-DOCSEC-01 DS-1 (§5.2 step 4): the SHA-256 of the exact bytes an upload sends, computed chunk by chunk in the order the chunks are
 * numbered, so a file of any size is never held whole. The Authority binds this digest to the upload's intent and refuses a commit whose
 * processed bytes have another one. Web Crypto offers no incremental SHA-256, hence `@noble/hashes` (pinned exactly, PB-11 review).
 */
export interface ContentDigest {
  /** Adds the next chunk (chunks must be added once each, in index order). */
  update(bytes: Uint8Array): void;
  /** The lower-case hexadecimal digest of everything added; the digest is finished and cannot be updated afterwards. */
  finishHex(): string;
}

export function createContentDigest(): ContentDigest {
  const hash = sha256.create();
  return {
    update: (bytes) => {
      hash.update(bytes);
    },
    finishHex: () => bytesToHex(hash.digest()),
  };
}

/** The one-shot digest of a complete byte sequence (tests and small inputs). */
export function contentDigestHex(bytes: Uint8Array): string {
  return bytesToHex(sha256(bytes));
}
