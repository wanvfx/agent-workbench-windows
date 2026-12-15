import { Check, ChevronRight } from "lucide-react";
import { useTheme } from "../theme";
import { THEMES, type Palette } from "../themes";
import { UI_LANGUAGES, useI18n } from "../i18n";

const MODES = [
  { id: "system", label: "mode.system" },
  { id: "light", label: "mode.light" },
  { id: "dark", label: "mode.dark" },
] as const;

// A small preview drawn in the theme's own colors (current mode): its
// background, text, and three of its syntax colors.
export function ThemeSwatch({ id }: { id: Palette }) {
  return (
    <span className="theme-swatch" data-palette={id} aria-hidden="true">
      Aa
      <i />
      <i />
      <i />
    </span>
  );
}

// Mode, theme and interface language for the header's ⋯ menu. All apply at
// once and are remembered per browser.
export function Appearance() {
  const { theme, setTheme, palette, setPalette } = useTheme();
  const { uiLanguage, setUiLanguage, t } = useI18n();
  const current = THEMES.find((x) => x.id === palette) ?? THEMES[0];
  return (
    <div className="appearance">
      <span className="menu-label" id="appearance-mode">
        {t("appearance.mode")}
      </span>
      <div
        className="mode-toggle"
        role="group"
        aria-labelledby="appearance-mode"
      >
        {MODES.map((m) => (
          <button
            key={m.id}
            type="button"
            aria-pressed={theme === m.id}
            onClick={() => setTheme(m.id)}
          >
            {t(m.label)}
          </button>
        ))}
      </div>
      <span className="menu-label" id="appearance-language">
        {t("appearance.language")}
      </span>
      <div
        className="mode-toggle language-toggle"
        role="group"
        aria-labelledby="appearance-language"
      >
        {UI_LANGUAGES.map(([v, label]) => (
          <button
            key={v}
            type="button"
            aria-pressed={uiLanguage === v}
            onClick={() => setUiLanguage(v)}
          >
            {label}
          </button>
        ))}
      </div>
      <details className="theme-picker">
        <summary>
          <span className="menu-label">{t("appearance.theme")}</span>
          <ThemeSwatch id={current.id} />
          <span className="theme-current">{t(current.nameKey)}</span>
          <ChevronRight size={14} className="theme-chevron" />
        </summary>
        <div className="theme-list" role="group" aria-label={t("appearance.theme")}>
          {THEMES.map((x) => (
            <button
              key={x.id}
              type="button"
              aria-pressed={palette === x.id}
              title={t(x.descriptionKey)}
              onClick={() => setPalette(x.id)}
            >
              <ThemeSwatch id={x.id} />
              <span className="theme-name">{t(x.nameKey)}</span>
              {palette === x.id && <Check size={14} />}
            </button>
          ))}
        </div>
      </details>
    </div>
  );
}
