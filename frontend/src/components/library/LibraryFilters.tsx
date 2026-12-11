import type { ReactNode } from "react";
import {
  Button,
  Checkbox,
  CloseButton,
  Group,
  Popover,
  Stack,
} from "@mantine/core";
import { Filter } from "lucide-react";

import { HelpPopover } from "../overlays/HelpPopover";
import { ResourceName } from "./ResourceName";

export function LibraryCheckboxFilter<T extends string>({
  label,
  labels,
  value,
  onChange,
}: {
  label: string;
  labels: Record<T, string>;
  value: T[];
  onChange: (value: T[]) => void;
}) {
  return (
    <Checkbox.Group
      label={label}
      value={value}
      onChange={(values) =>
        onChange(
          values.filter((item): item is T => Object.hasOwn(labels, item)),
        )
      }
    >
      <Stack gap={8} mt={8}>
        {Object.keys(labels).map((value) => (
          <Checkbox key={value} value={value} label={labels[value as T]} />
        ))}
      </Stack>
    </Checkbox.Group>
  );
}

export function LibraryFilters({
  label,
  opened,
  onChange,
  onOpen,
  filtered,
  onReset,
  onApply,
  children,
}: {
  label: string;
  opened: boolean;
  onChange: (opened: boolean) => void;
  onOpen: () => void;
  filtered: boolean;
  onReset: () => void;
  onApply: () => void;
  children: ReactNode;
}) {
  return (
    <HelpPopover
      opened={opened}
      onChange={onChange}
      position="bottom-end"
      width="min(430px, calc(100vw - 24px))"
      trapFocus
    >
      <Popover.Target>
        <Button
          variant="outline"
          className="aperture-library-filter-toggle"
          data-filtered={filtered || undefined}
          leftSection={<Filter size={16} aria-hidden="true" />}
          onClick={() => {
            if (!opened) onOpen();
            onChange(!opened);
          }}
        >
          Filters
        </Button>
      </Popover.Target>
      <Popover.Dropdown
        aria-label={label}
        className="aperture-library-filter-dropdown"
      >
        <form
          onSubmit={(event) => {
            event.preventDefault();
            onApply();
            onChange(false);
          }}
        >
          {children}
          <Group justify="space-between" mt={16} gap={8}>
            <Button type="button" variant="subtle" onClick={onReset}>
              Reset
            </Button>
            <Button type="submit">Apply filters</Button>
          </Group>
        </form>
      </Popover.Dropdown>
    </HelpPopover>
  );
}

export function LibraryFilterChip({
  label,
  onRemove,
}: {
  label: string;
  onRemove: () => void;
}) {
  return (
    <span className="aperture-library-filter-chip">
      <ResourceName name={label} />
      <CloseButton
        size={24}
        aria-label={`Remove filter: ${label}`}
        onClick={onRemove}
      />
    </span>
  );
}
