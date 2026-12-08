import { useState } from "react";
import { ActionIcon, Menu, Select } from "@mantine/core";
import {
  Ellipsis,
  ExternalLink,
  FileDown,
  Info,
  Pencil,
  Trash2,
  type LucideIcon,
} from "lucide-react";

const datasetOptions = ["Retail sales", "Customer support", "Inventory"];

const groupedOptions = [
  { group: "Original", items: ["Retail sales", "Customer support"] },
  { group: "Prepared", items: ["Monthly revenue", "Response times"] },
];

const monthlyOptions = Array.from({ length: 24 }, (_, index) => {
  const year = 2025 + Math.floor(index / 12);
  const month = String((index % 12) + 1).padStart(2, "0");
  return `Sales · ${year}-${month}`;
});

const menuActions: { label: string; Icon: LucideIcon; disabled?: boolean }[] = [
  { label: "Open dataset", Icon: ExternalLink },
  { label: "Rename", Icon: Pencil },
  { label: "View details", Icon: Info },
  { label: "Export", Icon: FileDown, disabled: true },
];

function ContextMenuExample() {
  const [lastAction, setLastAction] = useState("");

  return (
    <section className="pg-section" aria-labelledby="pg-menu">
      <h2 id="pg-menu">Context menu</h2>
      <div className="pg-inline">
        <Menu width={224} position="bottom-start" returnFocus>
          <Menu.Target>
            <ActionIcon variant="outline" aria-label="Dataset actions">
              <Ellipsis size={18} strokeWidth={1.75} aria-hidden="true" />
            </ActionIcon>
          </Menu.Target>
          <Menu.Dropdown>
            {menuActions.map(({ label, Icon, disabled }) => (
              <Menu.Item
                key={label}
                disabled={disabled}
                leftSection={
                  <Icon size={16} strokeWidth={1.75} aria-hidden="true" />
                }
                onClick={() => setLastAction(label)}
              >
                {label}
              </Menu.Item>
            ))}
            <Menu.Divider role="separator" />
            <Menu.Item
              color="red.9"
              leftSection={
                <Trash2 size={16} strokeWidth={1.75} aria-hidden="true" />
              }
              onClick={() => setLastAction("Delete dataset")}
            >
              Delete dataset
            </Menu.Item>
          </Menu.Dropdown>
        </Menu>
        <p className="pg-action-result muted" role="status">
          {lastAction && `Demo action: ${lastAction}`}
        </p>
      </div>
    </section>
  );
}

export function DropdownExamples() {
  const [emptySearch, setEmptySearch] = useState("No match");

  return (
    <>
      <section className="pg-section" aria-labelledby="pg-dropdowns">
        <h2 id="pg-dropdowns">Dropdowns and selects</h2>
        <div className="pg-select-grid">
          <Select
            label="Standard select"
            data={datasetOptions}
            defaultValue="Retail sales"
          />
          <Select
            label="Searchable select"
            placeholder="Search datasets"
            data={datasetOptions}
            searchable
          />
          <Select
            label="Grouped options"
            placeholder="Choose a dataset"
            data={groupedOptions}
          />
          <Select
            label="Scrollable list"
            placeholder="Choose a month"
            data={monthlyOptions}
          />
          <Select
            label="Empty search result"
            placeholder="Search datasets"
            data={datasetOptions}
            searchValue={emptySearch}
            onSearchChange={setEmptySearch}
            searchable
          />
          <Select
            label="Unavailable options"
            placeholder="Choose a dataset"
            data={[
              { value: "retail", label: "Retail sales" },
              {
                value: "inventory",
                label: "Inventory (unavailable)",
                disabled: true,
              },
              { value: "support", label: "Customer support" },
            ]}
          />
        </div>
      </section>
      <ContextMenuExample />
    </>
  );
}
