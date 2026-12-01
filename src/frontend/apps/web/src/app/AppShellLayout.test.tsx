import { act, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const logout = vi.fn(() => Promise.resolve());
const navigate = vi.fn();
let capabilities: string[] = [];

vi.mock("@enterpriseforms/app-runtime", () => ({
  LOGO_PATH: "/logo.png",
  PresenceHeartbeat: () => null,
  useRuntime: () => ({ coordinator: { clearSecurityContext: () => undefined } }),
  // C11 WP2: the header badge asks for the caller's unread count (mocked below through useQuery).
  useApi: () => ({ notifications: { unreadCount: () => Promise.resolve({ result: { unreadCount: unread, cap: 99 } }) } }),
  useSession: () => ({
    status: "authenticated",
    error: null,
    bootstrap: { branding: { hasLogo: false, organizationDisplayName: "Northwind" } },
    session: { displayName: "Avery Owner", organizationDisplayName: "Northwind" },
    identityProviderKind: "TestIdentityProvider",
    hasCapability: (c: string) => capabilities.includes(c),
    logout,
  }),
}));
let unread = 0;
vi.mock("@tanstack/react-query", () => ({ useQuery: () => ({ data: { unreadCount: unread, cap: 99 } }) }));
vi.mock("@tanstack/react-router", () => ({
  Link: ({ to, children, className, "aria-label": label }: { to: string; children: React.ReactNode; className?: string; "aria-label"?: string }) => <a href={to} className={className} aria-label={label}>{children}</a>,
  Navigate: () => null,
  useNavigate: () => navigate,
  useRouterState: () => false,
}));

const { AppShellLayout, NotificationsLink } = await import("./AppShellLayout");

const frames: FrameRequestCallback[] = [];

function scrollTo(y: number) {
  Object.defineProperty(window, "scrollY", { value: y, configurable: true });
  act(() => {
    window.dispatchEvent(new Event("scroll"));
    for (const frame of frames.splice(0)) {
      frame(0); // the animation frame the handler asked for
    }
  });
}

const compactBar = () => screen.getByTestId("compact-header");
// jsdom applies no stylesheet, so the inactive bar is still in the tree; the full header is queried by scope.
const fullHeaderEl = () => document.querySelector("header") as HTMLElement;

beforeEach(() => {
  vi.clearAllMocks();
  capabilities = ["records.discover", "organization.manage"];
  Object.defineProperty(window, "scrollY", { value: 0, configurable: true });
  frames.length = 0;
  vi.stubGlobal("requestAnimationFrame", (callback: FrameRequestCallback) => frames.push(callback));
  vi.stubGlobal("cancelAnimationFrame", () => undefined);
});

afterEach(() => vi.unstubAllGlobals());

describe("AppShellLayout header", () => {
  it("shows the full header at the top: logo and name, the primary navigation and the account menu; the compact bar is hidden and inert", () => {
    render(
      <AppShellLayout>
        <p>page</p>
      </AppShellLayout>,
    );
    expect(compactBar()).toHaveAttribute("data-active", "false");
    expect(compactBar().className).toContain("invisible"); // visibility: hidden removes it from the accessibility tree and the tab order
    expect(compactBar().className).not.toContain("visible translate-y-0");
    const fullHeader = fullHeaderEl();
    expect(fullHeader).not.toHaveAttribute("inert");
    // The full header's controls are the ones in use.
    expect(within(fullHeader).getByRole("navigation", { name: "Primary" })).toBeInTheDocument();
    expect(within(fullHeader).getByRole("button", { name: /Account menu/ })).toBeInTheDocument();
    expect(screen.getByText("Northwind", { selector: "span.text-lg" })).toBeInTheDocument();
    expect(within(within(fullHeaderEl()).getByRole("navigation", { name: "Primary" })).getAllByRole("link").map((a) => a.textContent)).toEqual(["Dashboard", "My Records", "Forms", "Uploads", "My activity", "Organization"]);
  });

  it("collapses to the pinned compact bar after about 72px and restores the full header near the top", () => {
    render(
      <AppShellLayout>
        <p>page</p>
      </AppShellLayout>,
    );
    scrollTo(60);
    expect(compactBar()).toHaveAttribute("data-active", "false"); // not yet
    scrollTo(73);
    expect(compactBar()).toHaveAttribute("data-active", "true");
    expect(compactBar().className).toContain("visible translate-y-0");
    expect(compactBar().className).not.toContain("invisible");
    // The full header is now hidden from assistive technology and inert.
    expect(document.querySelector("header")!.className).toContain("invisible");
    expect(document.querySelector("header")).toHaveAttribute("inert");
    expect(compactBar().className).toContain("fixed"); // pinned over the page; the full header keeps its place in the flow, so nothing jumps
    expect(compactBar().className).toContain("motion-reduce:transition-none");
    // The compact bar now carries the primary navigation and Sign out.
    expect(within(compactBar()).getByRole("navigation", { name: "Primary", hidden: true })).toBeInTheDocument();
    expect(within(compactBar()).getByRole("button", { name: "Sign out" })).toBeInTheDocument();
    scrollTo(50); // hysteresis: no flicker while hovering around the threshold
    expect(compactBar()).toHaveAttribute("data-active", "true");
    scrollTo(0);
    expect(compactBar()).toHaveAttribute("data-active", "false");
    expect(document.querySelector("header")!.className).not.toContain("invisible"); // the full header is back
  });

  it("re-renders only when a threshold is crossed, not on every scroll event", () => {
    let renders = 0;
    function Probe() {
      renders += 1;
      return null;
    }
    render(
      <AppShellLayout>
        <Probe />
      </AppShellLayout>,
    );
    const before = renders;
    for (const y of [5, 10, 20, 30, 35, 38, 39]) {
      scrollTo(y);
    }
    expect(renders).toBe(before); // children are not re-rendered by scrolling inside the same state (AppShellLayout state unchanged)
  });

  it("keeps Sign out visible in the compact bar and uses the session's one logout operation", async () => {
    render(
      <AppShellLayout>
        <p>page</p>
      </AppShellLayout>,
    );
    scrollTo(200);
    await userEvent.click(within(compactBar()).getByRole("button", { name: "Sign out" }));
    expect(logout).toHaveBeenCalledTimes(1);
  });

  it("offers the primary links and, on a phone, the account actions in one accessible Menu button, which keeps the capability rules", async () => {
    capabilities = ["security.administer"];
    render(
      <AppShellLayout>
        <p>page</p>
      </AppShellLayout>,
    );
    scrollTo(200);
    const user = userEvent.setup();
    await user.click(within(compactBar()).getByRole("button", { name: "Main menu" }));
    const items = (await screen.findAllByRole("menuitem")).map((i) => i.textContent);
    expect(items).toEqual(["Dashboard", "Forms", "Uploads", "My activity", "Organization", "Security home", "Security incidents", "My Profile", "Preferences", "My jobs"]); // C8 M4-4: Security home for either role
    expect(items).not.toContain("My Records"); // records.discover is not held
    await user.click(screen.getByRole("menuitem", { name: "Organization" }));
    expect(navigate).toHaveBeenCalledWith({ to: "/app/organization" });
  });

  it("the account menu goes to the User area and uses the same Sign out", async () => {
    render(
      <AppShellLayout>
        <p>page</p>
      </AppShellLayout>,
    );
    const user = userEvent.setup();
    await user.click(within(fullHeaderEl()).getByRole("button", { name: /Account menu for Avery Owner/ }));
    await user.click(await screen.findByRole("menuitem", { name: "My Profile" }));
    expect(navigate).toHaveBeenCalledWith({ to: "/app/user" });
    await user.click(within(fullHeaderEl()).getByRole("button", { name: /Account menu for Avery Owner/ }));
    await user.click(await screen.findByRole("menuitem", { name: "Preferences" }));
    expect(navigate).toHaveBeenLastCalledWith({ to: "/app/user/regional" });
    // Phase C12: PG-026 (the person's exports and uploads) is in the account menu.
    await user.click(within(fullHeaderEl()).getByRole("button", { name: /Account menu for Avery Owner/ }));
    await user.click(await screen.findByRole("menuitem", { name: "My jobs" }));
    expect(navigate).toHaveBeenLastCalledWith({ to: "/app/jobs" });
    await user.click(within(fullHeaderEl()).getByRole("button", { name: /Account menu for Avery Owner/ }));
    await user.click(await screen.findByRole("menuitem", { name: "Sign out" }));
    expect(logout).toHaveBeenCalledTimes(1);
  });

  it("C12-VF1 F1: the account menu is bounded by the room Radix measures and scrolls, and Sign out is reachable by keyboard", async () => {
    render(
      <AppShellLayout>
        <p>page</p>
      </AppShellLayout>,
    );
    const user = userEvent.setup();
    const trigger = within(fullHeaderEl()).getByRole("button", { name: /Account menu for Avery Owner/ });
    trigger.focus();
    await user.keyboard("{Enter}");
    const menu = await screen.findByRole("menu");
    // jsdom applies no stylesheet: the bound is the shared menu class (max height = Radix's available height, vertical scroll), so at a
    // 320x256 CSS px viewport (400% zoom) a menu taller than the space below its trigger scrolls instead of running off the screen.
    expect(menu.className).toContain("max-h-[var(--radix-dropdown-menu-content-available-height)]");
    expect(menu.className).toContain("overflow-y-auto");
    expect(within(menu).getAllByRole("menuitem").map((item) => item.textContent)).toEqual(["My Profile", "Preferences", "My jobs", "Sign out"]);
    // Keyboard: End moves to the last item (Sign out) and Enter chooses it; focus management is Radix's own.
    await user.keyboard("{End}");
    expect(within(menu).getByRole("menuitem", { name: "Sign out" })).toHaveFocus();
    await user.keyboard("{Enter}");
    expect(logout).toHaveBeenCalledTimes(1);
    await waitFor(() => expect(trigger).toHaveFocus()); // focus returns to the account menu button when the menu closes
  });

  it("C12-VF1 F1: the phone Menu uses the same bounded, scrolling menu content", async () => {
    render(
      <AppShellLayout>
        <p>page</p>
      </AppShellLayout>,
    );
    scrollTo(200);
    const user = userEvent.setup();
    await user.click(within(compactBar()).getByRole("button", { name: "Main menu" }));
    const menu = await screen.findByRole("menu");
    expect(menu.className).toContain("max-h-[var(--radix-dropdown-menu-content-available-height)]");
    expect(menu.className).toContain("overflow-y-auto");
  });
});

describe("C11 notifications badge", () => {
  afterEach(() => {
    unread = 0;
  });

  it("links to PG-009, shows no count when there is nothing unread and caps the count at 99+", () => {
    const { unmount } = render(<NotificationsLink />);
    expect(screen.getByRole("link", { name: "Notifications" })).toHaveAttribute("href", "/app/notifications");
    unmount();
    unread = 120;
    render(<NotificationsLink />);
    const link = screen.getByRole("link", { name: "Notifications 99+ unread" });
    expect(within(link).getByText("99+")).toBeInTheDocument();
  });
});

describe("AppShellLayout in French (Phase C14)", () => {
  it("renders the shell from the catalogs in the rendered interface language; the organization's own name is not translated", async () => {
    const { setLanguageSource, resetLanguageSource } = await import("@enterpriseforms/i18n");
    setLanguageSource({ getLanguage: () => "fr-CA", subscribe: () => () => undefined });
    try {
      render(
        <AppShellLayout>
          <p>page</p>
        </AppShellLayout>,
      );
      const fullHeader = fullHeaderEl();
      const nav = within(fullHeader).getByRole("navigation", { name: "Navigation principale" });
      expect(within(nav).getAllByRole("link").map((a) => a.textContent)).toEqual(["Tableau de bord", "Mes fiches", "Formulaires", "Téléversements", "Mon activité", "Organisation"]);
      expect(within(fullHeader).getByRole("button", { name: "Menu du compte de Avery Owner" })).toBeInTheDocument();
      expect(screen.getByText("Passer au contenu principal")).toBeInTheDocument();
      expect(screen.getByText("Northwind", { selector: "span.text-lg" })).toBeInTheDocument();
    } finally {
      resetLanguageSource();
    }
  });
});
