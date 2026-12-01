import type { Translation } from "@enterpriseforms/i18n";
import type { en } from "./en";

/**
 * Canadian French text of the identity feature. Claude-drafted Development/Test text following `packages/i18n/GLOSSARY.md`;
 * a human Canadian French language review is required before production use (C19). No translation service was used.
 * U+00A0 precedes « : » and sits inside « », U+202F precedes « ; ? ! ».
 */
export const fr = {
  // Shared
  "identity.common.cancel": "Annuler",
  "identity.common.close": "Fermer",
  "identity.common.actions": "Actions",
  "identity.common.actionsFor": "Actions pour {name}",
  "identity.common.actionOn": "{action} : {name}",
  "identity.common.none": "Aucun",
  "identity.common.noRole": "Aucun rôle",
  "identity.common.reason": "Motif",
  "identity.common.name": "Nom",
  "identity.common.objectId": "ID d'objet",
  "identity.common.identityProvider": "Fournisseur d'identité",
  "identity.common.initialRole": "Rôle initial",
  "identity.common.status": "État",
  "identity.common.person": "Personne",
  "identity.common.clearFilters": "Effacer les filtres",
  "identity.common.notAvailableTitle": "Non disponible dans cet environnement",
  "identity.common.stepUpLabel": "Confirmer avec l'authentification renforcée de développement",
  "identity.common.stepUpHelp": "Un substitut synthétique d'une confirmation par clé d'accès, qui n'existe qu'en développement et en test locaux.",
  "identity.common.stepUpMissing": "Confirmez avec l'authentification renforcée pour continuer.",
  "identity.common.nameMissing": "Entrez le nom de la personne.",
  "identity.common.reasonMissing": "Indiquez un motif.",
  "identity.common.reasonMissingRange": "Indiquez un motif (de 3 à 500 caractères).",
  "identity.common.nameHelp": "Affiché dans Personnes jusqu'à ce que la personne se connecte. Affichage seulement.",
  "identity.common.requestReasonHelp": "Enregistré avec la demande (de 3 à 500 caractères).",
  "identity.common.idWithProvider": "{subject} · {provider}",

  // Roles
  "identity.role.short.OrganizationOwner": "Propriétaire",
  "identity.role.short.Designer": "Concepteur",
  "identity.role.short.SecurityAdministrator": "Administrateur de la sécurité",
  "identity.role.short.SecurityAuditor": "Auditeur de sécurité",
  "identity.role.full.OrganizationOwner": "Propriétaire de l'organisation",
  "identity.role.full.Designer": "Concepteur",
  "identity.role.full.SecurityAdministrator": "Administrateur de la sécurité",
  "identity.role.full.SecurityAuditor": "Auditeur de sécurité",

  // Identity providers
  "identity.provider.test": "Fournisseur d'identité de test",

  // Sign-in
  "identity.login.title": "Se connecter",
  "identity.login.lead": "Enterprise Forms utilise le fournisseur d'identité de votre organisation. Cette application ne conserve aucun mot de passe.",
  "identity.login.notConfiguredTitle": "La connexion par l'organisation n'est pas configurée dans cette version",
  "identity.login.notConfiguredBody":
    "La connexion Microsoft Entra ID est spécifiée (ADR-PB-008), mais elle n'est pas opérationnelle ici ; le serveur refuse d'ouvrir une session sans fournisseur d'identité vérifié. Les personas de développement sont désactivés hors des environnements Development/Testing.",
  "identity.login.developmentTitle": "Connexion de développement (identités synthétiques)",
  "identity.login.developmentOnlyTitle": "Développement seulement",
  "identity.login.developmentOnlyBody":
    "Ces personas sont créés par le plan opérateur de l'autorité et n'existent qu'en Development/Testing. Le serveur refuse ce mode de connexion dans tout autre environnement ; ce n'est donc pas un contournement en production.",
  "identity.login.loadingPersonas": "Chargement des personas",
  "identity.login.member": "membre",
  "identity.login.signInAs": "Se connecter en tant que {name}",
  "identity.login.signInAsLabel": "Se connecter en tant que {name} ({personaKey})",

  // People directory
  "identity.people.title": "Personnes",
  "identity.people.lead": "Toutes les personnes de cette organisation, telles que l'autorité d'autorisation les connaît.",
  "identity.people.updatedAt": "Mis à jour à {time}",
  "identity.people.refresh": "Actualiser",
  "identity.people.refreshLabel": "Actualiser Personnes",
  "identity.people.addUser": "Ajouter un utilisateur",
  "identity.people.refreshFailedTitle": "L'actualisation a échoué",
  "identity.people.refreshFailedBody": "{problem} Ce qui est affiché ci-dessous n'est peut-être plus à jour.",
  "identity.people.refreshProblem": "{title}.",
  "identity.people.tryAgain": "Réessayer",
  "identity.people.changeRecorded": "Modification enregistrée",
  "identity.people.dismiss": "Fermer",
  "identity.people.changesUnavailableTitle": "Les modifications ne sont pas disponibles dans cet environnement",
  "identity.people.changesUnavailableBody":
    "Les modifications d'appartenance et de rôle exigent une nouvelle confirmation par clé d'accès (authentification renforcée), qui n'est pas encore disponible (PB-08). L'autorité d'autorisation refuse ici toute modification.",
  "identity.people.loading": "Chargement des personnes",
  "identity.people.cardTitle": "Personnes ({count})",
  "identity.people.coverageComplete":
    "Liste chaque identité que l'autorité d'autorisation a liée à cette organisation, active ou désactivée, avec ses rôles dans l'organisation.",
  "identity.people.coverageFallback":
    "La liste de l'autorité d'autorisation n'est pas disponible : seules les personnes connues de cette application sont listées, sans rôles ni état d'appartenance, et aucune modification n'est possible.",
  "identity.people.rolesUnavailableTitle": "Rôles non disponibles",
  "identity.people.rolesUnavailableBody":
    "La liste de l'autorité d'autorisation n'est pas disponible ; aucun rôle ni état d'appartenance n'est affiché et aucune modification n'est possible.",
  "identity.people.searchLabel": "Rechercher des personnes",
  "identity.people.searchPlaceholder": "Nom, identité ou équipe",
  "identity.people.roleFilter": "Rôle",
  "identity.people.allRoles": "Tous les rôles",
  "identity.people.membershipFilter": "Appartenance",
  "identity.people.membershipAll": "Actives et désactivées",
  "identity.people.membershipEnabled": "Active",
  "identity.people.membershipDisabled": "Désactivée",
  "identity.people.signInFilter": "Connexion",
  "identity.people.signInAll": "Tout état de connexion",
  "identity.people.signInSignedIn": "Connectée",
  "identity.people.signInNotRecorded": "Connexion non enregistrée",
  "identity.people.signInNever": "Jamais connectée",
  "identity.people.pagesLabel": "Pages de Personnes",
  "identity.people.pagerNoun": "personnes",
  "identity.people.sourceComplete":
    "Source : liste de l'autorité d'autorisation (liaisons d'identité et rôles dans l'organisation), avec les noms, les heures de connexion et les équipes de l'annuaire d'affaires. La présence est informative (elle n'a jamais d'effet sur l'accès) et s'actualise environ une fois par minute. Être membre ne signifie pas pouvoir se connecter : la véritable connexion Microsoft Entra arrivera avec PB-08.",
  "identity.people.sourceFallback":
    "Source : annuaire d'affaires seulement (la liste de l'autorité d'autorisation n'est pas disponible). La présence est informative (elle n'a jamais d'effet sur l'accès) et s'actualise environ une fois par minute. Être membre ne signifie pas pouvoir se connecter : la véritable connexion Microsoft Entra arrivera avec PB-08.",

  // Member table
  "identity.members.tableLabel": "Personnes",
  "identity.members.colPerson": "Personne",
  "identity.members.colRoles": "Rôles",
  "identity.members.colMembership": "Appartenance",
  "identity.members.colPresence": "Présence",
  "identity.members.colTeams": "Équipes",
  "identity.members.colActions": "Actions",
  "identity.members.noMatch": "Aucune personne ne correspond.",
  "identity.members.nameUnknown": "Nom encore inconnu",
  "identity.members.you": "(vous)",
  "identity.members.rolesUnavailable": "Non disponible",
  "identity.members.disabled": "Désactivée",
  "identity.members.active": "Active",
  "identity.members.unknown": "Inconnue",

  // Member actions
  "identity.action.EditProfile": "Modifier le profil",
  "identity.action.GrantDesigner": "Nommer concepteur",
  "identity.action.RevokeDesigner": "Retirer le rôle de concepteur",
  "identity.action.ProposeOwnerGrant": "Proposer comme propriétaire",
  "identity.action.ProposeOwnerRevoke": "Proposer le retrait du propriétaire",
  "identity.action.DisableMembership": "Désactiver l'appartenance",
  "identity.action.EnableMembership": "Réactiver l'appartenance",
  "identity.action.ProposeOwnerDisable": "Proposer la désactivation",
  "identity.action.ProposeOwnerEnable": "Proposer la réactivation",
  "identity.action.AppointSecurityAdministrator": "Nommer administrateur de la sécurité",
  "identity.action.RemoveSecurityAdministrator": "Retirer l'administrateur de la sécurité",
  "identity.action.AppointSecurityAuditor": "Nommer auditeur de sécurité",
  "identity.action.RemoveSecurityAuditor": "Retirer l'auditeur de sécurité",

  // Recovery restrictions
  "identity.recovery.button": "Restrictions de récupération",
  "identity.recovery.ends": "Les restrictions de récupération prennent fin le {time} ({remaining}).",
  "identity.recovery.cannot": "D'ici là, ce propriétaire ne peut pas :",
  "identity.recovery.noTeams": "ajouter à des équipes d'autres propriétaires récupérés par le même dossier",
  "identity.recovery.noDesigner": "leur attribuer le rôle de concepteur",
  "identity.recovery.noSecondOwner": "agir comme leur deuxième propriétaire pour les changements de propriétaire",
  "identity.recovery.note":
    "Un propriétaire ne peut jamais s'ajouter lui-même à une équipe. Ces restrictions sont distinctes de l'état d'appartenance, de la connexion et de la présence. Rien d'autre n'est restreint.",
  "identity.remaining.lessThanMinute": "moins d'une minute",
  "identity.remaining.minutes": { one: "environ {count} minute", other: "environ {count} minutes" },
  "identity.remaining.hours": { one: "environ {count} heure", other: "environ {count} heures" },
  "identity.remaining.days": { one: "environ {count} jour", other: "environ {count} jours" },

  // Member change dialog
  "identity.change.GrantOwner": "en faire un propriétaire de l'organisation",
  "identity.change.RevokeOwner": "lui retirer le rôle de propriétaire de l'organisation",
  "identity.change.DisableOwner": "désactiver son appartenance",
  "identity.change.EnableOwner": "réactiver son appartenance",
  "identity.change.approveTitle": "Approuver : {change} ({name})",
  "identity.change.approveDescription":
    "Proposé par : {proposer}. Votre approbation à titre de deuxième propriétaire de l'organisation l'exécute maintenant. L'autorité d'autorisation revérifie à ce moment la proposition, la personne qui l'a faite et chaque règle.",
  "identity.change.approveConfirm": "Approuver et appliquer",
  "identity.change.grantDesignerTitle": "Nommer concepteur : {name}",
  "identity.change.grantDesignerDescription": "Les concepteurs peuvent créer et concevoir des formulaires. Le rôle ne donne aucun accès aux fiches.",
  "identity.change.revokeDesignerTitle": "Retirer le rôle de concepteur : {name}",
  "identity.change.revokeDesignerDescription":
    "La personne ne peut plus créer de formulaires. Les formulaires pour lesquels elle a reçu des droits de conception conservent ces droits.",
  "identity.change.disableTitle": "Désactiver l'appartenance : {name}",
  "identity.change.disableDescription":
    "La personne est déconnectée partout à la fois et ne peut plus utiliser l'organisation. Ses rôles, ses équipes et les partages qu'elle détient sont conservés mais inutilisables, et reviennent si vous la réactivez. Les partages qu'elle a délégués à d'autres personnes prennent fin définitivement et ne reviennent pas. Les fiches d'une personne qui en est encore propriétaire doivent d'abord être réattribuées.",
  "identity.change.enableTitle": "Réactiver l'appartenance : {name}",
  "identity.change.enableDescription":
    "Ses rôles, équipes et partages conservés redeviennent utilisables. Rien de nouveau n'est accordé ; la personne se connecte de nouveau.",
  "identity.change.appointAdministratorTitle": "Nommer administrateur de la sécurité : {name}",
  "identity.change.appointAdministratorDescription":
    "Les administrateurs de la sécurité approuvent les champs en clair qui peuvent être recherchés et les personnes qui peuvent les rechercher. Le rôle ne donne aucun accès aux fiches, aucun droit de concepteur de formulaires et aucun contrôle sur la politique de chiffrement.",
  "identity.change.appoint": "Nommer",
  "identity.change.removeAdministratorTitle": "Retirer l'administrateur de la sécurité : {name}",
  "identity.change.removeAdministratorDescription":
    "La personne perd l'administration des approbations de recherche à sa prochaine requête. Rien d'autre ne change dans son compte.",
  "identity.change.removeAdministratorConfirm": "Retirer l'administrateur",
  "identity.change.appointAuditorTitle": "Nommer auditeur de sécurité : {name}",
  "identity.change.appointAuditorDescription":
    "Les auditeurs de sécurité peuvent examiner la piste d'audit de sécurité de l'organisation. Le rôle ne donne aucun accès aux fiches, aucun droit de concepteur de formulaires et aucun droit d'administration.",
  "identity.change.removeAuditorTitle": "Retirer l'auditeur de sécurité : {name}",
  "identity.change.removeAuditorDescription":
    "La personne perd l'accès à la piste d'audit de sécurité à sa prochaine requête. Rien d'autre ne change dans son compte.",
  "identity.change.removeAuditorConfirm": "Retirer l'auditeur",
  "identity.change.proposeTitle": "Proposer : {change} ({name})",
  "identity.change.proposeDescription":
    "Les changements touchant un propriétaire de l'organisation exigent deux propriétaires. Seule votre proposition est enregistrée ; rien ne change tant qu'un autre propriétaire ne l'a pas approuvée dans les 24 heures.",
  "identity.change.proposeConfirm": "Enregistrer la proposition",
  "identity.change.confirm": "Confirmer",
  "identity.change.auditorNoteHelp":
    "Chiffrée avant l'envoi et conservée uniquement sous forme chiffrée avec la commande. Elle ne peut pas être relue dans cette application, n'est jamais montrée aux auditeurs de sécurité et n'est pas conservée dans le journal d'audit de cette application.",
  "identity.change.reasonChooseHelp": "Choisissez le motif enregistré avec cette modification.",
  "identity.change.reasonsLoadFailed": "Les motifs n'ont pas pu être chargés. Fermez cette boîte de dialogue et réessayez.",
  "identity.change.reasonChooseMissing": "Choisissez un motif pour continuer.",
  "identity.change.reasonSelect": "Sélectionnez un motif",
  "identity.change.note": "Note (facultative)",
  "identity.change.noteCount": "{length} / {limit}",
  "identity.change.reasonHelp": "Enregistré avec la modification par l'autorité d'autorisation (de 3 à 500 caractères).",
  "identity.change.reassignRecords": "Réattribuer les fiches de {name}",
  "identity.change.stepUpHelp":
    "Un substitut synthétique d'une confirmation par clé d'accès, qui n'existe qu'en développement et en test locaux. Il ne prouve rien au sujet de la personne et ne peut jamais être activé en préproduction ni en production.",
  "identity.change.stepUpUnavailable":
    "Les modifications d'appartenance et de rôle exigent une nouvelle confirmation par clé d'accès (authentification renforcée), qui n'est pas encore disponible (PB-08). L'autorité d'autorisation refuse ici toute modification.",
  "identity.change.unavailableOther":
    "Les modifications d'appartenance et de rôle ne sont pas disponibles dans cet environnement. L'autorité d'autorisation refuse ici toute modification.",
  "identity.change.doneApproved": "Approuvé : {change} pour {name}.",
  "identity.change.doneGrantDesigner": "Nouveau concepteur : {name}.",
  "identity.change.doneRevokeDesigner": "N'est plus concepteur : {name}.",
  "identity.change.doneDisable": "Appartenance désactivée et sessions fermées : {name}.",
  "identity.change.doneEnable": "Appartenance de nouveau active : {name}.",
  "identity.change.doneAppointAdministrator": "Nouvel administrateur de la sécurité : {name}.",
  "identity.change.doneRemoveAdministrator": "N'est plus administrateur de la sécurité : {name}.",
  "identity.change.doneAppointAuditor": "Nouvel auditeur de sécurité : {name}.",
  "identity.change.doneRemoveAuditor": "N'est plus auditeur de sécurité : {name}.",
  "identity.change.doneProposal": "Proposition enregistrée pour {name}. Un autre propriétaire de l'organisation doit l'approuver avant le {time}.",

  // Security auditor reason codes
  "identity.auditorReason.AuditCoverageAssignment": "Affectation à la couverture d'audit",
  "identity.auditorReason.InvestigationSupport": "Soutien à une enquête",
  "identity.auditorReason.ReplacementOfDepartingAuditor": "Remplacement d'un auditeur sur le départ",
  "identity.auditorReason.ComplianceReview": "Examen périodique de conformité",
  "identity.auditorReason.AssignmentEnded": "Fin de l'affectation",
  "identity.auditorReason.RoleChange": "Changement de rôle ou de responsabilités",
  "identity.auditorReason.MembershipEnding": "Départ de l'organisation",
  "identity.auditorReason.ConflictOfInterest": "Conflit d'intérêts",
  "identity.auditorReason.SecurityConcern": "Préoccupation de sécurité",

  // Profile
  "identity.profile.displayName": "Nom affiché",
  "identity.profile.displayNameHelp": "Montré à tous les membres de cette organisation partout où votre nom apparaît.",
  "identity.profile.useIdentityName": "Utiliser le nom du fournisseur d'identité",
  "identity.profile.useIdentityNameHelp":
    "Votre fournisseur d'identité indique actuellement « {name} ». Un nom affiché modifié est conservé à chaque connexion jusqu'à ce que vous choisissiez cette option.",
  "identity.profile.preferredName": "Nom d'usage",
  "identity.profile.preferredNameHelp": "Facultatif. Comment vous souhaitez qu'on s'adresse à vous.",
  "identity.profile.jobTitle": "Titre du poste",
  "identity.profile.optional": "Facultatif.",
  "identity.profile.verifiedIdentity": "Identité vérifiée",
  "identity.profile.managedElsewhere":
    "Votre identité vérifiée, vos rôles dans l'organisation et votre appartenance sont gérés par l'autorité d'autorisation et ne peuvent pas être modifiés dans un profil.",
  "identity.profile.save": "Enregistrer le profil",
  "identity.profile.myTitle": "Mon profil",
  "identity.profile.myLead": "Comment votre nom apparaît aux personnes de cette organisation.",
  "identity.profile.loadingMine": "Chargement de votre profil",
  "identity.profile.saved": "Profil enregistré",
  "identity.profile.myConflictTitle": "Votre profil a changé",
  "identity.profile.myConflictBody":
    "Votre profil a été modifié ailleurs (par exemple par un propriétaire de l'organisation). Vos modifications n'ont pas été enregistrées ; la version la plus récente s'affiche après le rechargement.",
  "identity.profile.editTitle": "Modifier le profil : {name}",
  "identity.profile.editDescription":
    "Nom affiché, nom d'usage et titre du poste. L'identité vérifiée, les rôles et l'appartenance ne peuvent pas être modifiés ici.",
  "identity.profile.loading": "Chargement du profil",
  "identity.profile.conflictTitle": "Ce profil a changé",
  "identity.profile.conflictBody":
    "Quelqu'un d'autre a modifié ce profil. Vos modifications n'ont pas été enregistrées. Rechargez le profil le plus récent et réessayez.",
  "identity.profile.reload": "Recharger le profil le plus récent",
  "identity.profile.savedFor": "Profil enregistré pour {name}.",

  // Add user
  "identity.addUser.title": "Ajouter un utilisateur",
  "identity.addUser.description":
    "Demandez l'appartenance d'une personne du fournisseur d'identité de votre organisation. Rien n'est accordé tant que deux opérateurs n'ont pas approuvé la demande.",
  "identity.addUser.submit": "Demander l'appartenance",
  "identity.addUser.notConfigured": "Non configuré",
  "identity.addUser.providerHelp": "Le locataire Microsoft Entra configuré pour l'organisation. Les personnes d'autres locataires ne peuvent pas être ajoutées.",
  "identity.addUser.objectIdHelp": "L'ID d'objet Microsoft Entra immuable de la personne. Les adresses de courriel ne sont pas des identifiants.",
  "identity.addUser.notSignInTitle": "Être membre ne permet pas de se connecter",
  "identity.addUser.notSignInBody":
    "L'approbation fait de la personne un membre de cette organisation. Elle ne pourra se connecter que par Microsoft Entra, lorsque cette intégration (PB-08) sera disponible ; aucun mot de passe n'est jamais créé.",
  "identity.addUser.operatorAvailable": "L'approbation par les opérateurs est disponible dans cet environnement.",
  "identity.addUser.operatorUnavailable": "L'approbation par les opérateurs n'est pas disponible dans cet environnement ; la demande restera donc en attente.",
  "identity.addUser.stepUpUnavailable":
    "L'ajout de personnes exige une nouvelle confirmation par clé d'accès (authentification renforcée), qui n'est pas encore disponible (PB-08).",
  "identity.addUser.done":
    "Demande enregistrée pour {name}. Elle doit recevoir deux approbations d'opérateurs avant le {date} ; d'ici là, la personne n'est pas membre.",
  "identity.addUser.subjectMissing": "Entrez l'identité de la personne.",
  "identity.addUser.subjectEmail": "Utilisez l'ID d'objet de la personne, et non une adresse de courriel.",
  "identity.addUser.subjectEntra": "Entrez l'ID d'objet Microsoft Entra (un GUID comme 0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0).",
  "identity.addUser.subjectCharacters": "Utilisez uniquement des lettres, des chiffres et les caractères . _ : -",

  // Approvals panel
  "identity.approvals.title": "Propositions de propriétaire et demandes d'appartenance",
  "identity.approvals.lead":
    "Les changements touchant un propriétaire de l'organisation exigent un deuxième propriétaire dans les 24 heures. Les demandes d'appartenance exigent deux approbations d'opérateurs dans les 7 jours ; d'ici là, la personne n'est pas membre et ne peut pas se connecter (la connexion exige l'intégration Entra, PB-08).",
  "identity.approvals.proposalsHeading": "Propositions de propriétaire",
  "identity.approvals.requestsHeading": "Demandes d'appartenance",
  "identity.approvals.headingCount": "{heading} ({count})",
  "identity.approvals.searchProposals": "Rechercher des propositions",
  "identity.approvals.searchRequests": "Rechercher des demandes",
  "identity.approvals.searchPlaceholder": "Nom, identité ou motif",
  "identity.approvals.loadingProposals": "Chargement des propositions de propriétaire",
  "identity.approvals.loadingRequests": "Chargement des demandes d'appartenance",
  "identity.approvals.proposalsTable": "Liste des propositions de propriétaire",
  "identity.approvals.requestsTable": "Liste des demandes d'appartenance",
  "identity.approvals.noProposalsMatch": "Aucune proposition ne correspond.",
  "identity.approvals.noProposals": "Aucune proposition de propriétaire au cours des 30 derniers jours.",
  "identity.approvals.noRequestsMatch": "Aucune demande ne correspond.",
  "identity.approvals.noRequests": "Aucune demande d'appartenance au cours des 30 derniers jours.",
  "identity.approvals.colChange": "Changement",
  "identity.approvals.colProposedBy": "Proposé par",
  "identity.approvals.colRequestedBy": "Demandé par",
  "identity.approvals.expires": "Expire le {date}",
  "identity.approvals.approve": "Approuver",
  "identity.approvals.approveLabel": "Approuver : {change} pour {name}",
  "identity.approvals.anotherOwner": "Un autre propriétaire approuve",
  "identity.approvals.proposalsPages": "Pages des propositions de propriétaire",
  "identity.approvals.requestsPages": "Pages des demandes d'appartenance",
  "identity.approvals.proposalsNoun": "propositions",
  "identity.approvals.requestsNoun": "demandes",
  "identity.approvals.editedRequest": "Demande modifiée (remplace une demande antérieure)",
  "identity.approvals.copied": "ID d'objet copié",
  "identity.approvals.copyId": "Copier l'ID",
  "identity.approvals.editRequest": "Modifier la demande",
  "identity.approvals.cancelRequest": "Annuler la demande",
  "identity.approvals.viewDetails": "Afficher les détails",
  "identity.approvals.createNew": "Créer une nouvelle demande",
  "identity.approvals.detailReplaced": "Remplacée par une demande plus récente",
  "identity.approvals.detailCancelled": "Annulée le {date}",
  "identity.approvals.detailApproved": "Approuvée le {date}",
  "identity.approvals.detailRejected": "Refusée le {date}",
  "identity.approvals.detailExpired": "Expirée le {date}",
  "identity.proposal.GrantOwner": "Nommer propriétaire",
  "identity.proposal.RevokeOwner": "Retirer le propriétaire",
  "identity.proposal.DisableOwner": "Désactiver le propriétaire",
  "identity.proposal.EnableOwner": "Réactiver le propriétaire",

  // Status values
  "identity.state.all": "Tout état",
  "identity.state.Pending": "En attente",
  "identity.state.Approved": "Approuvée",
  "identity.state.Rejected": "Refusée",
  "identity.state.Expired": "Expirée",
  "identity.state.Cancelled": "Annulée",
  "identity.state.Replaced": "Remplacée",
  "identity.requestState.Pending": "En attente des opérateurs",

  // Membership request dialogs
  "identity.request.changedTitle": "Cette demande a changé",
  "identity.request.notPending": "La demande n'est plus en attente ; elle ne peut donc pas être modifiée. Rien n'a été enregistré.",
  "identity.request.changedBody":
    "Quelqu'un d'autre a modifié, annulé ou remplacé cette demande après que vous l'avez ouverte. Rien n'a été enregistré ; fermez cette boîte de dialogue et examinez la liste mise à jour.",
  "identity.request.stepUpUnavailable":
    "La modification des demandes exige une nouvelle confirmation par clé d'accès (authentification renforcée), qui n'est pas encore disponible (PB-08).",
  "identity.request.editTitle": "Modifier la demande : {name}",
  "identity.request.editDescription":
    "Modifiez le nom affiché, le rôle initial ou le motif. L'enregistrement remplace cette demande par une nouvelle, qui doit de nouveau recevoir deux approbations d'opérateurs.",
  "identity.request.saveChanges": "Enregistrer les modifications",
  "identity.request.cannotChange": "Ne peut pas être modifié.",
  "identity.request.objectIdReadOnlyHelp": "L'identité vérifiée ne peut pas être modifiée. Si elle est erronée, annulez cette demande et créez-en une nouvelle.",
  "identity.request.nothingChanged": "Modifiez le nom, le rôle ou le motif, ou fermez cette boîte de dialogue.",
  "identity.request.updated":
    "Demande mise à jour pour {name}. La demande modifiée attend deux approbations d'opérateurs et a une nouvelle échéance de sept jours.",
  "identity.request.cancelTitle": "Annuler la demande : {name}",
  "identity.request.cancelDescription":
    "La demande reste dans l'historique à l'état « Annulée » et ne peut jamais être approuvée. Rien n'a été accordé ; rien n'est donc retiré.",
  "identity.request.keep": "Conserver la demande",
  "identity.request.cancelConfirm": "Annuler la demande",
  "identity.request.cancelReasonHelp": "Enregistré avec l'annulation (de 3 à 500 caractères).",
  "identity.request.cancelled":
    "Demande annulée pour {name}. Elle ne peut plus être approuvée ; vous pouvez créer une nouvelle demande pour la même personne.",
  "identity.request.detailsTitle": "Détails de la demande : {name}",
  "identity.request.requestedBy": "Demandé par",
  "identity.request.requested": "Demandée le",
  "identity.request.expires": "Expire le",
  "identity.request.replaced": "Remplacée le",
  "identity.request.cancelled.term": "Annulée le",
  "identity.request.decided": "Décision",
  "identity.request.decidedWithReason": "{date} — {reason}",
  "identity.request.replaces": "Remplace",
  "identity.request.replacesValue": "Une demande antérieure ({id})",
  "identity.request.replacedBy": "Remplacée par",
  "identity.request.replacedByValue": "Une demande plus récente ({id})",
  "identity.request.requestId": "ID de la demande",
} as const satisfies Translation<typeof en>;
