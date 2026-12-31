import type { ImportSourceFormat } from "./types";

export interface ImportSession {
  id: string;
  revision: number;
  expiresAtUtc: string;
  sourceFormat: ImportSourceFormat;
}

export interface DelimitedConfiguration {
  delimiter: string | null;
  encoding: "Utf8" | "Windows1250" | "Windows1252" | "Utf16Le" | "Utf16Be";
  hasHeader: boolean;
  quote: string | null;
  escape: string | null;
  importAllColumnsAsText: boolean;
  skipLeadingLines: number;
}

export interface PreviewAlternative {
  encoding: DelimitedConfiguration["encoding"];
  text?: string;
  configuration?: DelimitedConfiguration;
  rows?: (string | null)[][];
}

export interface DelimitedPreview {
  revision: number;
  configuration: DelimitedConfiguration;
  columns: {
    name: string;
    suggestedType: string;
    importType: string;
    numericPrecisionRisk?: boolean;
  }[];
  rows: (string | null)[][];
  hasTruncatedValues: boolean;
  isSchemaOnly: boolean;
}

export interface ValidatedImport {
  revision: number;
  plan: {
    validatedRowCount: number;
    repairSummary?: {
      hasChanges: boolean;
      skippedRecordCount: number;
      manuallyReplacedRecordCount: number;
      paddedFieldCount: number;
      trimmedFieldCount: number;
      fragmentCorrectionCount: number;
    };
    columns: { name: string; type: string; dateFormat?: string | null }[];
  };
}

export interface ConfirmedImport {
  datasetId: string;
  datasetVersionId: string;
  importJobId: string;
}

export interface ImportDiagnostics {
  issues: {
    kind: string;
    recordNumber?: number;
    isHeader?: boolean;
    isPreparedRecord?: boolean;
    rawRecord?: string;
    rawRecordTruncated?: boolean;
    originalRawRecordStartOffset?: number | null;
    originalErrorOffset?: number | null;
  }[];
  unresolvedIssues?: ImportDiagnostics["issues"];
  unresolvedIssueCount?: number;
  repeatedHeaderRecordCount?: number;
  issuesTruncated?: boolean;
}

export interface ValueDiagnostics {
  issueCount: number;
  issues: {
    recordNumber: number;
    column: number;
    columnName: string;
    targetType: string;
    kind: string;
    sourceValue: string;
    isTruncated: boolean;
    isPreparedRecord?: boolean;
  }[];
}

export interface ImportRepairs {
  repairOptions?: {
    padMissingTrailingFields?: boolean;
    trimExtraEmptyTrailingFields?: boolean;
    skipBlankRecords?: boolean;
    skipRepeatedHeaders?: boolean;
  };
  manualCorrections?: {
    recordNumber: number;
    skip: boolean;
    replacement: string | null;
  }[];
  fragmentCorrections?: {
    id?: string;
    offset: number;
    originalText: string;
    replacement: string;
  }[];
}

export interface RawPreview {
  text: string;
  offset: number;
  revision: number;
  isTruncated: boolean;
}

export function sourceSelection(
  preview: RawPreview,
  start: number,
  end: number,
) {
  // A textarea displays CRLF as a single LF. Preserve the original characters
  // and count UTF-16 code units, including both halves of a surrogate pair.
  function originalIndex(position: number) {
    let index = 0;
    for (let i = 0; i < position && index < preview.text.length; i++) {
      if (preview.text[index] === "\r" && preview.text[index + 1] === "\n")
        index++;
      index++;
    }
    return index;
  }

  const from = originalIndex(start);
  return {
    offset: preview.offset + from,
    originalText: preview.text.slice(from, originalIndex(end)),
  };
}

export interface ImportSessions {
  withOperationSignal?(signal: () => AbortSignal): ImportSessions;
  workbook?: import("./xlsxImport").WorkbookApi;
  rawPreview?(
    sessionId: string,
    configuration: DelimitedConfiguration,
    offset: number,
    signal: AbortSignal,
  ): Promise<RawPreview>;
  upload(file: File): Promise<ImportSession>;
  preview(
    sessionId: string,
    expectedRevision: number,
    configuration: DelimitedConfiguration | null,
    columnNames?: string[],
    encoding?: DelimitedConfiguration["encoding"],
  ): Promise<DelimitedPreview>;
  validate(
    sessionId: string,
    expectedRevision: number,
    columnTypes: string[],
    repairs?: ImportRepairs,
    dateFormats?: (string | null)[],
  ): Promise<ValidatedImport>;
  confirm(
    sessionId: string,
    expectedRevision: number,
    datasetName: string,
  ): Promise<ConfirmedImport>;
  cancel(sessionId: string): Promise<void>;
}

export function delimitedFormat(file: File): ImportSourceFormat {
  if (/\.csv$/i.test(file.name)) return "CSV";
  if (/\.tsv$/i.test(file.name)) return "TSV";
  throw new Error("Choose a CSV or TSV file.");
}

export function defaultConfiguration(
  format: ImportSourceFormat,
): DelimitedConfiguration {
  return {
    delimiter: format === "TSV" ? "\t" : ",",
    encoding: "Utf8",
    hasHeader: true,
    quote: '"',
    escape: '"',
    importAllColumnsAsText: false,
    skipLeadingLines: 0,
  };
}

export const columnTypes = [
  "VARCHAR",
  "BOOLEAN",
  "TINYINT",
  "SMALLINT",
  "INTEGER",
  "BIGINT",
  "UTINYINT",
  "USMALLINT",
  "UINTEGER",
  "UBIGINT",
  "FLOAT",
  "DOUBLE",
  "DECIMAL",
  "DATE",
  "TIME",
  "TIMESTAMP",
  "TIMESTAMP_S",
  "TIMESTAMP_MS",
  "TIMESTAMP_NS",
  "TIMESTAMP WITH TIME ZONE",
  "TIMESTAMPTZ",
];

export const decimalType = /^DECIMAL\((\d*),(\d*)\)$/;

export function validColumnType(value: string) {
  const match = decimalType.exec(value);
  if (!match) return value !== "DECIMAL" && columnTypes.includes(value);
  const [, precision, scale] = match;
  return (
    precision !== "" &&
    scale !== "" &&
    Number(precision) >= 1 &&
    Number(precision) <= 38 &&
    Number(scale) <= Number(precision)
  );
}

export function updateRepairs(
  previous: ImportRepairs,
  next: ImportRepairs,
): ImportRepairs {
  return previous.fragmentCorrections === next.fragmentCorrections
    ? next
    : { ...next, manualCorrections: [] };
}
