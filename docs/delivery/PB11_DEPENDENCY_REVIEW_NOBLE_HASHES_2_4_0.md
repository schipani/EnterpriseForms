# PB-11 dependency review — `@noble/hashes` 2.4.0 (BL-DOCSEC-01 DS-1, reviewed under C-254)

**Status:** AI-performed dependency review, 2026-12-05. It is not independent human assurance and does not replace the PB-11
reviewer approval of the dependency change.

**Use:** `src/frontend/packages/upload-manager/src/contentDigest.ts` imports `sha256` from `@noble/hashes/sha2.js` and `bytesToHex`
from `@noble/hashes/utils.js` to compute an incremental SHA-256 of exactly the bytes the browser sends (DS-1 content binding). The
digest is not a secret and is not trusted by itself. The Authority accepts a document only when the digest that the server computes
from the received bytes matches the bound digest at Commit (rule 3). A faulty browser digest therefore fails closed: the upload is
refused. It cannot cause a release.

| Check | Result |
|---|---|
| Declaration | `packages/upload-manager/package.json` pins the exact version `"2.4.0"` (no range). |
| Lockfile | One entry, `node_modules/@noble/hashes` 2.4.0, resolved from `registry.npmjs.org`, `sha512-X5XaVWZI…+aW+eA==`. No other copy and no transitive dependencies. The DS-2a branch lockfile is identical to the DS-1 head `9115659e`. |
| Registry signature | `npm audit signatures`: 309 of 309 packages have verified registry signatures, and 90 have verified attestations. |
| Provenance | An npm SLSA v1 provenance attestation exists. Built by GitHub-hosted Actions from `github.com/paulmillr/noble-hashes`, workflow `.github/workflows/release.yml` at tag `refs/tags/2.4.0`, commit `663c2aeeffc308ac0cded59bd32f7c212adacfc2`. The attestation's subject SHA-512 (`5f95da55…f9a5be78`) equals the lockfile integrity value. |
| Licence | MIT (`package.json`, `LICENSE`, repository metadata). Compatible. |
| Known vulnerabilities | The GitHub advisory database has 0 advisories for `@noble/hashes`, and the repository has 0 published security advisories. `npm audit` reports 2 findings: `ws` 8.22.0 (high) and `minimatch` 11.0.9 (low). Both are development-only dependencies of jsdom, ESLint and openapi-typescript, both are already present on `main`, and neither is related to this package. |
| Browser compatibility | ES module with `sideEffects: false`. It uses class fields, `\|\|=`, typed arrays and `DataView`, which are all within the web build target `es2022` (`apps/web/vite.config.ts`). Native `Uint8Array.prototype.toHex` is used only when present, with a fallback otherwise. SHA-256 needs no BigInt, WebCrypto or `crypto.getRandomValues`. It runs in a Web Worker and on the main thread. `engines` requires Node 20.19 or later, which affects only tooling and tests; CI passed. |
| Supply chain and maintenance | The repository is active (last push 2026-12-06) and not archived. A third party audited the library in 2022 (Cure53; SHA-2 was in scope). The 2.x code postdates that audit and has been covered by the maintainer's own AI-assisted self-audits since April 2026. There is a **single maintainer** (`paulmillr`), so publication depends on one account; this is mitigated by the exact pin, the lockfile integrity, the provenance check and Renovate/Dependabot review of upgrades. |

**Conclusion:** no blocking issue. Residual risks for the PB-11 reviewer to accept:

- R1: there is a single maintainer and publisher.
- R2: the 2.x SHA-2 code postdates the 2022 third-party audit.
- R3: the two development-only `npm audit` findings already exist on `main` and are outside this package; they are not addressed here.

Recommended controls:

- Keep the exact pin.
- Verify provenance on every upgrade (`npm audit signatures`).
- Keep the server-side digest comparison as the only trusted check.
