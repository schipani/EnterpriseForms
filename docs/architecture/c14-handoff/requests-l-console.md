# C14 lane L-CONSOLE — requests to other lanes and notes for the orchestrator

## R-CONSOLE-1 → L-I18N: shared UI components used by the Platform Console still carry English text

**Why:** the Console renders its own text from `apps/platform-console/src/i18n/{en,fr}.ts`, but several `packages/ui` components it uses
contain built-in English (reported by `enterpriseforms/no-literal-interface-text` in `packages/ui/src`): `Pager` (`Collections.tsx`: "No …",
"Showing …–… of …", "Page … of …", "Previous", "Next", default noun "results"), `Dialog` (close button label "Close"), `Field`/`Checkbox`
("(required)"), `LoadingBlock`/`Surfaces` (": loading", "Unavailable"). On a French Console page these words stay English.

**Request:** localize them through the shared catalogs and the rendered language (the Console binds its language source with
`setLanguageSource`, so the shared components will follow it automatically). For `Pager`, the Console passes a localized `label` and a
localized plural noun (`console.approvals.pagerNoun` = « demandes », `console.organizations.pagerNoun`, `console.recovery.pagerNoun`); a
French sentence cannot be built by inserting a noun into an English template, so please give `Pager` a localized summary message (for
example a plural message with `{start}`, `{end}`, `{total}` and a caller-supplied noun or a caller-supplied formatter). The Console will
adopt whatever prop shape you choose. **Owner:** L-I18N (`packages/ui/src/**`).

## R-CONSOLE-2 → orchestrator (route to the Authority / Platform Console BFF owner): server English prose without codes

**Why:** design §3.3 — servers return codes and safe parameters. The Console receives these values as English prose with no code:

| Field (Console API) | Source | Console rendering today |
|---|---|---|
| `RequestDetail.consequences[]` | `MembershipProvisioningService.Consequences` (Authority) | shown as sent, marked `lang="en"` and `<bdi>`-isolated, with a localized note « Tel qu'énoncé par l'Autorité, en anglais » |
| `OnboardingCreateResponse.warnings[]`, `RecoveryCreateResponse.warnings[]` | `OrganizationOnboardingService`, `OwnerRecoveryService` (Authority) | shown as sent, `lang="en"`, under a localized heading |
| `OnboardingDetail.keyCustody.detail` | key inspection detail (Authority) | shown as sent, `lang="en"`, under a localized label |
| `evidenceAssurance`, `approvalAssurance` | `PlatformOperatorPolicy.SyntheticAssurance` / `UnavailableAssurance` | the leading mode identifier (`SyntheticDevelopment`, `None`) selects a catalog sentence; an unknown mode is shown as sent with `lang="en"` |
| `authenticationMode`, `environmentNotice` | `SessionEndpoints` (BFF constants) | catalog sentences (`console.authenticationMode.SyntheticDevelopment`, `console.signIn.environmentNotice`) |
| `refusalDetail`, Problem Details `detail` | Authority / BFF | never shown for a catalogued code; for a dry-run refusal it is offered inside a collapsed « Détails techniques fournis par l'Autorité (en anglais) » disclosure marked `lang="en"`; for an unknown code it is shown as a labelled `lang="en"` fallback |

**Request:** give these values stable codes with typed safe parameters (e.g. consequence codes `MEMBERSHIP_GRANTED{subject, organization,
role}`, `SIGN_IN_REQUIRES_IDP`, `NO_OTHER_ACCESS`, `APPROVALS_REQUIRED{count}`; warning codes `FEWER_THAN_RECOMMENDED_OWNERS{count}`,
`OWNER_MEMBER_ELSEWHERE{subject, count}`, `RECOVERY_LEAVES_FEW_OWNERS{count}`; an assurance/authentication mode code field) so the Console can
render them fully in French. The Console change is small once codes exist (add catalog entries keyed by the codes). Until then the Console
is correct (actual language marked) but these strings are English on French pages. Not in L-CONSOLE's ownership (`src/authority/**`,
`src/platform-console/**`).

## R-CONSOLE-3 → orchestrator: Playwright specs under `src/frontend/e2e-console/**`

The English text of the Console is unchanged except:
- the evidence assurance under « Your decision » is now the catalog sentence « Synthetic development evidence: development-only operator
  keys; not two-human approval evidence. » instead of the raw `SyntheticDevelopment (…)` string (the vitest assertion in
  `OwnerRecovery.test.tsx` was updated accordingly);
- the sign-in footer shows « Development operator selection; not production authentication. » (catalog) instead of the BFF's
  `authenticationMode` string, and the operators card shows the catalog environment notice;
- a non-pending request's unavailable reason reads « This request is no longer pending (status: Rejected). » instead of « This request is
  rejected. »;
- the « Created through Platform Console onboarding, approved by … » list uses `Intl.ListFormat` (three or more names get commas);
- a language switcher group « Console language » (buttons « English » / « Français ») is in the header on every page, including sign-in.
New English/French Console Playwright specs (AC-C14-15/21) belong to the orchestrator (`src/frontend/e2e/console-*.spec.ts`). Useful hooks:
`data-testid="console-language"` (switcher), `localStorage["ef-console-language"]` (`en`/`fr`, validated), channel `ef-console-language`.

## R-CONSOLE-4 → L-I18N: glossary terms used by the Console (please add or adjust)

Platform Operator → opérateur de plateforme; Platform Console → Console de plateforme; the Authority → l'Autorité; fingerprint →
empreinte; statement (approval statement) → énoncé; onboarding → intégration (d'organisations); key custody / key custodian → garde des
clés / gardien des clés; provision a key → créer une clé; owner recovery → récupération des propriétaires; recovery case → dossier de
récupération; waiting period → délai d'attente; objection / object → opposition / s'opposer; fail closed → fermeture sécuritaire;
replacement owner → propriétaire remplaçant; incident reference → référence de l'incident; verification method → méthode de vérification;
support call-back → rappel par le soutien; lifecycle → cycle de vie; membership request → demande d'adhésion.
