import { Card } from "@enterpriseforms/ui";
import type { ReactNode, Ref } from "react";

/**
 * The frame of a catalogue card. By default the shared Card with its title and actions (as before). `embedded` is for a page that
 * already shows the title and description in its own header (Catalogue Dependencies sections): no second title, the actions sit
 * above the content, and the heading element stays (visually hidden) as the card's accessible name and focus target.
 */
export function CardFrame({ embedded = false, headingId, headingRef, title, actions, children }: { embedded?: boolean | undefined; headingId: string; headingRef: Ref<HTMLSpanElement>; title: ReactNode; actions: ReactNode; children: ReactNode }) {
  if (!embedded) {
    return (
      <Card
        title={
          <span id={headingId} ref={headingRef} tabIndex={-1} className="outline-none focus-visible:ring-2 focus-visible:ring-focus">
            {title}
          </span>
        }
        aria-labelledby={headingId}
        actions={actions}
      >
        {children}
      </Card>
    );
  }
  return (
    <section aria-labelledby={headingId} className="flex min-w-0 flex-col gap-4">
      <span id={headingId} ref={headingRef} tabIndex={-1} className="sr-only">
        {title}
      </span>
      <div className="flex justify-end">{actions}</div>
      {children}
    </section>
  );
}
