import { FileQuestionMark } from "lucide-react";

import { dataFormatIcons, type DataFormat } from "./dataFormatIcons";

import "./dataFormatIcon.css";

export function DataFormatIcon({ format }: { format: DataFormat | null }) {
  const Icon = format === null ? FileQuestionMark : dataFormatIcons[format];

  return (
    <span
      className="aperture-data-format-icon"
      data-unknown={format === null || undefined}
      aria-hidden="true"
    >
      <Icon size={24} strokeWidth={1.75} />
    </span>
  );
}
