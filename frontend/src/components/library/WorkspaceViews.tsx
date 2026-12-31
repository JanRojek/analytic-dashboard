import "./workspaceTable.css";
import { Tabs } from "@mantine/core";

const views = ["Data preview", "Columns", "Corrections"] as const;
export type WorkspaceView = (typeof views)[number];
export function WorkspaceViews({
  value,
  onChange,
}: {
  value: WorkspaceView;
  onChange: (value: WorkspaceView) => void;
}) {
  return (
    <Tabs
      className="aperture-library-tabs"
      value={value}
      onChange={(v) => {
        const next = views.find((view) => view === v);
        if (next) onChange(next);
      }}
    >
      <Tabs.List aria-label="Workspace views">
        {views.map((view) => (
          <Tabs.Tab key={view} value={view}>
            {view}
          </Tabs.Tab>
        ))}
      </Tabs.List>
    </Tabs>
  );
}
