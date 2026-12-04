import { useDocumentLanguage } from "@enterpriseforms/i18n";
import { Button, LoadingBlock } from "@enterpriseforms/ui";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { useCallback, useEffect, useMemo, useState } from "react";
import { useText } from "../i18n";
import { bindConsoleLanguage, useConsoleLanguageSync } from "../i18n/language";
import { ApprovalsPage } from "../pages/ApprovalsPage";
import { OffboardingDetailPage, OffboardingQueuePage } from "../pages/OffboardingPages";
import { OnboardingDetailPage } from "../pages/OnboardingDetailPage";
import { OnboardingNewPage } from "../pages/OnboardingNewPage";
import { OnboardingQueuePage } from "../pages/OnboardingQueuePage";
import { RecoveryDetailPage } from "../pages/RecoveryDetailPage";
import { RecoveryNewPage } from "../pages/RecoveryNewPage";
import { RecoveryQueuePage } from "../pages/RecoveryQueuePage";
import { OrganizationDetailPage, OrganizationsPage } from "../pages/OrganizationsPage";
import { ReviewPage } from "../pages/ReviewPage";
import { SignInPage } from "../pages/SignInPage";
import { formatTime } from "./format";
import { LanguageSwitcher } from "./LanguageSwitcher";
import { navigate, useRoute, type Route } from "./router";
import { SessionProvider, useConsoleSession } from "./session";

// Phase C14 §3.1: the Console's one language state is its Console language choice (else the browser language).
bindConsoleLanguage();

const PAGE_TITLE_KEYS = {
  approvals: "console.shell.pageTitle.approvals",
  review: "console.shell.pageTitle.review",
  "sign-in": "console.shell.pageTitle.signIn",
  organizations: "console.shell.pageTitle.organizations",
  organization: "console.shell.pageTitle.organization",
  onboarding: "console.shell.pageTitle.onboarding",
  "onboarding-new": "console.shell.pageTitle.onboardingNew",
  "onboarding-detail": "console.shell.pageTitle.onboardingDetail",
  recovery: "console.shell.pageTitle.recovery",
  "recovery-new": "console.shell.pageTitle.recoveryNew",
  "recovery-detail": "console.shell.pageTitle.recoveryDetail",
  offboarding: "console.shell.pageTitle.offboarding",
  "offboarding-detail": "console.shell.pageTitle.offboardingDetail",
  "not-found": "console.shell.pageTitle.notFound",
} as const satisfies Record<Route["name"], string>;

const navLinkClass = "flex min-h-11 items-center rounded-control px-3 text-control font-medium underline-offset-4 hover:underline aria-[current=page]:underline";

export function App() {
  // One client per mount; signing out drops every cached queue and request so nothing outlives the session.
  const client = useMemo(() => new QueryClient({ defaultOptions: { queries: { retry: false, refetchOnWindowFocus: false, staleTime: 30_000 } } }), []);
  const onSignedOut = useCallback(() => client.clear(), [client]);
  return (
    <QueryClientProvider client={client}>
      <SessionProvider onSignedOut={onSignedOut}>
        <Shell />
      </SessionProvider>
    </QueryClientProvider>
  );
}

function Shell() {
  const t = useText();
  const language = useDocumentLanguage();
  useConsoleLanguageSync();
  const { state, signOut } = useConsoleSession();
  const route = useRoute();
  const [signOutFailed, setSignOutFailed] = useState(false);

  useEffect(() => {
    if (state.status === "signed-out" && route.name !== "sign-in") {
      navigate("/platform/sign-in", true);
    } else if (state.status === "signed-in" && (route.name === "sign-in" || window.location.pathname === "/")) {
      navigate("/platform/approvals", true);
    }
  }, [state.status, route.name]);

  useEffect(() => {
    document.title = t("console.shell.documentTitle", { page: t(PAGE_TITLE_KEYS[route.name]) });
  }, [route.name, t, language]);

  const signedIn = state.status === "signed-in" ? state : null;
  return (
    <div className="min-h-screen bg-page text-body">
      <a href="#main-content" className="sr-only focus:not-sr-only focus:absolute focus:left-2 focus:top-2 focus:z-50 focus:rounded-control focus:bg-surface focus:px-3 focus:py-2">
        {t("console.shell.skipToContent")}
      </a>
      <header>
        <div className="bg-primary text-primary-foreground">
          <div className="mx-auto flex w-full max-w-7xl flex-wrap items-center gap-x-4 gap-y-2 px-4 py-2">
            <a href="/platform/approvals" onClick={(event) => { event.preventDefault(); navigate(signedIn ? "/platform/approvals" : "/platform/sign-in"); }} className="flex min-h-11 items-center gap-3 rounded-control">
              <span aria-hidden="true" className="flex h-9 w-9 items-center justify-center rounded-control bg-primary-foreground font-bold text-primary">
                {t("console.shell.logoInitials")}
              </span>
              <span className="text-lg font-semibold">{t("console.shell.productName")}</span>
            </a>
            {signedIn ? (
              <nav aria-label={t("console.shell.navigation")} className="flex flex-wrap items-center">
                {[
                  { href: "/platform/organizations", label: t("console.shell.nav.organizations"), current: route.name === "organizations" || route.name === "organization" },
                  { href: "/platform/onboarding", label: t("console.shell.nav.onboarding"), current: route.name === "onboarding" || route.name === "onboarding-new" || route.name === "onboarding-detail" },
                  { href: "/platform/recovery", label: t("console.shell.nav.recovery"), current: route.name === "recovery" || route.name === "recovery-new" || route.name === "recovery-detail" },
                  { href: "/platform/offboarding", label: t("console.shell.nav.offboarding"), current: route.name === "offboarding" || route.name === "offboarding-detail" },
                  { href: "/platform/approvals", label: t("console.shell.nav.approvals"), current: route.name === "approvals" || route.name === "review" },
                ].map((link) => (
                  <a
                    key={link.href}
                    href={link.href}
                    aria-current={link.current ? "page" : undefined}
                    onClick={(event) => { event.preventDefault(); navigate(link.href); }}
                    className={navLinkClass}
                  >
                    {link.label}
                  </a>
                ))}
              </nav>
            ) : null}
            <div className="ml-auto flex flex-wrap items-center gap-3">
              <LanguageSwitcher />
              {signedIn ? (
                <>
                  <div className="min-w-0 text-right text-help" data-testid="operator-session">
                    <p className="break-words text-control font-medium">{signedIn.session.displayName}</p>
                    <p>
                      {t("console.shell.sessionExpiry", { idle: formatTime(new Date(signedIn.idleDeadline).toISOString()), absolute: formatTime(signedIn.session.absoluteExpiresOn) })}
                    </p>
                  </div>
                  <Button
                    variant="secondary"
                    size="sm"
                    onClick={() => {
                      setSignOutFailed(false);
                      void signOut().catch(() => setSignOutFailed(true));
                    }}
                  >
                    {t("console.shell.signOut")}
                  </Button>
                </>
              ) : null}
            </div>
          </div>
        </div>
        <div role="note" className="border-b border-[#92400e] bg-[#fffbeb] text-[#78350f]">
          <p className="mx-auto w-full max-w-7xl px-4 py-1.5 text-help font-medium">{t("console.shell.developmentBanner")}</p>
        </div>
      </header>
      <main id="main-content" tabIndex={-1} className="mx-auto w-full max-w-7xl px-4 py-6">
        {signOutFailed ? (
          <p role="alert" className="mb-4 rounded-control border-l-4 border-[#991b1b] bg-[#fef2f2] px-4 py-3 text-sm text-[#7f1d1d]">
            {t("console.shell.signOutFailed")}
          </p>
        ) : null}
        {state.status === "loading" ? <LoadingBlock label={t("console.shell.checkingSession")} /> : null}
        {state.status === "signed-out" ? <SignInPage notice={state.notice} /> : null}
        {signedIn && (route.name === "approvals" || route.name === "sign-in") ? <ApprovalsPage /> : null}
        {signedIn && route.name === "review" ? <ReviewPage key={route.requestId} organizationId={route.organizationId} requestId={route.requestId} /> : null}
        {signedIn && route.name === "organizations" ? <OrganizationsPage /> : null}
        {signedIn && route.name === "organization" ? <OrganizationDetailPage key={route.organizationId} organizationId={route.organizationId} /> : null}
        {signedIn && route.name === "onboarding" ? <OnboardingQueuePage /> : null}
        {signedIn && route.name === "onboarding-new" ? <OnboardingNewPage /> : null}
        {signedIn && route.name === "onboarding-detail" ? <OnboardingDetailPage key={route.requestId} requestId={route.requestId} /> : null}
        {signedIn && route.name === "recovery" ? <RecoveryQueuePage /> : null}
        {signedIn && route.name === "recovery-new" ? <RecoveryNewPage /> : null}
        {signedIn && route.name === "recovery-detail" ? <RecoveryDetailPage key={route.caseId} caseId={route.caseId} /> : null}
        {signedIn && route.name === "offboarding" ? <OffboardingQueuePage /> : null}
        {signedIn && route.name === "offboarding-detail" ? <OffboardingDetailPage key={route.caseId} caseId={route.caseId} /> : null}
        {signedIn && route.name === "not-found" ? (
          <div className="flex flex-col items-start gap-3">
            <h1 className="text-2xl font-semibold">{t("console.shell.notFound.heading")}</h1>
            <Button onClick={() => navigate("/platform/approvals")}>{t("console.shell.notFound.action")}</Button>
          </div>
        ) : null}
      </main>
    </div>
  );
}
