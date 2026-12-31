import { TextInput } from "@mantine/core";

import { ImportColumnType } from "./ImportColumnType";

export interface ColumnSettings {
  columns: { name: string; suggestedType: string }[];
  names: string[];
  types: string[];
  formats: (string | null)[];
  disabled: boolean;
  typesDisabled?: boolean;
  onName: (i: number, v: string) => void;
  onType: (i: number, v: string) => void;
  onFormat: (i: number, v: string | null) => void;
}
export function ColumnEditor({
  settings: s,
  index: i,
}: {
  settings: ColumnSettings;
  index: number;
}) {
  return (
    <div className="workspace-column-fields">
      <TextInput
        aria-label={"Name for " + s.columns[i].name}
        value={s.names[i] ?? s.columns[i].name}
        disabled={s.disabled}
        onChange={(e) => s.onName(i, e.currentTarget.value)}
      />
      <ImportColumnType
        name={s.names[i] ?? s.columns[i].name}
        suggested={s.columns[i].suggestedType}
        value={s.types[i]}
        dateFormat={s.formats[i]}
        onDateFormatChange={(v) => s.onFormat(i, v)}
        disabled={s.disabled || !!s.typesDisabled}
        onChange={(v) => s.onType(i, v)}
      />
    </div>
  );
}
