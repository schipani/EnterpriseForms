import { uiText } from "@enterpriseforms/i18n";
import { useId, type ReactNode } from "react";

/**
 * A titled part of a page: a `section` labelled by its heading (level 2 or 3), an optional help-text summary, actions grouped under
 * the title, and a hairline rule above with 24px spacing.
 */
export function Section({ title, level = 2, summary, actions, rule = true, id, children }: { title: ReactNode; level?: 2 | 3; summary?: ReactNode; actions?: ReactNode; rule?: boolean; id?: string; children?: ReactNode }) {
  const t = uiText.useText();
  const generated = useId();
  const headingId = `${id ?? generated}-heading`;
  const Heading = level === 3 ? "h3" : "h2";
  const plainTitle = typeof title === "string" ? title : undefined;
  return (
    <section id={id} aria-labelledby={headingId} className={`flex min-w-0 flex-col gap-4 ${rule ? "mt-6 border-t border-hairline pt-6 first:mt-0 first:border-t-0 first:pt-0" : ""}`}>
      <header className="flex flex-wrap items-start justify-between gap-x-4 gap-y-2">
        <div className="flex min-w-0 flex-col gap-1">
          <Heading id={headingId} className={`${level === 3 ? "text-body-copy" : "text-section"} font-semibold`}>
            {title}
          </Heading>
          {summary ? <p className="text-help text-muted">{summary}</p> : null}
        </div>
        {actions ? (
          <div role="group" {...(plainTitle ? { "aria-label": t("ui.section.actions", { title: plainTitle }) } : { "aria-labelledby": headingId })} className="flex flex-wrap items-center gap-2">
            {actions}
          </div>
        ) : null}
      </header>
      {children}
    </section>
  );
}
