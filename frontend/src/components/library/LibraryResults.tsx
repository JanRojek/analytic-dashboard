import { useEffect, useState } from "react";
import { Loader, Pagination } from "@mantine/core";
import type { PagedResult } from "../../data/types";
import { libraryPaginationProps } from "../../theme/library";

const number = new Intl.NumberFormat("en");

export function LibraryLoading({
  previous,
  resource,
}: {
  previous: boolean;
  resource: string;
}) {
  const [visible, setVisible] = useState(false);

  useEffect(() => {
    const timeout = window.setTimeout(() => setVisible(true), 200);
    return () => window.clearTimeout(timeout);
  }, []);

  if (!visible) return null;

  return (
    <span className="aperture-library-loading" role="status">
      <Loader size={12} type="oval" color="forest.7" aria-hidden="true" />
      {previous
        ? "Showing previous results while updating…"
        : `Updating ${resource}…`}
    </span>
  );
}

export function LibraryPagination({
  result,
  previous,
  resource,
  label,
  onChange,
}: {
  result: PagedResult<unknown>;
  previous: boolean;
  resource: string;
  label: string;
  onChange: (page: number) => void;
}) {
  return (
    <footer className="aperture-library-footer">
      <span className="muted">
        {previous && "Previous results · "}
        Showing {number.format((result.page - 1) * result.pageSize + 1)}–
        {number.format(
          Math.min(result.page * result.pageSize, result.totalCount),
        )}{" "}
        of {number.format(result.totalCount)} {resource}
      </span>
      <Pagination
        {...libraryPaginationProps}
        total={result.totalPages}
        value={result.page}
        onChange={onChange}
        disabled={previous}
        aria-label={label}
      />
    </footer>
  );
}
