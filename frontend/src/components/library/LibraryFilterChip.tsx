import { CloseButton } from "@mantine/core";

import { ResourceName } from "./ResourceName";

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
