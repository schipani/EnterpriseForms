import type { HelpArea, HelpArticle } from "./types";

/** Lower case, accents removed: "Création" matches "creation", "ÉQUIPE" matches "equipe". */
export function normalizeForSearch(text: string): string {
  return text
    .normalize("NFD")
    .replace(/[\u0300-\u036f]/g, "")
    .replace(/[\u2019']/g, "'")
    .toLowerCase();
}

export function articleText(article: HelpArticle): string {
  return [article.heading, article.summary, article.purpose, ...article.prerequisites, ...article.dependencies, ...article.steps, ...article.outcomes, ...article.guidance, ...article.refusals, ...(article.keywords ?? [])].join(" ");
}

export type HelpHit = { area: HelpArea; article: HelpArticle };

/** Every article containing all words of the query (accent- and case-insensitive); titles first. */
export function searchHelp(areas: readonly HelpArea[], query: string): HelpHit[] {
  const words = normalizeForSearch(query).split(/\s+/).filter(Boolean);
  if (words.length === 0) {
    return [];
  }
  const hits: Array<HelpHit & { rank: number }> = [];
  for (const area of areas) {
    for (const article of area.articles) {
      const body = normalizeForSearch(articleText(article));
      if (words.every((word) => body.includes(word))) {
        const title = normalizeForSearch(article.heading);
        hits.push({ area, article, rank: words.every((word) => title.includes(word)) ? 0 : 1 });
      }
    }
  }
  return hits.sort((a, b) => a.rank - b.rank).map(({ area, article }) => ({ area, article }));
}
