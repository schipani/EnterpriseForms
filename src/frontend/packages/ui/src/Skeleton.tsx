import { uiText } from "@enterpriseforms/i18n";

const widths = { full: "w-full", half: "w-1/2", third: "w-1/3" } as const;

/**
 * Placeholder bars while content loads. The container is a polite status with `aria-busy` and an accessible text (never the
 * pulse alone); the pulse stops under reduced motion.
 */
export function Skeleton({ lines = 3, width = "full", label }: { lines?: number; width?: keyof typeof widths; label?: string }) {
  const t = uiText.useText();
  return (
    <div role="status" aria-busy="true" className="flex flex-col gap-2">
      <span className="sr-only">{label ?? t("ui.loading.label")}</span>
      {Array.from({ length: Math.max(1, lines) }, (_, index) => (
        <span key={index} aria-hidden="true" className={`block h-4 max-w-full rounded-control bg-hover motion-safe:animate-pulse forced-colors:border forced-colors:border-[CanvasText] ${index === lines - 1 && lines > 1 ? "w-2/3" : widths[width]}`} />
      ))}
    </div>
  );
}
