import { OperationError } from "@enterpriseforms/app-runtime";
import { Link } from "@tanstack/react-router";
import { useText } from "../i18n";
import { SLOT, interleave } from "../i18n/auditCodes";

/** Whether a failed audit request was refused because the organization's authorization gate is closed. */
export function isGateClosed(error: unknown): boolean {
  return error instanceof OperationError && error.errorCode === "AUTHORITY_GATE_CLOSED";
}

/**
 * C8 M4-4 (OD-5): a path from the audit explorer to the Security Home when audit is unavailable because the gate is closed, or when
 * the audit permission cannot be confirmed. It is a link only: the Security Home authorizes each of its sections itself, and this
 * grants nothing.
 */
export function SecurityHomeHint() {
  const t = useText();
  return (
    <p className="text-sm">
      {interleave(
        t("audit.securityHome.hint", { link: SLOT }),
        <Link to="/app/security" className="underline underline-offset-4">
          {t("audit.securityHome.link")}
        </Link>,
      )}
    </p>
  );
}
