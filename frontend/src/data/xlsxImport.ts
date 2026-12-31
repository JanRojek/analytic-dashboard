import type { ValidatedImport } from "./importSessions";

export interface Range {
  startRow: number;
  endRow: number;
  startColumn: number;
  endColumn: number;
}
export interface Cell {
  rawValue: string | null;
  sourceKind: string;
  isTruncated: boolean;
  candidateValue: string | null;
  hasFormula: boolean;
  numberFormatIssue?: string | null;
  temporalIssue?: string | null;
  originalUtcOffset?: string | null;
  hasEscapedInvalidUnicode?: boolean;
}
export interface Row {
  row: number;
  startColumn: number;
  cells: (Cell | null)[];
}
export interface Issue {
  row: number;
  column: number;
  kind: string;
  cell: Cell;
  originalCell?: Cell;
  suggestion?: string;
}
export interface Diagnostics {
  issues: Issue[];
  issueCount: number;
  hasMoreIssues: boolean;
  columns: {
    column: number;
    issueCount: number;
    rawFormattedTextCount: number;
  }[];
  appliedCorrectionCount: number;
  nullCorrectionCount: number;
}
export interface Workbook {
  revision: number;
  worksheets: { name: string; visibility: string }[];
  suggestedSheetName: string | null;
}
export interface Preview {
  revision: number;
  columns: { name: string; suggestedType: string; column: number }[];
  rows: Row[];
  header: Row | null;
  suggestedHasHeader: boolean | null;
  hasMoreRows: boolean;
}
export interface Correction {
  row: number;
  column: number;
  replacement: string | null;
}
export interface WorkbookApi {
  sheets(id: string): Promise<Workbook>;
  range(
    id: string,
    sheet: string,
  ): Promise<{
    revision: number;
    usedRange: Range | null;
    canImportDetectedRange: boolean;
  }>;
  preview(
    id: string,
    expectedRevision: number,
    configuration: { sheetName: string; range: Range; hasHeader: boolean },
    columnNames?: string[],
  ): Promise<Preview>;
  validate(
    id: string,
    expectedRevision: number,
    columnTypes: string[],
    manualCorrections: Correction[],
    dateFormats: (string | null)[],
  ): Promise<ValidatedImport & { diagnostics: Diagnostics }>;
}
export function address(row: number, column: number) {
  let label = "";
  while (column > 0) {
    column--;
    label = String.fromCharCode(65 + (column % 26)) + label;
    column = Math.floor(column / 26);
  }
  return label + row;
}
export function parseAddress(text: string) {
  const m = /^([A-Z]{1,3})([1-9]\d{0,6})$/i.exec(text.trim());
  if (!m) return null;
  const column = [...m[1].toUpperCase()].reduce(
    (v, c) => v * 26 + c.charCodeAt(0) - 64,
    0,
  );
  const row = Number(m[2]);
  return column <= 16384 && row <= 1048576 ? { row, column } : null;
}
export function parseRange(text: string): Range | null {
  const parts = text.split(":");
  const a = parseAddress(parts[0]),
    b = parseAddress(parts[1] ?? parts[0]);
  return parts.length <= 2 && a && b && b.row >= a.row && b.column >= a.column
    ? {
        startRow: a.row,
        endRow: b.row,
        startColumn: a.column,
        endColumn: b.column,
      }
    : null;
}
