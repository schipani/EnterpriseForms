# Canadian French glossary — Enterprise Forms interface text

Phase C14 §3.2 (OD-C14-9 A). Binding for every `fr` catalog of the web application, the shared packages and the Platform
Console. **Status: Claude-drafted Development/Test terminology. A human Canadian French language review is mandatory before any
production use (C19); nothing here is a human-approved translation.** No translation service was used.

Request additions or changes through your lane's requests file (`docs/architecture/c14-handoff/requests-<lane>.md`); L-I18N owns
this file.

## 1. Conventions

- **Register:** formal *vous*; neutral, plain administrative language (Office québécois de la langue française usage first,
  then the Translation Bureau of Canada). Prefer Canadian forms over European ones (*courriel*, *téléverser*, *clavarder* —
  not *e-mail*, *uploader*, *chatter*).
- **Capitalization:** sentence case, as in the English source — only the first word and proper nouns of a title, heading,
  button or menu item take a capital (*Paramètres régionaux*, not *Paramètres Régionaux*). Product role names are common nouns
  in running text (*le propriétaire de l'organisation*).
- **Typography (checked by the catalog scan test):**
  - non-breaking space U+00A0 before `:` and inside guillemets: `Langue : français`, `« Brouillon »`;
  - narrow non-breaking space U+202F (or U+00A0) before `;`, `?` and `!`: `Voulez-vous continuer ?`;
  - French quotation marks « … » — never `"…"` or `“…”`;
  - apostrophe: the typographic ’ or the plain ' are both accepted; be consistent within a catalog file (the drafts use ').
- **Numbers, dates and times** are never written into messages: pass them as parameters formatted by the shared formatter
  (`useFormatter()`), which applies the user's number and date presets. Plural counts are formatted automatically.
- **Plurals:** French treats 0 and 1 as singular (`{ one: "{count} fiche", other: "{count} fiches" }`; 0 → *0 fiche*).
- **Inclusive writing:** prefer epicene wording (*la personne*, *les membres*, *l'équipe*) over doubled forms; when a role noun
  is unavoidable use the masculine generic of the source term list below. No *·e·s* abbreviations.
- **Gender and agreement of parameters:** a `{name}` parameter is user-authored text; write the sentence so that it does not
  need to agree with it (*Partagé avec : {name}*).
- **Never translated:** stable identifiers and codes (`FORM_TRANSLATIONS_PUBLISHED`, `INVALID_REQUEST`), field keys, IANA zone
  ids (`America/Toronto`), ISO codes, correlation ids, format names (CSV, JSON, PDF), product name *Enterprise Forms*, and
  every user-entered value, record data, document, search term or audit evidence text (CLAUDE.md §4F; C14 invariant 1).
- **Language names** in language pickers are shown in their own language (*English*, *Français*, *Español*, *العربية* …) and
  are not catalog entries.

## 2. Terms

| English | Canadian French | Notes |
|---|---|---|
| 24-hour / 12-hour clock | horloge de 24 heures / de 12 heures |  |
| access | accès (n.m.) | *Accès refusé* |
| access (permission) | autorisation (n.f.) | a permission granted to someone |
| account | compte | |
| action | action | |
| active | actif / active | |
| administration | administration | |
| anchored (archive state) | ancré |  |
| approval | approbation | *demande d'approbation* |
| approve / reject | approuver / refuser | |
| archive (v.) | archiver | *archivé* |
| archive receipt | accusé d'archivage |  |
| attachment | pièce jointe | |
| attestation | attestation |  |
| audit (n.) | audit (n.m.) | *journal d'audit* (audit log), *piste d'audit* (audit trail), *événement d'audit* |
| audit stream | flux d'audit |  |
| auditor (security) | auditeur de sécurité | role *SecurityAuditor* |
| authority (Authorization Authority) | Autorité d'autorisation; l'Autorité | a proper name of the separate security service: capitalized |
| authorization gate | barrière d'autorisation |  |
| back | retour / revenir | button: *Retour* |
| branding | image de marque |  |
| browser | navigateur | *Paramètres du navigateur* |
| business projection / business database | projection métier / base de données métier |  |
| byte units | o, Kio, Mio, Gio | binary multiples; *Mo* only where the source says MB |
| cancel | annuler | |
| change (n.) | modification | *modifications non enregistrées* |
| chunk (upload or import part) | segment |  |
| classification names | Public / Interne / Confidentiel / Restreint |  |
| clear (a value, a row) | effacer / vider | *Vider la rangée* (designer grid) |
| close | fermer | |
| column | colonne | |
| command row only (timeline) | ligne de la commande seulement | avoid *ligne de commande* alone (command line) |
| commit / committed (content) | valider / validé | *contenu validé* |
| comparison / compare | comparaison / comparer | |
| completeness (of translations) | état des traductions |  |
| condition | condition | |
| confirm | confirmer | |
| contributor | contributeur | record role *Contributor* |
| copy | copier / copie | |
| correlation id | identifiant de corrélation | |
| create | créer | |
| credential (technical) | justificatif |  |
| dashboard | tableau de bord | |
| deactivate | désactiver | options are deactivated, never deleted |
| default (organization) | par défaut de l'organisation | *Utiliser la valeur par défaut (paramètres de l'organisation)* |
| delete | supprimer | permanent or soft delete of an item |
| description | description | |
| designer (role) | concepteur | role *Designer*; *concepteur de formulaires* |
| designer (tool) | concepteur de formulaires | PG-029 |
| details | détails | |
| digest / fingerprint | empreinte |  |
| display language (form) | langue d'affichage du formulaire | distinct from the interface language |
| document | document | |
| download | télécharger | |
| draft | brouillon (n.m.) | *Enregistrer le brouillon* |
| dropdown | liste déroulante | |
| dry run (import) | simulation | the only term: never *essai à blanc* |
| duplicate (n.) | doublon |  |
| duplicate (v.) | dupliquer | |
| edit | modifier | |
| effective (command state) | en vigueur |  |
| eligibility | admissibilité |  |
| email | courriel | |
| empty | vide | |
| enable / disable | activer / désactiver | |
| entry (repeating) | entrée | *Autoriser plusieurs entrées* |
| error | erreur | |
| expire / expiry | expirer / expiration | |
| export (n. / v.) | exportation / exporter | *Centre d'exportation* |
| fail closed | fermeture sécuritaire |  |
| fallback (language) | langue de repli |  |
| field | champ | |
| file | fichier | |
| filter | filtre / filtrer | |
| form | formulaire | |
| group (repeating) | groupe répétitif | |
| help text | texte d'aide | |
| hidden | masqué | |
| history | historique | |
| import (n. / v.) | importation / importer | *Centre d'importation* |
| incident reference | référence de l'incident |  |
| interface language | langue de l'interface | |
| job | tâche | background job |
| journal-backed | appuyé par le journal |  |
| key custody / key custodian | garde des clés / gardien des clés |  |
| label | libellé | field label |
| language | langue | |
| layout | disposition | form layout; *mise en page* only for printing |
| lifecycle | cycle de vie |  |
| list | liste | |
| loading | chargement | *Chargement…* |
| lossy (CSV) | avec perte |  |
| lower / upper bound | borne inférieure / supérieure |  |
| manager (share role) | gestionnaire | record role *Manager* |
| manifest / seal | manifeste / sceau |  |
| manifest digest | condensé du manifeste |  |
| mapping (import) | mise en correspondance | *Ne pas importer* is the option name; not *correspondance* alone |
| mark as reviewed | marquer comme revue |  |
| member | membre | |
| membership (organization) / (team) | adhésion / appartenance à l'équipe |  |
| membership request | demande d'adhésion |  |
| move | déplacer | *Déplacer vers le haut / le bas* |
| name | nom | |
| new | nouveau / nouvelle | |
| notification | notification | |
| objection / object (v.) | opposition / s'opposer |  |
| onboarding (organization) | intégration | *demande d'intégration* |
| option | option | |
| option list | liste d'options | |
| optional | facultatif | |
| organization | organisation | the tenant |
| organization owner | propriétaire de l'organisation | role *OrganizationOwner* |
| owner | propriétaire | record owner |
| owner recovery / recovery case | récupération des propriétaires / dossier de récupération | not *rétablissement* |
| ownership transfer | transfert de propriété | |
| page | page | *Page précédente / suivante* |
| passkey | clé d'accès | FIDO2 passkey |
| permission | autorisation | |
| placeholder | texte indicatif |  |
| plaintext | texte clair |  |
| Platform Console / Platform Operator | Console de plateforme / opérateur de plateforme | the Console is a product name: capitalized |
| Platform Operators (collective) | opérateurs de la plateforme |  |
| preferences | préférences | |
| preview | aperçu | |
| principal (security) | entité de sécurité |  |
| projection | projection |  |
| provision a key | créer une clé |  |
| publish | publier | *Publier la version* |
| published | publié | |
| quarantine | quarantaine | |
| read-only | lecture seule | |
| readable field | champ lisible |  |
| reader | lecteur | record role *Reader* |
| rebound (authorization) | liée de nouveau |  |
| reconciliation | rapprochement | not *réconciliation* |
| record | fiche (n.f.) | a form record; chosen over *enregistrement* to avoid *Enregistrer l'enregistrement* |
| recorded (evidence) | consigné |  |
| redaction (audit) | caviardage | *non affiché en vertu de la politique* for "withheld by policy" |
| related form list | liste de formulaires liés | |
| remove (from the layout) | retirer | un-place, never delete data |
| rename | renommer | |
| replacement owner | propriétaire remplaçant |  |
| required | obligatoire | |
| restore | restaurer | |
| revision | révision | |
| revoke / revocation | révoquer / révocation | |
| role | rôle | |
| row (designer grid) | rangée | |
| row (table, import file) | ligne | |
| rule | règle | |
| save | enregistrer | |
| scan (malware) | analyse antimaliciel | |
| search | rechercher / recherche | |
| section | section | |
| security | sécurité | |
| security administrator | administrateur de la sécurité | role *SecurityAdministrator* |
| security key | clé de sécurité | |
| select / choose | sélectionner / choisir | |
| settings | paramètres | *Paramètres régionaux* |
| share (n.) | partage | *Modifier le partage* |
| share (v.) | partager | |
| sign in / sign out | se connecter / se déconnecter | |
| signing key | clé de signature |  |
| source changed (translation) | texte source modifié |  |
| source language | langue source | form source language |
| source record key | clé de fiche source |  |
| span (columns) | largeur (en colonnes) | *Largeur : 2 colonnes* |
| statement (approval or page statement) | énoncé |  |
| status | état | |
| step-up authentication | authentification renforcée | *Une authentification renforcée est requise* |
| submit | soumettre | |
| support call-back | rappel par le soutien |  |
| system administrator | administrateur système | role *SystemAdministrator* |
| team | équipe | |
| team administrator | administrateur d'équipe | |
| time zone | fuseau horaire | |
| title | titre | |
| translation | traduction | form translations (PG-036) |
| undo / redo | annuler / rétablir | |
| unsaved | non enregistré | |
| upload | téléverser / téléversement | Canadian usage |
| Upload Center | Centre de téléversement |  |
| user | utilisateur | prefer *personne* where natural |
| validation | validation | |
| value | valeur | |
| verification method | méthode de vérification |  |
| version | version | |
| view (v.) | afficher / consulter | |
| waiting period | délai d'attente |  |
| warning | avertissement | |
| withheld by policy | non affiché en vertu de la politique | not *retenu* |
