// The language switch, in Settings → General.
//
// It is a plain select rather than a list of buttons: the list is short and
// grows with every language added, and a select shows the current one in its
// own script ("简体中文") which is what a reader looks for. The change is
// immediate and remembered (i18n/language.ts), so no Save button.
import { LANGUAGES, type Language } from "../../i18n/language";
import { useT } from "../../i18n";

export function LanguagePicker({
  language,
  onChange,
}: {
  language: Language;
  onChange: (l: Language) => void;
}) {
  const t = useT();
  return (
    <label className="language-picker">
      <span>{t("settings.language")}</span>
      <select
        value={language}
        onChange={(e) => onChange(e.target.value as Language)}
        aria-label={t("settings.language")}
      >
        {LANGUAGES.map((l) => (
          <option key={l.code} value={l.code}>
            {l.native}
          </option>
        ))}
      </select>
    </label>
  );
}
