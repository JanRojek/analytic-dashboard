import { Pagination } from "@mantine/core";
import type { PagedResult } from "../../data/types";
import { libraryPaginationProps } from "../../theme/library";

const number = new Intl.NumberFormat("en");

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
