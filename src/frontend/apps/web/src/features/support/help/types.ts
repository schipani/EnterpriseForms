/** Help Centre content model (Phase C18). Articles are plain text, rendered as text; there is no Markdown or HTML. */
export type HelpLanguage = "en" | "fr";

export type HelpArticle = {
  /** Stable, identical in every language. */
  id: string;
  heading: string;
  /** One sentence shown in lists and search results. */
  summary: string;
  /** What the process is for. */
  purpose: string;
  /** What you need first, including permissions in user terms. */
  prerequisites: readonly string[];
  /** What it depends on or affects. */
  dependencies: readonly string[];
  steps: readonly string[];
  outcomes: readonly string[];
  /** Which option to choose. */
  guidance: readonly string[];
  /** What the system will refuse, and why. */
  refusals: readonly string[];
  /** Extra search terms (the title, summary and text are always searched). */
  keywords?: readonly string[];
};

/** One functional area in one language: one file per language per release; adding an area is adding one file per language. */
export type HelpArea = {
  id: string;
  heading: string;
  /** Position of the area in the contents. */
  order: number;
  /** The product release these articles describe. */
  release: string;
  articles: readonly HelpArticle[];
};

export type HelpReleaseSet = {
  release: string;
  /** Shown in the release selector. */
  label: string;
  areas: Readonly<Record<HelpLanguage, readonly HelpArea[]>>;
};
