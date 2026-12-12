import { uiText } from "@enterpriseforms/i18n";
import type { HTMLAttributes, ReactNode } from "react";
import { KeyValueList } from "./KeyValueList";

export type CardVariant = "interactive" | "form" | "plain";
const cardVariantClass: Record<CardVariant, string> = {
  plain: "",
  form: "",
  // One link or button target: hover background and a focus-within ring so keyboard users see the whole card is the target.
  interactive: "motion-safe:transition-colors hover:bg-hover focus-within:ring-2 focus-within:ring-focus",
};

/** A bordered surface. `plain` (default) shows content; `form` holds controls; `interactive` is one link or button target. */
export function Card({ title, actions, children, className = "", as: Tag = "section", variant = "plain", ...rest }: { title?: ReactNode; actions?: ReactNode; children: ReactNode; className?: string; as?: "section" | "article" | "div"; variant?: CardVariant } & Omit<HTMLAttributes<HTMLElement>, "title">) {
  return (
    <Tag data-card-variant={variant} className={`flex min-w-0 flex-col gap-4 rounded-panel border border-line bg-surface p-5 ${cardVariantClass[variant]} ${className}`} {...rest}>
      {title || actions ? (
        <header className="flex flex-wrap items-start justify-between gap-2">
          {title ? <h2 className="text-base font-semibold leading-snug">{title}</h2> : <span />}
          {actions ? <div className="flex flex-wrap gap-2">{actions}</div> : null}
        </header>
      ) : null}
      {children}
    </Tag>
  );
}

export type StatusTone = "info" | "success" | "warning" | "danger";
const tones: Record<StatusTone, string> = {
  info: "border-[var(--ui-info-border)] bg-[var(--ui-info-bg)] text-[var(--ui-info-text)]",
  success: "border-[var(--ui-success-border)] bg-[var(--ui-success-bg)] text-[var(--ui-success-text)]",
  warning: "border-[var(--ui-warning-border)] bg-[var(--ui-warning-bg)] text-[var(--ui-warning-text)]",
  danger: "border-[var(--ui-danger-border)] bg-[var(--ui-danger-bg)] text-[var(--ui-danger-surface-text)]",
};
const toneLabelKey = { info: "ui.status.info", success: "ui.status.success", warning: "ui.status.warning", danger: "ui.status.danger" } as const satisfies Record<StatusTone, string>;

/**
 * Status messages are announced and never rely on color alone: a text prefix identifies the tone. `announce={false}` renders the same
 * message as static text (no live region), for a state that is already on the page when it loads and is announced elsewhere when it changes.
 */
export function StatusMessage({ tone = "info", title, children, actions, announce = true }: { tone?: StatusTone; title?: ReactNode; children?: ReactNode; actions?: ReactNode; announce?: boolean }) {
  const t = uiText.useText();
  const toneLabel = t(toneLabelKey[tone]);
  return (
    <div role={announce ? (tone === "danger" ? "alert" : "status") : undefined} className={`flex flex-col gap-2 rounded-control border-l-4 px-4 py-3 ${tones[tone]}`}>
      <p className="font-semibold">
        {title ?? toneLabel}
        {title ? <span className="sr-only"> ({toneLabel})</span> : null}
      </p>
      {children ? <div className="text-sm">{children}</div> : null}
      {actions ? <div className="flex flex-wrap gap-2">{actions}</div> : null}
    </div>
  );
}

export function Badge({ children, tone = "info" }: { children: ReactNode; tone?: StatusTone | "neutral" }) {
  const cls = tone === "neutral" ? "border-input bg-page text-body" : tones[tone];
  return <span className={`inline-flex items-center rounded border px-2 py-0.5 text-xs font-medium ${cls}`}>{children}</span>;
}

export function EmptyState({ title, children, actions }: { title: string; children?: ReactNode; actions?: ReactNode }) {
  return (
    <div className="flex flex-col items-start gap-2 rounded-control border border-dashed border-input bg-page p-6">
      <p className="font-semibold">{title}</p>
      {children ? <p className="text-sm text-muted">{children}</p> : null}
      {actions ? <div className="mt-2 flex flex-wrap gap-2">{actions}</div> : null}
    </div>
  );
}

export function LoadingBlock({ label }: { label?: string }) {
  const t = uiText.useText();
  return (
    <div role="status" className="flex items-center gap-2 py-4 text-muted">
      <span aria-hidden="true" className="inline-block h-5 w-5 animate-spin rounded-full border-2 border-current border-r-transparent" />
      <span>{label ?? t("ui.loading.label")}&hellip;</span>
    </div>
  );
}

export function ProgressBar({ value, max = 100, label, labelHidden = false }: { value: number; max?: number; label: string; /** Keep the label as the accessible name only, for a bar whose caller shows its own progress text. */ labelHidden?: boolean }) {
  const percent = max === 0 ? 0 : Math.min(100, Math.round((value / max) * 100));
  return (
    <div className="flex flex-col gap-1">
      {labelHidden ? null : (
        <div className="flex justify-between text-sm">
          <span>{label}</span>
          <span aria-hidden="true">{percent}%</span>
        </div>
      )}
      <div role="progressbar" aria-label={label} aria-valuemin={0} aria-valuemax={100} aria-valuenow={percent} className="h-2 w-full overflow-hidden rounded bg-page ring-1 ring-input">
        <div className="h-full bg-primary transition-[width]" style={{ width: `${percent}%` }} />
      </div>
    </div>
  );
}

/** Term and detail pairs in one column: a thin wrapper over `KeyValueList` that keeps the established inline term | detail layout. */
export function DescriptionList({ items }: { items: Array<{ term: string; detail: ReactNode }> }) {
  return <KeyValueList items={items} columns={1} layout="inline" />;
}

