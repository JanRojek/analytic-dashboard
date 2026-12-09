import { useRef } from "react";
import {
  ActionIcon,
  Menu,
  Skeleton,
  Table,
  UnstyledButton,
} from "@mantine/core";
import {
  CircleX,
  Ellipsis,
  Eye,
  Info,
  Layers,
  Pencil,
  Trash2,
} from "lucide-react";
import { Link } from "react-router-dom";

import { DataFormatIcon } from "../../../components/icons/DataFormatIcon";
import type { DatasetListItem } from "../../../data/types";
import { resourceTableProps } from "../../../theme/library";
import {
  datasetWorkspacePath,
  hasActiveImport,
  type DatasetAction,
} from "../datasetLibraryActions";
import { date, number } from "../formatters";
import {
  DatasetLibraryQuality,
  DatasetLibraryStatus,
} from "./DatasetLibraryIndicators";

type DatasetActionHandler = (
  action: DatasetAction,
  dataset: DatasetListItem,
  trigger: HTMLButtonElement,
) => void;

function DatasetLibraryRow({
  dataset,
  showingPreviousResults,
  onAction,
}: {
  dataset: DatasetListItem;
  showingPreviousResults: boolean;
  onAction: DatasetActionHandler;
}) {
  const menuTrigger = useRef<HTMLButtonElement>(null);

  function chooseAction(action: DatasetAction) {
    if (menuTrigger.current) onAction(action, dataset, menuTrigger.current);
  }
  const href = datasetWorkspacePath(dataset.id);
  const ready = dataset.status === "Ready" && dataset.currentVersion !== null;
  const currentHref = ready && !showingPreviousResults ? href : undefined;
  const failed = dataset.status === "Failed";
  const canDelete = !hasActiveImport(dataset);
  const prepared = dataset.datasetType === "Prepared";
  const identity = (
    <>
      {prepared ? (
        <span className="aperture-data-format-icon" aria-hidden="true">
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
      ref={menuTrigger}
      variant="subtle"
      size="md"
      disabled={showingPreviousResults}
      aria-label={`Actions for ${dataset.name}`}
    >
      <Ellipsis size={18} aria-hidden="true" />
    </ActionIcon>
  );

  return (
    <Table.Tr>
      <Table.Td>
        {currentHref ? (
          <Link
            to={currentHref}
            title={dataset.name}
            className="aperture-dataset-identity dataset-library-open"
          >
            {identity}
          </Link>
        ) : failed && !showingPreviousResults ? (
          <UnstyledButton
            className="aperture-dataset-identity dataset-library-open"
            aria-label={`View import error for ${dataset.name}`}
            onClick={(event) =>
              onAction("import-error", dataset, event.currentTarget)
            }
          >
            {identity}
          </UnstyledButton>
        ) : (
          <div className="aperture-dataset-identity">{identity}</div>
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
        <DatasetLibraryStatus status={dataset.status} />
      </Table.Td>
      <Table.Td className="muted">{date(dataset.createdAtUtc)}</Table.Td>
      <Table.Td className="dataset-library-independent-cell">
        <DatasetLibraryQuality dataset={dataset} href={currentHref} />
      </Table.Td>
      <Table.Td className="dataset-library-independent-cell">
        {showingPreviousResults ? (
          actionsTrigger
        ) : (
          <Menu position="bottom-end" withinPortal>
            <Menu.Target>{actionsTrigger}</Menu.Target>
            <Menu.Dropdown>
              {currentHref ? (
                <Menu.Item
                  component={Link}
                  to={currentHref}
                  leftSection={<Eye size={16} />}
                >
                  Open dataset
                </Menu.Item>
              ) : failed ? (
                <Menu.Item
                  leftSection={<CircleX size={16} />}
                  onClick={() => chooseAction("import-error")}
                >
                  View import error
                </Menu.Item>
              ) : null}
              <Menu.Item
                leftSection={<Pencil size={16} />}
                onClick={() => chooseAction("rename")}
              >
                Rename
              </Menu.Item>
              <Menu.Item
                leftSection={<Info size={16} />}
                onClick={() => chooseAction("details")}
              >
                View details
              </Menu.Item>
              {canDelete && (
                <>
                  <Menu.Divider />
                  <Menu.Item
                    color="red"
                    leftSection={<Trash2 size={16} />}
                    onClick={() => chooseAction("delete")}
                  >
                    Delete dataset
                  </Menu.Item>
                </>
              )}
            </Menu.Dropdown>
          </Menu>
        )}
      </Table.Td>
    </Table.Tr>
  );
}

export function DatasetLibraryTable({
  items,
  showingPreviousResults = false,
  onAction,
}: {
  items?: DatasetListItem[];
  showingPreviousResults?: boolean;
  onAction: DatasetActionHandler;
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
        className={
          resourceTableProps.className +
          " aperture-library-table dataset-library-table"
        }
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
            ? items.map((dataset) => (
                <DatasetLibraryRow
                  key={dataset.id}
                  dataset={dataset}
                  onAction={onAction}
                  showingPreviousResults={showingPreviousResults}
                />
              ))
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
