// Color themes. Each has a light and a dark palette in themes.css; the mode
// (light, dark, system) is chosen separately. public/theme-init.js applies the
// stored theme before the first paint and keeps its own copy of the ids.
export const THEMES = [
  {
    id: "default",
    name: "Default",
    description: "Neutral interface; each agent keeps its own CLI's colors",
    nameKey: "themes.default.name",
    descriptionKey: "themes.default.description",
  },
  {
    id: "everforest",
    name: "Everforest",
    description: "Soft greens on warm paper, made to be easy on the eyes",
    nameKey: "themes.everforest.name",
    descriptionKey: "themes.everforest.description",
  },
  {
    id: "gruvbox",
    name: "Gruvbox",
    description: "Warm retro tones, soft contrast",
    nameKey: "themes.gruvbox.name",
    descriptionKey: "themes.gruvbox.description",
  },
  {
    id: "solarized",
    name: "Solarized",
    description: "Tuned contrast, the same accents in light and dark",
    nameKey: "themes.solarized.name",
    descriptionKey: "themes.solarized.description",
  },
  {
    id: "paper",
    name: "Paper",
    description: "Sepia for reading, low in blue light",
    nameKey: "themes.paper.name",
    descriptionKey: "themes.paper.description",
  },
  {
    id: "catppuccin",
    name: "Catppuccin",
    description: "Pastels: Latte and Mocha",
    nameKey: "themes.catppuccin.name",
    descriptionKey: "themes.catppuccin.description",
  },
  {
    id: "rose-pine",
    name: "Rosé Pine",
    description: "Muted rose and pine: Dawn and Moon",
    nameKey: "themes.rose-pine.name",
    descriptionKey: "themes.rose-pine.description",
  },
  {
    id: "nord",
    name: "Nord",
    description: "Arctic blue-grey",
    nameKey: "themes.nord.name",
    descriptionKey: "themes.nord.description",
  },
  {
    id: "tokyo-night",
    name: "Tokyo Night",
    description: "Deep blue: Day and Storm",
    nameKey: "themes.tokyo-night.name",
    descriptionKey: "themes.tokyo-night.description",
  },
  {
    id: "darcula",
    name: "Darcula",
    description: "JetBrains' classic dark, with IntelliJ Light",
    nameKey: "themes.darcula.name",
    descriptionKey: "themes.darcula.description",
  },
] as const;

export type Palette = (typeof THEMES)[number]["id"];

export function isPalette(v: unknown): v is Palette {
  return THEMES.some((t) => t.id === v);
}
