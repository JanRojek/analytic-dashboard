import { createElement, type ReactNode } from "react";
import { notifications, type NotificationsStore } from "@mantine/notifications";

import { feedbackIcons, type FeedbackTone } from "./feedbackIcons";

export function showToast(
  store: NotificationsStore,
  {
    id,
    tone,
    title,
    message,
  }: { id?: string; tone: FeedbackTone; title: string; message?: ReactNode },
) {
  return notifications.show(
    {
      id,
      title,
      message,
      autoClose: tone === "error" ? false : 4000,
      role: tone === "error" ? "alert" : "status",
      radius: 8,
      withBorder: true,
      "data-tone": tone,
      classNames: { root: "aperture-feedback-tone aperture-notification" },
      closeButtonProps: { "aria-label": "Dismiss " + title },
      icon: createElement(feedbackIcons[tone], {
        size: 18,
        strokeWidth: 1.75,
        "aria-hidden": true,
      }),
    },
    store,
  );
}
