import { PRODUCT_RELEASE } from "@enterpriseforms/app-runtime";
import { useRenderedLanguage } from "@enterpriseforms/i18n";
import { Button, Card, PageHeader, Select, StatusMessage, TextInput } from "@enterpriseforms/ui";
import { Link, useNavigate, useSearch } from "@tanstack/react-router";
import { useEffect, useMemo, useRef, useState } from "react";
import { useText } from "../i18n";
import { HELP_RELEASES, areasFor, releaseSet } from "./releases";
import { searchHelp } from "./search";
import type { HelpArea, HelpArticle } from "./types";

type SectionKey = "prerequisites" | "dependencies" | "steps" | "outcomes" | "guidance" | "refusals";
const LIST_SECTIONS: ReadonlyArray<{ key: SectionKey; ordered: boolean }> = [
  { key: "prerequisites", ordered: false },
  { key: "dependencies", ordered: false },
  { key: "steps", ordered: true },
  { key: "outcomes", ordered: false },
  { key: "guidance", ordered: false },
  { key: "refusals", ordered: false },
];

/**
 * Searchable help for one product release. All text is plain text from the versioned content modules; nothing here reads
 * organization data, so the same component serves the signed-in page and the public page (Phase C18, PG-011).
 */
export function HelpCentre({ basePath, extra, notice }: { basePath: "/app/help" | "/help"; extra?: React.ReactNode; notice?: React.ReactNode }) {
  const t = useText();
  const language = useRenderedLanguage() === "fr" ? "fr" : "en";
  const search = useSearch({ strict: false }) as { article?: string; release?: string };
  const navigate = useNavigate();
  const [query, setQuery] = useState("");
  const returnFocus = useRef<string | null>(null);
  const set = releaseSet(search.release);
  const areas = useMemo(() => areasFor(set, language), [set, language]);
  const hits = useMemo(() => searchHelp(areas, query), [areas, query]);
  const open = search.article ? areas.flatMap((area) => area.articles.map((article) => ({ area, article }))).find((entry) => entry.article.id === search.article) : undefined;
  // Back to the contents: put the focus on the link of the article just closed, so keyboard and screen-reader users keep their place.
  useEffect(() => {
    if (!open && returnFocus.current) {
      document.getElementById(`help-link-${returnFocus.current}`)?.focus();
      returnFocus.current = null;
    }
  }, [open]);
  const select = (next: { article?: string; release?: string }) => void navigate({ to: basePath, search: next as never });
  return (
    <>
      <PageHeader title={t("support.help.pageTitle")} lead={t("support.help.lead")} />
      {notice}
      {HELP_RELEASES.length > 1 || set.release !== PRODUCT_RELEASE ? (
        <div className="mb-4 max-w-sm">
          <Select
            label={t("support.help.releaseLabel")}
            value={set.release}
            onValueChange={(release) => select({ release, ...(search.article ? { article: search.article } : {}) })}
            options={HELP_RELEASES.map((entry) => ({ value: entry.release, label: t(entry.release === PRODUCT_RELEASE ? "support.help.releaseCurrent" : "support.help.releaseOlder", { release: entry.label }) }))}
          />
        </div>
      ) : null}
      {set.release !== PRODUCT_RELEASE ? (
        <StatusMessage tone="info" title={t("support.help.releaseNotice", { release: set.release, current: PRODUCT_RELEASE })} />
      ) : null}
      {search.article && !open ? <StatusMessage tone="warning" title={t("support.help.articleNotFound")} /> : null}
      {open ? (
        <ArticleView area={open.area} article={open.article} backTo={() => {
            returnFocus.current = open.article.id;
            select(set.release === PRODUCT_RELEASE ? {} : { release: set.release });
          }}
        />
      ) : (
        <div className="flex flex-col gap-4">
          <Card>
            <TextInput label={t("support.help.searchLabel")} helpText={t("support.help.searchHint")} type="search" value={query} onChange={(event) => setQuery(event.target.value)} />
            {query ? (
              <div>
                <Button variant="secondary" size="sm" onClick={() => setQuery("")}>
                  {t("support.help.clearSearch")}
                </Button>
              </div>
            ) : null}
            {query.trim() ? (
              <div>
                <p role="status" className="text-sm text-muted">{hits.length === 0 ? t("support.help.noResults") : t("support.help.results", { count: hits.length })}</p>
                <ul className="mt-2 flex flex-col gap-2">
                  {hits.map(({ area, article }) => (
                    <li key={`${area.id}/${article.id}`}>
                      <ArticleLink basePath={basePath} release={set.release} article={article} />
                      <p className="text-sm text-muted">
                        {area.heading} · {article.summary}
                      </p>
                    </li>
                  ))}
                </ul>
              </div>
            ) : null}
          </Card>
          <nav aria-label={t("support.help.contentsNav")} className="grid gap-4 md:grid-cols-2">
            {areas.map((area) => (
              <Card key={area.id} title={area.heading}>
                <ul className="flex flex-col gap-3">
                  {area.articles.map((article) => (
                    <li key={article.id}>
                      <ArticleLink basePath={basePath} release={set.release} article={article} />
                      <p className="text-sm text-muted">{article.summary}</p>
                    </li>
                  ))}
                </ul>
              </Card>
            ))}
          </nav>
          {extra}
        </div>
      )}
    </>
  );
}

function ArticleLink({ basePath, release, article }: { basePath: "/app/help" | "/help"; release: string; article: HelpArticle }) {
  return (
    <Link id={`help-link-${article.id}`} to={basePath} search={{ article: article.id, ...(release === PRODUCT_RELEASE ? {} : { release }) } as never} className="font-medium underline underline-offset-4">
      {article.heading}
    </Link>
  );
}

function ArticleView({ area, article, backTo }: { area: HelpArea; article: HelpArticle; backTo: () => void }) {
  const t = useText();
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => {
    heading.current?.focus();
  }, [article.id]);
  return (
    <article className="flex max-w-3xl flex-col gap-4" aria-labelledby={`help-article-${article.id}`}>
      <div>
        <Button variant="secondary" size="sm" onClick={backTo}>
          {t("support.help.backToContents")}
        </Button>
      </div>
      <header>
        <p className="text-sm text-muted">
          {area.heading} · {t("support.help.articleRelease", { release: area.release })}
        </p>
        <h2 id={`help-article-${article.id}`} ref={heading} tabIndex={-1} className="text-xl font-semibold leading-tight outline-offset-4">
          {article.heading}
        </h2>
        <p className="mt-1 text-muted">{article.summary}</p>
      </header>
      <section aria-labelledby={`help-${article.id}-purpose`}>
        <h3 id={`help-${article.id}-purpose`} className="text-base font-semibold">
          {t("support.help.section.purpose")}
        </h3>
        <p>{article.purpose}</p>
      </section>
      {LIST_SECTIONS.map(({ key, ordered }) => {
        const items = article[key];
        if (items.length === 0) {
          return null;
        }
        const List = ordered ? "ol" : "ul";
        return (
          <section key={key} aria-labelledby={`help-${article.id}-${key}`}>
            <h3 id={`help-${article.id}-${key}`} className="text-base font-semibold">
              {t(`support.help.section.${key}`)}
            </h3>
            <List className={`${ordered ? "list-decimal" : "list-disc"} ml-6 flex flex-col gap-1`}>
              {items.map((item) => (
                <li key={item}>{item}</li>
              ))}
            </List>
          </section>
        );
      })}
    </article>
  );
}
