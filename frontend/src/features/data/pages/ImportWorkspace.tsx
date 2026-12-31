import { FileSpreadsheet } from "lucide-react";
import { useEffect, useEffectEvent, useMemo, useRef, useState } from "react";
import { Alert, Button, TextInput, Textarea } from "@mantine/core";
import { useNavigate } from "react-router-dom";
import { WorkspaceViews, type WorkspaceView } from "../../../components/library/WorkspaceViews";
import { WorkspaceSidePanel } from "../../../components/library/WorkspaceSidePanel";
import { WorkspaceHeading } from "../../../components/library/WorkspaceHeading";
import { CellValue } from "../../../components/library/CellValue";
import { ImportColumns } from "../components/ImportColumns";
import { type ColumnSettings } from "../components/ColumnEditor";
import { ImportConfiguration } from "../components/ImportConfiguration";
import { PreviewAlternatives } from "../components/PreviewAlternatives";
import { DelimitedPreviewTable } from "../components/DelimitedPreviewTable";
import { takeImportFile } from "../importFile";
import "../styles/workspace.css";
import { WorkbookReview } from "../components/WorkbookReview";
import type { Workbook } from "../../../data/xlsxImport";
import { ImportRepair } from "../components/ImportRepair";
import { ImportDiagnostics } from "../components/ImportDiagnostics";
import { useImportDataset } from "../hooks";
import { useSession } from "../../../session/SessionContext";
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

export default function ImportWorkspace() {
  const lock = useRef(false);
  const [view, setView] = useState<WorkspaceView>("Data preview");
  const [picked, setPicked] = useState<{
    value: string | null;
    location: string;
  } | null>(null);
  const [risk, setRisk] = useState(false);
  const { mode, adapter } = useSession();
  const baseSessions = adapter.importSessions;
  const operation = useRef(new AbortController());
  const sessions = useMemo(
    () =>
      baseSessions.withOperationSignal?.(() => operation.current.signal) ??
      baseSessions,
    [baseSessions],
  );
  const navigate = useNavigate();

  const feedback = useRef<HTMLDivElement>(null);
  const active = useRef<string | null>(null);
  const mounted = useRef(false);
  const [workbook, setWorkbook] = useState<Workbook | null>(null);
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
  const [manualNames, setManualNames] = useState("");
  const [names, setNames] = useState<string[]>([]);
  const [uncertain, setUncertain] = useState(false);
  const [expired, setExpired] = useState(false);
  const [busy, setBusy] = useState(false);

  const mutation = useImportDataset();
  const datasetName = normalizeDatasetName(name);

  useEffect(() => {
    operation.current = new AbortController();
    mounted.current = true;
    return () => {
      mounted.current = false;
      operation.current.abort();
      if (active.current)
        void baseSessions.cancel(active.current).catch(() => undefined);
      active.current = null;
    };
  }, [baseSessions]);

  useEffect(() => {
    if (error || validated) {
      feedback.current?.scrollIntoView({ block: "nearest" });
    }
  }, [error, validated]);

  function reset() {
    active.current = null;
    setWorkbook(null);
    setSession(null);
    setAlternatives([]);
    setDiagnostics(null);
    setRepairs({});
    setManualNames("");
    setNames([]);
    setUncertain(false);
    setFile(null);
    setName("");
    setPreview(null);
    setValidated(null);
    setRisk(false);
    setTypes([]);
    setDateFormats([]);
    setConfiguration(null);
    setError(null);
    setExpired(false);

    mutation.reset();
  }

  async function run(action: () => Promise<void>) {
    if (lock.current || !mounted.current) return;
    lock.current = true;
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
        setView("Corrections");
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
      lock.current = false;
      if (mounted.current) setBusy(false);
    }
  }

  async function cancel() {
    if (!active.current) return;
    try {
      await baseSessions.cancel(active.current);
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
      navigate("/data");
    });
  }

  async function loadPreview(
    current: ImportSession,
    settings: DelimitedConfiguration | null,
    encoding?: DelimitedConfiguration["encoding"],
  ) {
    const data = await sessions.preview(
      current.id,
      current.revision,
      settings,
      settings && manualNames.trim() ? manualNames.split(/\r?\n/) : undefined,
      encoding,
    );
    if (!mounted.current) return;
    setDiagnostics(null);
    setRepairs({});
    setSession({ ...current, revision: data.revision });
    setConfiguration(data.configuration);
    setAlternatives([]);
    setPreview(data);
    setNames(data.columns.map((c) => c.name));
    setTypes(data.columns.map((column) => column.importType));
    setDateFormats(data.columns.map(() => null));
    setValidated(null);
  }

  async function start(candidate: File) {
    reset();
    setFile(candidate);
    setName(candidate.name.replace(/\.(csv|tsv|xlsx)$/i, ""));
    const uploaded = await sessions.upload(candidate);
    if (!mounted.current) {
      await baseSessions.cancel(uploaded.id);
      return;
    }
    active.current = uploaded.id;
    setSession(uploaded);
    if (uploaded.sourceFormat === "XLSX" && sessions.workbook) {
      const metadata = await sessions.workbook.sheets(uploaded.id);
      if (mounted.current) setWorkbook(metadata);
    } else {
      setConfiguration(defaultConfiguration(delimitedFormat(candidate)));
      await loadPreview(uploaded, null);
    }
  }
  const begin = useEffectEvent(() => {
    const candidate = takeImportFile();
    if (!candidate) {
      navigate("/data", { replace: true });
      return;
    }
    void run(() => start(candidate));
  });
  useEffect(() => {
    const id = setTimeout(() => begin(), 0);
    return () => clearTimeout(id);
  }, []);
  function invalidate() {
    setValidated(null);
    setRisk(false);
    setError(null);
    setDiagnostics(null);
  }
  function changeConfiguration(settings: DelimitedConfiguration) {
    setConfiguration(settings);
    setPreview(null);
    setRepairs({});
    setAlternatives([]);
    invalidate();
  }
  async function publish(current: ImportSession, plan: ValidatedImport) {
    if (!mounted.current) return;
    let result;
    try {
      result = await mutation.mutateAsync({
        sessionId: current.id,
        revision: plan.revision,
        name: datasetName.name,
      });
    } catch (e) {
      if (mounted.current)
        setUncertain(
          !(e instanceof ApiError) || e.status === 0 || e.status >= 500,
        );
      throw e;
    }
    if (!mounted.current) return;
    active.current = null;
    navigate("/data/" + result.datasetId, { replace: true });
  }
  async function importCsv() {
    if (!preview || !session) return;
    let revision = session.revision;
    if (names.some((v, i) => v !== preview.columns[i].name)) {
      const p = await sessions.preview(
        session.id,
        revision,
        configuration,
        names,
      );
      revision = p.revision;
      onRevision(revision);
      setPreview(p);
    }
    const plan = await sessions.validate(
      session.id,
      revision,
      types,
      repairs,
      dateFormats,
    );
    if (!mounted.current) return;
    onRevision(plan.revision);
    setValidated(plan);
    if (plan.plan.repairSummary?.hasChanges) {
      setRisk(true);
      return;
    }
    await publish(session, plan);
  }
  function onRevision(revision: number) {
    setSession((s) => (s ? { ...s, revision } : s));
  }
  const columns: ColumnSettings = {
    columns: preview?.columns ?? [],
    names,
    types,
    formats: dateFormats,
    disabled: busy || uncertain,
    typesDisabled: mode === "demo" || configuration?.importAllColumnsAsText,
    onName: (i, v) => {
      invalidate();
      setNames(names.map((n, j) => (i === j ? v : n)));
    },
    onType: (i, v) => {
      invalidate();
      setTypes(types.map((n, j) => (i === j ? v : n)));
      setDateFormats(dateFormats.map((n, j) => (i === j ? null : n)));
    },
    onFormat: (i, v) => {
      invalidate();
      setDateFormats(dateFormats.map((n, j) => (i === j ? v : n)));
    },
  };
  return (
    <main className="page-content aperture-library-page import-workspace">
      <WorkspaceHeading
        title="Import workspace"
        icon={
          <FileSpreadsheet size={28} strokeWidth={1.75} aria-hidden="true" />
        }
        actions={
          <>
            <Button
              variant="default"
              disabled={uncertain || mutation.isPending}
              onClick={() => {
                if (busy) {
                  mounted.current = false;
                  operation.current.abort();
                  navigate("/data");
                  return;
                }
                close();
              }}
            >
              Cancel
            </Button>
            {expired && file ? (
              <Button
                onClick={() =>
                  void run(async () => {
                    await cancel();
                    await start(file);
                  })
                }
              >
                Start new session
              </Button>
            ) : (
              <Button
                loading={busy}
                disabled={
                  expired ||
                  !!datasetName.error ||
                  (!validated &&
                    !workbook &&
                    (!preview || !types.every(validColumnType)))
                }
                type={workbook && !validated ? "submit" : "button"}
                form={workbook && !validated ? "workbook-import" : undefined}
                onClick={() => {
                  if (!session) return;
                  if (validated) void run(() => publish(session, validated));
                  else if (!workbook) void run(importCsv);
                }}
              >
                {uncertain
                  ? "Retry confirmation"
                  : risk
                    ? "Accept repairs and import"
                    : "Import dataset"}
              </Button>
            )}
          </>
        }
      />
      <div className="workspace-source">
        <TextInput
          aria-label="Dataset name"
          label="Dataset name"
          value={name}
          onChange={(e) => setName(e.currentTarget.value)}
          disabled={busy || expired || uncertain}
          error={file && datasetName.error}
        />
        <span>{file?.name}</span>
      </div>
      {busy && <p role="status">Processing file…</p>}
      {risk && validated && (
        <Alert color="yellow">
          Review the applied repairs before importing. Skipped records:{" "}
          {validated.plan.repairSummary?.skippedRecordCount}. Replaced records:{" "}
          {validated.plan.repairSummary?.manuallyReplacedRecordCount}. Padded
          fields: {validated.plan.repairSummary?.paddedFieldCount}. Trimmed
          fields: {validated.plan.repairSummary?.trimmedFieldCount}. Fragment
          corrections: {validated.plan.repairSummary?.fragmentCorrectionCount}.
        </Alert>
      )}
      <div ref={feedback}>
        {error && (
          <Alert color="red" role="alert">
            {error}{" "}
            {uncertain && "Retry confirmation with the same name and revision."}
          </Alert>
        )}
      </div>
      <WorkspaceViews value={view} onChange={setView} />
      {session && workbook && sessions.workbook && !expired && (
        <WorkbookReview
          key={session.id}
          api={sessions.workbook}
          session={session}
          workbook={workbook}
          disabled={busy || uncertain}
          view={view}
          setView={setView}
          run={run}
          onRevision={onRevision}
          onValidated={setValidated}
          onImport={(plan) => publish(session, plan)}
        />
      )}
      {configuration && !expired && (
        <details className="workspace-settings" open={!preview || undefined}>
          <summary>Source settings</summary>
          <fieldset disabled={busy || uncertain} className="import-options">
            <ImportConfiguration
              value={configuration}
              onChange={changeConfiguration}
              demo={mode === "demo"}
            />
            {mode === "api" && !preview && (
              <Textarea
                label="Column names (optional, one per line)"
                value={manualNames}
                onChange={(e) => setManualNames(e.currentTarget.value)}
              />
            )}
            {!preview && (
              <Button
                onClick={() =>
                  session && void run(() => loadPreview(session, configuration))
                }
              >
                Update preview
              </Button>
            )}
          </fieldset>
        </details>
      )}
      {session && configuration && (
        <PreviewAlternatives
          alternatives={alternatives}
          busy={busy}
          onSelect={(option) => {
            const dialect = option.configuration;
            changeConfiguration(
              dialect ?? { ...configuration, encoding: option.encoding },
            );
            void run(() =>
              loadPreview(
                session,
                dialect ?? null,
                dialect ? undefined : option.encoding,
              ),
            );
          }}
        />
      )}

      {preview && !expired && view === "Columns" && (
        <ImportColumns settings={columns} />
      )}
      <div
        className={
          view === "Corrections" && !workbook
            ? "workspace-with-side"
            : undefined
        }
      >
        {preview && !expired && view !== "Columns" && (
          <DelimitedPreviewTable
            preview={preview}
            columns={columns}
            onPick={(cell) => {
              setPicked(cell);
              setView("Corrections");
            }}
          />
        )}
        {view === "Corrections" && !workbook && (
          <WorkspaceSidePanel>
            {picked && (
              <div>
                <strong>{picked.location}</strong>
                <p>
                  <CellValue value={picked.value} />
                </p>
                {mode === "api" && (
                  <Button
                    variant="light"
                    disabled={busy || uncertain}
                    onClick={() => {
                      invalidate();
                      setRepairs(
                        updateRepairs(repairs, {
                          ...repairs,
                          fragmentCorrections: [
                            ...(repairs.fragmentCorrections ?? []),
                            {
                              id: crypto.randomUUID(),
                              offset: 0,
                              originalText: "",
                              replacement: "",
                            },
                          ],
                        }),
                      );
                      setPicked(null);
                    }}
                  >
                    Select source fragment
                  </Button>
                )}
              </div>
            )}
            {diagnostics && (
              <ImportDiagnostics
                error={diagnostics}
                onInspect={(location, value) => setPicked({ location, value })}
              />
            )}
            {mode === "api" &&
            preview &&
            configuration &&
            session &&
            !expired ? (
              <ImportRepair
                session={session}
                configuration={configuration}
                key={session.id}
                disabled={busy || uncertain}
                value={repairs}
                onChange={(next) => {
                  if (
                    next.fragmentCorrections !== repairs.fragmentCorrections
                  ) {
                    setDiagnostics(null);
                  }
                  setRepairs(updateRepairs(repairs, next));
                  setValidated(null);
                  setError(null);
                }}
                diagnostics={diagnostics?.diagnostics}
              />
            ) : (
              <p>No corrections available.</p>
            )}
          </WorkspaceSidePanel>
        )}
      </div>
    </main>
  );
}
