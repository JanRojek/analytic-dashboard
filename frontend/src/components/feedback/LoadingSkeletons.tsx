import { Skeleton, Table } from "@mantine/core";

import "./workspaceFeedback.css";

export function ResourceTableSkeleton() {
  return (
    <div
      className="aperture-skeleton-surface"
      role="status"
      aria-label="Loading datasets"
    >
      <div className="aperture-skeleton-toolbar" aria-hidden="true">
        <Skeleton height={18} width="34%" />
        <Skeleton height={32} width={92} />
      </div>
      <div className="aperture-skeleton-table" aria-hidden="true">
        <Table layout="fixed">
          <colgroup>
            <col style={{ width: "43%" }} />
            <col />
            <col />
            <col />
          </colgroup>
          <Table.Thead>
            <Table.Tr>
              {["65%", "58%", "52%", "62%"].map((width) => (
                <Table.Th key={width}>
                  <Skeleton height={10} width={width} radius={4} />
                </Table.Th>
              ))}
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {["82%", "68%", "55%"].map((width) => (
              <Table.Tr key={width}>
                <Table.Td>
                  <div className="aperture-skeleton-name">
                    <Skeleton height={28} width={28} />
                    <Skeleton height={10} width={width} radius={4} />
                  </div>
                </Table.Td>
                <Table.Td>
                  <Skeleton height={10} width="75%" radius={4} />
                </Table.Td>
                <Table.Td>
                  <Skeleton height={10} width="66%" radius={4} />
                </Table.Td>
                <Table.Td>
                  <Skeleton height={10} width="60%" radius={4} />
                </Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      </div>
    </div>
  );
}

export function DashboardCardSkeleton() {
  return (
    <div
      className="aperture-skeleton-surface"
      role="status"
      aria-label="Loading dashboard"
    >
      <div className="aperture-skeleton-dashboard" aria-hidden="true">
        <Skeleton height={52} />
        <Skeleton height={52} />
        <Skeleton height={28} />
      </div>
      <div className="aperture-skeleton-dashboard-label" aria-hidden="true">
        <Skeleton height={14} width="60%" />
        <Skeleton height={10} width="35%" />
      </div>
    </div>
  );
}
