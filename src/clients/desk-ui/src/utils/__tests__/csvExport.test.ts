import { describe, it, expect, vi, afterEach } from 'vitest';
import { buildCsvContent, downloadCsvBlob, escapeCsvCell } from '../csvExport';

describe('csvExport', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
  });

  it('escapes quotes, handles nullish values, and neutralizes spreadsheet formulas', () => {
    expect(escapeCsvCell(null)).toBe('""');
    expect(escapeCsvCell(undefined)).toBe('""');
    expect(escapeCsvCell('Hello "World"')).toBe('"Hello ""World"""');
    expect(escapeCsvCell(42)).toBe('"42"');
    expect(escapeCsvCell(-7.5)).toBe('"-7.5"');
    expect(escapeCsvCell('=SUM(A1:A2)')).toBe('"\'=SUM(A1:A2)"');
    expect(escapeCsvCell('+cmd|calc')).toBe('"\'+cmd|calc"');
    expect(escapeCsvCell('-1+1')).toBe('"\'-1+1"');
    expect(escapeCsvCell('@evil')).toBe('"\'@evil"');
    expect(escapeCsvCell('\tfoo')).toBe('"\'\tfoo"');
  });

  it('builds CRLF-separated RFC 4180 CSV content', () => {
    const csv = buildCsvContent(
      ['Name', 'Note'],
      [
        ['Alex', 'Desk, 401'],
        ['=BAD', 'Line "A"'],
      ]
    );
    expect(csv).toBe('"Name","Note"\r\n"Alex","Desk, 401"\r\n"\'=BAD","Line ""A"""');
  });

  it('downloads CSV via Blob + URL.createObjectURL and revokes the URL after clicking', () => {
    const createObjectURL = vi.fn((_blob: Blob) => 'blob:mock-csv-url');
    const revokeObjectURL = vi.fn();
    vi.stubGlobal('URL', { createObjectURL, revokeObjectURL });

    const click = vi.fn();
    const setAttribute = vi.fn();
    const mockLink = { href: '', setAttribute, click };
    const appendChild = vi.fn();
    const removeChild = vi.fn();

    vi.stubGlobal('document', {
      createElement: vi.fn(() => mockLink),
      body: { appendChild, removeChild },
    });

    downloadCsvBlob('report.csv', '"A"\r\n"1"');

    expect(createObjectURL).toHaveBeenCalledTimes(1);
    const createdBlob = createObjectURL.mock.calls[0][0];
    expect(createdBlob).toBeInstanceOf(Blob);
    expect(createdBlob.type).toBe('text/csv;charset=utf-8;');
    expect(mockLink.href).toBe('blob:mock-csv-url');
    expect(setAttribute).toHaveBeenCalledWith('download', 'report.csv');
    expect(appendChild).toHaveBeenCalledWith(mockLink);
    expect(click).toHaveBeenCalledTimes(1);
    expect(removeChild).toHaveBeenCalledWith(mockLink);
    expect(revokeObjectURL).toHaveBeenCalledWith('blob:mock-csv-url');
  });
});
