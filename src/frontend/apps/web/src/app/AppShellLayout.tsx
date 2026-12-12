import { LOGO_PATH, PresenceHeartbeat, detailLangProps, presentError, useApi, useRuntime, useSession, type SessionProblem } from "@enterpriseforms/app-runtime";
import { shellText } from "@enterpriseforms/i18n";
import { Button, LoadingBlock, menuContentClass, menuItemClass, NavigationIcons, StatusMessage, ToastProvider } from "@enterpriseforms/ui";
import * as DropdownMenu from "@radix-ui/react-dropdown-menu";
import { useQuery } from "@tanstack/react-query";
import { Link, Navigate, useNavigate, useRouterState } from "@tanstack/react-router";
import { useEffect, useLayoutEffect, useRef, useState, type PropsWithChildren, type RefObject } from "react";

/** The page has scrolled this far (px) before the header collapses to its compact bar; it expands again near the top. */
export const COMPACT_AFTER_PX = 72;
const EXPAND_BELOW_PX = 40;
/** After a header menu closes, how long the header waits at most for the menu to return the focus (normally a few milliseconds). */
const FOCUS_RETURN_FALLBACK_MS = 300;

/**
 * Whether the header is compact. One passive scroll listener, throttled with requestAnimationFrame; state changes only when a
 * threshold is crossed (with a small hysteresis so it cannot flicker), never on every scroll event.
 *
 * PX-C14-3: while keyboard focus is inside the full header it stays expanded. On a short viewport (400% zoom) the full header is taller
 * than the screen, so tabbing to its lower links scrolls the page; collapsing then would make the focused link inert and invisible and
 * lose the keyboard position. The same holds while a menu opened from the header is open: its content lives in a portal outside the
 * header and takes the focus, and on closing it returns the focus to its trigger in the header, which must not have become inert
 * meanwhile (WCAG 2.4.3). Radix returns that focus a moment after the menu reports itself closed, so an animation frame can run in
 * between with the focus on the document body: after a header menu closes the header is therefore held until the focus has landed
 * somewhere (the next `focusin`), with a short fallback for a close that moves the focus nowhere. Once focus has left the header and no
 * header menu is open, the next scroll, focus change or menu closing applies the threshold again.
 */
function useCompactHeader(header: RefObject<HTMLElement | null>): boolean {
  const [compact, setCompact] = useState(() => typeof window !== "undefined" && window.scrollY > COMPACT_AFTER_PX);
  const current = useRef(compact);
  useEffect(() => {
    let frame = 0;
    let menuWasOpen = false;
    let awaitingFocus = false;
    let settle = 0;
    const evaluate = () => {
      frame = 0;
      const y = window.scrollY;
      const root = header.current;
      const menuOpen = root !== null && root.querySelector('[aria-haspopup="menu"][aria-expanded="true"]') !== null;
      if (menuWasOpen && !menuOpen) {
        // A header menu has just closed: wait for its focus return before applying the threshold.
        awaitingFocus = true;
        window.clearTimeout(settle);
        settle = window.setTimeout(releaseFocusWait, FOCUS_RETURN_FALLBACK_MS);
      }
      menuWasOpen = menuOpen;
      const holdsHeader = root !== null && (menuOpen || awaitingFocus || root.contains(document.activeElement));
      const next = holdsHeader ? false : current.current ? y > EXPAND_BELOW_PX : y > COMPACT_AFTER_PX;
      if (next !== current.current) {
        current.current = next;
        setCompact(next);
      }
    };
    const onScroll = () => {
      if (frame === 0) {
        frame = window.requestAnimationFrame(evaluate);
      }
    };
    function releaseFocusWait() {
      if (awaitingFocus) {
        awaitingFocus = false;
        window.clearTimeout(settle);
        onScroll();
      }
    }
    evaluate();
    window.addEventListener("scroll", onScroll, { passive: true });
    // Re-evaluated in the next frame, when the newly focused element is known, and when a header menu opens or closes.
    const element = header.current;
    element?.addEventListener("focusout", onScroll);
    document.addEventListener("focusin", releaseFocusWait);
    const menus = typeof MutationObserver === "undefined" ? null : new MutationObserver(onScroll);
    if (element && menus) {
      menus.observe(element, { subtree: true, attributes: true, attributeFilter: ["aria-expanded"] });
    }
    return () => {
      window.removeEventListener("scroll", onScroll);
      element?.removeEventListener("focusout", onScroll);
      document.removeEventListener("focusin", releaseFocusWait);
      window.clearTimeout(settle);
      menus?.disconnect();
      if (frame !== 0) {
        window.cancelAnimationFrame(frame);
      }
    };
  }, [header]);
  return compact;
}

/** Root shell: skip link, header with organization logo top-left (ADR-PB-014), main landmark. Navigation lives in the authenticated layout. */
export function AppShellLayout({ children }: PropsWithChildren) {
  const session = useSession();
  const branding = session.bootstrap?.branding ?? null;
  const authenticated = session.status === "authenticated";
  // The form designer is a three-pane workspace (C1 designer rebuild): it uses the full viewport width below the same
  // global header instead of the reading-width container every other page keeps.
  const wide = useRouterState({ select: (state) => /^\/app\/forms\/[^/]+\/(design|translations)$/.test(state.location.pathname) });
  const headerRef = useRef<HTMLElement>(null);
  const compact = useCompactHeader(headerRef) && authenticated;
  const width = wide ? "max-w-[100rem]" : "max-w-7xl";
  const t = shellText.useText();
  return (
    // UX modernization P0: the one toast queue of the page lives in the shell (standard section 11); no page shows a toast yet.
    <ToastProvider>
      <div className="min-h-screen bg-page text-body">
      <a href="#main-content" className="sr-only focus:not-sr-only focus:absolute focus:left-2 focus:top-2 focus:z-[60] focus:rounded-control focus:bg-surface focus:px-3 focus:py-2">
        {t("shell.link.skipToMain")}
      </a>
      {/* The full header stays in the page flow, so collapsing never moves the content. While the compact bar is pinned over the top
          the full header is made invisible (visibility, which a Radix dialog cannot undo the way it restores aria-hidden) and inert, so there is always exactly one set of controls. */}
      <header ref={headerRef} data-testid="app-header" className={`border-b border-hairline bg-surface ${compact ? "invisible" : ""}`} inert={compact}>
        <div className={`mx-auto flex w-full ${width} flex-wrap items-center gap-3 px-4 py-2`}>
          <Link to={authenticated ? "/app/dashboard" : "/"} className="flex min-h-11 items-center gap-3 rounded-control">
            <Brand branding={branding} size="full" />
          </Link>
          <div className="ml-auto flex min-w-0 max-w-full items-center gap-2">
            {authenticated ? <NotificationsLink /> : null}
            {authenticated ? <UserMenu /> : null}
          </div>
        </div>
        {authenticated ? <PrimaryNav width={width} /> : null}
      </header>
      {authenticated ? <CompactBar active={compact} width={width} branding={branding} /> : null}
      {authenticated && session.error ? (
        <div className={`mx-auto w-full ${width} px-4 pt-4`}>
          <StatusMessage tone="danger" title={t("shell.session.stillSignedIn")} actions={<Button onClick={() => void session.logout().catch(() => undefined)}>{t("shell.session.trySignOutAgain")}</Button>}>
            <SessionProblemText problem={session.error} />
          </StatusMessage>
        </div>
      ) : null}
      <main id="main-content" tabIndex={-1} className={`mx-auto w-full px-4 ${wide ? "max-w-[100rem] py-4" : "max-w-7xl py-6"}`}>
        {children}
      </main>
      {authenticated ? <PresenceHeartbeat /> : null}
      <SessionExpiredNotice />
      </div>
    </ToastProvider>
  );
}

/**
 * C11 WP2 (WP-0 Section 3.3): the unread-notification badge. It counts only the caller's own notifications, refreshes on window focus and after
 * navigation, and never polls (ADR-PB-007 A1, SD-6). Above 99 it reads "99+".
 */
export function NotificationsLink() {
  const api = useApi();
  const pathname = useRouterState({ select: (state) => state.location.pathname });
  const unread = useQuery({
    queryKey: ["notifications", "unread", pathname],
    queryFn: ({ signal }) => api.notifications.unreadCount(signal).then((r) => r.result),
    refetchOnWindowFocus: true,
    staleTime: 0,
    retry: false,
  });
  const count = Number(unread.data?.unreadCount ?? 0);
  const cap = Number(unread.data?.cap ?? 99);
  const shown = count > cap ? `${cap}+` : String(count);
  const t = shellText.useText();
  return (
    <Link
      to="/app/notifications"
      className="inline-flex min-h-11 items-center gap-2 rounded-control px-3 text-control font-medium text-muted hover:bg-hover hover:text-body"
    >
      {/* WCAG 2.5.3: the accessible name is the visible text plus "unread" for screen readers, never a different label. */}
      <span>{t("shell.notifications.link")}</span>
      {count > 0 ? (
        <span className="rounded-full bg-primary px-2 py-0.5 text-help font-semibold text-primary-foreground">
          {shown}
          <span className="sr-only"> {t("shell.notifications.unread")}</span>
        </span>
      ) : null}
    </Link>
  );
}

type Branding = NonNullable<ReturnType<typeof useSession>["bootstrap"]>["branding"] | null;

function Brand({ branding, size }: { branding: Branding; size: "full" | "small" }) {
  const small = size === "small";
  const t = shellText.useText();
  const name = branding?.organizationDisplayName ?? t("shell.brand.productName");
  return (
    <>
      {branding?.hasLogo ? (
        <img src={LOGO_PATH} alt={branding.logoAlternativeText || t("shell.brand.logoAlt", { organization: branding.organizationDisplayName })} className={`${small ? "h-8" : "h-9"} w-auto max-w-40 object-contain`} />
      ) : (
        <span aria-hidden="true" className={`flex ${small ? "h-8 w-8 text-control" : "h-9 w-9"} items-center justify-center rounded-control bg-primary font-bold text-primary-foreground`}>
          {(branding?.organizationDisplayName ?? "EF").slice(0, 2).toUpperCase()}
        </span>
      )}
      {small ? <span className="sr-only">{name}</span> : <span className="text-section font-semibold">{name}</span>}
    </>
  );
}

/** The primary destinations, each shown only to people with its capability (every destination is authorized again by the server). */
export function usePrimaryNavItems(): Array<{ to: string; label: string; exact?: boolean }> {
  const session = useSession();
  const t = shellText.useText();
  const items: Array<{ to: string; label: string; show: boolean; exact?: boolean }> = [
    { to: "/app/dashboard", label: t("shell.nav.dashboard"), show: true },
    { to: "/app/records", label: t("shell.nav.records"), show: session.hasCapability("records.discover") },
    { to: "/app/forms", label: t("shell.nav.forms"), show: true },
    { to: "/app/uploads", label: t("shell.nav.uploads"), show: true },
    { to: "/app/activity", label: t("shell.nav.activity"), show: true },
    { to: "/app/organization", label: t("shell.nav.organization"), show: session.hasCapability("organization.manage") || session.hasCapability("security.administer") },
    // C8 M4-4 (D8-70, OD-5): either role, from the existing capabilities only; exact, so it is not also active on its sub pages.
    { to: "/app/security", label: t("shell.nav.securityHome"), show: session.hasCapability("security.administer") || session.hasCapability("audit.view"), exact: true },
    // Phase C16 (SD-3): Security Auditors read incidents too (view_security_incidents).
    { to: "/app/security/incidents", label: t("shell.nav.securityIncidents"), show: session.hasCapability("security.administer") || session.hasCapability("security.incidents.view") },
    { to: "/app/security/audit", label: t("shell.nav.audit"), show: session.hasCapability("audit.view") },
  ];
  return items.filter((item) => item.show);
}

/**
 * One primary link. The router marks the active route with `aria-current="page"` (an item is active on its sub pages too, so
 * Organization stays active on every Organization page); the style reads that attribute, so the active item shows a solid
 * underline in the primary token (black in the default theme) under its label, a background and semibold text. Focus has its own
 * outline and is not confused with the active indicator.
 */
function PrimaryLink({ to, label, exact = false }: { to: string; label: string; exact?: boolean | undefined }) {
  return (
    <Link
      to={to}
      activeOptions={{ exact }}
      activeProps={{ "aria-current": "page" }}
      className="group inline-flex min-h-11 items-center rounded-control px-3 text-control font-medium text-muted hover:bg-hover hover:text-body aria-[current=page]:bg-page aria-[current=page]:font-semibold aria-[current=page]:text-body"
    >
      <span className="border-b-4 border-transparent group-aria-[current=page]:border-primary">{label}</span>
    </Link>
  );
}

function PrimaryNav({ width }: { width: string }) {
  const items = usePrimaryNavItems();
  const t = shellText.useText();
  return (
    <nav aria-label={t("shell.nav.primary")} className={`mx-auto w-full ${width} px-4`}>
      <ul className="flex flex-wrap gap-1 py-1">
        {items.map((item) => (
          <li key={item.to}>
            <PrimaryLink to={item.to} label={item.label} exact={item.exact} />
          </li>
        ))}
      </ul>
    </nav>
  );
}

/** The room the compact bar's primary links need and have, in CSS px (PX-C14-3). */
export type CompactLinksMeasure = { linksWidth: number; slotWidth: number; menuWidth: number; gap: number; menuShown: boolean };

/**
 * PX-C14-3: whether the compact bar's primary links fit on its one row beside the logo and the account controls. `linksWidth` is the
 * links' natural width and `slotWidth` the room the navigation has now. While the Menu button is shown it takes room that the links
 * would get back, so that room is counted too and the bar cannot flip back and forth between the two states.
 */
export function compactLinksFit({ linksWidth, slotWidth, menuWidth, gap, menuShown }: CompactLinksMeasure): boolean {
  const room = slotWidth + (menuShown ? menuWidth + gap : 0);
  return linksWidth <= room + 0.5; // sub-pixel rounding
}

/**
 * PX-C14-3: measures (rather than assumes from the viewport width) whether the primary links fit in the compact bar. Longer labels
 * (French), more destinations (the security roles have three more), a larger organization text size or a long account name otherwise
 * ran the links under the Notifications link at 1440 px (overlapping targets, WCAG 2.2 SC 2.5.8). When they do not fit, the links
 * move into the Menu button, as they already do below `xl`. Without layout (jsdom) or ResizeObserver every width reads 0, so they fit.
 */
function useCompactLinksFit(slot: RefObject<HTMLElement | null>, links: RefObject<HTMLElement | null>, menu: RefObject<HTMLElement | null>, account: RefObject<HTMLElement | null>): boolean {
  const [fits, setFits] = useState(true);
  const current = useRef(fits);
  useLayoutEffect(() => {
    const evaluate = () => {
      const width = (element: HTMLElement | null) => element?.getBoundingClientRect().width ?? 0;
      const gap = account.current ? Number.parseFloat(getComputedStyle(account.current).columnGap) : 0;
      const next = compactLinksFit({ linksWidth: width(links.current), slotWidth: width(slot.current), menuWidth: width(menu.current), gap: Number.isFinite(gap) ? gap : 0, menuShown: !current.current });
      if (next !== current.current) {
        current.current = next;
        setFits(next);
      }
    };
    evaluate();
    if (typeof ResizeObserver === "undefined") {
      return undefined;
    }
    // Applied in the next frame: changing the layout inside the observer's own callback would be reported as a ResizeObserver loop.
    let frame = 0;
    const observer = new ResizeObserver(() => {
      if (frame === 0) {
        frame = window.requestAnimationFrame(() => {
          frame = 0;
          evaluate();
        });
      }
    });
    for (const element of [slot.current, links.current, account.current]) {
      if (element) {
        observer.observe(element);
      }
    }
    return () => {
      observer.disconnect();
      if (frame !== 0) {
        window.cancelAnimationFrame(frame);
      }
    };
  }, [slot, links, menu, account]);
  return fits;
}

/**
 * The compact, pinned header (after about 72px of scrolling): small logo, the primary links on one row from `xl` when they fit (a Menu
 * button below `xl`, or when they do not fit, so nothing overlaps or overflows), account access and a visible Sign out. It is pinned
 * over the page with `fixed`, below menus and dialogs (z-40 against their z-50) and above the content. Until the page has scrolled
 * it is slid away and `visibility: hidden`, which removes it from the accessibility tree and the tab order.
 */
function CompactBar({ active, width, branding }: { active: boolean; width: string; branding: Branding }) {
  const items = usePrimaryNavItems();
  const signOut = useSignOut();
  const t = shellText.useText();
  const slot = useRef<HTMLElement>(null);
  const links = useRef<HTMLUListElement>(null);
  const menu = useRef<HTMLDivElement>(null);
  const account = useRef<HTMLDivElement>(null);
  const fits = useCompactLinksFit(slot, links, menu, account);
  return (
    <div
      data-testid="compact-header"
      data-active={active ? "true" : "false"}
      className={`fixed inset-x-0 top-0 z-40 h-14 border-b border-hairline bg-surface shadow-menu transition-transform duration-150 motion-reduce:transition-none ${active ? "visible translate-y-0" : "invisible -translate-y-full"}`}
    >
      <div className={`mx-auto flex h-full w-full ${width} items-center gap-2 px-4`}>
        <Link to="/app/dashboard" className="flex min-h-11 shrink-0 items-center gap-2 rounded-control">
          <Brand branding={branding} size="small" />
        </Link>
        {/* The navigation keeps its place (and so its measured room) when the links do not fit; `invisible` then removes it, empty,
            from the accessibility tree and the tab order, and the same links are offered by the Menu button. */}
        <nav ref={slot} aria-label={t("shell.nav.primary")} data-links-fit={fits ? "true" : "false"} className={`hidden min-w-0 flex-1 xl:block ${fits ? "" : "invisible overflow-hidden"}`}>
          <ul ref={links} className="flex w-max flex-nowrap items-center gap-1">
            {items.map((item) => (
              <li key={item.to} className="shrink-0">
                <PrimaryLink to={item.to} label={item.label} exact={item.exact} />
              </li>
            ))}
          </ul>
        </nav>
        <div ref={account} className="ml-auto flex min-w-0 items-center gap-2 xl:ml-0">
          <MobileMenu ref={menu} items={items} visibleOnWideScreens={!fits} />
          <NotificationsLink />
          <div className="hidden md:block">
            <UserMenu />
          </div>
          <Button variant="secondary" size="sm" className="min-h-11!" onClick={signOut}>
            {t("shell.menu.signOut")}
          </Button>
        </div>
      </div>
    </div>
  );
}

/**
 * Below `xl` (and from `xl` when the links do not fit, PX-C14-3) the primary links, and below `md` also the account actions, live in one
 * accessible menu. Choosing a destination closes it.
 */
function MobileMenu({ items, visibleOnWideScreens, ref }: { items: Array<{ to: string; label: string }>; visibleOnWideScreens: boolean; ref: RefObject<HTMLDivElement | null> }) {
  const navigate = useNavigate();
  const t = shellText.useText();
  return (
    <div ref={ref} data-testid="compact-menu" className={visibleOnWideScreens ? "" : "xl:hidden"}>
      <DropdownMenu.Root>
        <DropdownMenu.Trigger asChild>
          <Button variant="secondary" size="sm" className="min-h-11!" aria-label={t("shell.menu.main")} icon={NavigationIcons.menu}>
            {t("shell.menu.button")}
          </Button>
        </DropdownMenu.Trigger>
        <DropdownMenu.Portal>
          <DropdownMenu.Content align="end" sideOffset={6} className={`${menuContentClass} min-w-56`}>
            <DropdownMenu.Label className="px-3 py-2 text-help text-muted">{t("shell.menu.goTo")}</DropdownMenu.Label>
            {items.map((item) => (
              <DropdownMenu.Item key={item.to} className={`${menuItemClass} min-h-11`} onSelect={() => void navigate({ to: item.to })}>
                {item.label}
              </DropdownMenu.Item>
            ))}
            <div className="md:hidden">
              <DropdownMenu.Separator className="my-1 h-px bg-line" />
              <DropdownMenu.Item className={`${menuItemClass} min-h-11`} onSelect={() => void navigate({ to: "/app/user" })}>
                {t("shell.menu.profile")}
              </DropdownMenu.Item>
              <DropdownMenu.Item className={`${menuItemClass} min-h-11`} onSelect={() => void navigate({ to: "/app/user/regional" })}>
                {t("shell.menu.preferences")}
              </DropdownMenu.Item>
              <DropdownMenu.Item className={`${menuItemClass} min-h-11`} onSelect={() => void navigate({ to: "/app/jobs" })}>
                {t("shell.menu.jobs")}
              </DropdownMenu.Item>
              <DropdownMenu.Item className={`${menuItemClass} min-h-11`} onSelect={() => void navigate({ to: "/app/help" })}>
                {t("shell.menu.help")}
              </DropdownMenu.Item>
            </div>
          </DropdownMenu.Content>
        </DropdownMenu.Portal>
      </DropdownMenu.Root>
    </div>
  );
}

/** The one sign-out operation (the session's secure logout); a failure to confirm revocation is shown by the shell and keeps the user signed in. */
function useSignOut(): () => void {
  const session = useSession();
  const navigate = useNavigate();
  return () => {
    void session.logout().then(
      () => navigate({ to: "/login" }),
      () => undefined, // shown by the shell (sign-out not confirmed; still signed in)
    );
  };
}

function UserMenu() {
  const session = useSession();
  const navigate = useNavigate();
  const signOut = useSignOut();
  const t = shellText.useText();
  const name = session.session?.displayName ?? t("shell.menu.defaultUserName");
  return (
    <DropdownMenu.Root>
      <DropdownMenu.Trigger asChild>
        <Button variant="secondary" size="sm" className="min-h-11! max-w-full whitespace-normal! text-left" aria-label={t("shell.menu.account", { name })}>
          <span className="min-w-0 break-words">{name}</span>
        </Button>
      </DropdownMenu.Trigger>
      <DropdownMenu.Portal>
        <DropdownMenu.Content align="end" sideOffset={6} className={`${menuContentClass} min-w-56`}>
          <DropdownMenu.Label className="px-3 py-2 text-help text-muted">
            {session.session?.organizationDisplayName} · {session.identityProviderKind === "TestIdentityProvider" ? t("shell.menu.developmentIdentity") : session.identityProviderKind}
          </DropdownMenu.Label>
          <DropdownMenu.Item className={menuItemClass} onSelect={() => void navigate({ to: "/app/user" })}>
            {t("shell.menu.profile")}
          </DropdownMenu.Item>
          <DropdownMenu.Item className={menuItemClass} onSelect={() => void navigate({ to: "/app/user/regional" })}>
            {t("shell.menu.preferences")}
          </DropdownMenu.Item>
          {/* Phase C12: PG-026, the person's own exports and uploads. */}
          <DropdownMenu.Item className={menuItemClass} onSelect={() => void navigate({ to: "/app/jobs" })}>
            {t("shell.menu.jobs")}
          </DropdownMenu.Item>
          <DropdownMenu.Item className={menuItemClass} onSelect={() => void navigate({ to: "/app/help" })}>
            {t("shell.menu.help")}
          </DropdownMenu.Item>
          <DropdownMenu.Separator className="my-1 h-px bg-line" />
          <DropdownMenu.Item className={menuItemClass} onSelect={signOut}>
            {t("shell.menu.signOut")}
          </DropdownMenu.Item>
        </DropdownMenu.Content>
      </DropdownMenu.Portal>
    </DropdownMenu.Root>
  );
}

/** Guard for /app/*: waits for the session probe, redirects anonymous users to the login page. */
export function AuthenticatedLayout({ children }: PropsWithChildren) {
  const session = useSession();
  const t = shellText.useText();
  if (session.status === "loading") {
    return <LoadingBlock label={t("shell.session.checking")} />;
  }
  if (session.status === "anonymous") {
    return <Navigate to="/login" />;
  }
  if (session.status === "unavailable") {
    return (
      <StatusMessage tone="danger" title={t("shell.session.cannotStart")} actions={<Button onClick={() => void session.refresh()}>{t("shell.session.retry")}</Button>}>
        <SessionProblemText problem={session.error} />
      </StatusMessage>
    );
  }
  return <>{children}</>;
}

export function LandingRedirect() {
  const session = useSession();
  const t = shellText.useText();
  if (session.status === "loading") {
    return <LoadingBlock label={t("shell.session.checking")} />;
  }
  return <Navigate to={session.status === "authenticated" ? "/app/dashboard" : "/login"} />;
}

/** Session-expired handling: the page stays, queued work is failed by the coordinator, the user re-authenticates. */
function SessionExpiredNotice() {
  const session = useSession();
  const { coordinator } = useRuntime();
  const navigate = useNavigate();
  const [shown, setShown] = useState(false);
  const t = shellText.useText();
  useEffect(() => {
    if (session.status === "expired") {
      coordinator.clearSecurityContext();
      setShown(true);
    }
  }, [session.status, coordinator]);
  if (!shown || session.status !== "expired") {
    return null;
  }
  return (
    <div role="alertdialog" aria-modal="true" aria-labelledby="expired-title" className="fixed inset-0 z-50 flex items-center justify-center bg-black/50 p-4">
      <div className="w-full max-w-md rounded-panel border border-input bg-surface p-5">
        <h2 id="expired-title" className="text-section font-semibold">
          {t("shell.session.expiredTitle")}
        </h2>
        <p className="mt-2 text-muted">{t("shell.session.expiredBody")}</p>
        <div className="mt-4 flex justify-end gap-2">
          <Button
            onClick={() => {
              setShown(false);
              void navigate({ to: "/login" });
            }}
          >
            {t("shell.session.signInAgain")}
          </Button>
        </div>
      </div>
    </div>
  );
}

/**
 * A session problem in the current interface language (C14): what happened, the problem's title, and its explanation — the
 * server's English diagnostic only as a fallback, marked `lang="en"`.
 */
function SessionProblemText({ problem }: { problem: SessionProblem | null }) {
  const t = shellText.useText();
  if (!problem) {
    return null;
  }
  // Rendered now, in the current interface language, from the stored failure's codes (never pre-rendered text).
  const presented = presentError(problem.error);
  return (
    <>
      {problem.kind === "sign-out-unconfirmed" ? <>{t("shell.session.signOutUnconfirmed")} </> : null}
      {presented.title}
      {presented.detail ? (
        <>
          {": "}
          <span {...detailLangProps(presented)}>{presented.detail}</span>
        </>
      ) : null}
    </>
  );
}
