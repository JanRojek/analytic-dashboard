import { useRef } from "react";
import { ActionIcon, Menu } from "@mantine/core";
import {
  Copy,
  Ellipsis,
  Eye,
  Info,
  Pencil,
  SquarePen,
  Trash2,
} from "lucide-react";
import { Link, useHref, useLinkClickHandler } from "react-router-dom";

import { ResourceName } from "../../../components/library/ResourceName";
import type { DashboardListItem } from "../../../data/types";
import { date, number } from "../../data/formatters";
import { DashboardThumbnail } from "./DashboardThumbnail";

export type DashboardAction = "rename" | "details" | "duplicate" | "delete";

export function DashboardCard({
  dashboard,
  disabled,
  onAction,
}: {
  dashboard: DashboardListItem;
  disabled: boolean;
  onAction: (
    action: DashboardAction,
    dashboard: DashboardListItem,
    trigger: HTMLButtonElement,
  ) => void;
}) {
  const trigger = useRef<HTMLButtonElement>(null);
  const path = `/dashboards/${encodeURIComponent(dashboard.id)}`;
  const view = `${path}/view`;
  const href = useHref(view);
  const open = useLinkClickHandler(view);
  const content = (
    <>
      <DashboardThumbnail
        dashboardId={dashboard.id}
        widgetCount={dashboard.widgetCount}
        visualRevision={dashboard.visualRevision}
        publicationId={dashboard.thumbnailPublicationId}
      />
      <div className="dashboard-card-info">
        <h2>
          <ResourceName name={dashboard.name} />
        </h2>
        <p>
          Last updated{" "}
          {dashboard.lastUpdatedAtUtc ? date(dashboard.lastUpdatedAtUtc) : "—"}
        </p>
        <p>
          {number.format(dashboard.widgetCount)}{" "}
          {dashboard.widgetCount === 1 ? "widget" : "widgets"}
        </p>
      </div>
    </>
  );

  function select(action: DashboardAction) {
    if (!disabled && trigger.current)
      onAction(action, dashboard, trigger.current);
  }

  return (
    <article className="dashboard-card" aria-disabled={disabled || undefined}>
      {/* Keep the thumbnail mounted while showing previous search results. */}
      <a
        href={disabled ? undefined : href}
        onClick={disabled ? undefined : open}
        className="dashboard-card-link"
        aria-label={`Open ${dashboard.name}`}
        aria-disabled={disabled || undefined}
      >
        {content}
      </a>
      <div className="dashboard-card-actions">
        <Menu key={String(disabled)} position="bottom-end" disabled={disabled}>
          <Menu.Target>
            <ActionIcon
              ref={trigger}
              variant="subtle"
              size="md"
              disabled={disabled}
              aria-label={`Options for ${dashboard.name}`}
            >
              <Ellipsis size={18} strokeWidth={1.75} aria-hidden="true" />
            </ActionIcon>
          </Menu.Target>
          <Menu.Dropdown>
            <Menu.Item
              component={Link}
              to={`${path}/view`}
              leftSection={<Eye size={16} />}
            >
              Open dashboard
            </Menu.Item>
            <Menu.Item
              component={Link}
              to={`${path}/edit`}
              leftSection={<SquarePen size={16} />}
            >
              Edit dashboard
            </Menu.Item>
            <Menu.Item
              leftSection={<Pencil size={16} />}
              onClick={() => select("rename")}
            >
              Rename
            </Menu.Item>
            <Menu.Item
              leftSection={<Info size={16} />}
              onClick={() => select("details")}
            >
              View details
            </Menu.Item>
            <Menu.Item
              leftSection={<Copy size={16} />}
              onClick={() => select("duplicate")}
            >
              Duplicate
            </Menu.Item>
            <Menu.Divider />
            <Menu.Item
              color="red"
              leftSection={<Trash2 size={16} />}
              onClick={() => select("delete")}
            >
              Delete dashboard
            </Menu.Item>
          </Menu.Dropdown>
        </Menu>
      </div>
    </article>
  );
}
