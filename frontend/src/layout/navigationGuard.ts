import {
  createContext,
  useCallback,
  useLayoutEffect,
  useRef,
  type MouseEvent,
} from "react";

type Guard = (path?: string, canCancel?: boolean) => boolean;
export type RegisterNavigationGuard = (guard: Guard) => () => void;
export const NavigationContext = createContext<ReturnType<
  typeof useNavigationGuard
> | null>(null);

export function focusMainContent(event: MouseEvent<HTMLAnchorElement>) {
  if (
    event.button !== 0 ||
    event.ctrlKey ||
    event.metaKey ||
    event.shiftKey ||
    event.altKey
  )
    return;
  const main = document.getElementById("main-content");
  if (!main) return;
  event.preventDefault();
  main.focus();
}

type HistoryPosition = {
  path: string;
  nativeKey?: string;
  index?: number;
};

function historyPosition(): HistoryPosition {
  return {
    path: location.pathname,
    nativeKey: window.navigation?.currentEntry?.key,
    index: Number.isInteger(history.state?.idx) ? history.state.idx : undefined,
  };
}

export function historyReturnTarget(
  from: HistoryPosition,
  to: HistoryPosition,
): { key: string } | { delta: number } | null {
  if (from.nativeKey && to.nativeKey && from.nativeKey !== to.nativeKey)
    return { key: from.nativeKey };
  if (
    from.index !== undefined &&
    to.index !== undefined &&
    from.index !== to.index
  )
    return { delta: from.index - to.index };
  return null;
}

function isSameEntry(from: HistoryPosition, to: HistoryPosition) {
  if (from.nativeKey && to.nativeKey) return from.nativeKey === to.nativeKey;
  return (
    from.index !== undefined && from.index === to.index && from.path === to.path
  );
}

export function useNavigationGuard() {
  const entry = useRef<{ guard: Guard; position: HistoryPosition } | null>(
    null,
  );
  const register = useCallback<RegisterNavigationGuard>((guard) => {
    entry.current = { guard, position: historyPosition() };
    return () => {
      if (entry.current?.guard === guard) entry.current = null;
    };
  }, []);
  const canLeave = useCallback(
    (path?: string) => entry.current?.guard(path) !== false,
    [],
  );

  useLayoutEffect(() => {
    let returning: HistoryPosition | undefined;
    let timer: ReturnType<typeof setTimeout> | undefined;
    function settled() {
      returning = undefined;
      clearTimeout(timer);
    }

    function returnTo(
      target: NonNullable<ReturnType<typeof historyReturnTarget>>,
    ) {
      if ("key" in target) {
        const result = window.navigation.traverseTo(target.key);
        void result.committed?.catch(() => {});
        void result.finished?.catch(() => {});
      } else {
        history.go(target.delta);
      }
    }

    function traverse(event: PopStateEvent) {
      const current = entry.current;
      if (!current) return;
      const destination = historyPosition();
      if (returning) {
        if (isSameEntry(returning, destination)) {
          settled();
        } else {
          event.stopImmediatePropagation();
          const target = historyReturnTarget(returning, destination);
          // A rapid second traversal may interrupt the return. The native
          // entry key is absolute, so requesting it again cannot overshoot.
          if (target && "key" in target) returnTo(target);
        }
        return;
      }
      if (current.position.path === destination.path) {
        current.position = destination;
        return;
      }

      const target = historyReturnTarget(current.position, destination);
      // Without either position source this traversal cannot be reversed.
      // Let the router follow the real entry and still attempt to preserve edits.
      if (current.guard(destination.path, target !== null) || !target) return;

      event.stopImmediatePropagation();
      returning = current.position;
      timer = setTimeout(settled, 1000);
      returnTo(target);
    }

    window.addEventListener("popstate", traverse, true);
    return () => {
      settled();
      window.removeEventListener("popstate", traverse, true);
    };
  }, []);
  return { register, canLeave };
}
