import test from "node:test";
import assert from "node:assert/strict";

import { appendChartToDashboard } from "../src/features/analytics/appendChartToDashboard.ts";

const input = {
  datasetId: "new-source",
  type: "BarChart",
  title: "Revenue by region",
  groupByColumn: "region",
  measureColumn: "revenue",
  aggregation: "Sum",
};

const placement = {
  widgetId: "new-widget",
  layout: { x: 6, y: 0, width: 6, height: 14 },
};

const detached = {
  id: "old-detached",
  dashboardId: "board",
  datasetId: null,
  type: "Kpi",
  title: "Chart without source",
  groupByColumn: "region",
  measureColumn: "revenue",
  aggregation: "Count",
  layout: { x: 0, y: 0, width: 6, height: 14 },
  createdAtUtc: "2026-11-27T00:00:00Z",
};

test("appends a chart without removing existing or detached widgets", async () => {
  const calls = [];
  const widgets = [detached];

  const adapter = {
    getDashboardEditorState: async (dashboardId) => {
      calls.push("GET");

      return {
        dashboard: {
          id: dashboardId,
          name: "Sales",
          revision: 10,
        },
        widgets,
      };
    },

    updateDashboardWidgets: async (dashboardId, updates, revision) => {
      calls.push("PUT");

      assert.equal(dashboardId, "board");
      assert.equal(revision, 10);
      assert.equal(updates.length, 2);

      assert.deepEqual(updates[0], {
        widgetId: detached.id,
        datasetId: null,
        type: detached.type,
        title: detached.title,
        groupByColumn: detached.groupByColumn,
        measureColumn: detached.measureColumn,
        aggregation: detached.aggregation,
        layout: detached.layout,
      });

      const added = updates[1];

      assert.equal(added.datasetId, input.datasetId);
      assert.equal(added.title, input.title);
      assert.equal(added.type, input.type);
      assert.equal(added.aggregation, input.aggregation);
      assert.equal(added.widgetId, placement.widgetId);
      assert.notEqual(added.widgetId, detached.id);
      assert.deepEqual(added.layout, placement.layout);

      return { revision: 11 };
    },
  };

  const result = await appendChartToDashboard(
    adapter,
    "board",
    input,
    placement,
  );

  assert.deepEqual(result, { revision: 11 });
  assert.deepEqual(calls, ["GET", "PUT"]);
});

test("supports adding the first widget to an empty dashboard", async () => {
  let submittedWidgets;

  const adapter = {
    getDashboardEditorState: async () => ({
      dashboard: { id: "empty", revision: 0 },
      widgets: [],
    }),

    updateDashboardWidgets: async (_, updates, revision) => {
      assert.equal(revision, 0);
      submittedWidgets = updates;

      return { revision: 1 };
    },
  };

  await appendChartToDashboard(adapter, "empty", input, placement);

  assert.equal(submittedWidgets.length, 1);
  assert.equal(submittedWidgets[0].datasetId, input.datasetId);
});

test("does not automatically overwrite a revision conflict", async () => {
  let saveAttempts = 0;

  const adapter = {
    getDashboardEditorState: async () => ({
      dashboard: { id: "board", revision: 3 },
      widgets: [],
    }),

    updateDashboardWidgets: async () => {
      saveAttempts++;

      throw new Error("Dashboard revision conflict.");
    },
  };

  await assert.rejects(
    appendChartToDashboard(adapter, "board", input, placement),
    /revision conflict/,
  );

  assert.equal(saveAttempts, 1);
});

test("does not write anything when snapshot retrieval fails", async () => {
  let writes = 0;

  const adapter = {
    getDashboardEditorState: async () => {
      throw new Error("Dashboard unavailable.");
    },

    updateDashboardWidgets: async () => {
      writes++;
    },
  };

  await assert.rejects(
    appendChartToDashboard(adapter, "board", input, placement),
    /Dashboard unavailable/,
  );

  assert.equal(writes, 0);
});
