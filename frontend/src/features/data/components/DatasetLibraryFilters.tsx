import { useState } from "react";
import {
  Button,
  Checkbox,
  CloseButton,
  Group,
  Popover,
  Stack,
} from "@mantine/core";
import { Filter } from "lucide-react";

import { HelpPopover } from "../../../components/overlays/HelpPopover";
import type {
  DatasetQualityFilter,
  DatasetReadiness,
} from "../../../data/types";
import { qualityLabels, statusLabels } from "../datasetLibraryOptions";

type Filters = {
  statuses: DatasetReadiness[];
  quality: DatasetQualityFilter[];
};

export function DatasetLibraryFilters({
  filters,
  onChange,
}: {
  filters: Filters;
  onChange: (filters: Filters) => void;
}) {
  const [opened, setOpened] = useState(false);
  const [draftStatuses, setDraftStatuses] = useState<string[]>([]);
  const [draftQuality, setDraftQuality] = useState<string[]>([]);

  return (
    <HelpPopover
      opened={opened}
      onChange={setOpened}
      position="bottom-end"
      trapFocus
    >
      <Popover.Target>
        <Button
          variant="outline"
          className="dataset-library-filter-toggle"
          data-filtered={
            filters.statuses.length > 0 ||
            filters.quality.length > 0 ||
            undefined
          }
          leftSection={<Filter size={16} />}
          onClick={() => {
            if (!opened) {
              setDraftStatuses(filters.statuses);
              setDraftQuality(filters.quality);
            }
            setOpened(!opened);
          }}
        >
          Filters
        </Button>
      </Popover.Target>
      <Popover.Dropdown aria-label="Dataset filters">
        <form
          onSubmit={(event) => {
            event.preventDefault();
            onChange({
              statuses: draftStatuses.filter((item): item is DatasetReadiness =>
                Object.hasOwn(statusLabels, item),
              ),
              quality: draftQuality.filter(
                (item): item is DatasetQualityFilter =>
                  Object.hasOwn(qualityLabels, item),
              ),
            });
            setOpened(false);
          }}
        >
          <div className="dataset-library-filter-groups">
            <Checkbox.Group
              label="Status"
              value={draftStatuses}
              onChange={setDraftStatuses}
            >
              <Stack gap={8} mt={8}>
                {Object.entries(statusLabels).map(([value, label]) => (
                  <Checkbox key={value} value={value} label={label} />
                ))}
              </Stack>
            </Checkbox.Group>
            <Checkbox.Group
              label="Quality"
              value={draftQuality}
              onChange={setDraftQuality}
            >
              <Stack gap={8} mt={8}>
                {Object.entries(qualityLabels).map(([value, label]) => (
                  <Checkbox key={value} value={value} label={label} />
                ))}
              </Stack>
            </Checkbox.Group>
          </div>
          <Group justify="space-between" mt={16} gap={8}>
            <Button
              type="button"
              variant="subtle"
              onClick={() => {
                setDraftStatuses([]);
                setDraftQuality([]);
              }}
            >
              Reset
            </Button>
            <Button type="submit">Apply filters</Button>
          </Group>
        </form>
      </Popover.Dropdown>
    </HelpPopover>
  );
}

export function DatasetLibraryFilterChip({
  label,
  onRemove,
}: {
  label: string;
  onRemove: () => void;
}) {
  return (
    <span className="dataset-library-filter-chip">
      {label}
      <CloseButton
        size={24}
        aria-label={`Remove filter: ${label}`}
        onClick={onRemove}
      />
    </span>
  );
}
