import { Popover, Button, TextInput } from "@mantine/core";
import { ImportColumnType } from "./ImportColumnType";
import { friendlyType } from "../importOptions";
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
function Editor({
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
export function ColumnHeader({
  settings: s,
  index: i,
}: {
  settings: ColumnSettings;
  index: number;
}) {
  return (
    <Popover position="bottom-start" withArrow shadow="sm">
      <Popover.Target>
        <Button
          variant="subtle"
          size="compact-sm"
          disabled={s.disabled}
          title={"Edit column · " + s.types[i]}
        >
          {s.names[i] ?? s.columns[i].name} ▾
        </Button>
      </Popover.Target>
      <Popover.Dropdown>
        <Editor settings={s} index={i} />
      </Popover.Dropdown>
    </Popover>
  );
}
export function ImportColumns({ settings: s }: { settings: ColumnSettings }) {
  return (
    <div className="workspace-columns">
      <div className="workspace-column-label">Column name / Data type</div>
      {s.columns.map((c, i) => (
        <div className="workspace-column" key={c.name}>
          <span>{i + 1}</span>
          <Editor settings={s} index={i} />
          <small>{friendlyType(s.types[i])}</small>
        </div>
      ))}
    </div>
  );
}
