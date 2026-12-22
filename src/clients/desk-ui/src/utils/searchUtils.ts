export const SEARCH_DEBOUNCE_MS = 250;
export const MIN_SERVER_SEARCH_LENGTH = 2;

export function normalizeServerSearchTerm(
  raw?: string,
  minLength: number = MIN_SERVER_SEARCH_LENGTH
): string | undefined {
  if (!raw) {
    return undefined;
  }

  const trimmed = raw.trim();
  if (trimmed.length < minLength) {
    return undefined;
  }

  return trimmed;
}
