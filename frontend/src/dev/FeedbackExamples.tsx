import { useState } from "react";
import { Button } from "@mantine/core";
import { createNotificationsStore } from "@mantine/notifications";
import { TriangleAlert } from "lucide-react";

import { feedbackIcons } from "../components/feedback/feedbackIcons";
import { showToast } from "../components/feedback/showToast";
import { InlineMessage } from "../components/feedback/InlineMessage";
import { ResourceStatus } from "../components/feedback/ResourceStatus";
import { WorkspaceNotifications } from "../components/feedback/WorkspaceNotifications";
import { DataFormatIcon } from "../components/icons/DataFormatIcon";

const resourceStatuses = [
  "ready",
  "importing",
  "pending",
  "needs-repair",
  "failed",
  "draft",
] as const;

const feedbackExamples = [
  {
    tone: "information",
    label: "Information",
    message: "Your original dataset will remain unchanged.",
    notificationTitle: "Preview ready",
    notificationMessage: "You can now review the file structure.",
  },
  {
    tone: "success",
    label: "Success",
    message: "Your dataset has been published successfully.",
    notificationTitle: "Dataset renamed",
    notificationMessage: "Changes have been saved.",
  },
  {
    tone: "warning",
    label: "Warning",
    message:
      "This dataset is used by 3 dashboards. Some charts may be affected by your changes.",
    notificationTitle: "Missing values detected",
    notificationMessage: "Review the affected columns before publishing.",
  },
  {
    tone: "error",
    label: "Error",
    message:
      "The file could not be imported. Review the detected problems and try again.",
    notificationTitle: "Could not save dashboard",
    notificationMessage: "Check your connection and try again.",
  },
] as const;

function NotificationExamples() {
  const [store] = useState(createNotificationsStore);

  return (
    <section className="pg-section" aria-labelledby="pg-notifications">
      <h2 id="pg-notifications">Notifications</h2>
      <div className="pg-inline">
        {feedbackExamples.map(
          ({ tone, label, notificationTitle, notificationMessage }) => {
            const Icon = feedbackIcons[tone];
            return (
              <Button
                key={tone}
                variant="outline"
                leftSection={
                  <Icon size={16} strokeWidth={1.75} aria-hidden="true" />
                }
                onClick={() =>
                  showToast(store, {
                    id: tone,
                    tone,
                    title: notificationTitle,
                    message: notificationMessage,
                  })
                }
              >
                {label}
              </Button>
            );
          },
        )}
      </div>
      <WorkspaceNotifications store={store} />
    </section>
  );
}

export function FeedbackExamples() {
  const [reviewing, setReviewing] = useState(false);

  return (
    <>
      <section className="pg-section" aria-labelledby="pg-statuses">
        <h2 id="pg-statuses">Resource statuses</h2>
        <div className="pg-inline">
          {resourceStatuses.map((status) => (
            <ResourceStatus key={status} status={status} />
          ))}
        </div>
        <div className="pg-status-resource">
          <div className="pg-status-name">
            <DataFormatIcon format="CSV" />
            <div>
              <strong>Sales 2026</strong>
              <p className="muted">CSV · 12,480 rows</p>
            </div>
          </div>
          <div className="pg-inline">
            <ResourceStatus status="ready" />
            <span
              className="aperture-feedback-tone aperture-feedback-detail"
              data-tone="warning"
            >
              <TriangleAlert size={16} strokeWidth={1.75} aria-hidden="true" />3
              issues found
            </span>
          </div>
        </div>
      </section>

      <section className="pg-section" aria-labelledby="pg-inline-messages">
        <h2 id="pg-inline-messages">Inline messages</h2>
        {feedbackExamples.map(({ tone, label, message }) => (
          <InlineMessage key={tone} title={label} tone={tone} role="group">
            {message}
          </InlineMessage>
        ))}
        <InlineMessage
          title="Manual correction required"
          tone="warning"
          role="group"
        >
          <p>
            7 records cannot be repaired automatically. Review their contents to
            resolve the remaining problems.
          </p>
          <div className="pg-feedback-actions">
            <Button
              aria-controls="pg-records-to-review"
              aria-expanded={reviewing}
              onClick={() => setReviewing(!reviewing)}
            >
              {reviewing ? "Hide records" : "Review records"}
            </Button>
          </div>
          <ul
            id="pg-records-to-review"
            className="pg-records"
            hidden={!reviewing}
          >
            <li>Rows 18, 24 and 39 contain more fields than expected.</li>
            <li>Rows 56 and 61 contain an unterminated quoted field.</li>
            <li>Rows 73 and 80 contain invalid values in the Date column.</li>
          </ul>
        </InlineMessage>
      </section>

      <NotificationExamples />
    </>
  );
}
