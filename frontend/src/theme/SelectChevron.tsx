import { useRef } from "react";
import { UnstyledButton, useComboboxContext } from "@mantine/core";

import { ChevronDown } from "lucide-react";

export function SelectChevron() {
  const { readOnly, store } = useComboboxContext();
  const openedOnPointerDown = useRef(false);

  return (
    <UnstyledButton
      type="button"
      className="aperture-select-chevron"
      tabIndex={-1}
      aria-hidden="true"
      disabled={readOnly}
      onPointerDown={() => {
        // Mantine can dismiss the dropdown before click because the chevron is outside the input.
        openedOnPointerDown.current = store.dropdownOpened;
      }}
      onMouseDown={(event) => event.preventDefault()}
      onClick={(event) => {
        if (store.targetRef.current?.matches(":disabled")) return;

        const wasOpened =
          event.detail === 0
            ? store.dropdownOpened
            : openedOnPointerDown.current;

        if (wasOpened) {
          store.closeDropdown();
        } else {
          store.openDropdown();
          store.focusTarget();
        }
      }}
    >
      <ChevronDown
        size="var(--aperture-control-icon, 14px)"
        strokeWidth={1.75}
        aria-hidden="true"
      />
    </UnstyledButton>
  );
}
