type Stage =
  | "fontsMs"
  | "cloneMs"
  | "assetsMs"
  | "serializeMs"
  | "decodeMs"
  | "composeMs"
  | "encodeMs";

type TimingEntry = PerformanceEntry & { blockingDuration?: number };

export function observeCapture(started: number) {
  const stages: Record<Stage, number> = {
    fontsMs: 0,
    cloneMs: 0,
    assetsMs: 0,
    serializeMs: 0,
    decodeMs: 0,
    composeMs: 0,
    encodeMs: 0,
  };

  function collect(type: "longtask" | "long-animation-frame") {
    if (!PerformanceObserver.supportedEntryTypes.includes(type)) return null;
    const entries: TimingEntry[] = [];
    const observer = new PerformanceObserver((list) => {
      entries.push(...list.getEntries());
    });
    observer.observe({ type });

    return {
      observer,
      summarize(end: number) {
        entries.push(...observer.takeRecords());
        const overlapping = entries.filter(
          ({ startTime, duration }) =>
            startTime < end && startTime + duration > started,
        );
        return {
          count: overlapping.length,
          maxMs: Math.max(0, ...overlapping.map(({ duration }) => duration)),
          maxBlockingMs: Math.max(
            0,
            ...overlapping.map(({ blockingDuration }) => blockingDuration ?? 0),
          ),
          entries: overlapping.map(
            ({ startTime, duration, blockingDuration }) => ({
              startMs: startTime - started,
              durationMs: duration,
              blockingMs: blockingDuration,
            }),
          ),
        };
      },
    };
  }
  const tasks = collect("longtask");
  const frames = collect("long-animation-frame");
  let previous: number | undefined;
  let maxFrameGapMs = 0;
  let frameId = requestAnimationFrame(trackFrame);

  function trackFrame(time: number) {
    if (previous !== undefined) {
      maxFrameGapMs = Math.max(maxFrameGapMs, time - previous);
    }
    previous = time;
    frameId = requestAnimationFrame(trackFrame);
  }

  return {
    measure<T>(stage: Stage, action: () => T): T {
      const start = performance.now();
      try {
        return action();
      } finally {
        stages[stage] += performance.now() - start;
      }
    },
    async measureAsync<T>(stage: Stage, action: () => Promise<T>): Promise<T> {
      const start = performance.now();
      try {
        return await action();
      } finally {
        stages[stage] += performance.now() - start;
      }
    },
    async finish() {
      const ended = performance.now();
      // Let the rendering timeline deliver the final frame and observer entries.
      await new Promise<void>((resolve) => setTimeout(resolve, 0));
      return {
        started,
        ended,
        totalMs: ended - started,
        ...stages,
        longTasks: tasks?.summarize(ended) ?? null,
        longAnimationFrames: frames?.summarize(ended) ?? null,
        maxFrameGapMs,
      };
    },
    dispose() {
      cancelAnimationFrame(frameId);
      tasks?.observer.disconnect();
      frames?.observer.disconnect();
    },
  };
}

export type CaptureObserver = ReturnType<typeof observeCapture>;
