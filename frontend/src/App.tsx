import {
  NavigationContext,
  useNavigationGuard,
} from "./layout/navigationGuard";
import {
  Component,
  lazy,
  Suspense,
  useLayoutEffect,
  type ErrorInfo,
  type ReactNode,
} from "react";
import { GuestOnly } from "./features/auth/components/GuestOnly";
import {
  matchPath,
  Navigate,
  Outlet,
  Route,
  Routes,
  useLocation,
} from "react-router-dom";
import AppLayout from "./layout/AppLayout.tsx";
import { useSession } from "./session/SessionContext";
import { SessionProvider } from "./session/SessionProvider";
import { EmptyState } from "./components/feedback/EmptyState";
import { ErrorState } from "./components/feedback/ErrorState";
import { LoadingState } from "./components/feedback/LoadingState";
import { Button } from "@mantine/core";

const LoginPage = lazy(() => import("./features/auth/pages/LoginPage"));

const RegisterPage = lazy(() => import("./features/auth/pages/RegisterPage"));

const ForgotPasswordPage = lazy(
  () => import("./features/auth/pages/ForgotPasswordPage"),
);

const ResetPasswordPage = lazy(
  () => import("./features/auth/pages/ResetPasswordPage"),
);

const ConfirmEmailPage = lazy(
  () => import("./features/auth/pages/ConfirmEmailPage"),
);

const ImportWorkspace = lazy(
  () => import("./features/data/pages/ImportWorkspace"),
);
const DataPage = lazy(async () => ({
  default: (await import("./features/data/pages/DataPage")).DataPage,
}));
const DatasetPage = lazy(async () => ({
  default: (await import("./features/data/pages/DatasetPage")).DatasetPage,
}));
const DashboardsPage = lazy(async () => ({
  default: (await import("./features/analytics/pages/DashboardsPage"))
    .DashboardsPage,
}));

const DashboardEditorPage = lazy(async () => ({
  default: (await import("./features/analytics/pages/DashboardEditorPage"))
    .DashboardEditorPage,
}));

const DashboardViewPage = lazy(async () => ({
  default: (await import("./features/analytics/pages/DashboardViewPage"))
    .DashboardViewPage,
}));

function ProtectedWorkspace() {
  const {
    session,
    cacheScope,
    loading,
    restorationError,
    retrySession,
    clearSession,
  } = useSession();
  if (loading) return <LoadingState label="Restoring your workspace…" />;
  if (restorationError)
    return (
      <div className="page-content">
        <ErrorState
          error={restorationError}
          title="Unable to verify your session"
          description="The server is currently unavailable. Try again or return to sign in."
          retry={retrySession}
        />
        <Button variant="default" mt="lg" onClick={clearSession}>
          Back to sign in
        </Button>
      </div>
    );
  return session ? (
    <Outlet key={cacheScope} />
  ) : (
    <Navigate to="/login" replace />
  );
}
class ApplicationBoundary extends Component<
  { children: ReactNode },
  { error: boolean }
> {
  state = { error: false };
  static getDerivedStateFromError() {
    return { error: true };
  }
  componentDidCatch(error: Error, info: ErrorInfo) {
    console.error(
      "Workspace rendering failed",
      error.message,
      info.componentStack,
    );
  }
  render() {
    return this.state.error ? (
      <EmptyState
        icon="warning"
        title="Let’s get you back on track."
        description="This view could not be displayed. Your saved work is still in place."
        action={
          <Button onClick={() => window.location.assign("/data")}>
            Return to Data
          </Button>
        }
      />
    ) : (
      this.props.children
    );
  }
}

function RoutePosition() {
  const { pathname } = useLocation();
  useLayoutEffect(() => {
    window.scrollTo({ top: 0, left: 0, behavior: "instant" });
  }, [pathname]);
  return null;
}
function ApplicationRoutes() {
  return (
    <ApplicationBoundary>
      <RoutePosition />
      <Suspense fallback={<LoadingState label="Opening your workspace…" />}>
        <Routes>
          <Route path="/" element={<Navigate to="/data" replace />} />

          <Route
            path="login"
            element={
              <GuestOnly>
                <LoginPage />
              </GuestOnly>
            }
          />

          <Route
            path="register"
            element={
              <GuestOnly>
                <RegisterPage />
              </GuestOnly>
            }
          />

          <Route
            path="forgot-password"
            element={
              <GuestOnly>
                <ForgotPasswordPage />
              </GuestOnly>
            }
          />

          <Route path="reset-password" element={<ResetPasswordPage />} />

          <Route path="confirm-email" element={<ConfirmEmailPage />} />

          <Route element={<ProtectedWorkspace />}>
            <Route element={<AppLayout />}>
              <Route path="data" element={<DataPage />} />
              <Route path="data/import" element={<ImportWorkspace />} />
              <Route path="data/:datasetId" element={<DatasetPage />} />
              <Route path="dashboards" element={<DashboardsPage />} />
              <Route
                path="dashboards/:dashboardId/edit"
                element={<DashboardEditorPage />}
              />
              <Route
                path="dashboards/:dashboardId/view"
                element={<DashboardViewPage />}
              />
            </Route>
          </Route>
          <Route
            path="*"
            element={
              <EmptyState
                title="This page wandered off."
                description="Head back to your workspace to find your bearings."
                action={
                  <Button component="a" href="/data">
                    Back to Data
                  </Button>
                }
              />
            }
          />
        </Routes>
      </Suspense>
    </ApplicationBoundary>
  );
}

const ComponentPlayground = import.meta.env.DEV
  ? lazy(() => import("./dev/ComponentPlayground"))
  : null;

const DashboardThumbnailLab = import.meta.env.DEV
  ? lazy(() => import("./dev/DashboardThumbnailLab"))
  : null;

export default function App() {
  const navigation = useNavigationGuard();
  const { pathname } = useLocation();

  if (
    DashboardThumbnailLab &&
    matchPath("/dev/dashboard-thumbnail", pathname)
  ) {
    return (
      <AppLayout showAccount={false}>
        <DashboardThumbnailLab />
      </AppLayout>
    );
  }
  if (ComponentPlayground && matchPath("/dev/components", pathname)) {
    return (
      <AppLayout showAccount={false}>
        <ComponentPlayground />
      </AppLayout>
    );
  }

  return (
    <SessionProvider>
      <NavigationContext.Provider value={navigation}>
        <ApplicationRoutes />
      </NavigationContext.Provider>
    </SessionProvider>
  );
}
