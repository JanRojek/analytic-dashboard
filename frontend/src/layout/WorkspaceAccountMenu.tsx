import { Menu } from "@mantine/core";
import { useNavigate } from "react-router-dom";

import { Icon } from "../components/Icon";
import { useSession } from "../session/SessionContext";

export function WorkspaceAccountMenu({
  canLeave,
  onError,
}: {
  canLeave: () => boolean;
  onError: (message: string) => void;
}) {
  const { mode, session, signOut } = useSession();
  const navigate = useNavigate();
  const user = session?.user;
  const initials =
    user?.displayName
      .trim()
      .split(/\s+/)
      .slice(0, 2)
      .map((part) => part[0])
      .join("")
      .toUpperCase() || "A";

  function leaveSession() {
    if (!canLeave()) return;

    onError("");
    void signOut()
      .then(() => navigate("/login"))
      .catch((error: unknown) =>
        onError(error instanceof Error ? error.message : "Unable to sign out."),
      );
  }

  return (
    <Menu position="bottom-end" shadow="md" width={240}>
      <Menu.Target>
        <button
          type="button"
          className="workspace-account"
          aria-label="Open account menu"
        >
          <span className="workspace-avatar" aria-hidden="true">
            {initials}
          </span>
          <Icon name="down" size={12} />
        </button>
      </Menu.Target>

      <Menu.Dropdown>
        {mode === "demo" ? (
          <>
            <Menu.Label>Demo workspace</Menu.Label>
            <Menu.Label>Changes are saved in this browser.</Menu.Label>
          </>
        ) : (
          <>
            {user?.displayName && <Menu.Label>{user.displayName}</Menu.Label>}
            {user?.email && <Menu.Label>{user.email}</Menu.Label>}
          </>
        )}
        <Menu.Divider />
        <Menu.Item
          leftSection={<Icon name="logout" size={15} />}
          onClick={leaveSession}
        >
          {mode === "demo" ? "Exit demo" : "Sign out"}
        </Menu.Item>
      </Menu.Dropdown>
    </Menu>
  );
}
