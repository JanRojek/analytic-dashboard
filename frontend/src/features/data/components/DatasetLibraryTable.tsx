import { ActionIcon, Menu, Skeleton, Table, Tooltip } from "@mantine/core";
import {
  ChevronRight,
  CircleCheck,
  Ellipsis,
  Eye,
  Layers,
  Trash2,
  TriangleAlert,
} from "lucide-react";
import { Link } from "react-router-dom";

import {
  ResourceStatus,
  type ResourceStatusValue,
} from "../../../components/feedback/WorkspaceFeedback";
import { DataFormatIcon } from "../../../components/icons/DataFormatIcon";
import type { DatasetListItem, DatasetReadiness } from "../../../data/types";
import { resourceTableProps } from "../../../theme/library";
import { date, number } from "../formatters";

const statusStyles = {
  Ready: "ready",
  Pending: "pending",
  Importing: "importing",
  Failed: "failed",
  Unknown: "unknown",
} satisfies Record<DatasetReadiness, ResourceStatusValue>;

const issueDescription =
  "This result covers the data quality rules currently supported.";

function DatasetQuality({
  dataset,
  href,
}: {
  dataset: DatasetListItem;
  href?: string;
}) {
  if (dataset.status !== "Ready" || !dataset.currentVersion) return "—";

  const issues = dataset.qualityIssueCount;
  if (issues == null) return <span className="muted">Not assessed</span>;
  if (issues === 0)
    return (
      <Tooltip
        label={issueDescription}
        events={{ hover: true, focus: true, touch: false }}
        openDelay={350}
        classNames={{ tooltip: "aperture-help-surface aperture-help-tooltip" }}
        multiline
      >
        <span
          className="dataset-quality aperture-feedback-tone"
          data-tone="success"
          tabIndex={0}
        >
          <CircleCheck size={16} aria-hidden="true" />
          No issues
        </span>
      </Tooltip>
    );

  const warningClass =
    "dataset-quality dataset-quality-warning aperture-feedback-tone";
  const issueLabel = `${number.format(issues)} ${issues === 1 ? "issue" : "issues"} found`;

  return href ? (
    <Link to={href} className={warningClass} data-tone="warning">
      <TriangleAlert size={14} aria-hidden="true" />
      {issueLabel}
      <ChevronRight size={14} aria-hidden="true" />
    </Link>
  ) : (
    <span className={warningClass} data-tone="warning">
      <TriangleAlert size={14} aria-hidden="true" />
      {issueLabel}
    </span>
  );
}

export function DatasetLibraryTable({
  items,
  showingPreviousResults = false,
  onDelete,
}: {
  items?: DatasetListItem[];
  showingPreviousResults?: boolean;
  onDelete: (dataset: DatasetListItem) => void;
}) {
  return (
    <div
      className="aperture-table-frame"
      role="region"
      aria-label="Datasets"
      tabIndex={0}
    >
      {!items && (
        <span className="sr-only" role="status">
          Loading datasets
        </span>
      )}
      <Table
        {...resourceTableProps}
        className={resourceTableProps.className + " dataset-library-table"}
        layout="fixed"
        aria-busy={!items || showingPreviousResults}
      >
        <colgroup>
          <col />
          <col className="dataset-column-type" />
          <col className="dataset-column-rows" />
          <col className="dataset-column-columns" />
          <col className="dataset-column-status" />
          <col className="dataset-column-date" />
          <col className="dataset-column-quality" />
          <col className="dataset-column-actions" />
        </colgroup>
        <Table.Thead>
          <Table.Tr>
            <Table.Th scope="col">Name</Table.Th>
            <Table.Th scope="col">Type</Table.Th>
            <Table.Th scope="col" data-numeric>
              Rows
            </Table.Th>
            <Table.Th scope="col" data-numeric>
              Columns
            </Table.Th>
            <Table.Th scope="col">Status</Table.Th>
            <Table.Th scope="col">Created</Table.Th>
            <Table.Th scope="col">Quality</Table.Th>
            <Table.Th scope="col">
              <span className="sr-only">Actions</span>
            </Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {items
            ? items.map((dataset) => {
                const href = `/data/${encodeURIComponent(dataset.id)}`;
                const ready =
                  dataset.status === "Ready" && dataset.currentVersion !== null;
                const currentHref =
                  ready && !showingPreviousResults ? href : undefined;
                const prepared = dataset.datasetType === "Prepared";
                const identity = (
                  <>
                    {prepared ? (
                      <span
                        className="aperture-data-format-icon"
                        aria-hidden="true"
                      >
                        <Layers size={24} strokeWidth={1.75} />
                      </span>
                    ) : (
                      <DataFormatIcon format={dataset.sourceFormat} />
                    )}
                    <span className="dataset-library-name" title={dataset.name}>
                      <strong>{dataset.name}</strong>
                      <span className="muted">
                        {prepared ? "Prepared dataset" : dataset.sourceFormat}
                      </span>
                    </span>
                  </>
                );

                const actionsTrigger = (
                  <ActionIcon
                    variant="subtle"
                    size="md"
                    disabled={showingPreviousResults}
                    aria-label={`Actions for ${dataset.name}`}
                  >
                    <Ellipsis size={18} aria-hidden="true" />
                  </ActionIcon>
                );

                return (
                  <Table.Tr key={dataset.id}>
                    <Table.Td>
                      {currentHref ? (
                        <Link
                          to={currentHref}
                          title={dataset.name}
                          className="aperture-dataset-identity dataset-library-open"
                        >
                          {identity}
                        </Link>
                      ) : (
                        <div className="aperture-dataset-identity">
                          {identity}
                        </div>
                      )}
                    </Table.Td>
                    <Table.Td className="muted">{dataset.datasetType}</Table.Td>
                    <Table.Td data-numeric>
                      {dataset.currentVersion
                        ? number.format(dataset.currentVersion.rowCount)
                        : "—"}
                    </Table.Td>
                    <Table.Td data-numeric>
                      {dataset.currentVersion
                        ? number.format(dataset.currentVersion.columnCount)
                        : "—"}
                    </Table.Td>
                    <Table.Td>
                      <ResourceStatus status={statusStyles[dataset.status]} />
                    </Table.Td>
                    <Table.Td className="muted">
                      {date(dataset.createdAtUtc)}
                    </Table.Td>
                    <Table.Td className="dataset-library-independent-cell">
                      <DatasetQuality dataset={dataset} href={currentHref} />
                    </Table.Td>
                    <Table.Td className="dataset-library-independent-cell">
                      {showingPreviousResults ? (
                        actionsTrigger
                      ) : (
                        <Menu position="bottom-end" withinPortal>
                          <Menu.Target>{actionsTrigger}</Menu.Target>
                          <Menu.Dropdown>
                            {currentHref && (
                              <>
                                <Menu.Item
                                  component={Link}
                                  to={currentHref}
                                  leftSection={<Eye size={16} />}
                                >
                                  Open dataset
                                </Menu.Item>
                                <Menu.Divider />
                              </>
                            )}
                            <Menu.Item
                              color="red"
                              leftSection={<Trash2 size={16} />}
                              onClick={() => onDelete(dataset)}
                            >
                              Delete dataset
                            </Menu.Item>
                          </Menu.Dropdown>
                        </Menu>
                      )}
                    </Table.Td>
                  </Table.Tr>
                );
              })
            : [66, 50, 58].map((width) => (
                <Table.Tr key={width} aria-hidden="true">
                  <Table.Td>
                    <span className="aperture-dataset-identity">
                      <Skeleton width={40} height={40} />
                      <Skeleton width={`${width}%`} height={12} />
                    </span>
                  </Table.Td>
                  {[52, 48, 34, 64, 76, 80, 16].map((width) => (
                    <Table.Td key={width}>
                      <Skeleton width={width} maw="100%" height={12} />
                    </Table.Td>
                  ))}
                </Table.Tr>
              ))}
        </Table.Tbody>
      </Table>
    </div>
  );
}
