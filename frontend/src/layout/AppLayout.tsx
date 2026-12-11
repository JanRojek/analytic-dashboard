import {
  Suspense,
  useEffect,
  useRef,
  useState,
  useCallback,
  type ReactNode,
} from "react";
import { Alert, MantineThemeProvider } from "@mantine/core";
import { notifications, notificationsStore } from "@mantine/notifications";
import { NavLink, Outlet } from "react-router-dom";

import { Brand } from "../components/Brand";
import { LoadingState } from "../components/Feedback";
import { WorkspaceNotifications } from "../components/feedback/WorkspaceNotifications";
import { workspaceControlsTheme } from "../theme/controls";
import { WorkspaceAccountMenu } from "./WorkspaceAccountMenu";

import "./styles/app-shell.css";

const sections = [
  { path: "/data", label: "Data" },
  { path: "/dashboards", label: "Dashboards" },
];

export type RegisterNavigationGuard = (guard: () => boolean) => () => void;

export default function AppLayout({
  children,
  showAccount = true,
}: {
  children?: ReactNode;
  showAccount?: boolean;
}) {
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
  useEffect(() => () => notifications.clean(notificationsStore), []);
  const [signOutError, setSignOutError] = useState("");
  const canLeave = () => navigationGuard.current?.() !== false;

  return (
    <MantineThemeProvider theme={workspaceControlsTheme}>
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

            if (!canLeave()) event.preventDefault();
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

          {showAccount && (
            <WorkspaceAccountMenu
              canLeave={canLeave}
              onError={setSignOutError}
            />
          )}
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
            {children ?? <Outlet context={registerNavigationGuard} />}
          </Suspense>
        </main>
        <WorkspaceNotifications store={notificationsStore} />
      </div>
    </MantineThemeProvider>
  );
}
