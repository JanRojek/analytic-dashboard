import { Modal, type ModalProps } from "@mantine/core";
import type { LucideIcon } from "lucide-react";

import { ResourceName } from "../library/ResourceName";

import "./overlays.css";

type WorkspaceDialogProps = Pick<
  ModalProps,
  "opened" | "onClose" | "size" | "children"
> & {
  title: string;
  subtitle?: string;
  truncateTitle?: boolean;
  busy?: boolean;
  icon: LucideIcon;
  tone: "standard" | "information" | "warning" | "destructive";
};

export function WorkspaceDialog({
  title,
  subtitle,
  truncateTitle = false,
  busy = false,
  icon: Icon,
  tone,
  ...props
}: WorkspaceDialogProps) {
  return (
    <Modal
      {...props}
      radius={10}
      padding="var(--aperture-space-24)"
      centered
      closeOnClickOutside={false}
      closeOnEscape={!busy}
      closeButtonProps={{ "aria-label": "Close dialog", disabled: busy }}
      overlayProps={{ backgroundOpacity: 0.4, blur: 0 }}
      title={
        <>
          <span className="aperture-dialog-icon" data-tone={tone}>
            <Icon size={20} strokeWidth={1.75} aria-hidden="true" />
          </span>
          <span className="aperture-dialog-title-text">
            {truncateTitle ? <ResourceName name={title} focusable /> : title}
            {subtitle && (
              <span className="aperture-dialog-subtitle">{subtitle}</span>
            )}
          </span>
        </>
      }
      classNames={{
        content: "aperture-dialog-content",
        title: "aperture-dialog-title",
        close: "aperture-dialog-close",
        body: "aperture-dialog-body",
      }}
      styles={{ header: { paddingBottom: "var(--aperture-space-16)" } }}
    />
  );
}
