import { CellValue } from "../../../components/library/CellValue";
import { WorkspaceTable } from "../../../components/library/WorkspaceTable";
import { ColumnHeader } from "./ColumnHeader";
import { type ColumnSettings } from "./ColumnEditor";
import type { DelimitedPreview } from "../../../data/importSessions";
export function DelimitedPreviewTable({
  preview,
  columns,
  onPick,
}: {
  preview: DelimitedPreview;
  columns: ColumnSettings;
  onPick: (cell: { value: string | null; location: string }) => void;
}) {
  return (
    <>
      <p className="data-muted">
        {preview.isSchemaOnly
          ? "Schema only"
          : "Preview · " + preview.rows.length + " sample rows"}{" "}
        {preview.hasTruncatedValues && "Some values are shortened."}
      </p>
      <WorkspaceTable label="File preview">
        <thead>
          <tr>
            <th>Row</th>
            {preview.columns.map((c, i) => (
              <th key={c.name}>
                <ColumnHeader settings={columns} index={i} />
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {preview.rows.map((row, i) => (
            <tr key={i}>
              <th>{i + 1}</th>
              {row.map((v, j) => (
                <td key={j}>
                  <button
                    className="workbook-cell"
                    onClick={() => {
                      onPick({
                        value: v,
                        location:
                          "Preview row " + (i + 1) + " · " + columns.names[j],
                      });
                    }}
                  >
                    <CellValue value={v} />
                  </button>
                </td>
              ))}
            </tr>
          ))}
        </tbody>
      </WorkspaceTable>
    </>
  );
}
