import { useState } from "react";
import {
  ActionIcon,
  Button,
  FileButton,
  Menu,
  Pagination,
  SegmentedControl,
  Select,
  Table,
  Tabs,
  TextInput,
} from "@mantine/core";
import {
  Ellipsis,
  ExternalLink,
  FileUp,
  Info,
  Pencil,
  Search,
} from "lucide-react";

import { ResourceState } from "../components/feedback/ResourceState";
import { ResourceStatus, type ResourceStatusValue } from "../components/feedback/ResourceStatus";
import { DataFormatIcon } from "../components/icons/DataFormatIcon";
import type { DataFormat } from "../components/icons/dataFormatIcons";
import { libraryPaginationProps, resourceTableProps } from "../theme/library";

import "./libraryExamples.css";

const sources = [
  ["Retail sales", "CSV", "original", "ready", 12480],
  ["Customer support", "Excel", "original", "ready", 3480],
  ["Web events", "JSON", "original", "needs-repair", 12800],
  ["Inventory", "PostgreSQL", "original", "importing", null],
  ["Monthly revenue", "CSV", "prepared", "ready", 96],
  ["Regional overview", "Excel", "prepared", "draft", null],
  ["Order history", "CSV", "original", "failed", null],
  ["Supplier directory", "PostgreSQL", "original", "pending", null],
] as const satisfies readonly [
  string,
  DataFormat,
  "original" | "prepared",
  ResourceStatusValue,
  number | null,
][];

const datasets = Array.from({ length: 124 }, (_, index) => {
  const [name, format, kind, status, rows] = sources[index % sources.length];
  const collection = Math.floor(index / sources.length);

  return {
    id: index + 1,
    name: collection === 0 ? name : name + " · " + (collection + 1),
    format,
    kind,
    status,
    rows,
  };
});

const tabs = [
  { value: "all", label: "All datasets" },
  { value: "original", label: "Original" },
  { value: "prepared", label: "Prepared" },
];

const statuses = [
  { value: "all", label: "All statuses" },
  { value: "ready", label: "Ready" },
  { value: "importing", label: "Importing" },
  { value: "pending", label: "Pending" },
  { value: "needs-repair", label: "Needs repair" },
  { value: "failed", label: "Failed" },
  { value: "draft", label: "Draft" },
];

const sorts = [
  { value: "recent", label: "Recently added" },
  { value: "name", label: "Name A–Z" },
  { value: "rows", label: "Most rows" },
];

const listActions = [
  ["Open dataset", ExternalLink],
  ["Rename", Pencil],
  ["View details", Info],
] as const;

const numberFormat = new Intl.NumberFormat("en-US");

type DemoDataset = (typeof datasets)[number];

function DatasetActions({
  name,
  onAction,
}: {
  name: string;
  onAction: (action: string) => void;
}) {
  return (
    <Menu position="bottom-end" returnFocus>
      <Menu.Target>
        <ActionIcon
          size="sm"
          variant="subtle"
          aria-label={"Actions for " + name}
        >
          <Ellipsis size={18} strokeWidth={1.75} aria-hidden="true" />
        </ActionIcon>
      </Menu.Target>
      <Menu.Dropdown>
        {listActions.map(([label, Icon]) => (
          <Menu.Item
            key={label}
            leftSection={
              <Icon size={16} strokeWidth={1.75} aria-hidden="true" />
            }
            onClick={() => onAction(label + " · " + name)}
          >
            {label}
          </Menu.Item>
        ))}
      </Menu.Dropdown>
    </Menu>
  );
}

function DatasetIdentity({ dataset }: { dataset: DemoDataset }) {
  return (
    <div className="aperture-dataset-identity">
      <DataFormatIcon format={dataset.format} />
      <div>
        <strong>{dataset.name}</strong>
        <p className="muted">{dataset.format}</p>
      </div>
    </div>
  );
}

export function LibraryExamples() {
  const [category, setCategory] = useState("all");
  const [search, setSearch] = useState("");
  const [status, setStatus] = useState("all");
  const [sort, setSort] = useState("recent");
  const [view, setView] = useState("table");
  const [pageSize, setPageSize] = useState(10);
  const [page, setPage] = useState(1);
  const [action, setAction] = useState("");
  const searchTerm = search.trim().toLowerCase();

  const results = datasets.filter(
    (dataset) =>
      (category === "all" || category === dataset.kind) &&
      (status === "all" || status === dataset.status) &&
      dataset.name.toLowerCase().includes(searchTerm),
  );
  if (sort === "name")
    results.sort((a, b) =>
      a.name.localeCompare(b.name, "en", { numeric: true }),
    );
  if (sort === "rows") results.sort((a, b) => (b.rows ?? -1) - (a.rows ?? -1));
  if (sort === "recent") results.reverse();

  const first = (page - 1) * pageSize;
  const visible = results.slice(first, first + pageSize);
  const pageCount = Math.max(1, Math.ceil(results.length / pageSize));

  return (
    <section className="pg-section" aria-labelledby="pg-library">
      <div className="aperture-library-heading">
        <h2 id="pg-library">Dataset library</h2>
        <FileButton
          accept=".csv,text/csv"
          onChange={(file) =>
            file && setAction("Selected " + file.name + " for the demo.")
          }
        >
          {(props) => (
            <Button
              {...props}
              leftSection={
                <FileUp size={18} strokeWidth={1.75} aria-hidden="true" />
              }
            >
              Import data
            </Button>
          )}
        </FileButton>
      </div>

      <Tabs
        value={category}
        onChange={(value) => {
          if (!value) return;
          setCategory(value);
          setPage(1);
        }}
        className="aperture-library-tabs"
        keepMounted={false}
      >
        <Tabs.List aria-label="Dataset categories">
          {tabs.map(({ value, label }) => (
            <Tabs.Tab key={value} value={value}>
              {label}
            </Tabs.Tab>
          ))}
        </Tabs.List>

        {tabs.map(({ value }) => (
          <Tabs.Panel
            key={value}
            value={value}
            className="aperture-library-panel"
          >
            {category === value && (
              <>
                <div className="aperture-library-toolbar">
                  <TextInput
                    type="search"
                    aria-label="Search library datasets"
                    placeholder="Search datasets"
                    value={search}
                    leftSection={
                      <Search size={18} strokeWidth={1.75} aria-hidden="true" />
                    }
                    onChange={(event) => {
                      setSearch(event.currentTarget.value);
                      setPage(1);
                    }}
                  />
                  <div className="aperture-library-filters">
                    <Select
                      aria-label="Filter by status"
                      data={statuses}
                      value={status}
                      allowDeselect={false}
                      onChange={(value) => {
                        if (!value) return;
                        setStatus(value);
                        setPage(1);
                      }}
                    />
                    <Select
                      aria-label="Sort datasets"
                      data={sorts}
                      value={sort}
                      allowDeselect={false}
                      onChange={(value) => {
                        if (!value) return;
                        setSort(value);
                        setPage(1);
                      }}
                    />
                    <Select
                      aria-label="Datasets per page"
                      data={[10, 25, 50].map((size) => ({
                        value: String(size),
                        label: size + " per page",
                      }))}
                      value={String(pageSize)}
                      allowDeselect={false}
                      onChange={(value) => {
                        if (!value) return;
                        setPageSize(Number(value));
                        setPage(1);
                      }}
                    />
                  </div>
                </div>

                <div className="pg-library-view">
                  <SegmentedControl
                    aria-label="Dataset view"
                    data={[
                      { value: "table", label: "Table" },
                      { value: "cards", label: "Cards" },
                    ]}
                    value={view}
                    onChange={setView}
                    className="aperture-library-segmented"
                  />
                </div>

                {visible.length === 0 ? (
                  <ResourceState
                    Icon={Search}
                    title="No matching datasets"
                    description="Try a different search term or adjust your filters."
                    action={
                      <Button
                        variant="outline"
                        onClick={() => {
                          setSearch("");
                          setStatus("all");
                          setPage(1);
                        }}
                      >
                        Clear filters
                      </Button>
                    }
                  />
                ) : view === "table" ? (
                  <div
                    className="aperture-table-frame"
                    role="region"
                    aria-label="Dataset table scroll area"
                    tabIndex={0}
                  >
                    <Table
                      {...resourceTableProps}
                      aria-label="Library datasets"
                    >
                      <Table.Thead>
                        <Table.Tr>
                          <Table.Th scope="col">Name</Table.Th>
                          <Table.Th scope="col">Status</Table.Th>
                          <Table.Th scope="col" data-numeric>
                            Rows
                          </Table.Th>
                          <Table.Th scope="col" aria-label="Actions" />
                        </Table.Tr>
                      </Table.Thead>
                      <Table.Tbody>
                        {visible.map((dataset) => (
                          <Table.Tr key={dataset.id}>
                            <Table.Th scope="row">
                              <DatasetIdentity dataset={dataset} />
                            </Table.Th>
                            <Table.Td>
                              <ResourceStatus status={dataset.status} />
                            </Table.Td>
                            <Table.Td data-numeric>
                              {dataset.rows === null
                                ? "—"
                                : numberFormat.format(dataset.rows)}
                            </Table.Td>
                            <Table.Td>
                              <DatasetActions
                                name={dataset.name}
                                onAction={setAction}
                              />
                            </Table.Td>
                          </Table.Tr>
                        ))}
                      </Table.Tbody>
                    </Table>
                  </div>
                ) : (
                  <ul className="pg-library-cards" aria-label="Dataset cards">
                    {visible.map((dataset) => (
                      <li key={dataset.id}>
                        <DatasetIdentity dataset={dataset} />
                        <div>
                          <ResourceStatus status={dataset.status} />
                          <DatasetActions
                            name={dataset.name}
                            onAction={setAction}
                          />
                        </div>
                      </li>
                    ))}
                  </ul>
                )}

                <div className="aperture-library-footer">
                  <p className="muted" role="status">
                    {results.length > 0
                      ? "Showing " +
                        (first + 1) +
                        "–" +
                        (first + visible.length) +
                        " of " +
                        results.length +
                        " datasets"
                      : "Showing 0 datasets"}
                  </p>
                  <Pagination
                    aria-label="Dataset pages"
                    {...libraryPaginationProps}
                    total={pageCount}
                    value={page}
                    onChange={setPage}
                  />
                </div>
              </>
            )}
          </Tabs.Panel>
        ))}
      </Tabs>

      {action && (
        <p className="muted" role="status">
          {action}
        </p>
      )}
    </section>
  );
}
