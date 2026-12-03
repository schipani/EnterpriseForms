import { Button, Card, LoadingBlock, Select, StatusMessage, TextArea, TextInput } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { useEffect, useRef, useState } from "react";
import { consoleApi, ConsoleApiError, type OnboardingCreateResponse, type OnboardingOwnerInput } from "../api/client";
import { consoleFailure, describeError } from "../app/errors";
import { EnglishText, ErrorText, LocalizedTextView } from "../app/ErrorText";
import { codedList, formatNumber, verificationMethodOptions, type CodedTextItem } from "../app/format";
import { navigate, onboardingPath } from "../app/router";
import { useConsoleSession } from "../app/session";
import { useText } from "../i18n";
import { ErrorStatus } from "./DecisionParts";
import { defaultsComplete, emptyDefaults, OnboardingDefaultsCard, toDefaultsInput, type DefaultsState } from "./OnboardingDefaultsCard";

export const MIN_OWNERS = 2;
export const MAX_OWNERS = 10;
export const RECOMMENDED_OWNERS = 3;
const NAME_MIN = 2;
const NAME_MAX = 200;
export const REFERENCE_MIN = 3;
export const REFERENCE_MAX = 100;
const JUSTIFICATION_MIN = 10;
const JUSTIFICATION_MAX = 500;

interface OwnerRow extends OnboardingOwnerInput {
  rowKey: number;
}

const blankOwner = (rowKey: number, issuerUri: string): OwnerRow => ({ rowKey, issuerUri, subjectIdentifier: "", displayNameHint: "", verificationMethod: "", verificationReference: "" });
const newKey = () => `onb-${crypto.randomUUID()}`;

/** Whether a trimmed value is outside `min..max` characters. */
export const outOfRange = (value: string, min: number, max: number): boolean => {
  const length = value.trim().length;
  return length < min || length > max;
};

/**
 * The outcome of a dry-run check: the eligible result with the Authority's warnings (coded `warningItems` from the catalog; an
 * unknown code falls back to the Authority's English warning, marked), or the refusal by its code (catalog message; the Authority's
 * English detail only as a labelled technical fallback).
 */
export function CheckOutcome({
  check,
  passedNoWarnings,
}: {
  check: { eligible: boolean; refusalCode: string | null; refusalDetail: string | null; warnings: string[]; warningItems?: CodedTextItem[] | null; correlationId?: string | null };
  passedNoWarnings: string;
}) {
  const t = useText();
  if (check.eligible) {
    const warnings = codedList("warning", check.warningItems, check.warnings);
    return (
      <StatusMessage tone={warnings.length > 0 ? "warning" : "success"} title={t("console.common.checkPassed")}>
        {warnings.length > 0 ? (
          <>
            <span className="block">{warnings.some((w) => w.english) ? t("console.common.checkWarnings") : t("console.common.checkWarningsCoded")}</span>
            <ul className="list-disc pl-5">
              {warnings.map((w, index) => (
                <li key={`${index}-${w.text}`}>
                  <LocalizedTextView value={w} />
                </li>
              ))}
            </ul>
          </>
        ) : (
          passedNoWarnings
        )}
      </StatusMessage>
    );
  }
  const refusal = describeError(new ConsoleApiError(409, check.refusalCode ?? "", check.refusalDetail ?? "", false));
  return (
    <StatusMessage tone={refusal.tone} title={refusal.title}>
      <ErrorText error={refusal} />
      {check.refusalDetail && !refusal.englishDetail ? (
        <details className="mt-1 text-help">
          <summary className="cursor-pointer">{t("console.common.technicalDetailsEnglish")}</summary>
          <EnglishText block>{check.refusalDetail}</EnglishText>
        </details>
      ) : null}
    </StatusMessage>
  );
}

/** PG-073 New organization: the operator proposes an organization and its initial owners; creating only files the request for two-operator approval. */
export function OnboardingNewPage() {
  const t = useText();
  const { touch, handleError } = useConsoleSession();
  const issuers = useQuery({ queryKey: ["onboarding-issuers"], queryFn: () => consoleApi.onboardingQueue({ q: "", status: "all", limit: 1 }), staleTime: 60_000 });
  const issuerList = issuers.data?.approvedIdentityIssuers ?? [];
  const nextRow = useRef(RECOMMENDED_OWNERS);
  const [name, setName] = useState("");
  const [owners, setOwners] = useState<OwnerRow[]>(() => Array.from({ length: RECOMMENDED_OWNERS }, (_, i) => blankOwner(i, "")));
  const [defaults, setDefaults] = useState<DefaultsState>(emptyDefaults);
  const [justification, setJustification] = useState("");
  const [showErrors, setShowErrors] = useState(false);
  const [busy, setBusy] = useState<"check" | "create" | null>(null);
  const [check, setCheck] = useState<OnboardingCreateResponse | null>(null);
  const [failure, setFailure] = useState<unknown>(null);
  // One idempotency key per form content: a retry of the same submission replays, an edited form gets a fresh key.
  const keyRef = useRef(newKey());
  const headingRef = useRef<HTMLHeadingElement>(null);

  useEffect(() => headingRef.current?.focus(), []);
  useEffect(() => {
    if (issuers.isSuccess) {
      touch();
    }
  }, [issuers.isSuccess, issuers.dataUpdatedAt, touch]);
  useEffect(() => {
    if (issuers.isError) {
      handleError(issuers.error);
    }
  }, [issuers.isError, issuers.error, handleError]);
  // A single approved issuer is the obvious default for every row that has none yet.
  useEffect(() => {
    if (issuerList.length === 1) {
      setOwners((rows) => rows.map((r) => (r.issuerUri ? r : { ...r, issuerUri: issuerList[0]! })));
    }
  }, [issuerList.length, issuerList]);

  const changed = () => {
    keyRef.current = newKey();
    setCheck(null);
    setFailure(null);
  };
  const updateOwner = (rowKey: number, patch: Partial<OnboardingOwnerInput>) => {
    changed();
    setOwners((rows) => rows.map((r) => (r.rowKey === rowKey ? { ...r, ...patch } : r)));
  };

  const range = (min: number, max: number) => t("console.common.lengthRange", { min: formatNumber(min), max: formatNumber(max) });
  const lengthError = (value: string, min: number, max: number): string | undefined => (outOfRange(value, min, max) ? range(min, max) : undefined);
  const unavailable = !issuers.isLoading && !issuers.isError && issuerList.length === 0;
  const nameError = lengthError(name, NAME_MIN, NAME_MAX);
  const justificationError = lengthError(justification, JUSTIFICATION_MIN, JUSTIFICATION_MAX);
  const ownerErrors = owners.map((o) => ({
    issuer: o.issuerUri ? undefined : t("console.owner.error.issuer"),
    subject: o.subjectIdentifier.trim() ? (o.subjectIdentifier.includes("@") ? t("console.owner.error.subjectEmail") : undefined) : t("console.owner.error.subject"),
    display: o.displayNameHint.trim() ? undefined : t("console.owner.error.displayName"),
    method: o.verificationMethod ? undefined : t("console.owner.error.method"),
    reference: lengthError(o.verificationReference, REFERENCE_MIN, REFERENCE_MAX),
  }));
  const valid = !nameError && !justificationError && defaultsComplete(defaults) && owners.length >= MIN_OWNERS && owners.every((_, i) => Object.values(ownerErrors[i]!).every((e) => !e));

  const send = async (dryRun: boolean) => {
    setShowErrors(true);
    setFailure(null);
    if (!valid || unavailable) {
      return;
    }
    setBusy(dryRun ? "check" : "create");
    try {
      const response = await consoleApi.createOnboarding({
        idempotencyKey: keyRef.current,
        organizationDisplayName: name.trim(),
        initialOwners: owners.map((o) => ({
          issuerUri: o.issuerUri,
          verificationMethod: o.verificationMethod,
          subjectIdentifier: o.subjectIdentifier.trim(),
          displayNameHint: o.displayNameHint.trim(),
          verificationReference: o.verificationReference.trim(),
        })),
        justification: justification.trim(),
        dryRun,
        defaults: toDefaultsInput(defaults),
      });
      touch();
      if (dryRun) {
        setCheck(response);
      } else if (response.request) {
        navigate(onboardingPath(response.request.requestId));
      } else {
        setFailure(consoleFailure("CONSOLE_REQUEST_NOT_CONFIRMED"));
      }
    } catch (error) {
      if (!handleError(error)) {
        setFailure(error);
      }
    } finally {
      setBusy(null);
    }
  };

  const ownerWarning = owners.length < RECOMMENDED_OWNERS;
  const methods = verificationMethodOptions();
  return (
    <div className="flex flex-col gap-4">
      <div>
        <Button variant="ghost" size="sm" onClick={() => navigate("/platform/onboarding")}>
          {t("console.onboarding.back")}
        </Button>
        <h1 ref={headingRef} tabIndex={-1} className="mt-1 text-2xl font-semibold">
          {t("console.onboarding.newOrganization")}
        </h1>
        <p className="mt-1 text-sm text-muted">{t("console.onboardingNew.intro")}</p>
      </div>
      {issuers.isLoading ? <LoadingBlock label={t("console.onboardingNew.checkingAvailability")} /> : null}
      {issuers.isError ? <ErrorStatus error={issuers.error} /> : null}
      {unavailable ? (
        <StatusMessage tone="warning" title={t("console.onboardingNew.unavailableTitle")}>
          {t("console.onboardingNew.unavailableMessage")}
        </StatusMessage>
      ) : null}
      <form
        noValidate
        className="flex flex-col gap-4"
        onSubmit={(event) => {
          event.preventDefault();
          void send(false);
        }}
      >
        <Card title={t("console.common.organization")}>
          <TextInput
            label={t("console.common.organizationName")}
            required
            value={name}
            maxLength={NAME_MAX + 50}
            onChange={(event) => {
              changed();
              setName(event.target.value);
            }}
            error={showErrors || name.length > 0 ? nameError : undefined}
            helpText={t("console.common.charactersRange", { min: formatNumber(NAME_MIN), max: formatNumber(NAME_MAX) })}
            disabled={unavailable}
            autoComplete="off"
          />
        </Card>
        <OnboardingDefaultsCard
          value={defaults}
          onChange={(next) => {
            changed();
            setDefaults(next);
          }}
          showErrors={showErrors}
          disabled={unavailable}
        />
        <Card title={t("console.onboardingNew.initialOwners")}>
          <p className="text-sm text-muted">{t("console.onboardingNew.ownersIntro", { min: formatNumber(MIN_OWNERS), max: formatNumber(MAX_OWNERS) })}</p>
          {ownerWarning ? (
            <StatusMessage tone="warning" title={t("console.onboardingNew.fewerThanRecommended", { recommended: formatNumber(RECOMMENDED_OWNERS) })}>
              {t("console.onboardingNew.recommendation")}
            </StatusMessage>
          ) : null}
          <ol className="flex list-none flex-col gap-4 p-0">
            {owners.map((owner, index) => {
              const errors = ownerErrors[index]!;
              const n = formatNumber(index + 1);
              return (
                <li key={owner.rowKey}>
                  <fieldset className="flex flex-col gap-3 rounded-control border border-line p-4">
                    <legend className="px-1 text-sm font-semibold">{t("console.onboardingNew.ownerLegend", { n })}</legend>
                    <div className="grid gap-3 sm:grid-cols-2">
                      <Select
                        label={t("console.onboardingNew.ownerIssuer", { n })}
                        required
                        value={owner.issuerUri || undefined}
                        onValueChange={(value) => updateOwner(owner.rowKey, { issuerUri: value })}
                        options={issuerList.map((i) => ({ value: i, label: i }))}
                        error={showErrors ? errors.issuer : undefined}
                        disabled={unavailable}
                      />
                      <TextInput
                        label={t("console.onboardingNew.ownerSubject", { n })}
                        required
                        value={owner.subjectIdentifier}
                        onChange={(event) => updateOwner(owner.rowKey, { subjectIdentifier: event.target.value })}
                        error={showErrors || owner.subjectIdentifier.includes("@") ? errors.subject : undefined}
                        helpText={t("console.owner.subjectHelp")}
                        disabled={unavailable}
                        autoComplete="off"
                      />
                      <TextInput
                        label={t("console.onboardingNew.ownerDisplayName", { n })}
                        required
                        value={owner.displayNameHint}
                        maxLength={200}
                        onChange={(event) => updateOwner(owner.rowKey, { displayNameHint: event.target.value })}
                        error={showErrors ? errors.display : undefined}
                        disabled={unavailable}
                        autoComplete="off"
                      />
                      <Select
                        label={t("console.onboardingNew.ownerMethod", { n })}
                        required
                        value={owner.verificationMethod || undefined}
                        onValueChange={(value) => updateOwner(owner.rowKey, { verificationMethod: value })}
                        options={methods}
                        error={showErrors ? errors.method : undefined}
                        disabled={unavailable}
                      />
                      <TextInput
                        label={t("console.onboardingNew.ownerReference", { n })}
                        required
                        value={owner.verificationReference}
                        maxLength={REFERENCE_MAX + 50}
                        onChange={(event) => updateOwner(owner.rowKey, { verificationReference: event.target.value })}
                        error={showErrors || owner.verificationReference.length > 0 ? errors.reference : undefined}
                        helpText={t("console.owner.referenceHelp", { min: formatNumber(REFERENCE_MIN), max: formatNumber(REFERENCE_MAX) })}
                        disabled={unavailable}
                        autoComplete="off"
                        className="sm:col-span-2"
                      />
                    </div>
                    {owners.length > MIN_OWNERS ? (
                      <Button
                        type="button"
                        variant="ghost"
                        size="sm"
                        className="self-start"
                        onClick={() => {
                          changed();
                          setOwners((rows) => rows.filter((r) => r.rowKey !== owner.rowKey));
                        }}
                      >
                        {t("console.onboardingNew.removeOwner", { n })}
                      </Button>
                    ) : null}
                  </fieldset>
                </li>
              );
            })}
          </ol>
          <Button
            type="button"
            variant="secondary"
            size="sm"
            className="self-start"
            disabled={owners.length >= MAX_OWNERS || unavailable}
            onClick={() => {
              changed();
              setOwners((rows) => [...rows, blankOwner(nextRow.current++, issuerList.length === 1 ? issuerList[0]! : "")]);
            }}
          >
            {t("console.onboardingNew.addOwner")}
          </Button>
        </Card>
        <Card title={t("console.common.justification")}>
          <TextArea
            label={t("console.common.yourJustification")}
            required
            rows={3}
            value={justification}
            maxLength={JUSTIFICATION_MAX + 100}
            onChange={(event) => {
              changed();
              setJustification(event.target.value);
            }}
            error={showErrors || justification.length > 0 ? justificationError : undefined}
            helpText={t("console.onboardingNew.justificationHelp", { length: formatNumber(justification.trim().length), max: formatNumber(JUSTIFICATION_MAX) })}
            disabled={unavailable}
          />
        </Card>
        <div aria-live="polite" className="flex flex-col gap-3">
          {check ? <CheckOutcome check={check} passedNoWarnings={t("console.onboardingNew.canBeCreated")} /> : null}
          {failure ? (
            <StatusMessage tone={describeError(failure).tone} title={describeError(failure).title}>
              <ErrorText error={describeError(failure)} />
            </StatusMessage>
          ) : null}
          {showErrors && !valid && !unavailable ? (
            <StatusMessage tone="danger" title={t("console.common.fixFields.title")}>
              {t("console.common.fixFields.message")}
            </StatusMessage>
          ) : null}
        </div>
        <div className="flex flex-wrap gap-2">
          <Button type="button" variant="secondary" busy={busy === "check"} disabled={unavailable || busy !== null} onClick={() => void send(true)}>
            {t("console.onboardingNew.check")}
          </Button>
          <Button type="submit" variant="primary" busy={busy === "create"} disabled={unavailable || busy !== null}>
            {t("console.onboardingNew.createRequest")}
          </Button>
        </div>
        <Card title={t("console.common.whatHappensNext")}>
          <p className="text-sm">{t("console.onboardingNew.whatNext")}</p>
        </Card>
      </form>
    </div>
  );
}
