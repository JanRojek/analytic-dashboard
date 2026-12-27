import { useEffect, useRef, useState } from "react";
import {
  Alert,
  Button,
  Checkbox,
  Modal,
  NumberInput,
  Select,
  TextInput,
  Textarea,
} from "@mantine/core";
import { useNavigate } from "react-router-dom";

import { ImportColumnType } from "./ImportColumnType";
import { ImportRepair, ImportDiagnostics } from "./ImportRepair";
import { useImportDataset } from "../hooks";
import { csvUploadSizeLimit, isCsvUploadTooLarge } from "../csvUploadLimit";
import { useSession } from "../../../session/SessionContext";
import { createSampleFile } from "../../../mocks/csv";
import { Icon } from "../../../components/Icon";
import { ApiError } from "../../../data/api";
import { normalizeDatasetName } from "../../../data/datasetName";
import {
  defaultConfiguration,
  validColumnType,
  updateRepairs,
  delimitedFormat,
  type DelimitedConfiguration,
  type DelimitedPreview,
  type PreviewAlternative,
  type ImportSession,
  type ImportRepairs,
  type ValidatedImport,
} from "../../../data/importSessions";

const DEMO_CSV_MAX_SIZE = 10 * 1024 * 1024;
const delimiters = [
  { value: ",", label: "Comma" },
  { value: "\t", label: "Tab" },
  { value: ";", label: "Semicolon" },
  { value: "|", label: "Pipe" },
  { value: " ", label: "Space" },
  { value: "none", label: "No delimiter (single column)" },
  { value: "custom", label: "Custom" },
];

const encodings = [
  { value: "Utf8", label: "UTF-8" },
  { value: "Windows1250", label: "Windows-1250" },
  { value: "Windows1252", label: "Windows-1252" },
  { value: "Utf16Le", label: "UTF-16 LE" },
  { value: "Utf16Be", label: "UTF-16 BE" },
];

const quotes = [
  { value: '"', label: "Double quote" },
  { value: "'", label: "Single quote" },
  { value: "none", label: "None" },
];

function ImportConfiguration({
  value,
  onChange,
  demo,
}: {
  value: DelimitedConfiguration;
  onChange: (value: DelimitedConfiguration) => void;
  demo: boolean;
}) {
  const delimiter = value.delimiter ?? "none";
  const custom = !delimiters.some((option) => option.value === delimiter);
  function change(update: Partial<DelimitedConfiguration>) {
    onChange({ ...value, ...update });
  }

  return (
    <div className="import-settings">
      <Select
        label="Delimiter"
        data={delimiters}
        value={custom ? "custom" : delimiter}
        allowDeselect={false}
        onChange={(v) =>
          change({ delimiter: v === "none" ? null : v === "custom" ? "" : v })
        }
      />
      {custom && (
        <TextInput
          label="Custom delimiter"
          value={delimiter}
          maxLength={1}
          onChange={(event) => change({ delimiter: event.currentTarget.value })}
        />
      )}
      <Select
        label="Encoding"
        data={encodings}
        value={value.encoding}
        allowDeselect={false}
        onChange={(v) =>
          change({ encoding: v as DelimitedConfiguration["encoding"] })
        }
      />
      <Select
        label="Quote"
        data={quotes}
        value={value.quote ?? "none"}
        allowDeselect={false}
        onChange={(v) =>
          change({
            quote: v === "none" ? null : v,
            escape: v === "none" ? null : v,
          })
        }
      />
      <Select
        label="Escape"
        data={[...quotes, { value: "\\", label: "Backslash" }]}
        value={value.escape ?? "none"}
        disabled={value.quote === null}
        allowDeselect={false}
        onChange={(v) => change({ escape: v === "none" ? null : v })}
      />
      <NumberInput
        label="Skip leading lines"
        min={0}
        max={10000}
        allowDecimal={false}
        value={value.skipLeadingLines}
        onChange={(v) => change({ skipLeadingLines: Number(v) })}
      />
      <Checkbox
        label="First row contains headers"
        checked={value.hasHeader}
        onChange={(event) => change({ hasHeader: event.currentTarget.checked })}
      />
      <Checkbox
        label="Import all columns as text"
        checked={demo || value.importAllColumnsAsText}
        disabled={demo}
        onChange={(event) =>
          change({ importAllColumnsAsText: event.currentTarget.checked })
        }
      />
    </div>
  );
}

export function ImportDataDialog({
  opened,
  onClose,
}: {
  opened: boolean;
  onClose: () => void;
}) {
  const { mode, adapter } = useSession();
  const sessions = adapter.importSessions;
  const navigate = useNavigate();
  const input = useRef<HTMLInputElement>(null);
  const feedback = useRef<HTMLDivElement>(null);
  const active = useRef<string | null>(null);
  const mounted = useRef(false);
  const [file, setFile] = useState<File | null>(null);
  const [name, setName] = useState("");
  const [session, setSession] = useState<ImportSession | null>(null);
  const [configuration, setConfiguration] =
    useState<DelimitedConfiguration | null>(null);
  const [preview, setPreview] = useState<DelimitedPreview | null>(null);
  const [types, setTypes] = useState<string[]>([]);
  const [dateFormats, setDateFormats] = useState<(string | null)[]>([]);
  const [validated, setValidated] = useState<ValidatedImport | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [alternatives, setAlternatives] = useState<PreviewAlternative[]>([]);
  const [diagnostics, setDiagnostics] = useState<ApiError | null>(null);
  const [repairs, setRepairs] = useState<ImportRepairs>({});
  const [columnNames, setColumnNames] = useState("");
  const [uncertain, setUncertain] = useState(false);
  const [expired, setExpired] = useState(false);
  const [busy, setBusy] = useState(false);
  const [dragging, setDragging] = useState(false);
  const mutation = useImportDataset();
  const datasetName = normalizeDatasetName(name);

  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
      if (active.current)
        void sessions.cancel(active.current).catch(() => undefined);
      active.current = null;
    };
  }, [sessions]);

  useEffect(() => {
    if (error || validated) {
      feedback.current?.scrollIntoView({ block: "nearest" });
    }
  }, [error, validated]);

  function reset() {
    active.current = null;
    setSession(null);
    setAlternatives([]);
    setDiagnostics(null);
    setRepairs({});
    setColumnNames("");
    setUncertain(false);
    setFile(null);
    setName("");
    setPreview(null);
    setValidated(null);
    setTypes([]);
    setDateFormats([]);
    setConfiguration(null);
    setError(null);
    setExpired(false);
    setDragging(false);
    mutation.reset();
  }

  async function run(action: () => Promise<void>) {
    if (busy || !mounted.current) return;
    setBusy(true);
    setError(null);
    try {
      await action();
    } catch (caught) {
      if (!mounted.current) return;
      setDiagnostics(null);
      setAlternatives(
        caught instanceof ApiError ? (caught.alternatives ?? []) : [],
      );
      if (
        caught instanceof ApiError &&
        (caught.diagnostics || caught.valueDiagnostics)
      ) {
        setDiagnostics(caught);
      }
      if (
        caught instanceof ApiError &&
        session &&
        (caught.status === 404 || caught.status === 409)
      ) {
        setExpired(true);
        setError(
          caught.status === 404
            ? "This import session has expired or is no longer available. Choose the file again."
            : "This import session has changed. Choose the file again to start a new session.",
        );
      } else {
        setError(
          caught instanceof Error
            ? caught.message
            : "The import could not be completed.",
        );
      }
    } finally {
      if (mounted.current) setBusy(false);
    }
  }

  async function cancel() {
    if (!active.current) return;
    try {
      await sessions.cancel(active.current);
    } catch (caught) {
      if (!(
        caught instanceof ApiError &&
        (caught.status === 404 || caught.status === 409)
      ))
        throw caught;
    }
  }

  function close() {
    void run(async () => {
      await cancel();
      if (!mounted.current) return;
      reset();
      onClose();
    });
  }

  async function loadPreview(
    current: ImportSession,
    settings: DelimitedConfiguration | null,
    encoding?: DelimitedConfiguration["encoding"],
  ) {
    const names =
      settings && columnNames.trim()
        ? columnNames.split(/\r?\n/).map((name) => name.trim())
        : undefined;
    const data = await sessions.preview(
      current.id,
      current.revision,
      settings,
      names,
      encoding,
    );
    if (!mounted.current) return;
    setDiagnostics(null);
    setRepairs({});
    setSession({ ...current, revision: data.revision });
    setConfiguration(data.configuration);
    setAlternatives([]);
    setPreview(data);
    setTypes(data.columns.map((column) => column.importType));
    setDateFormats(data.columns.map(() => null));
    setValidated(null);
  }

  function chooseFile(candidate?: File) {
    if (!candidate) return;
    void run(async () => {
      const format = delimitedFormat(candidate);
      if (!candidate.size) throw new Error("Choose a non-empty file.");
      if (mode === "demo" && candidate.size > DEMO_CSV_MAX_SIZE)
        throw new Error("The local demo supports files up to 10 MB.");
      if (isCsvUploadTooLarge(candidate.size))
        throw new Error(`The file cannot exceed ${csvUploadSizeLimit}.`);

      await cancel();
      if (!mounted.current) return;
      reset();
      const uploaded = await sessions.upload(candidate);
      if (!mounted.current) {
        await sessions.cancel(uploaded.id);
        return;
      }
      active.current = uploaded.id;
      setSession(uploaded);
      setFile(candidate);
      setName(candidate.name.replace(/\.(csv|tsv)$/i, ""));
      setConfiguration(defaultConfiguration(format));
      await loadPreview(uploaded, null);
    });
  }

  function changeConfiguration(settings: DelimitedConfiguration) {
    setConfiguration(settings);
    setAlternatives([]);
    setRepairs({});
    setDiagnostics(null);
    setPreview(null);
    setValidated(null);
    setError(null);
  }

  function validate() {
    if (!session || !preview || !types.every(validColumnType)) return;
    void run(async () => {
      const result = await sessions.validate(
        session.id,
        session.revision,
        types,
        repairs,
        dateFormats,
      );
      if (!mounted.current) return;
      setDiagnostics(null);
      setSession({ ...session, revision: result.revision });
      setValidated(result);
    });
  }

  function confirm() {
    if (!session || !validated || datasetName.error) return;
    void run(async () => {
      const result = await mutation
        .mutateAsync({
          sessionId: session.id,
          revision: validated.revision,
          name: datasetName.name,
        })
        .catch((failure: unknown) => {
          if (mounted.current) {
            setUncertain(
              !(failure instanceof ApiError) ||
                failure.status === 0 ||
                failure.status >= 500,
            );
          }
          throw failure;
        });
      if (!mounted.current) return;
      reset();
      onClose();
      navigate(`/data/${result.datasetId}`);
    });
  }

  return (
    <Modal
      opened={opened}
      onClose={close}
      title="Add data to your workspace"
      size={file ? "xl" : "lg"}
      centered
      closeOnClickOutside={!busy}
      closeOnEscape={!busy}
      withCloseButton={!busy}
    >
      <div className="import-dialog">
        <div className="import-steps" aria-label="Import progress">
          <span className={!file ? "active" : "complete"}>
            <b>{file ? <Icon name="check" size={12} /> : "1"}</b> Choose a file
          </span>
          <i />
          <span className={file ? "active" : ""}>
            <b>2</b> Review & import
          </span>
        </div>
        <p className="data-muted">
          {file
            ? "Check the preview and column types. Validate the file before confirming the import."
            : "Choose a CSV or TSV file to preview and configure your data."}
        </p>
        <input
          ref={input}
          type="file"
          accept=".csv,.tsv,text/csv,text/tab-separated-values"
          className="sr-only"
          tabIndex={-1}
          aria-label="Choose a CSV or TSV file"
          onChange={(event) => {
            chooseFile(event.target.files?.[0]);
            event.target.value = "";
          }}
        />
        {!file ? (
          <>
            <button
              type="button"
              className={`import-dropzone ${dragging ? "is-dragging" : ""}`}
              disabled={busy}
              onClick={() => input.current?.click()}
              onDragOver={(event) => {
                event.preventDefault();
                setDragging(true);
              }}
              onDragLeave={() => setDragging(false)}
              onDrop={(event) => {
                event.preventDefault();
                setDragging(false);
                chooseFile(event.dataTransfer.files[0]);
              }}
            >
              <span className="import-file-icon">
                <Icon name="upload" size={24} />
              </span>
              <strong>
                {busy ? "Reading your file…" : "Drop your CSV or TSV here"}
              </strong>
              <span>
                or <u>browse files</u>
              </span>
              <small>
                {mode === "demo"
                  ? "CSV or TSV · up to 10 MB / 20,000 rows"
                  : `CSV or TSV · up to ${csvUploadSizeLimit}`}
              </small>
            </button>
            <button
              type="button"
              className="sample-data-button"
              disabled={busy}
              onClick={() => chooseFile(createSampleFile())}
            >
              <span className="sample-data-icon">
                <Icon name="data" size={20} />
              </span>
              <span>
                <strong>Try it with sample data</strong>
                <small>A small commerce dataset, ready to explore.</small>
              </span>
              <Icon name="arrow" />
            </button>
          </>
        ) : (
          <>
            <div className="import-selected-file">
              <span className="data-file-symbol">
                <Icon name="data" size={22} />
              </span>
              <div>
                <strong>{file.name}</strong>
                <small>
                  {file.size >= 1024 * 1024
                    ? `${(file.size / (1024 * 1024)).toFixed(1)} MB`
                    : `${(file.size / 1024).toFixed(1)} KB`}
                  {preview && ` · ${preview.columns.length} columns`}
                </small>
              </div>
              <Button
                variant="subtle"
                disabled={busy || uncertain}
                onClick={() => input.current?.click()}
              >
                Change
              </Button>
            </div>
            <TextInput
              label="Dataset name"
              value={name}
              error={datasetName.error}
              onChange={(event) => setName(event.currentTarget.value)}
              disabled={busy || expired || uncertain}
              required
            />
            {configuration && !expired && (
              <fieldset disabled={busy || uncertain} className="import-options">
                <ImportConfiguration
                  value={configuration}
                  onChange={changeConfiguration}
                  demo={mode === "demo"}
                />
                {mode === "api" && (
                  <details>
                    <summary>Manual column names</summary>
                    <Textarea
                      label="One name per line, in source order"
                      placeholder="Leave empty to detect names automatically"
                      value={columnNames}
                      onChange={(event) => {
                        setColumnNames(event.currentTarget.value);
                        changeConfiguration(configuration);
                      }}
                    />
                  </details>
                )}
              </fieldset>
            )}
            {preview && !expired && (
              <div className="import-preview">
                <div className="data-section-label">
                  {preview.isSchemaOnly ? "SCHEMA ONLY" : "FILE PREVIEW"}
                  {!preview.isSchemaOnly && (
                    <span>First {preview.rows.length} rows</span>
                  )}
                </div>
                {preview.isSchemaOnly && (
                  <Alert color="yellow">
                    The file could not be previewed. Review the column names and
                    validate to identify records that need repair.
                  </Alert>
                )}
                <div
                  className="data-table-scroll"
                  tabIndex={0}
                  aria-label="File preview"
                >
                  <table className="data-table compact">
                    <thead>
                      <tr>
                        {preview.columns.map((column, index) => (
                          <th key={column.name} scope="col">
                            <div
                              className="import-column-name"
                              title={column.name}
                            >
                              {column.name}
                            </div>
                            {column.numericPrecisionRisk && (
                              <p>
                                {column.suggestedType} suggested to avoid
                                numeric loss.
                              </p>
                            )}
                            <ImportColumnType
                              name={column.name}
                              suggested={column.suggestedType}
                              value={types[index]}
                              dateFormat={dateFormats[index]}
                              onDateFormatChange={(format) => {
                                setDateFormats(
                                  dateFormats.map((previous, i) =>
                                    i === index ? format : previous,
                                  ),
                                );
                                setValidated(null);
                                setDiagnostics(null);
                                setError(null);
                              }}
                              disabled={
                                busy ||
                                uncertain ||
                                mode === "demo" ||
                                configuration?.importAllColumnsAsText === true
                              }
                              onChange={(value) => {
                                setDateFormats(
                                  dateFormats.map((previous, i) =>
                                    i === index ? null : previous,
                                  ),
                                );
                                setTypes(
                                  types.map((type, i) =>
                                    i === index ? value : type,
                                  ),
                                );
                                setValidated(null);
                                setDiagnostics(null);
                                setError(null);
                              }}
                            />
                          </th>
                        ))}
                      </tr>
                    </thead>
                    <tbody>
                      {preview.rows.map((row, index) => (
                        <tr key={index}>
                          {row.map((value, column) => (
                            <td key={column}>
                              {value === null ? (
                                <span className="null-value">NULL</span>
                              ) : value === "" ? (
                                <span className="null-value">Empty text</span>
                              ) : (
                                value
                              )}
                            </td>
                          ))}
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
                {preview.hasTruncatedValues && (
                  <p>Some preview values are shortened.</p>
                )}
              </div>
            )}
          </>
        )}
        {diagnostics && !expired && <ImportDiagnostics error={diagnostics} />}
        {mode === "api" && preview && configuration && session && !expired && (
          <ImportRepair
            session={session}
            configuration={configuration}
            key={session.id}
            disabled={busy || uncertain}
            value={repairs}
            onChange={(next) => {
              if (next.fragmentCorrections !== repairs.fragmentCorrections) {
                setDiagnostics(null);
              }
              setRepairs(updateRepairs(repairs, next));
              setValidated(null);
              setError(null);
            }}
            diagnostics={diagnostics?.diagnostics}
          />
        )}
        <div ref={feedback} className="import-feedback">
          {validated && !expired && !error && (
            <Alert color="green" role="status">
              Validated {validated.plan.validatedRowCount.toLocaleString()} rows
              and {validated.plan.columns.length} columns. Confirm to create the
              dataset.
              {validated.plan.repairSummary?.hasChanges && (
                <div className="import-repair-summary">
                  <strong>Changes applied during import</strong>
                  <span>
                    Skipped records:{" "}
                    {validated.plan.repairSummary.skippedRecordCount}
                  </span>
                  <span>
                    Replaced records:{" "}
                    {validated.plan.repairSummary.manuallyReplacedRecordCount}
                  </span>
                  <span>
                    Fields filled with NULL:{" "}
                    {validated.plan.repairSummary.paddedFieldCount}
                  </span>
                  <span>
                    Empty fields removed:{" "}
                    {validated.plan.repairSummary.trimmedFieldCount}
                  </span>
                  <span>
                    Fragment corrections:{" "}
                    {validated.plan.repairSummary.fragmentCorrectionCount}
                  </span>
                </div>
              )}
            </Alert>
          )}
          {session &&
            configuration &&
            alternatives.map((option, index) => {
              const dialect = option.configuration;
              const label = dialect
                ? [
                    delimiters.find(
                      (item) => item.value === (dialect.delimiter ?? "none"),
                    )?.label ?? dialect.delimiter,
                    "Quote " + (dialect.quote ?? "none"),
                    "Escape " + (dialect.escape ?? "none"),
                    dialect.hasHeader ? "Header row" : "No header",
                  ].join(" · ")
                : encodings.find((item) => item.value === option.encoding)
                    ?.label;
              return (
                <div key={index} className="import-alternative">
                  <Button
                    variant="outline"
                    disabled={busy}
                    onClick={() => {
                      changeConfiguration(
                        dialect ?? {
                          ...configuration,
                          encoding: option.encoding,
                        },
                      );
                      void run(() =>
                        loadPreview(
                          session,
                          dialect ?? null,
                          dialect ? undefined : option.encoding,
                        ),
                      );
                    }}
                  >
                    Use {label}
                  </Button>
                  <code>
                    {option.text ??
                      option.rows?.map((row) => JSON.stringify(row)).join("\n")}
                  </code>
                </div>
              );
            })}
          {error && (
            <Alert
              color={alternatives.length ? "yellow" : "red"}
              icon={<Icon name="warning" />}
              role="alert"
            >
              {error}
              {uncertain && (
                <p>
                  The server may have accepted the import. Retry confirmation
                  with the same name and revision.
                </p>
              )}
            </Alert>
          )}
        </div>
        <div className="import-boundary">
          <Icon name={mode === "demo" ? "eye" : "lock"} size={15} />
          <span>
            {mode === "demo"
              ? "Demo workspace: files are processed locally. All columns are imported as text."
              : "Your file is uploaded to your private workspace. Cancel to discard the import session."}
          </span>
        </div>
        <div className="dialog-footer">
          <Button variant="default" onClick={close} disabled={busy}>
            Cancel
          </Button>
          {file && expired && (
            <Button loading={busy} onClick={() => chooseFile(file)}>
              Start new session
            </Button>
          )}
          {file &&
            !expired &&
            (!preview ? (
              <Button
                disabled={!configuration || configuration.delimiter === ""}
                loading={busy}
                onClick={() => {
                  if (session && configuration)
                    void run(() => loadPreview(session, configuration));
                }}
              >
                Update preview
              </Button>
            ) : !validated ? (
              <Button
                disabled={!types.every(validColumnType)}
                loading={busy}
                onClick={validate}
              >
                Validate file
              </Button>
            ) : (
              <Button
                rightSection={<Icon name="arrow" size={16} />}
                disabled={Boolean(datasetName.error)}
                loading={busy}
                onClick={confirm}
              >
                {uncertain ? "Retry confirmation" : "Import dataset"}
              </Button>
            ))}
        </div>
      </div>
    </Modal>
  );
}
