# C14 lane L-I18N — requests and notes for the orchestrator

## R-I18N-1 (phase 1, made in the runtime commit; please confirm) — workspace manifests outside the lane's folders

Creating the new workspace package `src/frontend/packages/i18n` necessarily changes the workspace manifests, which are not in
any lane's exclusive ownership list (design §10):

- `src/frontend/package-lock.json`: the two entries npm requires for a new workspace (`packages/i18n`,
  `node_modules/@enterpriseforms/i18n` link) and the new `@enterpriseforms/i18n` dependency lines of the four dependents below.
  Generated with `npm install --package-lock-only --offline`; npm dropped the nested `node_modules/vite/node_modules/fsevents`
  entry, which was restored by hand (the known lockfile gotcha), so the diff is additions only. No external dependency changed.
- `@enterpriseforms/i18n: 0.0.0` added to `dependencies` of `packages/ui/package.json` (the formatting store uses the
  language helpers), `packages/form-designer/package.json` (its catalog), `apps/web/package.json` and
  `apps/platform-console/package.json` (both import the package; L-WEB-1…3 and L-CONSOLE need it declared).

`npm ci` succeeds with the result. If the orchestrator prefers to own these lines, the content can be taken as is.

## Note for L-CONSOLE (no action needed from the orchestrator)

`src/frontend/eslint.config.js` (owned by L-I18N) already exempts exactly one Console module from the Console's
`localStorage` ban: `apps/platform-console/src/i18n/language.ts`, for the per-browser Console language choice (§3.1,
I-C14-8). Put the choice's storage access in that file; `sessionStorage`, `fetch` and `XMLHttpRequest` stay banned there.
