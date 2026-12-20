import { FileQuestionMark } from "lucide-react";

import { dataFormatIcons, type DataFormat } from "./dataFormatIcons";

import "./dataFormatIcon.css";

export function DataFormatIcon({ format }: { format: DataFormat | null }) {
  const formatIcon = format === null ? undefined : dataFormatIcons[format];
  const Icon = formatIcon ?? FileQuestionMark;

  return (
    <span
      className="aperture-data-format-icon"
      data-unknown={!formatIcon || undefined}
      aria-hidden="true"
    >
      <Icon size={24} strokeWidth={1.75} />
    </span>
  );
}
