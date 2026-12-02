import type { ValidationTranslation } from "./types";

/** Hindi. Status: Claude-drafted Development/Test text; its human review before production stays with C19 (C-233 covers French only). */
export const hi: ValidationTranslation = {
  required: "{label} आवश्यक है",
  maxLength: "{label} में अधिकतम {count} वर्ण हो सकते हैं",
  minLength: "{label} में कम से कम {count} वर्ण होने चाहिए",
  pattern: "{label} आवश्यक प्रारूप से मेल नहीं खाता",
  wholeNumber: "{label} एक पूर्ण संख्या होनी चाहिए",
  minimumValue: "{label} कम से कम {minimum} होना चाहिए",
  maximumValue: "{label} अधिकतम {maximum} होना चाहिए",
  decimal: "{label} अधिकतम चार दशमलव स्थानों वाली संख्या होनी चाहिए",
  dateFormat: "{label} YYYY-MM-DD प्रारूप में एक तारीख होनी चाहिए",
  dateOnOrAfter: "{label} {date} को या उसके बाद की होनी चाहिए",
  dateOnOrBefore: "{label} {date} को या उससे पहले की होनी चाहिए",
  dateTime: "{label} एक तारीख और समय होना चाहिए",
  uuid: "{label} एक UUID होना चाहिए, जैसे {example}",
  boolean: "{label} चयनित या अचयनित होना चाहिए",
  optionUnknown: "{label} सूचीबद्ध विकल्पों में से एक होना चाहिए",
  optionUnavailable: "{label}: चुना गया विकल्प अब उपलब्ध नहीं है; कोई दूसरा विकल्प चुनें",
  optionDisabledByOrganization: "{label}: चुना गया विकल्प आपके संगठन ने निष्क्रिय कर दिया है; कोई दूसरा विकल्प चुनें",
  numberAmbiguous: "{label} को दो अलग-अलग संख्याओं के रूप में पढ़ा जा सकता है; इसे हज़ार विभाजक के बिना, या दशमलव विभाजक के बाद एक और अंक के साथ लिखें",
  dependentUnavailable: "{label}: यह चयन {parent} के चुने गए मान के लिए उपलब्ध नहीं है; कोई दूसरा विकल्प चुनें",
  entriesMinimum: { one: "{title} में कम से कम {count} प्रविष्टि आवश्यक है", other: "{title} में कम से कम {count} प्रविष्टियाँ आवश्यक हैं" },
  entriesMaximum: { one: "{title} में अधिकतम {count} प्रविष्टि हो सकती है", other: "{title} में अधिकतम {count} प्रविष्टियाँ हो सकती हैं" },
  inEntry: "{message} (प्रविष्टि {number})",
  dateTimeGap: "उस तारीख को {zone} में यह समय मौजूद नहीं है (घड़ियाँ आगे की जाती हैं)। कोई दूसरा समय चुनें।",
  dateTimeAmbiguous: "उस तारीख को {zone} में यह समय दो बार आता है (घड़ियाँ पीछे की जाती हैं)। चुनें कि आपका आशय कौन-सा है।",
};
