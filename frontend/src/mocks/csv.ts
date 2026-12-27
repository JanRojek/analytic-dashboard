import type { DelimitedConfiguration } from "../data/importSessions.ts";
import type { DataRow } from "../data/types.ts";
import { createSeed } from "./seed.ts";

export interface ParsedCsv {
  delimiter: string | null;
  columns: string[];
  rows: DataRow[];
}

export function createSampleFile(): File {
  const { columns, rows } = createSeed().datasets[0];
  const escape = (value: string | null) =>
    value === null
      ? ""
      : value === ""
        ? '""'
        : /[",\r\n]/.test(value)
          ? `"${value.replaceAll('"', '""')}"`
          : value;
  const content = [
    columns.map(escape).join(","),
    ...rows.map((row) =>
      columns.map((column) => escape(row[column])).join(","),
    ),
  ].join("\r\n");
  return new File([content], "retail_sales_sample.csv", { type: "text/csv" });
}

export const sampleCsvFile = createSampleFile;

/** A deliberately bounded CSV reader for the local demo, including quoted newlines. */
export function parseCsv(
  source: string,
  settings?: DelimitedConfiguration,
): ParsedCsv {
  const text = source
    .replace(/^\uFEFF/, "")
    .replace(
      new RegExp(
        `^(?:[^\r\n]*(?:\r\n|\r|\n)){${settings?.skipLeadingLines ?? 0}}`,
      ),
      "",
    );
  if (!text.trim())
    throw new Error(
      "This file is empty. Include column headers and at least one data row.",
    );
  const firstLine = text.split(/\r\n|\r|\n/, 1)[0];
  const delimiterCounts = new Map([
    [",", 0],
    [";", 0],
    ["\t", 0],
  ]);
  let inQuotes = false;
  for (let i = 0; i < firstLine.length; i++) {
    if (firstLine[i] === '"') {
      if (inQuotes && firstLine[i + 1] === '"') {
        i++;
        continue;
      }
      inQuotes = !inQuotes;
    } else if (!inQuotes && delimiterCounts.has(firstLine[i]))
      delimiterCounts.set(firstLine[i], delimiterCounts.get(firstLine[i])! + 1);
  }
  const [detected, count] = [...delimiterCounts].sort((a, b) => b[1] - a[1])[0];
  const delimiter = settings ? settings.delimiter : count ? detected : null;
  const quote = settings ? settings.quote : '"';
  const escape = settings ? settings.escape : '"';
  const matrix: (string | null)[][] = [];
  let row: (string | null)[] = [];
  let value = "";
  let quoted = false;
  let closedQuote = false;
  const endField = () => {
    row.push(value || closedQuote ? value : null);
    value = "";
    closedQuote = false;
  };
  const endRow = () => {
    endField();
    if (row.length > 1 || row[0] !== null) matrix.push(row);
    row = [];
  };
  for (let i = 0; i < text.length; i++) {
    const character = text[i];
    if (quoted) {
      if (
        character === escape &&
        (text[i + 1] === quote || text[i + 1] === escape)
      ) {
        value += text[++i];
      } else if (character === quote) {
        quoted = false;
        closedQuote = true;
      } else value += character;
    } else if (character === delimiter) endField();
    else if (character === "\n" || character === "\r") {
      if (character === "\r" && text[i + 1] === "\n") i++;
      endRow();
    } else if (character === quote && value.length === 0 && !closedQuote)
      quoted = true;
    else {
      if (closedQuote || character === quote)
        throw new Error(
          "A quoted value is malformed. Check the quotation marks in your file.",
        );
      value += character;
    }
  }
  if (quoted)
    throw new Error(
      "A quoted value is unfinished. Check the quotation marks in your file.",
    );
  if (value.length || row.length || closedQuote) endRow();
  const columns =
    settings?.hasHeader === false
      ? (matrix[0] ?? []).map((_, index) => `column${index}`)
      : (matrix.shift()?.map((column) => column?.trim() ?? "") ?? []);
  if (columns.length > 512) throw new Error("Use up to 512 columns.");
  if (!columns.length || columns.some((column) => !column))
    throw new Error("Each column needs a name in the first row.");
  if (new Set(columns).size !== columns.length)
    throw new Error(
      "Column names must be unique. Rename duplicate headers and try again.",
    );
  if (!matrix.length)
    throw new Error("This file contains headers but no data rows.");
  if (matrix.length > 20_000)
    throw new Error(
      "The local demo supports up to 20,000 rows. Use the connected workspace for larger files.",
    );
  const rows = matrix.map((cells, index) => {
    if (cells.length !== columns.length)
      throw new Error(
        `Row ${index + 2} has ${cells.length} values; the header has ${columns.length} columns.`,
      );
    return Object.fromEntries(
      columns.map((column, i) => [column, cells[i]]),
    ) as DataRow;
  });
  return { delimiter, columns, rows };
}
