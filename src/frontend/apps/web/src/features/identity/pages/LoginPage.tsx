import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { Button, Card, LoadingBlock, PageHeader, StatusMessage } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { Navigate, useNavigate } from "@tanstack/react-router";
import { useState } from "react";
import { ErrorPanel, PublicHelpLink } from "../../support";
import { roleLabel } from "../components/MemberTable";
import { useText } from "../i18n";

/**
 * PG-001 sign-in. Production uses the Entra ID BFF flow (ADR-PB-008); this build fails closed for Entra and offers
 * the seeded development personas only when the server reports the test identity provider (Development/Testing).
 */
export function LoginPage() {
  const text = useText();
  const session = useSession();
  const api = useApi();
  const navigate = useNavigate();
  const [busyPersona, setBusyPersona] = useState<string | null>(null);
  const [error, setError] = useState<unknown>(null);
  const developmentAvailable = session.identityProviderKind === "TestIdentityProvider";
  const personas = useQuery({ queryKey: ["session", "personas"], queryFn: () => api.session.personas().then((r) => r.result), enabled: developmentAvailable });

  if (session.status === "authenticated") {
    return <Navigate to="/app/dashboard" />;
  }

  return (
    <div className="mx-auto max-w-2xl">
      <PageHeader title={text("identity.login.title")} lead={text("identity.login.lead")} />
      {!developmentAvailable ? (
        <StatusMessage tone="warning" title={text("identity.login.notConfiguredTitle")}>
          {text("identity.login.notConfiguredBody")}
        </StatusMessage>
      ) : (
        <Card title={text("identity.login.developmentTitle")}>
          <StatusMessage tone="info" title={text("identity.login.developmentOnlyTitle")}>
            {text("identity.login.developmentOnlyBody")}
          </StatusMessage>
          {personas.isPending ? <LoadingBlock label={text("identity.login.loadingPersonas")} /> : null}
          {personas.isError ? <ErrorPanel error={personas.error} onRetry={() => void personas.refetch()} /> : null}
          {error ? <ErrorPanel error={error} /> : null}
          <ul className="flex flex-col gap-2">
            {(personas.data ?? []).map((persona) => (
              <li key={persona.personaKey} className="flex flex-wrap items-center justify-between gap-2 rounded-control border border-line p-3">
                <div>
                  <p className="font-medium">{persona.displayName}</p>
                  <p className="text-sm text-muted">
                    {persona.organizationDisplayName} · {persona.organizationRoles.map((role) => roleLabel(role, "full")).join(", ") || text("identity.login.member")}
                  </p>
                </div>
                <Button
                  busy={busyPersona === persona.personaKey}
                  disabled={busyPersona !== null}
                  aria-label={text("identity.login.signInAsLabel", { name: persona.displayName, personaKey: persona.personaKey })}
                  onClick={() => {
                    setBusyPersona(persona.personaKey);
                    setError(null);
                    session
                      .loginWithPersona(persona.personaKey)
                      .then(() => navigate({ to: "/app/dashboard" }))
                      .catch((failure: unknown) => setError(failure))
                      .finally(() => setBusyPersona(null));
                  }}
                >
                  {text("identity.login.signInAs", { name: persona.displayName.split(" ")[0] ?? persona.displayName })}
                </Button>
              </li>
            ))}
          </ul>
        </Card>
      )}
      <PublicHelpLink />
    </div>
  );
}
