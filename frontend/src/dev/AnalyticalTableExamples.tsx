import { useState } from "react";
import { ActionIcon, Button, Menu, Select, Table } from "@mantine/core";
import {
  ArrowDown,
  ArrowDown01,
  ArrowDown10,
  ArrowDownAZ,
  ArrowDownZA,
  ArrowUp,
  BarChart3,
  CalendarArrowDown,
  CalendarArrowUp,
  ChevronDown,
  Filter,
  ListRestart,
  X,
} from "lucide-react";

import { analyticalTableProps } from "../theme/library";

const regions = ["Europe", "North America", "Asia Pacific", "Latin America"];
const channels = ["Online", "Retail", "Partner"];

const rows = Array.from({ length: 28 }, (_, index) => {
  const quantity = index % 9 === 4 ? null : ((index * 7) % 42) + 1;
  return {
    id: 1001 + index,
    date: "2026-04-" + String(((index * 5) % 28) + 1).padStart(2, "0"),
    region:
      index % 11 === 5 || index === 7 ? null : regions[index % regions.length],
    channel: channels[index % channels.length],
    sku: "SKU-" + (340 + ((index * 13) % 19)),
    quantity,
    revenue:
      quantity === null || index % 12 === 2
        ? null
        : quantity * (16 + index * 0.25),
  };
});

type ColumnKey = keyof (typeof rows)[number];

const columns = [
  { key: "id", label: "Order ID", type: "number" },
  { key: "date", label: "Order date", type: "date" },
  { key: "region", label: "Region", type: "text" },
  { key: "channel", label: "Channel", type: "text" },
  { key: "sku", label: "Product SKU", type: "text" },
  { key: "quantity", label: "Quantity", type: "number" },
  { key: "revenue", label: "Revenue", type: "number" },
] as const satisfies readonly {
  key: ColumnKey;
  label: string;
  type: "number" | "text" | "date";
}[];

const sortOptions = {
  number: [
    ["Smallest to largest", ArrowDown01],
    ["Largest to smallest", ArrowDown10],
  ],
  text: [
    ["A to Z", ArrowDownAZ],
    ["Z to A", ArrowDownZA],
  ],
  date: [
    ["Oldest to newest", CalendarArrowDown],
    ["Newest to oldest", CalendarArrowUp],
  ],
} as const;

const textOrder = new Intl.Collator("en", {
  numeric: true,
  sensitivity: "base",
});
const currency = new Intl.NumberFormat("en-US", {
  style: "currency",
  currency: "USD",
});

type Sort = { key: ColumnKey; direction: "ascending" | "descending" };
type ColumnTool = { key: ColumnKey; kind: "filter" | "statistics" };

export function AnalyticalTableExamples() {
  const [sort, setSort] = useState<Sort | null>(null);
  const [tool, setTool] = useState<ColumnTool | null>(null);
  const [filter, setFilter] = useState<{
    key: ColumnKey;
    value: string;
  } | null>(null);

  const visible = filter
    ? rows.filter((row) =>
        filter.value === "missing"
          ? row[filter.key] === null
          : "value:" + row[filter.key] === filter.value,
      )
    : [...rows];

  if (sort) {
    visible.sort((a, b) => {
      const left = a[sort.key];
      const right = b[sort.key];
      if (left === null) return right === null ? 0 : 1;
      if (right === null) return -1;

      const order =
        typeof left === "number" && typeof right === "number"
          ? left - right
          : textOrder.compare(String(left), String(right));
      return sort.direction === "ascending" ? order : -order;
    });
  }

  const toolColumn = tool && columns.find((column) => column.key === tool.key);
  const distinct =
    tool &&
    new Set(
      (tool.kind === "filter" ? rows : visible).map((row) => row[tool.key]),
    );
  const missing =
    tool && visible.filter((row) => row[tool.key] === null).length;

  return (
    <section className="pg-section" aria-labelledby="pg-analytical-table">
      <h2 id="pg-analytical-table">Analytical table</h2>

      {tool && toolColumn && distinct && (
        <div
          className="pg-column-tool"
          role="group"
          aria-label={toolColumn.label + " column tools"}
        >
          {tool.kind === "filter" ? (
            <Select
              label={"Filter " + toolColumn.label}
              data={[
                { value: "all", label: "All values" },
                ...Array.from(distinct, (value) => ({
                  value: value === null ? "missing" : "value:" + value,
                  label: value === null ? "Missing values" : String(value),
                })),
              ]}
              value={filter?.key === tool.key ? filter.value : "all"}
              allowDeselect={false}
              onChange={(value) =>
                setFilter(
                  !value || value === "all" ? null : { key: tool.key, value },
                )
              }
            />
          ) : (
            <div>
              <strong>{toolColumn.label} statistics</strong>
              <p className="muted">
                {visible.length - (missing ?? 0)} populated · {missing} missing
                · {distinct.size - Number(distinct.has(null))} distinct values
              </p>
            </div>
          )}
          <ActionIcon
            size="sm"
            variant="subtle"
            aria-label="Close column tools"
            onClick={() => setTool(null)}
          >
            <X size={16} strokeWidth={1.75} aria-hidden="true" />
          </ActionIcon>
        </div>
      )}

      {filter && (
        <div className="pg-analytical-filter">
          <span className="muted" role="status">
            {visible.length} matching rows
          </span>
          <Button size="sm" variant="subtle" onClick={() => setFilter(null)}>
            Clear column filter
          </Button>
        </div>
      )}

      <div
        className="aperture-table-frame aperture-analytical-scroll"
        tabIndex={0}
        role="region"
        aria-label="Analytical table scroll area"
      >
        <Table {...analyticalTableProps} aria-label="Sample sales rows">
          <Table.Thead>
            <Table.Tr>
              <Table.Th data-row-number scope="col" aria-label="Row number">
                #
              </Table.Th>
              {columns.map(({ key, label, type }) => {
                const direction =
                  sort?.key === key ? sort.direction : undefined;
                const DirectionIcon =
                  direction === "ascending"
                    ? ArrowUp
                    : direction === "descending"
                      ? ArrowDown
                      : ChevronDown;
                const [[ascLabel, AscIcon], [descLabel, DescIcon]] =
                  sortOptions[type];

                return (
                  <Table.Th
                    key={key}
                    scope="col"
                    aria-sort={direction}
                    data-numeric={type === "number" || undefined}
                  >
                    <div className="aperture-column-heading">
                      <span>{label}</span>
                      <Menu position="bottom-end" returnFocus>
                        <Menu.Target>
                          <ActionIcon
                            variant="subtle"
                            size={24}
                            aria-label={"Column actions for " + label}
                          >
                            <DirectionIcon
                              size={16}
                              strokeWidth={1.75}
                              aria-hidden="true"
                            />
                          </ActionIcon>
                        </Menu.Target>
                        <Menu.Dropdown>
                          <Menu.Item
                            leftSection={
                              <AscIcon
                                size={16}
                                strokeWidth={1.75}
                                aria-hidden="true"
                              />
                            }
                            onClick={() =>
                              setSort({ key, direction: "ascending" })
                            }
                          >
                            {ascLabel}
                          </Menu.Item>
                          <Menu.Item
                            leftSection={
                              <DescIcon
                                size={16}
                                strokeWidth={1.75}
                                aria-hidden="true"
                              />
                            }
                            onClick={() =>
                              setSort({ key, direction: "descending" })
                            }
                          >
                            {descLabel}
                          </Menu.Item>
                          <Menu.Item
                            leftSection={
                              <ListRestart
                                size={16}
                                strokeWidth={1.75}
                                aria-hidden="true"
                              />
                            }
                            disabled={!direction}
                            onClick={() => setSort(null)}
                          >
                            Clear sorting
                          </Menu.Item>
                          <Menu.Divider />
                          <Menu.Item
                            leftSection={
                              <Filter
                                size={16}
                                strokeWidth={1.75}
                                aria-hidden="true"
                              />
                            }
                            onClick={() => setTool({ key, kind: "filter" })}
                          >
                            Filter values
                          </Menu.Item>
                          <Menu.Item
                            leftSection={
                              <BarChart3
                                size={16}
                                strokeWidth={1.75}
                                aria-hidden="true"
                              />
                            }
                            onClick={() => setTool({ key, kind: "statistics" })}
                          >
                            Column statistics
                          </Menu.Item>
                        </Menu.Dropdown>
                      </Menu>
                    </div>
                  </Table.Th>
                );
              })}
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {visible.map((row, index) => (
              <Table.Tr key={row.id}>
                <Table.Th scope="row" data-row-number>
                  {index + 1}
                </Table.Th>
                {columns.map(({ key, type }) => {
                  const value = row[key];

                  return (
                    <Table.Td
                      key={key}
                      data-numeric={type === "number" || undefined}
                      data-missing={value === null || undefined}
                    >
                      {value === null ? (
                        <>
                          <span aria-hidden="true">NULL</span>
                          <span className="sr-only">Missing value</span>
                        </>
                      ) : key === "revenue" && typeof value === "number" ? (
                        currency.format(value)
                      ) : (
                        value
                      )}
                    </Table.Td>
                  );
                })}
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      </div>
    </section>
  );
}
