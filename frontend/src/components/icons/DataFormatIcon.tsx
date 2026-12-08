import { dataFormatIcons, type DataFormat } from "./dataFormatIcons";

import "./dataFormatIcon.css";

export function DataFormatIcon({ format }: { format: DataFormat }) {
  const Icon = dataFormatIcons[format];

  return (
    <span className="aperture-data-format-icon" aria-hidden="true">
      <Icon size={24} strokeWidth={1.75} />
    </span>
  );
}
