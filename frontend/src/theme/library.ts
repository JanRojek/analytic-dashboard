import type { PaginationProps, TableProps } from "@mantine/core";

import "./library.css";

export const resourceTableProps = {
  className: "aperture-resource-table",
  highlightOnHover: true,
} satisfies Partial<TableProps>;

export const analyticalTableProps = {
  className: "aperture-analytical-table",
  stickyHeader: true,
  withColumnBorders: true,
} satisfies Partial<TableProps>;

const paginationControlLabels = {
  first: "First page",
  previous: "Previous page",
  next: "Next page",
  last: "Last page",
};

export const libraryPaginationProps = {
  className: "aperture-library-pages",
  size: "sm",
  vars: () => ({
    root: { "--pagination-control-size": "var(--aperture-control-height-sm)" },
  }),
  gap: 4,
  getItemProps: (page) => ({ "aria-label": "Page " + page }),
  getControlProps: (control) => ({
    "aria-label": paginationControlLabels[control],
  }),
} satisfies Partial<PaginationProps>;
