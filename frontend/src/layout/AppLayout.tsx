import {
  Suspense,
  useContext,
  useEffect,
  useState,
  type ReactNode,
} from "react";
import { Alert, MantineThemeProvider } from "@mantine/core";
import { notifications, notificationsStore } from "@mantine/notifications";
import { NavLink, Outlet } from "react-router-dom";

import { focusMainContent, NavigationContext } from "./navigationGuard";
import { Brand } from "../components/Brand";
import { LoadingState } from "../components/feedback/LoadingState";
import { WorkspaceNotifications } from "../components/feedback/WorkspaceNotifications";
import { workspaceControlsTheme } from "../theme/controls";
import { WorkspaceAccountMenu } from "./WorkspaceAccountMenu";

import "./styles/app-shell.css";

const sections = [
  { path: "/data", label: "Data" },
  { path: "/dashboards", label: "Dashboards" },
];

export default function AppLayout({
  children,
  showAccount = true,
}: {
  children?: ReactNode;
  showAccount?: boolean;
}) {
  const navigation = useContext(NavigationContext);
  useEffect(() => () => notifications.clean(notificationsStore), []);
  const [signOutError, setSignOutError] = useState("");
  const canLeave = navigation?.canLeave ?? (() => true);

  return (
    <MantineThemeProvider theme={workspaceControlsTheme}>
      <div
        className="app-shell"
        onClickCapture={(event) => {
          if (
            event.defaultPrevented ||
            event.button !== 0 ||
            event.metaKey ||
            event.ctrlKey ||
            event.shiftKey ||
            event.altKey ||
            !(event.target instanceof Element)
          )
            return;
          const link = event.target.closest<HTMLAnchorElement>("a[href]");
          if (
            !link ||
            link.target ||
            link.hasAttribute("download") ||
            link.origin !== location.origin ||
            link.pathname === location.pathname
          )
            return;
          if (!canLeave(link.pathname)) event.preventDefault();
        }}
      >
        <a
          className="skip-link"
          href="#main-content"
          onClick={focusMainContent}
        >
          Skip to content
        </a>

        <header className="workspace-topbar">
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
            {children ?? <Outlet context={navigation?.register} />}
          </Suspense>
        </main>
        <WorkspaceNotifications store={notificationsStore} />
      </div>
    </MantineThemeProvider>
  );
}
