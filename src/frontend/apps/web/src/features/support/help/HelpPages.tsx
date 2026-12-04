import { PRODUCT_RELEASE, useSession } from "@enterpriseforms/app-runtime";
import { useRenderedLanguage } from "@enterpriseforms/i18n";
import { Button, Card, StatusMessage, buttonClass } from "@enterpriseforms/ui";
import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { useText } from "../i18n";
import { HelpCentre } from "./HelpCentre";
import { buildSupportReport, diagnosticsId } from "./supportReport";

/** The signed-in Help Centre (PG-011): the articles plus the application-support sections. */
export function HelpPage() {
  return <HelpCentre basePath="/app/help" extra={<SupportSections />} />;
}

/** The public Help Centre, reachable before sign-in. It serves the same static articles and reads no organization data. */
export function PublicHelpPage() {
  const t = useText();
  const session = useSession();
  return (
    <HelpCentre
      basePath="/help"
      notice={
        <div className="mb-4">
          <StatusMessage tone="info" title={t("support.help.publicNote")} announce={false} />
          {session.status === "authenticated" ? null : (
            <p className="mt-2">
              <Link to="/login" className="underline underline-offset-4">
                {t("support.help.signInLink")}
              </Link>
            </p>
          )}
        </div>
      }
    />
  );
}

/** One link for the sign-in page. */
export function PublicHelpLink() {
  const t = useText();
  return (
    <p className="mt-4">
      <Link to="/help" className="underline underline-offset-4">
        {t("support.help.loginLink")}
      </Link>
    </p>
  );
}

function SupportSections() {
  const t = useText();
  const language = useRenderedLanguage();
  const [report, setReport] = useState<string | null>(null);
  const [copy, setCopy] = useState<"idle" | "copied" | "failed">("idle");
  const keyRows: Array<[string, string]> = [
    [t("support.help.keys.tab"), t("support.help.keys.tabAction")],
    [t("support.help.keys.activate"), t("support.help.keys.activateAction")],
    [t("support.help.keys.escape"), t("support.help.keys.escapeAction")],
    [t("support.help.keys.arrows"), t("support.help.keys.arrowsAction")],
    [t("support.help.keys.undo"), t("support.help.keys.undoAction")],
  ];
  const prepare = () => {
    setCopy("idle");
    setReport(
      buildSupportReport(
        { release: PRODUCT_RELEASE, userAgent: typeof navigator === "undefined" ? "" : navigator.userAgent, language, diagnosticsId: diagnosticsId(), generatedAt: new Date().toISOString() },
        { release: t("support.help.report.release"), browser: t("support.help.report.browser"), language: t("support.help.report.language"), diagnostics: t("support.help.report.diagnostics"), generated: t("support.help.report.generated"), separator: t("support.help.report.separator") },
      ),
    );
  };
  const copyReport = () => {
    const done = (state: "copied" | "failed") => setCopy(state);
    if (report === null || typeof navigator === "undefined" || !navigator.clipboard) {
      done("failed");
      return;
    }
    navigator.clipboard.writeText(report).then(() => done("copied"), () => done("failed"));
  };
  return (
    <div className="grid gap-4 md:grid-cols-2">
      <Card title={t("support.help.nav.title")}>
        <p>{t("support.help.nav.body")}</p>
      </Card>
      <Card title={t("support.help.keys.title")}>
        <table className="w-full text-left text-sm">
          <caption className="sr-only">{t("support.help.keys.caption")}</caption>
          <thead>
            <tr>
              <th scope="col" className="py-1 pr-3">
                {t("support.help.keys.key")}
              </th>
              <th scope="col" className="py-1">
                {t("support.help.keys.action")}
              </th>
            </tr>
          </thead>
          <tbody>
            {keyRows.map(([keys, action]) => (
              <tr key={keys} className="border-t border-line">
                <th scope="row" className="py-1 pr-3 font-medium">
                  {keys}
                </th>
                <td className="py-1">{action}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </Card>
      <Card title={t("support.help.display.title")}>
        <p>{t("support.help.display.body")}</p>
        <div>
          <Link to="/app/user/regional" className={buttonClass("secondary", "sm")}>
            {t("support.help.display.link")}
          </Link>
        </div>
      </Card>
      <Card title={t("support.help.uploads.title")}>
        <p>{t("support.help.uploads.body")}</p>
      </Card>
      <Card title={t("support.help.contact.title")}>
        <p>{t("support.help.contact.body")}</p>
      </Card>
      <Card title={t("support.help.report.title")}>
        <p>{t("support.help.report.body")}</p>
        <p className="text-sm">
          <strong>{t("support.help.diagnostics.title")}</strong> <code>{diagnosticsId()}</code>
          <br />
          <span className="text-muted">{t("support.help.diagnostics.body")}</span>
        </p>
        <div>
          <Button variant="secondary" onClick={prepare}>
            {t("support.help.report.prepare")}
          </Button>
        </div>
        {report !== null ? (
          <>
            <label className="flex flex-col gap-1 text-sm font-medium">
              {t("support.help.report.label")}
              <textarea readOnly rows={7} value={report} className="w-full rounded-control border border-line bg-surface p-2 font-mono text-sm font-normal" />
            </label>
            <div className="flex flex-wrap items-center gap-3">
              <Button onClick={copyReport}>{t("support.help.report.copy")}</Button>
              <span role="status" className="text-sm">
                {copy === "copied" ? t("support.help.report.copied") : copy === "failed" ? t("support.help.report.copyFailed") : ""}
              </span>
            </div>
          </>
        ) : null}
      </Card>
    </div>
  );
}
