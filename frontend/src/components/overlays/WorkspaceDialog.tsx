import { Modal, type ModalProps } from "@mantine/core";
import type { LucideIcon } from "lucide-react";

import "./overlays.css";

type WorkspaceDialogProps = Pick<
  ModalProps,
  "opened" | "onClose" | "size" | "children"
> & {
  title: string;
  icon: LucideIcon;
  tone: "standard" | "information" | "warning" | "destructive";
};

export function WorkspaceDialog({
  title,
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
      closeButtonProps={{ "aria-label": "Close dialog" }}
      overlayProps={{ backgroundOpacity: 0.4, blur: 0 }}
      title={
        <>
          <span className="aperture-dialog-icon" data-tone={tone}>
            <Icon size={20} strokeWidth={1.75} aria-hidden="true" />
          </span>
          <span className="aperture-dialog-title-text">{title}</span>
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
