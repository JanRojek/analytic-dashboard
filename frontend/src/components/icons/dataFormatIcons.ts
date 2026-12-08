import { Database, FileJson, FileSpreadsheet } from "lucide-react";

import { CsvIcon } from "./CsvIcon";

export const dataFormatIcons = {
  CSV: CsvIcon,
  Excel: FileSpreadsheet,
  JSON: FileJson,
  PostgreSQL: Database,
};

export type DataFormat = keyof typeof dataFormatIcons;
