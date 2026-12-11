import type { Widget } from "../data/types";
import { demoAdapter } from "../mocks/adapter";
import { queryRows } from "../mocks/analytics";
import { createSeed } from "../mocks/seed";
import type { SessionContextValue } from "../session/SessionContext";

const seed = createSeed();
const manyGroups = Array.from({ length: 21 }, (_, index) => ({
  label: index === 20 ? "Other groups" : `Customer segment ${index + 1}`,
  value: 68210 / (index + 1),
}));

export const ignore = () => undefined;

export const labSession: SessionContextValue = {
  session: null,
  mode: "demo",
  cacheScope: "dev-thumbnail-lab",
  loading: false,
  restorationError: null,
  retrySession: ignore,
  clearSession: ignore,
  startDemo: ignore,
  signIn: ignore,
  signOut: async () => undefined,
  adapter: {
    ...demoAdapter,
    async query(id, config) {
      // Match the query reader's 20 groups plus combined remainder.
      if (id === "lab-many-groups") return manyGroups;
      const source = seed.datasets.find((item) => item.dataset.id === id);
      if (!source) throw new Error("Missing experiment source.");
      return queryRows(source.columns, source.rows, config);
    },
  },
};

const base = seed.widgets[0];
const heavy: Widget = {
  ...base,
  id: "group-averages",
  title: "Average revenue by segment",
  datasetId: "lab-many-groups",
  groupByColumn: "customer_segment",
  aggregation: "Average",
};
const mixed = [
  ...seed.widgets,
  { ...base, id: "results", title: "Revenue table" },
  { ...base, id: "detached", title: "Archived source", datasetId: null },
].map((widget, index): Widget => ({
  ...widget,
  layout: {
    x: (index % 3) * 8,
    y: Math.floor(index / 3) * 14,
    width: 8,
    height: 14,
  },
}));

export const scenarios = {
  Single: [{ ...base, layout: { x: 0, y: 0, width: 24, height: 14 } }],
  Mixed: mixed,
  Tall: Array.from({ length: 10 }, (_, index) =>
    mixed.map((widget) => ({
      ...widget,
      id: `${widget.id}-${index}`,
      layout: { ...widget.layout, y: widget.layout.y + 28 * index },
    })),
  ).flat(),
  Heavy: [{ ...heavy, layout: { x: 0, y: 0, width: 24, height: 30 } }],
  Dense: Array.from({ length: 12 }, (_, index) => {
    const widget = index % 4 === 0 ? heavy : mixed[index % mixed.length];
    return {
      ...widget,
      id: `${widget.id}-dense-${index}`,
      layout: {
        x: (index % 4) * 6,
        y: Math.floor(index / 4) * 14,
        width: 6,
        height: 14,
      },
    };
  }),
  "Crop boundary": [
    { ...mixed[1], layout: { x: 0, y: 0, width: 24, height: 18 } },
    { ...mixed[2], layout: { x: 0, y: 18, width: 12, height: 22 } },
    { ...mixed[4], layout: { x: 12, y: 27, width: 12, height: 16 } },
    { ...mixed[3], layout: { x: 0, y: 40, width: 24, height: 18 } },
  ],
};

export type LabScenario = keyof typeof scenarios;
