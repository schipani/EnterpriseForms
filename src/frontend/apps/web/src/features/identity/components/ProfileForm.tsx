import type { UpdateUserProfileRequest, UserProfileResponse } from "@enterpriseforms/api-client";
import { Button, Checkbox, DescriptionList, TextInput } from "@enterpriseforms/ui";
import { useState, type ReactNode } from "react";
import { useText } from "../i18n";
import { providerName } from "./MemberTable";

export const DISPLAY_NAME_MAXIMUM = 200;
export const PREFERRED_NAME_MAXIMUM = 100;
export const JOB_TITLE_MAXIMUM = 100;

/** What the form would send, or null when nothing changed. Exported for tests. */
export function profileRequest(profile: UserProfileResponse, values: { displayName: string; preferredName: string; jobTitle: string; useIdentityName: boolean }): UpdateUserProfileRequest | null {
  const preferred = values.preferredName.trim() || null;
  const title = values.jobTitle.trim() || null;
  const reset = values.useIdentityName;
  const name = values.displayName.trim().replace(/\s+/g, " ");
  const nameChanged = reset ? profile.displayNameOverridden : name !== profile.displayName;
  if (!nameChanged && preferred === (profile.preferredName ?? null) && title === (profile.jobTitle ?? null)) {
    return null;
  }

  return { displayName: reset ? null : name, preferredName: preferred, jobTitle: title, expectedRevision: profile.profileRevision, resetDisplayName: reset };
}

/**
 * Non-security profile fields (display name, preferred name, job title) with the verified identity shown read-only. Used by the
 * People "Edit profile" dialog (owners) and the "My profile" page. Nothing here changes identity, membership or roles.
 */
export function ProfileForm({
  profile,
  busy,
  error,
  onSubmit,
  onCancel,
}: {
  profile: UserProfileResponse;
  busy: boolean;
  error?: ReactNode;
  onSubmit: (request: UpdateUserProfileRequest) => void;
  onCancel?: (() => void) | undefined;
}) {
  const text = useText();
  const [displayName, setDisplayName] = useState(profile.displayName);
  const [preferredName, setPreferredName] = useState(profile.preferredName ?? "");
  const [jobTitle, setJobTitle] = useState(profile.jobTitle ?? "");
  const [useIdentityName, setUseIdentityName] = useState(false);
  const request = profileRequest(profile, { displayName, preferredName, jobTitle, useIdentityName });
  const nameMissing = !useIdentityName && displayName.trim().length === 0;
  const identityName = profile.identityDisplayName;
  return (
    <form
      className="flex flex-col gap-4"
      onSubmit={(event) => {
        event.preventDefault();
        if (request && !nameMissing) {
          onSubmit(request);
        }
      }}
    >
      <TextInput
        label={text("identity.profile.displayName")}
        required
        value={useIdentityName ? identityName : displayName}
        disabled={useIdentityName}
        maxLength={DISPLAY_NAME_MAXIMUM}
        autoComplete="off"
        helpText={text("identity.profile.displayNameHelp")}
        onChange={(event) => setDisplayName(event.target.value)}
      />
      {profile.displayNameOverridden || identityName !== profile.displayName ? (
        <Checkbox
          label={text("identity.profile.useIdentityName")}
          checked={useIdentityName}
          onCheckedChange={(checked) => setUseIdentityName(checked === true)}
          helpText={text("identity.profile.useIdentityNameHelp", { name: identityName })}
        />
      ) : null}
      <TextInput
        label={text("identity.profile.preferredName")}
        value={preferredName}
        maxLength={PREFERRED_NAME_MAXIMUM}
        autoComplete="off"
        helpText={text("identity.profile.preferredNameHelp")}
        onChange={(event) => setPreferredName(event.target.value)}
      />
      <TextInput label={text("identity.profile.jobTitle")} value={jobTitle} maxLength={JOB_TITLE_MAXIMUM} autoComplete="off" helpText={text("identity.profile.optional")} onChange={(event) => setJobTitle(event.target.value)} />
      <DescriptionList
        items={[
          { term: text("identity.profile.verifiedIdentity"), detail: <span title={text("identity.common.idWithProvider", { subject: profile.identitySubject, provider: profile.identityIssuer })}>{text("identity.common.idWithProvider", { subject: profile.identitySubject, provider: providerName(profile.identityIssuer) })}</span> },
        ]}
      />
      <p className="m-0 text-help text-muted">{text("identity.profile.managedElsewhere")}</p>
      {error}
      <div className="flex flex-wrap justify-end gap-2">
        {onCancel ? (
          <Button type="button" variant="secondary" onClick={onCancel} disabled={busy}>
            {text("identity.common.cancel")}
          </Button>
        ) : null}
        <Button type="submit" busy={busy} disabled={!request || nameMissing}>
          {text("identity.profile.save")}
        </Button>
      </div>
    </form>
  );
}
