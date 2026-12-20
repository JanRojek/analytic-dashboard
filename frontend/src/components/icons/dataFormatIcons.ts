import { Database, FileJson, FileSpreadsheet, FileText } from "lucide-react";

import { CsvIcon } from "./CsvIcon";

export const dataFormatIcons = {
  CSV: CsvIcon,
  TSV: FileText,
  Excel: FileSpreadsheet,
  JSON: FileJson,
  PostgreSQL: Database,
};

export type DataFormat = keyof typeof dataFormatIcons;
