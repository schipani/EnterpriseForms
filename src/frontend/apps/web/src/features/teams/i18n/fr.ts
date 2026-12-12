import type { Translation } from "@enterpriseforms/i18n";
import type { en } from "./en";

/**
 * Canadian French text of the teams feature. Claude-drafted Development/Test text following `packages/i18n/GLOSSARY.md`; it is AI-reviewed with automated checks (C-233), not human-certified.
 */
export const fr = {
  // Shared
  "teams.common.refresh": "Actualiser",
  "teams.common.cancel": "Annuler",
  "teams.common.active": "Active",
  "teams.common.inactive": "Inactive",
  "teams.common.pending": "En attente",
  "teams.common.teamName": "Nom de l'équipe",
  "teams.common.created": "Créée",
  "teams.common.members": "Membres",
  "teams.common.source": "Source",
  "teams.common.sourceStatement":
    "projection métier des commandes d'équipe de l'Autorité (RegisterTeam, AddTeamMember, RemoveTeamMember) ; ne confère aucune autorisation",

  // Directory (PG-048)
  "teams.directory.title": "Équipes",
  "teams.directory.lead":
    "Les équipes regroupent des personnes pour la propriété des fiches et l'accès aux formulaires. L'adhésion qui confère un accès existe uniquement dans l'Autorité d'autorisation ; ce répertoire en est la projection.",
  "teams.directory.refresh": "Actualiser les équipes",
  "teams.directory.create": "Créer une équipe",
  "teams.directory.loading": "Chargement des équipes",
  "teams.directory.cardTitle": { one: "Équipes ({count})", other: "Équipes ({count})" },
  "teams.directory.source": "Source : {source}.",
  "teams.directory.sourceDisclosure": "Provenance de cette liste",
  "teams.directory.caption": "Équipes",
  "teams.directory.emptyManage": "Aucune équipe pour l'instant. Créez-en une pour regrouper des personnes pour la propriété et l'accès aux formulaires.",
  "teams.directory.empty": "Aucune équipe pour l'instant.",
  "teams.directory.team": "Équipe",
  "teams.directory.status": "État",
  "teams.directory.createdPending":
    "L'Autorité d'autorisation a validé l'équipe, mais ne l'a pas encore rendue effective. Elle apparaîtra dès que l'Autorité la déclarera effective ; actualisez pour vérifier.",
  "teams.create.title": "Créer une équipe",
  "teams.create.description":
    "Inscrit l'équipe auprès de l'Autorité d'autorisation (une commande de sécurité consignée). Les membres sont ajoutés ensuite à partir de la page de l'équipe.",

  // Detail (PG-049)
  "teams.detail.fallbackTitle": "Équipe",
  "teams.detail.allTeams": "Toutes les équipes",
  "teams.detail.refresh": "Actualiser l'équipe",
  "teams.detail.rename": "Renommer",
  "teams.detail.addMember": "Ajouter un membre",
  "teams.detail.loading": "Chargement de l'équipe",
  "teams.detail.cardTeam": "Équipe",
  "teams.detail.cardMembers": { one: "Membres ({count})", other: "Membres ({count})" },
  "teams.detail.ownerNote":
    "Les membres de l'équipe propriétaire d'une fiche détenue par une équipe ont les autorisations de propriétaire de cette fiche. Ajouter une personne ici est une commande de sécurité de l'Autorité ; cela n'accorde jamais de droits de conception de formulaires.",
  "teams.detail.rosterNote":
    "Cette liste des membres est la copie d'affichage de l'organisation. L'accès est toujours décidé par l'Autorité d'autorisation, et une modification faite ailleurs peut prendre un moment avant d'apparaître ici.",
  "teams.detail.manageNote": "Seul un propriétaire de l'organisation ou un administrateur de la sécurité peut ajouter ou retirer des membres.",

  // Operations in running text
  "teams.operation.adding": "l'ajout de {name} à l'équipe",
  "teams.operation.removing": "le retrait de {name} de l'équipe",
  "teams.operation.fallbackName": "la personne",

  // Pending operations
  "teams.pending.checkNow": "Vérifier maintenant",
  "teams.pending.local": "L'Autorité d'autorisation n'a pas encore confirmé {action}.",
  "teams.pending.checksStopped": "Les vérifications automatiques de l'état sont arrêtées ; utilisez Vérifier maintenant.",
  "teams.pending.checksAutomatic": "Cette page vérifie l'état automatiquement.",
  "teams.pending.localTail":
    "La liste des membres ne change qu'après que l'Autorité a déclaré la modification en vigueur, et le serveur termine la modification même si vous fermez cette page.",
  "teams.pending.server": "L'Autorité d'autorisation n'a pas encore confirmé {action}. Le serveur la termine sans que personne ait à la répéter.",
  "teams.pending.serverSlow":
    "L'Autorité d'autorisation n'a pas encore confirmé {action} (cela prend plus de temps que prévu). Le serveur la termine sans que personne ait à la répéter.",

  // Outcomes
  "teams.outcome.effective": "En vigueur",
  "teams.outcome.rejected": "Refusée",
  "teams.outcome.attention": "Intervention requise",
  "teams.outcome.failed": "Échec",
  "teams.outcome.effectiveText": "L'Autorité d'autorisation a confirmé {action} ; la liste des membres ci-dessous est lue sur le serveur.",
  "teams.outcome.attentionText": "{detail} ({action}). Un administrateur peut vérifier de nouveau ci-dessous.",
  "teams.outcome.failedText": "{detail} ({action}). Rien n'a été modifié.",
  "teams.outcome.authorityRefused": "L'Autorité d'autorisation a refusé la modification ({code})",
  "teams.outcome.authorityRefusedNoCode": "refusée",
  "teams.outcome.authorityFailed": "L'Autorité d'autorisation n'a pas pu terminer la modification ; un opérateur doit enquêter",
  "teams.outcome.notCommitted":
    "L'Autorité d'autorisation n'a jamais reçu la modification ; elle n'est pas renvoyée — lancez une nouvelle modification si elle est encore souhaitée",
  "teams.outcome.unconfirmed": "Le serveur n'a pas pu confirmer la modification ({code}) ; rien n'a été modifié dans la liste des membres",
  "teams.outcome.checkFailed": "vérification échouée",
  "teams.outcome.neverReached": "La demande n'a jamais atteint le serveur ; rien n'a été envoyé ni modifié",
  "teams.outcome.serverError": "{title} ({code})",

  // Needs attention (server operations)
  "teams.attention.item": "{action} : {reason}",
  "teams.attention.lateCommit":
    "l'Autorité l'a acceptée après qu'elle a été déclarée non reçue ; la liste des membres peut différer de celle de l'Autorité jusqu'à la prochaine modification visant cette personne.",
  "teams.attention.authorityFailed": "l'Autorité n'a pas pu la terminer ; un opérateur doit enquêter.",
  "teams.attention.notCommitted": "l'Autorité ne l'a jamais reçue ; elle n'est pas renvoyée.",
  "teams.attention.unconfirmed": "le serveur n'a pas pu la confirmer ({code}) ; la liste des membres n'a pas été modifiée.",
  "teams.attention.checkAgain": "Vérifier de nouveau",
  "teams.attention.markReviewed": "Marquer comme examinée",

  // Dialogs
  "teams.add.title": "Ajouter un membre",
  "teams.add.description":
    "Choisissez une personne vue dans cette organisation. L'adhésion est une commande consignée de l'Autorité d'autorisation et prend effet dès que l'Autorité la déclare effective.",
  "teams.add.person": "Personne",
  "teams.add.choose": "Choisir une personne",
  "teams.remove.title": "Retirer {name} de l'équipe {team}",
  "teams.remove.description": "La personne perd chaque autorisation conférée par cette équipe dès sa prochaine demande. Ses propres autorisations et propriétés sont inchangées.",
  "teams.remove.keep": "Garder le membre",
  "teams.remove.confirm": "Retirer le membre",
  "teams.rename.title": "Renommer l'équipe",
  "teams.rename.description":
    "Modifie seulement le nom affiché de l'équipe. L'adhésion et les autorisations dans l'Autorité d'autorisation sont inchangées. La modification est auditée.",
  "teams.rename.save": "Enregistrer le nom",

  // Roster
  "teams.roster.caption": "Membres de l'équipe",
  "teams.roster.empty": "Cette équipe n'a encore aucun membre.",
  "teams.roster.name": "Nom",
  "teams.roster.presence": "Présence",
  "teams.roster.memberSince": "Membre depuis",
  "teams.roster.command": "Commande de l'Autorité",
  "teams.roster.effective": "En vigueur",
  "teams.roster.unverified": "Ligne de projection non vérifiée",
  "teams.roster.actions": "Actions",
  "teams.roster.remove": "Retirer",
  "teams.roster.removeMember": "Retirer {name} de l'équipe",
} as const satisfies Translation<typeof en>;
