import { Popover, Button } from "@mantine/core";

import { ColumnEditor, type ColumnSettings } from "./ColumnEditor";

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
        <ColumnEditor settings={s} index={i} />
      </Popover.Dropdown>
    </Popover>
  );
}
