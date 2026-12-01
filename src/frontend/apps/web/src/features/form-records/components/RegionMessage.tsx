import { contentNode, interfaceNode, type FormTextResolver, type ShownText } from "@enterpriseforms/form-renderer";
import { useRenderedLanguage } from "@enterpriseforms/i18n";
import { FORM_NAME_SLOT } from "../../form-catalog";

/**
 * An interface message shown inside the form region that names a form element (a related list or document collection label).
 * Phase C14 §3.6 ("mixed language on one page"): the label is form content in the form display language (marked with its own
 * `lang`/`dir` when it is a fallback), the rest of the message is interface text marked with the interface language when that
 * differs from the region's. Pass the message with `FORM_NAME_SLOT` as its label parameter.
 */
export function RegionMessage({ message, label, fallbackLabel, text }: { message: string; label: ShownText | null; fallbackLabel: string; text: FormTextResolver }) {
  const interfaceLanguage = useRenderedLanguage();
  const region = text.region.lang;
  const [before = "", ...rest] = message.split(FORM_NAME_SLOT);
  const after = rest.join("");
  return (
    <>
      {before ? interfaceNode(before, interfaceLanguage, region) : null}
      {rest.length === 0 ? null : label ? contentNode(label, region) : interfaceNode(fallbackLabel, interfaceLanguage, region)}
      {after ? interfaceNode(after, interfaceLanguage, region) : null}
    </>
  );
}
