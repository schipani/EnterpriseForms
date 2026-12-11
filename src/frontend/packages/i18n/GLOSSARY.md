# Canadian English and Canadian French glossary — Enterprise Forms interface text

Bilingual EN-CA ↔ FR-CA terminology glossary. Phase C14 §3.2 (OD-C14-9 A), extended by the permanent owner decision **C-229**
(2026-12-01, `docs/governance/CANADIAN_LANGUAGE_STANDARD.md`): Canadian English (`en-CA`) and Canadian French (`fr-CA`) are the
product language standards. Binding for every `en` and `fr` catalogue of the web application, the shared packages and the
Platform Console, and for user-facing documentation.

**Status of the French terms: Claude-drafted terminology, quality-assured by the C-233 process (fresh-context AI linguistic review,
AI glossary-consistency review and automated checks; `docs/governance/CANADIAN_LANGUAGE_STANDARD.md` §9). There is no human Canadian
French review; nothing here is a human-reviewed or human-certified translation.** No translation service was used. The English
spellings follow Canadian usage (Canadian Oxford Dictionary, *The Canadian Style*); this glossary records the product's choices.

How to read the table in §2: use the term in the *English (en-CA)* and *Canadian French (fr-CA)* columns; the *Avoid* columns
list forms that must not be used in interface text (American spellings, British -ise forms, European French or anglicisms).
The Canadian spelling check (`scripts/ci/check_canadian_spelling.py`) reads this file with the *Avoid* and French columns and
the *italic* French examples excluded. Request additions or changes through the work package that needs them; keep keys and
parameters identical in `en` and `fr`.

## 1. Conventions

### 1.1 Canadian English (`en-CA`)

- **Spelling:** Canadian, not American and not British: *catalogue*, *centre*, *colour*, *behaviour*, *favourite*,
  *cancelled*, *labelled*, *modelling*, *fulfil*, *licence* (noun) / *license* (verb), *defence*, *grey*, *enrol*, *cheque*,
  *metre*, *litre*, *dialogue* — with the -ize / -ization endings (*organization*, *authorization*, *localization*,
  *recognize*). The full rule table is in `docs/governance/CANADIAN_LANGUAGE_STANDARD.md` §3.
- **Technical identifiers never change:** keys, codes, routes, property and class names, ARIA roles (`dialog`), CSS names
  (`color-scheme`), third-party and brand names, quotations and user-authored text keep their exact spelling.
- **Capitalization:** sentence case for headings, buttons and menu items; page and product names keep their capitals
  (*Import Centre*, *Export Centre*, *Help Centre*, *Upload Centre*, *Platform Console*, *Authorization Authority*).

### 1.2 Canadian French (`fr-CA`)

- **Register:** formal *vous*; neutral, plain administrative language (Office québécois de la langue française usage first,
  then the Translation Bureau of Canada). Prefer Canadian forms over European ones (*courriel*, *téléverser*, *clavarder* —
  not *e-mail*, *uploader*, *chatter*).
- **Capitalization:** sentence case, as in the English source — only the first word and proper nouns of a title, heading,
  button or menu item take a capital (*Paramètres régionaux*, not *Paramètres Régionaux*). Product role names are common nouns
  in running text (*le propriétaire de l'organisation*).
- **Typography (checked by the catalogue scan test):**
  - non-breaking space U+00A0 before `:` and inside guillemets: `Langue : français`, `« Brouillon »`;
  - narrow non-breaking space U+202F (or U+00A0) before `;`, `?` and `!`: `Voulez-vous continuer ?`;
  - French quotation marks « … » — never `"…"` or `“…”`;
  - apostrophe: the typographic ’ or the plain ' are both accepted; be consistent within a catalogue file (the drafts use ').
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
  are not catalogue entries.

## 2. Terms

| English (en-CA) | Avoid in English | Canadian French (fr-CA) | Avoid in French | Notes |
|---|---|---|---|---|
| 24-hour / 12-hour clock | | horloge de 24 heures / de 12 heures | |  |
| access | | accès (n.m.) | | *Accès refusé* |
| access (permission) | | autorisation (n.f.) | | a permission granted to someone |
| account | | compte | |  |
| action | | action | |  |
| active | | actif / active | |  |
| administration | | administration | |  |
| anchored (archive state) | | ancré | |  |
| approval | | approbation | | *demande d'approbation* |
| approve / reject | | approuver / refuser | |  |
| archive (v.) | | archiver | | *archivé* |
| archive receipt | | accusé d'archivage | |  |
| attachment | | pièce jointe | |  |
| attestation | | attestation | |  |
| audit (n.) | | audit (n.m.) | | *journal d'audit* (audit log), *piste d'audit* (audit trail), *événement d'audit* |
| audit stream | | flux d'audit | |  |
| auditor (security) | | auditeur de sécurité | | role *SecurityAuditor* |
| authority (Authorization Authority) | `authorization authority (lower case)` | Autorité d'autorisation; l'Autorité | `autorité (lower case)` | a proper name of the separate security service: capitalized in both languages |
| authorization gate | | barrière d'autorisation | |  |
| available (state of a catalogue option) | | disponible | | the state of an option the organization lets members choose; not *offert(e)*; the verb is *activer* / *désactiver* (an option is *activée*, *désactivée par l'organisation*) |
| back | | retour / revenir | | button: *Retour* |
| behaviour | `behavior` | comportement |  | *Règles et comportement du champ* |
| branding | | image de marque | |  |
| browser | | navigateur | | *Paramètres du navigateur* |
| built-in list | | liste intégrée | `liste globale` | a list supplied by the application; read-only for the organization |
| business projection / business database | | projection métier / base de données métier | `d'affaires` | *base de données métier*, *Lignes métier* |
| byte units | | o, Kio, Mio, Gio | | binary multiples; *Mo* only where the source says MB |
| cancel | | annuler | |  |
| cancelled / cancelling | `canceled`, `canceling` | annulé / annulation |  |  |
| catalogue (field catalogue) | `catalog` | catalogue des champs |  | the Form Designer's list of a form's fields |
| Catalogue Availability | `Catalog Availability` | Disponibilité des catalogues |  | organization-governed option availability (CLAUDE.md §4G) |
| Catalogue Entry | `Catalog Entry` | Entrée de catalogue |  |  |
| Catalogue Management | `Catalog Management` | Gestion des catalogues |  |  |
| Catalogue Value | `Catalog Value` | Valeur de catalogue |  |  |
| change (n.) | | modification | | *modifications non enregistrées* |
| chunk (upload or import part) | | segment | |  |
| classification names | | Public / Interne / Confidentiel / Restreint | |  |
| clear (a value, a row) | | effacer / vider | | *Vider la rangée* (designer grid) |
| close | | fermer | |  |
| colour | `color` | couleur |  | CSS names such as `color-scheme` are code and stay |
| column | | colonne | |  |
| command row only (timeline) | | ligne de la commande seulement | | avoid *ligne de commande* alone (command line) |
| commit / committed (content) | | valider / validé | | *contenu validé* |
| comparison / compare | | comparaison / comparer | |  |
| completeness (of translations) | | état des traductions | |  |
| concept (field concept) | | concept (concept de champ) | | C16 organization search concept; a field is *lié* to a concept (*lier*, *lien*), not *associé* (*association* is the dependency term to avoid) |
| condition | | condition | |  |
| confirm | | confirmer | |  |
| contributor | | contributeur | | record role *Contributor* |
| copy | | copier / copie | |  |
| correlation id | | identifiant de corrélation | `ID de corrélation` | |
| create | | créer | |  |
| credential (technical) | | justificatif | |  |
| dashboard | | tableau de bord | |  |
| deactivate | | désactiver | | options are deactivated, never deleted |
| default (organization) | | par défaut de l'organisation | | *Utiliser la valeur par défaut (paramètres de l'organisation)* |
| dependency (catalogue) | | dépendance | `association` | a parent option that restricts the options of a dependent list; *option parente*, *option dépendante* (not *enfant*); *mise en correspondance* is reserved for import mapping |
| delete | | supprimer | | permanent or soft delete of an item |
| description | | description | |  |
| designer (role) | | concepteur | | role *Designer*; *concepteur de formulaires* |
| designer (tool) | | concepteur de formulaires | | PG-029 |
| details | | détails | |  |
| dialogue (box) | `dialog (in prose)` | boîte de dialogue |  | the ARIA role `dialog` and component names are code and stay |
| digest / fingerprint | | empreinte | |  |
| display language (form) | | langue d'affichage du formulaire | | distinct from the interface language |
| document | | document | |  |
| download | | télécharger | | upload is *téléverser*, never *télécharger* |
| draft | | brouillon (n.m.) | | *Enregistrer le brouillon* |
| dropdown | | liste déroulante | |  |
| dry run (import) | | simulation | `essai à blanc` | the only term |
| duplicate (n.) | | doublon | |  |
| duplicate (v.) | | dupliquer | |  |
| edit | | modifier | |  |
| effective (command state) | | en vigueur | |  |
| eligibility | | admissibilité | |  |
| email | `e-mail` | courriel | `e-mail`, `mail`, `courrier électronique` | *adresse de courriel* |
| empty | | vide | |  |
| enable / disable | | activer / désactiver | |  |
| entry (repeating) | | entrée | | *Autoriser plusieurs entrées* |
| error | | erreur | |  |
| expire / expiry | | expirer / expiration | |  |
| export (n. / v.) | | exportation / exporter | | *Centre d'exportation* |
| Export Centre | `Export Center` | Centre d'exportation |  | page name: capitalized |
| fail closed | | fermeture sécuritaire | |  |
| fallback (language) | | langue de repli | |  |
| favourite | `favorite` | favori |  |  |
| field | | champ | |  |
| file | | fichier | |  |
| filter | | filtre / filtrer | |  |
| form | | formulaire | |  |
| group (repeating) | | groupe répétitif | |  |
| Help Centre | `Help Center` | Centre d'aide |  | page name: capitalized |
| help text | | texte d'aide | |  |
| hidden | | masqué | |  |
| history | | historique | |  |
| identifier (id) |  | identifiant | `ID` | *Identifiant de la fiche*; Microsoft Entra's own *ID d'objet* (object ID) and the brand *Microsoft Entra ID* stay |
| import (n. / v.) | | importation / importer | | *Centre d'importation* |
| Import Centre | `Import Center` | Centre d'importation |  | page name: capitalized |
| incident reference | | référence de l'incident | |  |
| interface language | | langue de l'interface | |  |
| job | | tâche | | background job |
| journal-backed | | appuyé par le journal | |  |
| key custody / key custodian | | garde des clés / gardien des clés | |  |
| label | | libellé | `étiquette (for a field label)` | field label; Canadian English doubles the l: *labelled*, *labelling* |
| language | | langue | |  |
| layout | | disposition | | form layout; *mise en page* only for printing |
| licence (n.) / *license* (v.) | `license (n.)` | licence (n.f.) |  |  |
| lifecycle | | cycle de vie | |  |
| list | | liste | |  |
| list option | | option | | an entry of a list or catalogue (not *élément*); *choisir* is the verb, *choix* only means the choice a person made |
| loading | | chargement | | *Chargement…* |
| lossy (CSV) | | avec perte | |  |
| lower / upper bound | | borne inférieure / supérieure | |  |
| manager (share role) | | gestionnaire | | record role *Manager* |
| manifest / seal | | manifeste / sceau | |  |
| manifest digest | | condensé du manifeste | |  |
| mapping (import) | | mise en correspondance | `correspondance (alone)` | *Mettre en correspondance la source*; *Ne pas importer* is the option name |
| mark as reviewed | | marquer comme revue | |  |
| member | | membre | |  |
| membership (organization) / (team) | | adhésion / appartenance à l'équipe | |  |
| membership request | | demande d'adhésion | |  |
| move | | déplacer | | *Déplacer vers le haut / le bas* |
| name | | nom | |  |
| new | | nouveau / nouvelle | |  |
| notification | | notification | |  |
| objection / object (v.) | | opposition / s'opposer | |  |
| onboarding (organization) | | intégration | | *demande d'intégration* |
| option | | option | |  |
| option list | | liste d'options | |  |
| optional | | facultatif | |  |
| organization | `organisation` | organisation | | the tenant; Canadian English keeps -ize/-ization |
| Organization Catalogue(s) | `Organization Catalog(s)` | Catalogue(s) de l'organisation |  | Canadian English keeps *organization* with a z |
| organization owner | | propriétaire de l'organisation | | role *OrganizationOwner* |
| owner | | propriétaire | | record owner |
| owner recovery / recovery case | | récupération des propriétaires / dossier de récupération | `rétablissement` | |
| ownership transfer | | transfert de propriété | |  |
| page | | page | | *Page précédente / suivante* |
| passkey | | clé d'accès | | FIDO2 passkey |
| PIN (document) | | NIP (n.m.) | `code PIN`, `numéro d'identification personnel` | a 6 to 12 digit code that unlocks a Protected document (BL-DOCSEC-01 DS-2b); distinct from the record passphrase |
| Secured / Protected (document security level) | | sécurisé / protégé | | levels of a document; *Document protégé*, *Niveau de sécurité* |
| passphrase (record challenge) | | phrase de passe (n.f.) | | record access challenge (§4C.5, Phase C15); distinct from a sign-in password (mot de passe) |
| permission | | autorisation | |  |
| placeholder | | texte indicatif | |  |
| plaintext | | texte clair | |  |
| Platform Console / Platform Operator | | Console de plateforme / opérateur de plateforme | | the Console is a product name: capitalized |
| Platform Operators (collective) | | opérateurs de la plateforme | |  |
| preferences | | préférences | |  |
| preview | | aperçu | |  |
| principal (security) | | entité de sécurité | |  |
| projection | | projection | |  |
| provision a key | | créer une clé | |  |
| publish | | publier | | *Publier la version* |
| published | | publié | |  |
| quarantine | | quarantaine | |  |
| read-only | | lecture seule | |  |
| readable field | | champ lisible | |  |
| reader | | lecteur | | record role *Reader* |
| rebound (authorization) | | liée de nouveau | |  |
| reconciliation | | rapprochement | `réconciliation` | |
| record | | fiche (n.f.) | `enregistrement (for a record)` | a form record; *enregistrement* is kept for the act of saving (*avant l'enregistrement*) |
| recorded (evidence) | | consigné | |  |
| redaction (audit) | | caviardage | | *non affiché en vertu de la politique* for "withheld by policy" |
| related form list | | liste de formulaires liés | |  |
| remove (from the layout) | | retirer | | un-place, never delete data |
| rename | | renommer | |  |
| replacement owner | | propriétaire remplaçant | |  |
| required | | obligatoire | |  |
| restore | | restaurer | |  |
| revision | | révision | |  |
| revoke / revocation | | révoquer / révocation | |  |
| role | | rôle | |  |
| row (designer grid) | | rangée | |  |
| row (table, import file) | | ligne | |  |
| rule | | règle | |  |
| save | | enregistrer | |  |
| scan (malware) | | analyse antimaliciel | |  |
| search | | rechercher / recherche | |  |
| section | | section | |  |
| security | | sécurité | |  |
| security administrator | | administrateur de la sécurité | | role *SecurityAdministrator* |
| security key | | clé de sécurité | |  |
| select / choose | | sélectionner / choisir | |  |
| settings | | paramètres | | *Paramètres régionaux* |
| share (n.) | | partage | | *Modifier le partage* |
| share (v.) | | partager | |  |
| sign in / sign out | `log in`, `log out` | se connecter / se déconnecter | `login`, `se loguer` | |
| sign-in (n.) | `login (n.)` | connexion | `login` |  |
| signing key | | clé de signature | |  |
| source changed (translation) | | texte source modifié | |  |
| source language | | langue source | | form source language |
| source record key | | clé de fiche source | |  |
| span (columns) | | largeur (en colonnes) | | *Largeur : 2 colonnes* |
| statement (approval or page statement) | | énoncé | |  |
| status | | état | |  |
| step-up authentication | | authentification renforcée | | *Une authentification renforcée est requise* |
| submit | | soumettre | |  |
| support call-back | | rappel par le soutien | |  |
| system administrator | | administrateur système | | role *SystemAdministrator* |
| team | | équipe | |  |
| team administrator | | administrateur d'équipe | |  |
| time zone | | fuseau horaire | |  |
| title | | titre | |  |
| translation | | traduction | | form translations (PG-036) |
| undo / redo | | annuler / rétablir | |  |
| unlock (v.) / unlock (n.) | | déverrouiller / déverrouillage (n.m.) | `débarrer` | record passphrase unlock (Phase C15): *Déverrouiller la fiche* |
| unsaved | | non enregistré | |  |
| upload | | téléverser / téléversement | `télécharger`, `uploader`, `charger` | Canadian usage |
| Upload Centre | `Upload Center` | Centre de téléversement | | page name: capitalized |
| user | | utilisateur | | prefer *personne* where natural |
| validation | | validation | |  |
| value | | valeur | |  |
| verification method | | méthode de vérification | |  |
| version | | version | |  |
| view (v.) | | afficher / consulter | |  |
| waiting period | | délai d'attente | |  |
| warning | | avertissement | |  |
| withheld by policy | | non affiché en vertu de la politique | `retenu` | |
