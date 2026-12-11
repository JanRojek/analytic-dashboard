import { useEffect, useRef, useState } from "react";
import { Tooltip } from "@mantine/core";

import "../overlays/overlays.css";
import "./resourceName.css";

export function ResourceName({
  name,
  inline = false,
  focusable = false,
}: {
  name: string;
  inline?: boolean;
  focusable?: boolean;
}) {
  const ref = useRef<HTMLSpanElement>(null);
  const [truncated, setTruncated] = useState(false);

  useEffect(() => {
    const element = ref.current;
    if (!element) return;

    function measure() {
      if (!element) return;
      setTruncated(element.scrollWidth > element.clientWidth);
    }

    measure();
    const observer = new ResizeObserver(measure);
    observer.observe(element);
    return () => observer.disconnect();
  }, [name, inline]);

  return (
    <Tooltip
      label={name}
      disabled={!truncated}
      openDelay={350}
      multiline
      events={{ hover: true, focus: true, touch: false }}
      classNames={{
        tooltip:
          "aperture-help-surface aperture-help-tooltip aperture-resource-name-tooltip",
      }}
    >
      <span
        ref={ref}
        className="aperture-resource-name"
        data-inline={inline || undefined}
        tabIndex={focusable && truncated ? 0 : undefined}
      >
        {name}
      </span>
    </Tooltip>
  );
}
