import { Badge, Button, Card, LoadingBlock, StatusMessage, TextArea } from "@enterpriseforms/ui";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { consoleApi, type LanguageEntitlementView } from "../api/client";
import { formatNumber } from "../app/format";
import { forcedLanguages, normalizeSelection, sameSelection } from "../app/languageEntitlement";
import { useConsoleSession } from "../app/session";
import { useText } from "../i18n";
import { ErrorStatus } from "./DecisionParts";
import { LanguageChecklist, languageName, type LanguageChoice } from "./LanguageChecklist";

const JUSTIFICATION_MIN = 1;
const JUSTIFICATION_MAX = 500;

/**
 * BL-LANG-01 (PG-072 details): the languages the platform permits for one organization. Shows the permitted set, the languages that
 * await the organization's own enablement, and — for any active operator — an editor with the shared checklist and a justification.
 * Newly permitted languages never become available by themselves; stored data is never changed. The Authority audits each view and
 * change and refuses a stale revision (reload) or an invalid set (its code is shown localized).
 */
export function OrganizationLanguagesCard({ organizationId }: { organizationId: string }) {
  const t = useText();
  const queryClient = useQueryClient();
  const { touch, handleError } = useConsoleSession();
  const key = ["organization-language-entitlement", organizationId];
  const entitlement = useQuery({
    queryKey: key,
    queryFn: () => consoleApi.languageEntitlement(organizationId),
    staleTime: Infinity,
    gcTime: 0,
  });
  const reference = useQuery({
    queryKey: ["onboarding-defaults-reference"],
    queryFn: () => consoleApi.onboardingDefaultsReference(),
    staleTime: 300_000,
  });
  const [editing, setEditing] = useState(false);
  const [selected, setSelected] = useState<string[]>([]);
  const [justification, setJustification] = useState("");
  const [showErrors, setShowErrors] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<unknown>(null);
  const [saved, setSaved] = useState(false);

  useEffect(() => {
    if (entitlement.isSuccess) {
      touch();
    }
  }, [entitlement.isSuccess, entitlement.dataUpdatedAt, touch]);
  useEffect(() => {
    if (entitlement.isError) {
      handleError(entitlement.error);
    }
  }, [entitlement.isError, entitlement.error, handleError]);

  const view = entitlement.data;
  const choices: LanguageChoice[] = (view?.supportedLanguageCodes ?? []).map(
    (code) =>
      reference.data?.languages.find((l) => l.languageCode === code) ?? {
        languageCode: code,
        nativeName: code,
        name: { english: code, french: code },
      },
  );
  const order = choices.map((c) => c.languageCode);
  const current = view ? (view.isRestricted ? view.permittedLanguageCodes : view.supportedLanguageCodes) : [];
  const forced = view ? forcedLanguages(view.defaultLanguageCode) : [];
  const draft = normalizeSelection(order, selected, forced);
  const changed = view !== undefined && !sameSelection(draft, normalizeSelection(order, current, forced));
  const trimmed = justification.trim().length;
  const justificationError =
    trimmed < JUSTIFICATION_MIN || trimmed > JUSTIFICATION_MAX
      ? t("console.common.lengthRange", {
          min: formatNumber(JUSTIFICATION_MIN),
          max: formatNumber(JUSTIFICATION_MAX),
        })
      : undefined;

  const startEditing = () => {
    if (!view) {
      return;
    }
    setSelected([...current]);
    setJustification("");
    setShowErrors(false);
    setFailure(null);
    setSaved(false);
    setEditing(true);
  };
  const stopEditing = () => {
    setEditing(false);
    setFailure(null);
    setShowErrors(false);
  };
  const reload = async () => {
    setFailure(null);
    setEditing(false);
    await entitlement.refetch();
  };
  const save = async () => {
    if (!view) {
      return;
    }
    setShowErrors(true);
    setFailure(null);
    if (justificationError || !changed) {
      return;
    }
    setBusy(true);
    try {
      const next = await consoleApi.setLanguageEntitlement(organizationId, {
        permittedLanguageCodes: draft,
        expectedEntitlementRevision: Number(view.entitlementRevision),
        justification: justification.trim(),
      });
      queryClient.setQueryData<LanguageEntitlementView>(key, next);
      touch();
      setEditing(false);
      setSaved(true);
    } catch (error) {
      if (!handleError(error)) {
        setFailure(error);
      }
    } finally {
      setBusy(false);
    }
  };

  const awaiting = new Set(view?.awaitingEnablementLanguageCodes ?? []);
  return (
    <Card
      title={t("console.languages.title")}
      actions={
        view && !editing ? (
          <Button variant="secondary" size="sm" onClick={startEditing}>
            {t("console.languages.edit")}
          </Button>
        ) : undefined
      }
    >
      {entitlement.isLoading ? <LoadingBlock label={t("console.languages.loading")} /> : null}
      {entitlement.isError ? (
        <ErrorStatus
          error={entitlement.error}
          action={(errorView) =>
            errorView.retryable || errorView.reload ? (
              <Button variant="secondary" size="sm" onClick={() => void entitlement.refetch()}>
                {t("console.languages.reload")}
              </Button>
            ) : undefined
          }
        />
      ) : null}
      {saved && !editing ? (
        <StatusMessage tone="success" title={t("console.languages.saved.title")}>
          {t("console.languages.saved.message")}
        </StatusMessage>
      ) : null}
      {view && !editing ? (
        view.isRestricted ? (
          <>
            <p className="text-sm">
              {t("console.languages.summary", {
                count: formatNumber(view.permittedLanguageCodes.length),
                total: formatNumber(view.supportedLanguageCodes.length),
              })}
            </p>
            <ul aria-label={t("console.languages.permitted")} className="flex list-none flex-col gap-2 p-0">
              {view.permittedLanguageCodes.map((code) => {
                const name = languageName(choices, code);
                const nativeName = choices.find((c) => c.languageCode === code)?.nativeName;
                return (
                  <li key={code} className="flex flex-wrap items-center justify-between gap-2 rounded-control border border-line p-3">
                    <p className="min-w-0 break-words font-medium">
                      {name}
                      {nativeName && nativeName !== name ? <span className="ms-2 text-help font-normal text-muted">{nativeName}</span> : null}
                    </p>
                    <span className="flex flex-wrap gap-2">
                      {code === view.defaultLanguageCode ? <Badge tone="neutral">{t("console.languages.defaultLanguage")}</Badge> : null}
                      {awaiting.has(code) ? <Badge tone="warning">{t("console.languages.awaiting")}</Badge> : null}
                    </span>
                  </li>
                );
              })}
            </ul>
          </>
        ) : (
          <p className="text-sm">{t("console.languages.unrestricted")}</p>
        )
      ) : null}
      {view && editing ? (
        <form
          noValidate
          className="flex flex-col gap-4"
          onSubmit={(event) => {
            event.preventDefault();
            void save();
          }}
        >
          <LanguageChecklist choices={choices} selected={draft} defaultLanguageCode={view.defaultLanguageCode} onChange={setSelected} helpText={t("console.languages.editHelp")} disabled={busy} />
          <TextArea
            label={t("console.common.yourJustification")}
            required
            rows={3}
            value={justification}
            maxLength={JUSTIFICATION_MAX + 100}
            onChange={(event) => setJustification(event.target.value)}
            error={showErrors ? justificationError : undefined}
            helpText={t("console.languages.justificationHelp", {
              length: formatNumber(trimmed),
              max: formatNumber(JUSTIFICATION_MAX),
            })}
            disabled={busy}
          />
          <div aria-live="polite" className="flex flex-col gap-3">
            {failure ? (
              <ErrorStatus
                error={failure}
                action={(errorView) =>
                  errorView.reload ? (
                    <Button variant="secondary" size="sm" onClick={() => void reload()}>
                      {t("console.languages.reload")}
                    </Button>
                  ) : undefined
                }
              />
            ) : null}
            {!changed ? <p className="text-help text-muted">{t("console.languages.noChange")}</p> : null}
          </div>
          <div className="flex flex-wrap gap-2">
            <Button type="submit" variant="primary" busy={busy} disabled={busy || !changed}>
              {t("console.languages.save")}
            </Button>
            <Button type="button" variant="secondary" disabled={busy} onClick={stopEditing}>
              {t("console.common.cancel")}
            </Button>
          </div>
        </form>
      ) : null}
    </Card>
  );
}
