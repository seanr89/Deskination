import { describe, expect, it } from 'vitest';
import {
  MIN_SERVER_SEARCH_LENGTH,
  SEARCH_DEBOUNCE_MS,
  normalizeServerSearchTerm,
} from '../searchUtils';

describe('searchUtils', () => {
  it('exports sensible default constants', () => {
    expect(SEARCH_DEBOUNCE_MS).toBeGreaterThanOrEqual(200);
    expect(MIN_SERVER_SEARCH_LENGTH).toBe(2);
  });

  it('returns undefined for empty, whitespace, or undefined terms', () => {
    expect(normalizeServerSearchTerm(undefined)).toBeUndefined();
    expect(normalizeServerSearchTerm('')).toBeUndefined();
    expect(normalizeServerSearchTerm('   ')).toBeUndefined();
  });

  it('suppresses terms shorter than the minimum length after trimming', () => {
    expect(normalizeServerSearchTerm('a')).toBeUndefined();
    expect(normalizeServerSearchTerm('  a  ')).toBeUndefined();
  });

  it('trims and returns terms meeting the minimum length', () => {
    expect(normalizeServerSearchTerm('ab')).toBe('ab');
    expect(normalizeServerSearchTerm('  LDN-401  ')).toBe('LDN-401');
  });

  it('respects a custom minLength argument', () => {
    expect(normalizeServerSearchTerm('a', 1)).toBe('a');
    expect(normalizeServerSearchTerm('ab', 3)).toBeUndefined();
    expect(normalizeServerSearchTerm('abc', 3)).toBe('abc');
  });
});
