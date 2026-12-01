import type { LayoutChangeDetailResponse, PublishImpactResponse } from "@enterpriseforms/api-client";
import { languageDirection } from "@enterpriseforms/i18n";
import { useText } from "./i18n";
import { LanguageName, fragments, slot } from "./languageName";

/**
 * D9-9a (Phase C14 §3.4/§3.7; AC-C14-11): translation changes in the semantic layout comparison and the publish review. The
 * server compares translations by stable ids and language (`languageCode`); this module only words them. A translated text is
 * shown in its own language (`lang`/`dir` of `languageCode`), bidi-isolated; an option is named by its source label.
 */

export const TRANSLATION_ASPECTS = ["TitleTranslation", "DescriptionTranslation", "LabelTranslation", "HelpTextTranslation", "PlaceholderTranslation", "OptionLabelTranslation"] as const;
export type TranslationAspect = (typeof TRANSLATION_ASPECTS)[number];

export function isTranslationAspect(aspect: string): aspect is TranslationAspect | "SourceLanguage" {
  return aspect === "SourceLanguage" || (TRANSLATION_ASPECTS as readonly string[]).includes(aspect);
}

/** A translated text in its own language, bidi-isolated (quoted by the surrounding interface text's punctuation). */
function TranslatedText({ text, language }: { text: string; language: string }) {
  return (
    <q lang={language} dir={languageDirection(language)}>
      {text}
    </q>
  );
}

/**
 * The sentence for one translation or source-language detail, or `null` for any other aspect (the caller words those). Use as
 * `translationDetail(detail) ?? describeDetail(detail)`.
 */
export function TranslationDetail({ detail }: { detail: LayoutChangeDetailResponse }) {
  const t = useText();
  if (detail.aspect === "SourceLanguage") {
    return <>{fragments(t("translationEditor.aspect.sourceLanguage", { before: slot("before"), after: slot("after") }), { before: <LanguageName code={detail.before ?? ""} />, after: <LanguageName code={detail.after ?? ""} /> })}</>;
  }
  if (!(TRANSLATION_ASPECTS as readonly string[]).includes(detail.aspect)) {
    return null;
  }
  const language = detail.languageCode ?? "";
  const aspect = t(`translationEditor.aspect.${detail.aspect as TranslationAspect}`);
  const nodes = {
    language: <LanguageName code={language} />,
    before: detail.before ? <TranslatedText text={detail.before} language={language} /> : null,
    after: detail.after ? <TranslatedText text={detail.after} language={language} /> : null,
  };
  const key = detail.before === null || detail.before === undefined ? "translationEditor.aspect.added" : detail.after === null || detail.after === undefined ? "translationEditor.aspect.removed" : "translationEditor.aspect.changed";
  return (
    <>
      {fragments(t(key, { aspect, language: slot("language"), before: slot("before"), after: slot("after") }), nodes)}
      {detail.aspect === "OptionLabelTranslation" && detail.subject ? (
        <>
          {" "}
          {fragments(t("translationEditor.aspect.option", { option: slot("option") }), { option: <bdi>{detail.subject}</bdi> })}
        </>
      ) : null}
    </>
  );
}

/** `detail` as a translation sentence when it is a translation aspect (D9-9a), otherwise `null`. */
export function translationDetail(detail: LayoutChangeDetailResponse) {
  return isTranslationAspect(detail.aspect) ? <TranslationDetail detail={detail} /> : null;
}

/**
 * Publish review (D9-9a, OD-C14-6 A): the draft's source language and per-language completeness. Publishing with missing
 * translations is allowed. Counts only; no translated text is shown here.
 */
export function TranslationCompletenessSummary({ impact }: { impact: Pick<PublishImpactResponse, "sourceLanguage" | "translationCompleteness"> }) {
  const t = useText();
  const languages = impact.translationCompleteness ?? [];
  return (
    <section className="flex flex-col gap-2" aria-labelledby="publish-translations-heading" data-publish-translations>
      <h4 id="publish-translations-heading" className="m-0 text-base font-semibold">
        {t("translationEditor.publish.title")}
      </h4>
      <p className="m-0 text-sm">{fragments(t("translationEditor.publish.source", { language: slot("language") }), { language: <LanguageName code={impact.sourceLanguage} /> })}</p>
      {languages.length === 0 ? (
        <p className="m-0 text-sm text-muted">{t("translationEditor.publish.none")}</p>
      ) : (
        <ul className="m-0 flex list-disc flex-col gap-1 ps-5 text-sm" aria-label={t("translationEditor.publish.listLabel")}>
          {languages.map((entry) => (
            <li key={entry.languageCode} data-language={entry.languageCode}>
              {fragments(t("translationEditor.publish.language", { language: slot("language"), translated: Number(entry.translatedTextCount), count: Number(entry.translatableTextCount) }), { language: <LanguageName code={entry.languageCode} /> })}
            </li>
          ))}
        </ul>
      )}
      {languages.length > 0 ? <p className="m-0 text-sm text-muted">{t("translationEditor.publish.note")}</p> : null}
    </section>
  );
}
