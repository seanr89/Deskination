const FORMULA_INJECTION_PREFIX_RE = /^[=+\-@\t\r]/;
const PLAIN_NUMBER_RE = /^-?\d+(?:\.\d+)?$/;

/**
 * Escapes a single CSV cell value, quoting all cells and neutralizing potential
 * spreadsheet formula injection for string values starting with =, +, -, @, tab, or CR.
 */
export function escapeCsvCell(value: unknown): string {
  if (value === undefined || value === null) {
    return '""';
  }

  let str = String(value);
  if (
    typeof value !== 'number' &&
    FORMULA_INJECTION_PREFIX_RE.test(str) &&
    !PLAIN_NUMBER_RE.test(str)
  ) {
    str = `'${str}`;
  }

  return `"${str.replace(/"/g, '""')}"`;
}

/**
 * Builds RFC 4180-compatible CSV content with CRLF line endings.
 */
export function buildCsvContent(
  headers: readonly string[],
  rows: readonly (readonly unknown[])[]
): string {
  const headerLine = headers.map(escapeCsvCell).join(',');
  const dataLines = rows.map(row => row.map(escapeCsvCell).join(','));
  return [headerLine, ...dataLines].join('\r\n');
}

/**
 * Triggers a browser download of CSV text via Blob + Object URL (avoiding data: URI size limits)
 * and immediately revokes the object URL afterwards.
 */
export function downloadCsvBlob(filename: string, csvContent: string): void {
  const blob = new Blob([csvContent], { type: 'text/csv;charset=utf-8;' });
  const url = URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.setAttribute('download', filename);
  document.body.appendChild(link);
  try {
    link.click();
  } finally {
    document.body.removeChild(link);
    URL.revokeObjectURL(url);
  }
}
