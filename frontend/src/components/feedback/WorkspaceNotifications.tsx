import { useReducedMotion } from "@mantine/hooks";
import { Notifications, type NotificationsStore } from "@mantine/notifications";

import "@mantine/notifications/styles.css";
import "./workspaceFeedback.css";

export function WorkspaceNotifications({
  store,
}: {
  store: NotificationsStore;
}) {
  const reducedMotion = useReducedMotion();

  return (
    <Notifications
      store={store}
      position="bottom-right"
      containerWidth={360}
      limit={4}
      transitionDuration={reducedMotion ? 0 : undefined}
      pauseResetOnHover="notification"
      allowDragDismiss={false}
      allowScrollDismiss={false}
    />
  );
}
