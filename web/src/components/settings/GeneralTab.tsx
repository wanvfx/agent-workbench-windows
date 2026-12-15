import { Appearance } from "../Appearance";
import { KeepAwakeToggles } from "../KeepAwakeToggles";
import { LanguagePicker } from "./LanguagePicker";
import { NotifyToggle } from "../NotifyToggle";
import { SuggestToggle } from "../SuggestToggle";
import type { Language } from "../../i18n/language";
import { useT } from "../../i18n";

// Preferences that apply at once: the same controls as the header's ⋯ menu.
export function GeneralTab({
  language,
  onLanguage,
}: {
  language: Language;
  onLanguage: (l: Language) => void;
}) {
  const t = useT();
  return (
    <>
      <section className="settings-section">
        <h3>{t("settings.language")}</h3>
        <p className="subtle">{t("settings.languageHint")}</p>
        <LanguagePicker language={language} onChange={onLanguage} />
      </section>
      <section className="settings-section">
        <h3>{t("settings.appearance")}</h3>
        <p className="subtle">{t("settings.appearanceHint")}</p>
        <Appearance />
      </section>
      <section className="settings-section">
        <h3>{t("settings.notify")}</h3>
        <NotifyToggle />
        <SuggestToggle />
      </section>
      <section className="settings-section">
        <h3>{t("settings.computer")}</h3>
        <p className="subtle">{t("settings.computerHint")}</p>
        <KeepAwakeToggles />
      </section>
    </>
  );
}
