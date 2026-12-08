import { Popover } from "@mantine/core";

import "./overlays.css";

export const HelpPopover = Popover.withProps({
  offset: 8,
  radius: 8,
  returnFocus: true,
  classNames: { dropdown: "aperture-help-surface aperture-help-popover" },
});
