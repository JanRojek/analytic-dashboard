import { Alert, type AlertProps } from "@mantine/core";
import { feedbackIcons, type FeedbackTone } from "./feedbackIcons";

import "./workspaceFeedback.css";

export function InlineMessage({
  tone,
  ...props
}: Pick<AlertProps, "title" | "children" | "role"> & { tone: FeedbackTone }) {
  const Icon = feedbackIcons[tone];

  return (
    <Alert
      {...props}
      icon={<Icon size={20} strokeWidth={1.75} aria-hidden="true" />}
      data-tone={tone}
      className="aperture-feedback-tone aperture-feedback-alert"
    />
  );
}
