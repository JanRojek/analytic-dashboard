type BrowserScheduler = {
  yield?: () => Promise<void>;
  postTask?: (
    callback: () => void,
    options: { priority: "background"; signal: AbortSignal },
  ) => Promise<void>;
};

const scheduler = (globalThis as { scheduler?: BrowserScheduler }).scheduler;

export function nextFrame(signal: AbortSignal) {
  signal.throwIfAborted();
  return new Promise<void>((resolve, reject) => {
    const id = requestAnimationFrame(() => {
      signal.removeEventListener("abort", cancel);
      resolve();
    });
    function cancel() {
      cancelAnimationFrame(id);
      reject(signal.reason);
    }
    signal.addEventListener("abort", cancel, { once: true });
  });
}

export async function yieldToBrowser(signal: AbortSignal) {
  signal.throwIfAborted();
  if (scheduler?.yield) await scheduler.yield();
  else await new Promise<void>((resolve) => setTimeout(resolve, 0));
  signal.throwIfAborted();
}

export async function waitForIdle(signal: AbortSignal) {
  signal.throwIfAborted();
  if (typeof window.requestIdleCallback === "function") {
    await new Promise<void>((resolve, reject) => {
      let id = window.requestIdleCallback(check);
      function check(deadline: IdleDeadline) {
        if (deadline.timeRemaining() < 4) {
          id = window.requestIdleCallback(check);
          return;
        }
        signal.removeEventListener("abort", cancel);
        resolve();
      }
      function cancel() {
        window.cancelIdleCallback(id);
        reject(signal.reason);
      }
      signal.addEventListener("abort", cancel, { once: true });
    });
  } else if (scheduler?.postTask) {
    await scheduler.postTask(() => undefined, {
      priority: "background",
      signal,
    });
  } else {
    await nextFrame(signal);
    await yieldToBrowser(signal);
  }
  signal.throwIfAborted();
}
