import { CellEditor } from "../../../components/library/CellEditor";
import { useEffect, useEffectEvent, useState } from "react";
import {
  Alert,
  Button,
  Checkbox,
  Group,
  Select,
  TextInput,
} from "@mantine/core";
import { ApiError } from "../../../data/api";
import {
  validColumnType,
  type ImportSession,
  type ValidatedImport,
} from "../../../data/importSessions";
import {
  address,
  parseRange,
  parseAddress,
  type Workbook,
  type WorkbookApi,
  type Row,
  type Cell,
  type Preview,
  type Diagnostics,
  type Correction,
} from "../../../data/xlsxImport";
import { ColumnHeader } from "./ColumnHeader";
import { ImportColumns } from "./ImportColumns";
import { type ColumnSettings } from "./ColumnEditor";
import { WorkspaceTable } from "../../../components/library/WorkspaceTable";
import { CellValue } from "../../../components/library/CellValue";
import { WorkspaceSidePanel } from "../../../components/library/WorkspaceSidePanel";
import { type WorkspaceView } from "../../../components/library/WorkspaceViews";

function display(cell: Cell | null | undefined) {
  return cell?.rawValue == null
    ? "NULL"
    : cell.rawValue === ""
      ? '""'
      : cell.rawValue + (cell.isTruncated ? "…" : "");
}
export function WorkbookReview({
  view,
  setView,
  onImport,
  workbook,
  api,
  session,
  disabled,
  run,
  onRevision,
  onValidated,
}: {
  view: WorkspaceView;
  setView: (v: WorkspaceView) => void;
  onImport: (plan: ValidatedImport) => Promise<void>;
  workbook: Workbook;
  api: WorkbookApi;
  session: ImportSession;
  disabled: boolean;
  run: (action: () => Promise<void>) => Promise<void>;
  onRevision: (r: number) => void;
  onValidated: (v: ValidatedImport | null) => void;
}) {
  const [sheet, setSheet] = useState(
    workbook.suggestedSheetName ?? workbook.worksheets[0]?.name ?? "",
  );
  const [range, setRange] = useState("");
  const [header, setHeader] = useState(true);
  const [names, setNames] = useState<string[]>([]);
  const [preview, setPreview] = useState<Preview | null>(null);
  const [types, setTypes] = useState<string[]>([]),
    [formats, setFormats] = useState<(string | null)[]>([]);
  const [diagnostics, setDiagnostics] = useState<Diagnostics | null>(null);
  const [summary, setSummary] = useState<Diagnostics | null>(null);
  const [fixes, setFixes] = useState<Correction[]>([]);
  const [target, setTarget] = useState(""),
    [replacement, setReplacement] = useState(""),
    [asNull, setAsNull] = useState(false);
  const [notice, setNotice] = useState("");
  const parsed = parseRange(range);
  const point = parseAddress(target);
  const issue = diagnostics?.issues.find(
    (i) => i.row === point?.row && i.column === point?.column,
  );
  const row = preview?.rows.find((r) => r.row === point?.row);
  const [inspected, setInspected] = useState<{
    key: string;
    cell: Cell | null;
  } | null>(null);
  const inspectedTarget = inspected?.key === target;
  const known = !!issue || !!row || inspectedTarget;
  const original =
    issue?.originalCell ??
    issue?.cell ??
    (point && row
      ? row.cells[point.column - row.startColumn]
      : inspectedTarget
        ? inspected.cell
        : null);
  function invalidate() {
    onValidated(null);
    setSummary(null);
    setDiagnostics(null);
  }
  function configure() {
    invalidate();
    setInspected(null);
    setPreview(null);
    setFixes([]);
    setTarget("");
    setNotice("");
  }
  function choose(row: number, column: number) {
    const fix = fixes.find((x) => x.row === row && x.column === column);
    onValidated(null);
    setView("Corrections");
    setTarget(address(row, column));
    setReplacement(fix?.replacement ?? "");
    setAsNull(fix?.replacement === null);
  }
  function draw(r: Row) {
    return (
      <tr key={r.row}>
        <th>{r.row}</th>
        {r.cells.map((c, i) => (
          <td key={i}>
            <button
              type="button"
              className="workbook-cell"
              disabled={r === preview?.header}
              title={[
                address(r.row, r.startColumn + i),
                c?.sourceKind,
                display(c),
                c?.hasFormula ? "Cached formula" : null,
                c?.candidateValue,
                c?.originalUtcOffset,
                c?.numberFormatIssue,
                c?.temporalIssue,
                c?.isTruncated ? "Truncated preview" : null,
                c?.hasEscapedInvalidUnicode ? "Escaped invalid Unicode" : null,
              ]
                .filter(Boolean)
                .join(" · ")}
              onClick={() => choose(r.row, r.startColumn + i)}
            >
              <CellValue
                value={
                  c?.candidateValue ??
                  (c?.sourceKind === "Boolean"
                    ? c.rawValue === "true"
                      ? "Yes"
                      : "No"
                    : c?.rawValue)
                }
              />
              {c?.isTruncated && "…"}
            </button>
          </td>
        ))}
      </tr>
    );
  }
  function accept(p: Preview) {
    onRevision(p.revision);
    setPreview(p);
    setNames(p.columns.map((c) => c.name));
    setTypes(p.columns.map((c) => c.suggestedType));
    setFormats(p.columns.map(() => null));
  }
  async function detect(sheetName: string) {
    configure();
    setNames([]);
    setRange("");
    setSheet(sheetName);
    const result = await api.range(session.id, sheetName);
    const r = result.usedRange;
    if (!r) {
      setNotice("This worksheet is empty.");
      return;
    }
    setRange(
      address(r.startRow, r.startColumn) + ":" + address(r.endRow, r.endColumn),
    );
    if (!result.canImportDetectedRange) {
      setNotice("Select a smaller range to import.");
      return;
    }
    setHeader(false);
    const config = { sheetName, range: r, hasHeader: false };
    let p = await api.preview(session.id, session.revision, config);
    onRevision(p.revision);
    if (p.suggestedHasHeader === true && r.startRow < r.endRow) {
      p = await api.preview(session.id, p.revision, {
        ...config,
        hasHeader: true,
      });
      setHeader(true);
    }
    accept(p);
  }
  const auto = useEffectEvent(() => {
    if (sheet) void run(() => detect(sheet));
  });
  useEffect(() => {
    const id = setTimeout(() => auto(), 0);
    return () => clearTimeout(id);
  }, []);
  const settings: ColumnSettings = {
    columns: preview?.columns ?? [],
    names,
    types,
    formats,
    disabled,
    onType: (i, v) => {
      invalidate();
      setTypes(types.map((n, j) => (i === j ? v : n)));
      setFormats(formats.map((n, j) => (i === j ? null : n)));
    },
    onName: (i, v) => {
      invalidate();
      setNames(names.map((n, j) => (i === j ? v : n)));
    },
    onFormat: (i, v) => {
      invalidate();
      setFormats(formats.map((n, j) => (i === j ? v : n)));
    },
  };
  async function submit() {
    if (!preview || !parsed)
      throw Error("Select a valid worksheet range and update the preview.");
    if (target)
      throw Error(
        "Apply the cell correction or close the editor before importing.",
      );
    if (!types.every(validColumnType))
      throw Error("Check the precision and scale in Columns.");
    invalidate();
    let revision = session.revision;
    if (names.some((v, i) => preview.columns[i].name !== v)) {
      const p = await api.preview(
        session.id,
        revision,
        { sheetName: sheet, range: parsed, hasHeader: header },
        names,
      );
      revision = p.revision;
      onRevision(revision);
      setPreview(p);
    }
    try {
      const result = await api.validate(
        session.id,
        revision,
        types,
        fixes,
        formats,
      );
      onRevision(result.revision);
      setSummary(result.diagnostics);
      onValidated(result);
      await onImport(result);
    } catch (e) {
      if (e instanceof ApiError && e.workbookDiagnostics) {
        setDiagnostics(e.workbookDiagnostics);
        setView("Corrections");
      }
      throw e;
    }
  }
  return (
    <form
      id="workbook-import"
      onSubmit={(e) => {
        e.preventDefault();
        void run(submit);
      }}
    >
      <fieldset disabled={disabled} className="import-options workbook-options">
        <details className="workspace-settings" open={!preview || undefined}>
          <summary>
            Worksheet and range · {sheet} {range}
          </summary>
          <Select
            label="Worksheet"
            allowDeselect={false}
            value={sheet}
            data={workbook.worksheets.map((s) => ({
              value: s.name,
              label: s.name + " · " + s.visibility,
            }))}
            onChange={(s) => {
              if (s) void run(() => detect(s));
            }}
          />
          <Group align="end">
            <TextInput
              label="Cell range"
              placeholder="A1:H500"
              value={range}
              error={
                range && !parsed ? "Enter a valid Excel range." : undefined
              }
              onChange={(e) => {
                configure();
                setNames([]);
                setRange(e.currentTarget.value);
              }}
            />
            <Button
              variant="default"
              disabled={!sheet}
              onClick={() =>
                void run(async () => {
                  const result = await api.range(session.id, sheet);
                  configure();
                  const r = result.usedRange;
                  setRange(
                    r
                      ? address(r.startRow, r.startColumn) +
                          ":" +
                          address(r.endRow, r.endColumn)
                      : "",
                  );
                  setNotice(
                    !r
                      ? "This worksheet has no used cells."
                      : !result.canImportDetectedRange
                        ? "Select a smaller range to import."
                        : "",
                  );
                })
              }
            >
              Detect used range
            </Button>
          </Group>
          <Checkbox
            label="First row contains headers"
            checked={header}
            onChange={(e) => {
              configure();
              setNames([]);
              setHeader(e.currentTarget.checked);
            }}
          />

          {notice && <p>{notice}</p>}
          <Button
            variant="default"
            disabled={!parsed || !sheet}
            onClick={() =>
              void run(async () => {
                if (!parsed) return;
                const p = await api.preview(
                  session.id,
                  session.revision,
                  { sheetName: sheet, range: parsed, hasHeader: header },
                  names.length ? names : undefined,
                );
                configure();
                accept(p);
              })
            }
          >
            Update preview
          </Button>
        </details>
        {preview && (
          <>
            {view === "Columns" ? (
              <ImportColumns settings={settings} />
            ) : (
              <WorkspaceTable label="Worksheet preview">
                <thead>
                  <tr>
                    <th>Row</th>
                    {preview.columns.map((c, i) => (
                      <th key={c.column}>
                        <ColumnHeader settings={settings} index={i} />
                      </th>
                    ))}
                  </tr>
                </thead>
                <tbody>{preview.rows.map(draw)}</tbody>
              </WorkspaceTable>
            )}
            {view === "Corrections" && (
              <WorkspaceSidePanel>
                {diagnostics && (
                  <Alert
                    color="red"
                    title={diagnostics.issueCount + " validation issues"}
                  >
                    {diagnostics.hasMoreIssues && (
                      <p>
                        Showing the first {diagnostics.issues.length} affected
                        cells.
                      </p>
                    )}
                    {diagnostics.issues.map((i) => (
                      <div key={i.row + ":" + i.column + ":" + i.kind}>
                        <Button
                          variant="subtle"
                          onClick={() => choose(i.row, i.column)}
                        >
                          {address(i.row, i.column)}
                        </Button>{" "}
                        {display(i.originalCell ?? i.cell)} · {i.kind}{" "}
                        {i.suggestion}
                      </div>
                    ))}
                  </Alert>
                )}
                <TextInput
                  label="Cell to correct"
                  placeholder="B2"
                  value={target}
                  onChange={(e) => {
                    onValidated(null);
                    setTarget(e.currentTarget.value);
                    setReplacement("");
                    setAsNull(false);
                  }}
                />
                {target && (
                  <>
                    <small>
                      Source at {target}:{" "}
                      {known
                        ? display(original)
                        : "Outside the available preview"}
                    </small>
                    {!known &&
                      point &&
                      parsed &&
                      point.row >= parsed.startRow + Number(header) &&
                      point.row <= parsed.endRow &&
                      point.column >= parsed.startColumn &&
                      point.column <= parsed.endColumn && (
                        <Button
                          variant="default"
                          onClick={() =>
                            void run(async () => {
                              onValidated(null);
                              const single = await api.preview(
                                session.id,
                                session.revision,
                                {
                                  sheetName: sheet,
                                  range: {
                                    startRow: point.row,
                                    endRow: point.row,
                                    startColumn: point.column,
                                    endColumn: point.column,
                                  },
                                  hasHeader: false,
                                },
                              );
                              onRevision(single.revision);
                              // Restore the selected schema before enabling validation again.
                              setPreview(null);
                              const restored = await api.preview(
                                session.id,
                                single.revision,
                                {
                                  sheetName: sheet,
                                  range: parsed,
                                  hasHeader: header,
                                },
                                names.length ? names : undefined,
                              );
                              onRevision(restored.revision);
                              setPreview(restored);
                              setInspected({
                                key: target,
                                cell: single.rows[0]?.cells[0] ?? null,
                              });
                            })
                          }
                        >
                          Read source cell
                        </Button>
                      )}
                    <CellEditor
                      replacement={replacement}
                      asNull={asNull}
                      onText={setReplacement}
                      onNull={setAsNull}
                      onClose={() => setTarget("")}
                    />
                    <Button
                      variant="default"
                      disabled={
                        !known ||
                        !point ||
                        !parsed ||
                        point.row < parsed.startRow + Number(header) ||
                        point.row > parsed.endRow ||
                        point.column < parsed.startColumn ||
                        point.column > parsed.endColumn
                      }
                      onClick={() => {
                        if (!point) return;
                        onValidated(null);
                        setSummary(null);
                        setFixes([
                          ...fixes.filter(
                            (c) =>
                              c.row !== point.row || c.column !== point.column,
                          ),
                          {
                            ...point,
                            replacement: asNull ? null : replacement,
                          },
                        ]);
                        setTarget("");
                      }}
                    >
                      Apply correction
                    </Button>
                  </>
                )}
                {summary && (
                  <small>
                    Validated corrections: {summary.appliedCorrectionCount} ·
                    NULL replacements: {summary.nullCorrectionCount}. Values
                    retained as raw formatted text:{" "}
                    {summary.columns.reduce(
                      (sum, c) => sum + c.rawFormattedTextCount,
                      0,
                    )}
                    .
                  </small>
                )}
                {fixes.map((f) => (
                  <Group key={address(f.row, f.column)}>
                    <code>
                      {address(f.row, f.column)} →{" "}
                      {f.replacement === null
                        ? "NULL"
                        : JSON.stringify(f.replacement)}
                    </code>
                    <Button
                      variant="subtle"
                      onClick={() => {
                        invalidate();
                        setFixes(fixes.filter((x) => x !== f));
                      }}
                    >
                      Remove
                    </Button>
                  </Group>
                ))}
              </WorkspaceSidePanel>
            )}
          </>
        )}
      </fieldset>
    </form>
  );
}
