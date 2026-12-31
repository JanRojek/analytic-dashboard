import "./workspaceTable.css";
export function CellValue({ value }: { value: string | null | undefined }) {
  return value == null || value === "" ? (
    <span className="null-value">{value == null ? "NULL" : "Empty text"}</span>
  ) : (
    <span title={value}>{value}</span>
  );
}
