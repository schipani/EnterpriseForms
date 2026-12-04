import type { HelpArea } from "../../types";
import { administration as administrationEn } from "./administration.en";
import { administration as administrationFr } from "./administration.fr";
import { basics as basicsEn } from "./basics.en";
import { basics as basicsFr } from "./basics.fr";
import { documents as documentsEn } from "./documents.en";
import { documents as documentsFr } from "./documents.fr";
import { exchange as exchangeEn } from "./exchange.en";
import { exchange as exchangeFr } from "./exchange.fr";
import { forms as formsEn } from "./forms.en";
import { forms as formsFr } from "./forms.fr";
import { offboarding as offboardingEn } from "./offboarding.en";
import { offboarding as offboardingFr } from "./offboarding.fr";
import { records as recordsEn } from "./records.en";
import { records as recordsFr } from "./records.fr";
import { search as searchEn } from "./search.en";
import { search as searchFr } from "./search.fr";
import { security as securityEn } from "./security.en";
import { security as securityFr } from "./security.fr";
import { sharing as sharingEn } from "./sharing.en";
import { sharing as sharingFr } from "./sharing.fr";

/** The articles of release 2026.12. A new area is one file per language, added here. */
export const areasEn: readonly HelpArea[] = [basicsEn, formsEn, recordsEn, sharingEn, documentsEn, searchEn, administrationEn, securityEn, exchangeEn, offboardingEn];
export const areasFr: readonly HelpArea[] = [basicsFr, formsFr, recordsFr, sharingFr, documentsFr, searchFr, administrationFr, securityFr, exchangeFr, offboardingFr];
