import test from "node:test";
import assert from "node:assert/strict";

import { appendChartToDashboard } from "../src/features/analytics/appendChartToDashboard.ts";

const input = {
    datasetId: "source",
    type: "BarChart",
    title: "Revenue by region",
    groupByColumn: "region",
    measureColumn: "revenue",
    aggregation: "Sum",
};

test("adding a configured draft preserves its exact ID, layout, and existing widgets", async () => {
    const layout = { x: 12, y: 14, width: 6, height: 14 };
    const detached = {
        id: "old-detached",
        dashboardId: "board",
        datasetId: null,
        type: "Kpi",
        title: "Missing source",
        groupByColumn: "region",
        measureColumn: "revenue",
        aggregation: "Count",
        layout: { x: 0, y: 0, width: 6, height: 14 },
        createdAtUtc: "2026-11-27T00:00:00Z",
    };
    const calls = [];
    const adapter = {
        getDashboardEditorState: async () => {
            calls.push("GET");
            return { dashboard: { revision: 8 }, widgets: [detached] };
        },
        updateDashboardWidgets: async (projectId, dashboardId, updates, revision) => {
            calls.push("PUT");
            assert.equal(projectId, "project");
            assert.equal(dashboardId, "board");
            assert.equal(revision, 8);
            assert.equal(updates.length, 2);
            assert.equal(updates[0].widgetId, detached.id);
            assert.equal(updates[0].datasetId, null);
            assert.deepEqual(updates[1], {
                widgetId: "draft-widget-id",
                ...input,
                layout,
            });
            return { revision: 9 };
        },
    };

    const result = await appendChartToDashboard(
        adapter,
        "project",
        "board",
        input,
        { widgetId: "draft-widget-id", layout },
    );
    assert.deepEqual(result, { revision: 9 });
    assert.deepEqual(calls, ["GET", "PUT"]);
});

test("failed draft save does not retry blindly after a conflict", async () => {
    let writes = 0;
    const adapter = {
        getDashboardEditorState: async () => ({
            dashboard: { revision: 3 },
            widgets: [],
        }),
        updateDashboardWidgets: async () => {
            writes++;
            throw new Error("Dashboard revision conflict.");
        },
    };

    await assert.rejects(
        appendChartToDashboard(adapter, "project", "board", input),
        /revision conflict/,
    );
    assert.equal(writes, 1);
});
