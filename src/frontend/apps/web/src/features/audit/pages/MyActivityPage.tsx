import { useApi } from "@enterpriseforms/app-runtime";
import { Button, Card, LoadingBlock, PageHeader } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { ErrorPanel } from "../../support";
import { ActivityTimeline } from "../components/ActivityTimeline";
import { useText } from "../i18n";

export function MyActivityPage() {
  const api = useApi();
  const t = useText();
  const activity = useQuery({ queryKey: ["audit", "mine"], queryFn: () => api.audit.mine(50).then((r) => r.result) });
  return (
    <>
      <PageHeader
        title={t("audit.activity.mineTitle")}
        lead={t("audit.activity.mineLead")}
        actions={
          <Button variant="secondary" busy={activity.isFetching} onClick={() => void activity.refetch()}>
            {t("audit.common.refresh")}
          </Button>
        }
      />
      <Card>
        {activity.isPending ? <LoadingBlock label={t("audit.activity.loading")} /> : activity.isError ? <ErrorPanel error={activity.error} onRetry={() => void activity.refetch()} /> : <ActivityTimeline events={activity.data} />}
      </Card>
    </>
  );
}
