import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { Button, buttonClass, LoadingBlock, PageHeader, StatusMessage } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { Link, useParams } from "@tanstack/react-router";
import { RecordAccessPanel } from "../components/RecordAccessPanel";
import { ErrorPanel } from "../../support";
import { useText } from "../i18n";
import { FormName } from "../i18n/formName";

/**
 * PG-022: display the record's sharing data after the Authority has verified the current caller's access.
 */
export function RecordSharingPage() {
  const { formRecordId } = useParams({ from: "/app/records/$formRecordId/sharing" });
  const { status, session, bootstrap } = useSession();
  const t = useText();

  if (status !== "authenticated" || !session?.authenticated || !session.organizationId || !session.userId || !bootstrap) {
    return <StatusMessage tone="info" title={t("sharing.page.signIn")} />;
  }

  const scope = [session.organizationId, session.userId, session.expiresOn, bootstrap.authorizationRevision] as const;
  return <VerifiedRecordSharingPage key={JSON.stringify([formRecordId, ...scope])} formRecordId={formRecordId} scope={scope} />;
}

function VerifiedRecordSharingPage({ formRecordId, scope }: { formRecordId: string; scope: readonly (string | number | null)[] }) {
  const t = useText();
  const api = useApi();

  const projection = useQuery({
    queryKey: ["record-sharing", "projection", ...scope, formRecordId],
    queryFn: ({ signal }) => api.records.projection(formRecordId, signal).then((r) => r.result),
    refetchOnMount: "always",
  });

  if (projection.fetchStatus === "paused") {
    return <StatusMessage tone="info" title={t("sharing.page.waitingConnection")} />;
  }

  if (projection.fetchStatus === "fetching" || projection.isPending || (!projection.isFetchedAfterMount && !projection.isError)) {
    return <LoadingBlock label={t("sharing.page.verifying")} />;
  }

  if (projection.isError) {
    return (
      <>
        <PageHeader title={t("sharing.page.title")} lead={t("sharing.page.deniedLead")} />
        <ErrorPanel error={projection.error} onRetry={() => void projection.refetch()} />
      </>
    );
  }

  const data = projection.data;
  const backLink = (
    <Link to="/app/records/$formRecordId" params={{ formRecordId }} search={{ tab: "sharing" }} className={buttonClass()}>
      {t("sharing.common.backToRecord")}
    </Link>
  );
  if (!data.permissions.canManageAccess) {
    return (
      <>
        <PageHeader title={t("sharing.page.title")} actions={backLink} />
        <StatusMessage tone="info" title={t("sharing.page.cannotManageTitle")}>
          {t("sharing.page.cannotManageBody")}
        </StatusMessage>
      </>
    );
  }

  return (
    <>
      <PageHeader
        title={t("sharing.page.title")}
        lead={data.formDefinitionName ? <FormName name={data.formDefinitionName} sourceLanguage={data.formNameSourceLanguage} translations={data.formNameTranslations} /> : undefined}
        actions={
          <>
            {backLink}
            <Button variant="secondary" onClick={() => void projection.refetch()}>
              {t("sharing.page.refreshAccess")}
            </Button>
          </>
        }
      />
      <RecordAccessPanel formRecordId={formRecordId} projection={data} verifiedScope={scope} />
    </>
  );
}
