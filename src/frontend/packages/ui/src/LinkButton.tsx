import { forwardRef, type AnchorHTMLAttributes, type ElementType, type ReactNode } from "react";
import type { ActionIconComponent } from "./actionIcons";
import { buttonClass, type ButtonSize, type ButtonVariant } from "./Button";

type Common = { variant?: ButtonVariant; size?: ButtonSize; icon?: ActionIconComponent; /** Unavailable: `aria-disabled`, no pointer events, no navigation. The caller shows the reason as visible text. */ disabled?: boolean; children?: ReactNode; className?: string };
export type LinkButtonProps = Common & Omit<AnchorHTMLAttributes<HTMLAnchorElement>, keyof Common> & { href?: string; /** A component such as the router's `Link`; the remaining props (for example `to`) are forwarded to it. */ as?: ElementType; /** Target of a router link given through `as`. */ to?: unknown };

/**
 * A navigation target that looks like a Button. Always an anchor (or the caller's router link through `as`), never a button inside
 * a link, never a `disabled` attribute on an anchor.
 */
export const LinkButton = forwardRef<HTMLAnchorElement, LinkButtonProps>(function LinkButton({ variant = "secondary", size = "md", icon: Icon, disabled = false, as, children, className = "", onClick, ...rest }, ref) {
  const Component: ElementType = as ?? "a";
  return (
    <Component
      ref={ref}
      aria-disabled={disabled || undefined}
      tabIndex={disabled ? -1 : undefined}
      onClick={(event: { preventDefault: () => void }) => {
        if (disabled) event.preventDefault();
        else (onClick as ((e: unknown) => void) | undefined)?.(event);
      }}
      className={`${buttonClass(variant, size)} ${disabled ? "pointer-events-none" : ""} ${className}`}
      {...rest}
    >
      {Icon ? <Icon aria-hidden="true" focusable="false" strokeWidth={2} className={size === "sm" ? "h-4 w-4 shrink-0" : "h-[1.125rem] w-[1.125rem] shrink-0"} /> : null}
      {children}
    </Component>
  );
});
