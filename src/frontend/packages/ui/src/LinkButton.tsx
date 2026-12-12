import { forwardRef, type ComponentPropsWithoutRef, type ElementType, type ReactElement, type ReactNode, type Ref } from "react";
import type { ActionIconComponent } from "./actionIcons";
import { buttonClass, type ButtonSize, type ButtonVariant } from "./Button";

type Common = { variant?: ButtonVariant; size?: ButtonSize; icon?: ActionIconComponent; /** Unavailable: `aria-disabled`, no pointer events, no navigation. The caller shows the reason as visible text. */ disabled?: boolean; children?: ReactNode; className?: string };
/**
 * Props are polymorphic in `as`: everything the given component accepts is accepted and type-checked, so a router link's `to`, `params`
 * and `search` keep that router's own (route-typed) signature instead of a loose `unknown`. Without `as` it is a plain anchor (`href`).
 */
export type LinkButtonProps<C extends ElementType = "a"> = Common & { /** A component such as the router's `Link`; its own props are forwarded to it. */ as?: C } & Omit<ComponentPropsWithoutRef<C>, keyof Common | "as">;

/**
 * A navigation target that looks like a Button. Always an anchor (or the caller's router link through `as`), never a button inside
 * a link, never a `disabled` attribute on an anchor.
 */
const LinkButtonImpl = forwardRef<HTMLAnchorElement, LinkButtonProps<ElementType>>(function LinkButton({ variant = "secondary", size = "md", icon: Icon, disabled = false, as, children, className = "", onClick, ...rest }, ref) {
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

// The cast restates the implementation (ref typed as an anchor element, props generic in `as`) as a generic call signature; the ref type is simplified to HTMLAnchorElement even when `as` renders another element.
export const LinkButton = LinkButtonImpl as <C extends ElementType = "a">(props: LinkButtonProps<C> & { ref?: Ref<HTMLAnchorElement> }) => ReactElement | null;
