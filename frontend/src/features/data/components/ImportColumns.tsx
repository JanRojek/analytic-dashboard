import { friendlyType } from "../importOptions";
import { ColumnEditor, type ColumnSettings } from "./ColumnEditor";

export function ImportColumns({ settings: s }: { settings: ColumnSettings }) {
  return (
    <div className="workspace-columns">
      <div className="workspace-column-label">Column name / Data type</div>
      {s.columns.map((c, i) => (
        <div className="workspace-column" key={c.name}>
          <span>{i + 1}</span>
          <ColumnEditor settings={s} index={i} />
          <small>{friendlyType(s.types[i])}</small>
        </div>
      ))}
    </div>
  );
}
