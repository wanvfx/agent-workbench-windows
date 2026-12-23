import { Appearance } from "../Appearance";
import { DetailToggles } from "../DetailToggles";
import { KeepAwakeToggles } from "../KeepAwakeToggles";
import { NotifyToggle } from "../NotifyToggle";
import { SuggestToggle } from "../SuggestToggle";
import { useI18n } from "../../i18n";

// Preferences that apply at once: the same controls as the header's ⋯ menu.
export function GeneralTab() {
  const { t } = useI18n();
  return (
    <>
      <section className="settings-section">
        <h3>{t("general.appearance")}</h3>
        <p className="subtle">{t("general.remembered")}</p>
        <Appearance />
      </section>
      <section className="settings-section">
        <h3>{t("general.notifications")}</h3>
        <NotifyToggle />
        <SuggestToggle />
      </section>
      <section className="settings-section">
        <h3>{t("general.conversation")}</h3>
        <p className="subtle">{t("general.conversationHint")}</p>
        <DetailToggles />
      </section>
      <section className="settings-section">
        <h3>{t("general.computer")}</h3>
        <p className="subtle">{t("general.computerHint")}</p>
        <KeepAwakeToggles />
      </section>
    </>
  );
}
