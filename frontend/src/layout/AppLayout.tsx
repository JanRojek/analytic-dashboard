import { Suspense, useRef, useState, useCallback } from "react";
import { Alert, Menu } from "@mantine/core";
import { NavLink, Outlet, useNavigate } from "react-router-dom";

import { Brand } from "../components/Brand";
import { LoadingState } from "../components/Feedback";
import { Icon } from "../components/Icon";
import { useSession } from "../session/SessionContext";

import "./styles/app-shell.css";

const sections = [
  { path: "/data", label: "Data" },
  { path: "/dashboards", label: "Dashboards" },
  { path: "/explore", label: "Explore" },
];

export type RegisterNavigationGuard = (guard: () => boolean) => () => void;

export default function AppLayout() {
  const { mode, session, signOut } = useSession();
  const navigate = useNavigate();
  const navigationGuard = useRef<(() => boolean) | null>(null);
  const registerNavigationGuard = useCallback<RegisterNavigationGuard>(
    (guard) => {
      navigationGuard.current = guard;
      return () => {
        if (navigationGuard.current === guard) navigationGuard.current = null;
      };
    },
    [],
  );
  const [signOutError, setSignOutError] = useState("");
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
    if (navigationGuard.current?.() === false) return;

    setSignOutError("");
    void signOut()
      .then(() => navigate("/login"))
      .catch((error: unknown) =>
        setSignOutError(
          error instanceof Error ? error.message : "Unable to sign out.",
        ),
      );
  }

  return (
    <div className="app-shell">
      <a className="skip-link" href="#main-content">
        Skip to content
      </a>

      <header
        className="workspace-topbar"
        onClickCapture={(event) => {
          if (
            event.metaKey ||
            event.ctrlKey ||
            event.shiftKey ||
            event.altKey ||
            !(event.target instanceof Element) ||
            !event.target.closest("a[href]")
          )
            return;

          if (navigationGuard.current?.() === false) event.preventDefault();
        }}
      >
        <Brand />

        <nav className="workspace-topbar-nav" aria-label="Main navigation">
          {sections.map(({ path, label }) => (
            <NavLink key={path} to={path} className="workspace-topbar-link">
              {label}
            </NavLink>
          ))}
        </nav>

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
                {user?.displayName && (
                  <Menu.Label>{user.displayName}</Menu.Label>
                )}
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
      </header>

      <main id="main-content" tabIndex={-1}>
        {signOutError && (
          <Alert
            color="red"
            role="alert"
            withCloseButton
            onClose={() => setSignOutError("")}
          >
            {signOutError}
          </Alert>
        )}
        <Suspense fallback={<LoadingState label="Opening your workspace…" />}>
          <Outlet context={registerNavigationGuard} />
        </Suspense>
      </main>
    </div>
  );
}
