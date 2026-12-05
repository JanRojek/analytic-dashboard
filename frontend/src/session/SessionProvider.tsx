import {
  useCallback,
  useEffect,
  useMemo,
  useRef,
  useState,
  type ReactNode,
} from "react";
import { useQueryClient } from "@tanstack/react-query";
import { getAdapter } from "../data/adapter";
import { ApiError, authApi, subscribeToSessionExpiry } from "../data/api";
import { SessionContext, type Session } from "./SessionContext";
import type { User } from "../data/types";
import { demoUser } from "../mocks/seed";

const modeKey = "aperture.mode.v1";
const legacySessionKey = "aperture.session.v1";

function readStoredMode(): "demo" | null {
  try {
    if (localStorage.getItem(modeKey) === "demo") {
      return "demo";
    }

    // Temporary compatibility with sessions saved by the previous version.
    const legacy = JSON.parse(
      localStorage.getItem(legacySessionKey) || "null",
    ) as Session | null;

    return legacy?.mode === "demo" ? "demo" : null;
  } catch {
    return null;
  }
}

function clearStoredMode() {
  try {
    localStorage.removeItem(modeKey);
    localStorage.removeItem(legacySessionKey);
  } catch {
    // Browser storage is optional for API sessions.
  }
}

function storeDemoMode() {
  try {
    localStorage.setItem(modeKey, "demo");
    localStorage.removeItem(legacySessionKey);
  } catch {
    // Demo still works for the current tab if storage is unavailable.
  }
}

export function SessionProvider({ children }: { children: ReactNode }) {
  const queryClient = useQueryClient();

  const [session, setSession] = useState<Session | null>(() =>
    readStoredMode() === "demo" ? { mode: "demo", user: demoUser } : null,
  );

  const [loading, setLoading] = useState(() => readStoredMode() !== "demo");

  const [restorationError, setRestorationError] = useState<Error | null>(null);

  const [restoreAttempt, setRestoreAttempt] = useState(0);

  const [boundary, setBoundary] = useState(() => ({
    controller: new AbortController(),
    generation: 0,
  }));
  const currentBoundary = useRef(boundary);

  const resetSessionRequests = useCallback(() => {
    const previous = currentBoundary.current;
    const next = {
      controller: new AbortController(),
      generation: previous.generation + 1,
    };
    currentBoundary.current = next;
    previous.controller.abort();
    queryClient.clear();
    setBoundary(next);
  }, [queryClient]);

  const clearSession = useCallback(() => {
    clearStoredMode();
    resetSessionRequests();
    setSession(null);
    setRestorationError(null);
    setLoading(false);
  }, [resetSessionRequests]);

  useEffect(
    () =>
      subscribeToSessionExpiry(() => {
        if (session?.mode === "api") {
          clearSession();
        }
      }),
    [clearSession, session?.mode],
  );

  useEffect(() => {
    if (readStoredMode() === "demo") return;

    const restore = new AbortController();
    const signal = AbortSignal.any([
      restore.signal,
      currentBoundary.current.controller.signal,
    ]);

    authApi
      .me(signal)
      .then((user) => {
        if (signal.aborted) return;

        setSession({
          mode: "api",
          user,
        });

        setRestorationError(null);
      })
      .catch((error: unknown) => {
        if (signal.aborted) return;

        if (error instanceof ApiError && error.status === 401) {
          clearSession();
          return;
        }

        setRestorationError(
          error instanceof Error
            ? error
            : new Error("Unable to restore your session. Please try again."),
        );
      })
      .finally(() => {
        if (!signal.aborted) {
          setLoading(false);
        }
      });

    return () => {
      restore.abort();
    };
  }, [clearSession, restoreAttempt]);

  function enterDemo() {
    storeDemoMode();
    resetSessionRequests();
    setRestorationError(null);
    setLoading(false);

    setSession({
      mode: "demo",
      user: demoUser,
    });
  }

  function enterApi(user: User) {
    clearStoredMode();
    resetSessionRequests();
    setRestorationError(null);
    setLoading(false);

    setSession({
      mode: "api",
      user,
    });
  }

  async function signOut() {
    const signal = currentBoundary.current.controller.signal;
    if (session?.mode === "api") {
      try {
        await authApi.logout(signal);
      } catch (error) {
        if (signal.aborted) return;
        if (!(error instanceof ApiError && error.status === 401)) {
          throw error;
        }
      }
    }

    if (!signal.aborted) clearSession();
  }

  const mode = session?.mode ?? "api";
  const adapter = useMemo(
    () => getAdapter(mode, boundary.controller.signal),
    [mode, boundary],
  );
  const cacheScope = [mode, session?.user.id, boundary.generation].join(":");

  return (
    <SessionContext.Provider
      value={{
        session,
        mode,
        adapter,
        cacheScope,
        loading,
        restorationError,
        clearSession,

        retrySession: () => {
          setLoading(true);
          setRestoreAttempt((value) => value + 1);
        },

        startDemo: enterDemo,
        signIn: enterApi,
        signOut,
      }}
    >
      {children}
    </SessionContext.Provider>
  );
}
