import { Loader } from "@mantine/core";
import { Check, CircleX, TriangleAlert } from "lucide-react";

import "./workspaceFeedback.css";

const saveIndicators = {
  saving: { label: "Saving changes...", tone: undefined, Icon: null },
  saved: { label: "All changes saved.", tone: undefined, Icon: Check },
  unsaved: { label: "Unsaved changes.", tone: "warning", Icon: TriangleAlert },
  failed: { label: "Could not save.", tone: "error", Icon: CircleX },
} as const;

export function SaveIndicator({
  state,
}: {
  state: keyof typeof saveIndicators;
}) {
  const { label, tone, Icon } = saveIndicators[state];

  return (
    <span
      className={
        tone
          ? "aperture-feedback-tone aperture-feedback-detail"
          : "aperture-feedback-detail"
      }
      data-tone={tone}
    >
      {Icon ? (
        <Icon size={16} strokeWidth={1.75} aria-hidden="true" />
      ) : (
        <Loader type="oval" size={16} color="var(--muted)" aria-hidden="true" />
      )}
      {label}
    </span>
  );
}
