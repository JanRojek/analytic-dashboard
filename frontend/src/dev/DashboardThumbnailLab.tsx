import { useEffect, useRef, useState } from "react";
import { Button, Group, Select, TextInput } from "@mantine/core";
import { useIsFetching } from "@tanstack/react-query";

import { DashboardCanvas } from "../features/analytics/components/DashboardCanvas";
import { DashboardWidgetContent } from "../features/analytics/components/DashboardWidgetContent";
import { WidgetResults } from "../features/analytics/components/WidgetResults";
import { SessionContext } from "../session/SessionContext";
import {
  captureThumbnail,
  strategies,
  waitForCanvas,
  type CaptureStrategy,
} from "./captureThumbnail";
import {
  ignore,
  labSession,
  scenarios,
  type LabScenario,
} from "./thumbnailLabFixtures";

import "./dashboardThumbnailLab.css";

type CaptureResult = Omit<
  Awaited<ReturnType<typeof captureThumbnail>>,
  "blob"
> & {
  url: string;
  type: string;
  bytes: number;
  fontReadyMs: number;
  readinessMs: number;
};

const strategyLabels: Record<CaptureStrategy, string> = {
  Baseline: "A · Baseline",
  Canvas: "B · Optimized canvas",
  Widgets: "C · Widget by widget",
  Sliced: "D · Sliced widget preparation",
};

export default function DashboardThumbnailLab() {
  const params = new URLSearchParams(window.location.search);
  const [scenario, setScenario] = useState<LabScenario>(() => {
    const requested = params.get("scenario");
    return requested && Object.hasOwn(scenarios, requested)
      ? (requested as LabScenario)
      : "Mixed";
  });
  const [strategy, setStrategy] = useState<CaptureStrategy>(() => {
    const requested = strategies.find(
      (item) => item === params.get("strategy"),
    );
    return requested ?? "Baseline";
  });
  const [results, setResults] = useState<CaptureResult[]>([]);
  const [result, setResult] = useState<CaptureResult>();
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const [showSource, setShowSource] = useState(true);
  const [clicks, setClicks] = useState(0);
  const root = useRef<HTMLDivElement>(null);
  const running = useRef<AbortController | null>(null);
  const urls = useRef(new Map<CaptureStrategy, string>());
  const queries = useIsFetching({
    queryKey: ["chart-data", labSession.cacheScope],
  });
  const widgets = scenarios[scenario];

  useEffect(() => {
    const allocatedUrls = urls.current;
    function handleVisibility() {
      if (document.hidden) running.current?.abort();
    }
    document.addEventListener("visibilitychange", handleVisibility);
    return () => {
      running.current?.abort();
      running.current = null;
      allocatedUrls.forEach((url) => URL.revokeObjectURL(url));
      allocatedUrls.clear();
      document.removeEventListener("visibilitychange", handleVisibility);
    };
  }, []);

  function changeScenario(value: string | null) {
    if (!value || !Object.hasOwn(scenarios, value)) return;
    urls.current.forEach((url) => URL.revokeObjectURL(url));
    urls.current.clear();
    setResults([]);
    setResult(undefined);
    setScenario(value as LabScenario);
  }

  async function generate(leaveAfterSnapshot = false) {
    const node = root.current;
    if (!node || running.current) return;
    const controller = new AbortController();
    running.current = controller;
    setBusy(true);
    setMessage("");
    setResult(undefined);
    try {
      const readinessStarted = performance.now();
      const fontReadyMs = await waitForCanvas(
        node,
        widgets.length,
        controller.signal,
      );
      const readinessMs = performance.now() - readinessStarted;
      const measured = await captureThumbnail(
        node,
        strategy,
        controller.signal,
        {
          noPruning: params.has("unpruned"),
          fullStyles: params.has("fullStyles"),
          freshFonts: params.has("freshFonts"),
          useBlob: params.has("blobSvg"),
          idle: params.has("idle"),
        },
        leaveAfterSnapshot ? () => setShowSource(false) : undefined,
      );
      const { blob, ...metrics } = measured;
      const previous = urls.current.get(strategy);
      if (previous) URL.revokeObjectURL(previous);
      const url = URL.createObjectURL(blob);
      urls.current.set(strategy, url);
      const next = {
        ...metrics,
        url,
        type: blob.type,
        bytes: blob.size,
        fontReadyMs,
        readinessMs,
      };
      setResult(next);
      setResults((previous) => [
        ...previous.filter((item) => item.strategy !== strategy),
        next,
      ]);
    } catch (error) {
      if (running.current === controller) {
        setMessage(
          error instanceof DOMException && error.name === "AbortError"
            ? "Capture cancelled."
            : error instanceof Error
              ? error.message
              : "Capture failed.",
        );
      }
    } finally {
      if (running.current === controller) {
        running.current = null;
        setBusy(false);
      }
    }
  }

  return (
    <SessionContext.Provider value={labSession}>
      <section className="page-content thumbnail-lab">
        <h1>Dashboard thumbnail experiment</h1>
        <Group align="end">
          <Select
            label="Dashboard"
            data={Object.keys(scenarios)}
            value={scenario}
            allowDeselect={false}
            disabled={busy}
            onChange={changeScenario}
          />
          <Select
            label="Capture strategy"
            data={strategies.map((value) => ({
              value,
              label: strategyLabels[value],
            }))}
            value={strategy}
            allowDeselect={false}
            disabled={busy}
            onChange={(value) => {
              const option = strategies.find((item) => item === value);
              if (option) setStrategy(option);
            }}
          />
          <Button
            onClick={() => void generate()}
            disabled={busy || queries > 0 || !showSource}
          >
            Generate thumbnail
          </Button>
          <Button
            variant="default"
            onClick={() => running.current?.abort()}
            disabled={!busy}
          >
            Cancel capture
          </Button>
        </Group>
        <Group align="end">
          <Button
            variant="default"
            onClick={() => setClicks((value) => value + 1)}
          >
            Count clicks ({clicks})
          </Button>
          <TextInput label="Type during capture" />
          <Button
            variant="default"
            onClick={() => {
              if (showSource) running.current?.abort();
              setShowSource(!showSource);
            }}
          >
            {showSource ? "Leave preview" : "Open saved preview"}
          </Button>
          <Button
            variant="default"
            onClick={() => void generate(true)}
            disabled={
              !showSource ||
              busy ||
              queries > 0 ||
              strategy === "Widgets" ||
              strategy === "Sliced"
            }
          >
            Leave after snapshot
          </Button>
        </Group>
        {message && <p role="status">{message}</p>}
        {showSource && (
          <div className="is-viewing">
            <div className="thumbnail-lab-source" ref={root} key={scenario}>
              <DashboardCanvas
                editing={false}
                geometry={Object.fromEntries(
                  widgets.map(({ id, layout }) => [
                    id,
                    {
                      x: layout.x,
                      y: layout.y,
                      w: layout.width,
                      h: layout.height,
                    },
                  ]),
                )}
              >
                {widgets.map((widget) => (
                  <section
                    key={widget.id}
                    data-layout-id={widget.id}
                    className={
                      widget.type === "Kpi" && !widget.id.startsWith("results")
                        ? "canvas-chart is-kpi"
                        : "canvas-chart"
                    }
                  >
                    {widget.id.startsWith("results") ? (
                      <>
                        <div className="canvas-chart-heading">
                          <h2>{widget.title}</h2>
                        </div>
                        <WidgetResults widget={widget} />
                      </>
                    ) : (
                      <DashboardWidgetContent
                        widget={widget}
                        editing={false}
                        selected={false}
                        onSelect={ignore}
                        onInspectResults={ignore}
                      />
                    )}
                  </section>
                ))}
              </DashboardCanvas>
            </div>
          </div>
        )}
        {result && <CaptureMeasurements result={result} />}
        {results.length > 0 && (
          <div className="thumbnail-lab-comparison">
            {results.map((image) => (
              <figure key={image.strategy} data-strategy={image.strategy}>
                <figcaption>
                  {strategyLabels[image.strategy]} · {image.sourceWidth}px
                  source
                </figcaption>
                <img
                  src={image.url}
                  alt={`Thumbnail from ${strategyLabels[image.strategy]}`}
                  width={image.width}
                  height={image.height}
                />
                {image.eligible ? (
                  <a
                    href={image.url}
                    download={`dashboard-${image.strategy}.webp`}
                  >
                    Download WebP
                  </a>
                ) : (
                  <p>
                    {image.type} · {image.bytes} bytes outside the WebP contract
                  </p>
                )}
              </figure>
            ))}
          </div>
        )}
      </section>
    </SessionContext.Provider>
  );
}

function CaptureMeasurements({ result }: { result: CaptureResult }) {
  const { url, ...measurement } = result;
  return (
    <details>
      <summary>Capture measurements</summary>
      <pre aria-label="Capture measurements" data-image-url={url}>
        {JSON.stringify(measurement, null, 2)}
      </pre>
    </details>
  );
}
