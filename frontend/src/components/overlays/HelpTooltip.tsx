import { useId, useRef, useState, type PointerEvent } from "react";
import { ActionIcon, Tooltip } from "@mantine/core";
import { useTimeout } from "@mantine/hooks";
import type { LucideIcon } from "lucide-react";

import "./overlays.css";

export function HelpTooltip({
  label,
  description,
  icon: HelpIcon,
  onClick,
}: {
  label: string;
  description: string;
  icon: LucideIcon;
  onClick?: () => void;
}) {
  const id = useId();
  const trigger = useRef<HTMLButtonElement>(null);
  const pointer = useRef<HTMLSpanElement>(null);
  const [anchor, setAnchor] = useState<"pointer" | "focus" | null>(null);
  const { start, clear } = useTimeout(() => setAnchor("pointer"), 350);

  function movePointer(event: PointerEvent<HTMLButtonElement>) {
    if (event.pointerType !== "mouse" || !pointer.current) return;
    pointer.current.style.left = `${event.clientX}px`;
    pointer.current.style.top = `${event.clientY}px`;
  }

  return (
    <>
      <span
        ref={pointer}
        className="aperture-tooltip-pointer"
        aria-hidden="true"
      />
      <span id={id} hidden>
        {description}
      </span>
      <ActionIcon
        ref={trigger}
        size={onClick ? "sm" : 24}
        variant={onClick ? "outline" : "subtle"}
        aria-label={label}
        aria-describedby={id}
        onClick={onClick}
        onPointerEnter={(event) => {
          if (event.pointerType !== "mouse" || anchor === "focus") return;
          movePointer(event);
          start();
        }}
        onPointerMove={movePointer}
        onPointerLeave={() => {
          clear();
          setAnchor((current) => (current === "pointer" ? null : current));
        }}
        onFocus={(event) => {
          if (!event.currentTarget.matches(":focus-visible")) return;
          clear();
          setAnchor("focus");
        }}
        onBlur={() =>
          setAnchor((current) => (current === "focus" ? null : current))
        }
        onKeyDown={(event) => {
          if (event.key !== "Escape") return;
          clear();
          setAnchor(null);
        }}
      >
        <HelpIcon size={16} strokeWidth={1.75} aria-hidden="true" />
      </ActionIcon>
      <Tooltip
        aria-hidden="true"
        label={description}
        target={anchor === "pointer" ? pointer : trigger}
        opened={anchor !== null}
        position={anchor === "pointer" ? "right" : "top"}
        offset={8}
        floatingStrategy="fixed"
        middlewares={{ flip: { padding: 8 }, shift: { padding: 8 } }}
        multiline
        classNames={{ tooltip: "aperture-help-surface aperture-help-tooltip" }}
      />
    </>
  );
}
