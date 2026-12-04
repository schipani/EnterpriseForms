/** Search parameters of the Help Centre routes: the open article and the release it is read in. Anything else is dropped. */
export type HelpSearch = { article?: string; release?: string };

export function parseHelpSearch(search: Record<string, unknown>): HelpSearch {
  const clean = (value: unknown) => (typeof value === "string" && /^[a-z0-9._-]{1,64}$/i.test(value) ? value : undefined);
  const article = clean(search.article);
  const release = clean(search.release);
  return { ...(article ? { article } : {}), ...(release ? { release } : {}) };
}
