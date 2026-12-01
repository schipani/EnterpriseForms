import { presentError, useApi, useSession } from "@enterpriseforms/app-runtime";
import { Card, LoadingBlock, StatusMessage } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { UserLayout } from "../../user-preferences";
import { ProfileForm } from "../components/ProfileForm";
import { useText } from "../i18n";

/**
 * My profile: the signed-in person edits their own display name, preferred name and job title. The name changes everywhere in the
 * application (header, people lists, pickers) once saved. Identity, roles and membership are shown read-only.
 */
export function MyProfilePage() {
  const text = useText();
  const api = useApi();
  const session = useSession();
  const queryClient = useQueryClient();
  const [saved, setSaved] = useState(false);
  const profile = useQuery({ queryKey: ["profile", "me"], queryFn: ({ signal }) => api.profile.mine(signal).then((r) => r.result), gcTime: 0 });
  const save = useMutation({
    mutationFn: (request: Parameters<typeof api.profile.updateMine>[0]) => api.profile.updateMine(request).then((r) => r.result),
    onSuccess: async () => {
      setSaved(true);
      await queryClient.invalidateQueries({ queryKey: ["profile"] });
      await queryClient.invalidateQueries({ queryKey: ["organization"] });
      await queryClient.invalidateQueries({ queryKey: ["users"] });
      await session.refresh();
    },
  });
  const conflict = save.isError && presentError(save.error).code === "PROFILE_REVISION_CONFLICT";
  return (
    <UserLayout title={text("identity.profile.myTitle")} lead={text("identity.profile.myLead")}>
      <Card>
        {profile.isPending ? <LoadingBlock label={text("identity.profile.loadingMine")} /> : null}
        {profile.isError ? <ErrorPanel error={profile.error} onRetry={() => void profile.refetch()} /> : null}
        {saved ? <StatusMessage tone="success" title={text("identity.profile.saved")} /> : null}
        {profile.data ? (
          <ProfileForm
            key={`${profile.data.userId}-${profile.data.profileRevision}`}
            profile={profile.data}
            busy={save.isPending}
            onSubmit={(request) => {
              setSaved(false);
              save.mutate(request);
            }}
            error={
              conflict ? (
                <StatusMessage tone="warning" title={text("identity.profile.myConflictTitle")}>
                  {text("identity.profile.myConflictBody")}
                </StatusMessage>
              ) : save.isError ? (
                <ErrorPanel error={save.error} />
              ) : null
            }
          />
        ) : null}
      </Card>
    </UserLayout>
  );
}
