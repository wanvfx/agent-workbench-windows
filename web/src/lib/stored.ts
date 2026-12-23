// Local-storage helpers shared by the wiki view and the settings it keeps:
// a JSON object under one key, with a missing or broken entry read as empty
// rather than thrown. The sidebar keeps its own copy of the same idea; this
// one is generic because the wiki stores booleans and widths alike.

export function readStored<T>(key: string): T {
  try {
    return JSON.parse(localStorage.getItem(key) || "{}") as T;
  } catch {
    return {} as T;
  }
}

export function writeStored(key: string, k: string, v: unknown): void {
  try {
    const stored = readStored<Record<string, unknown>>(key);
    stored[k] = v;
    localStorage.setItem(key, JSON.stringify(stored));
  } catch {
    // A full or disabled storage is not a reason to fail the view.
  }
}
