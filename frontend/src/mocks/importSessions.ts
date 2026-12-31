import { ApiError } from "../data/api.ts";
import { normalizeDatasetName } from "../data/datasetName.ts";
import {
  defaultConfiguration,
  delimitedFormat,
  type ImportSessions,
  type ImportSession,
} from "../data/importSessions.ts";
import { parseCsv, type ParsedCsv } from "./csv.ts";
import { mutateDemoState } from "./store.ts";

export function createDemoImportSessions(signal?: AbortSignal): ImportSessions {
  const sessions = new Map<
    string,
    {
      session: ImportSession;
      file: File;
      expiry: ReturnType<typeof setTimeout>;
      parsed?: ParsedCsv;
      validated?: boolean;
    }
  >();
  function remove(id: string) {
    clearTimeout(sessions.get(id)?.expiry);
    sessions.delete(id);
  }

  signal?.addEventListener(
    "abort",
    () => {
      for (const id of sessions.keys()) remove(id);
    },
    { once: true },
  );

  function current(id: string, revision: number) {
    signal?.throwIfAborted();
    const entry = sessions.get(id);
    if (!entry || Date.parse(entry.session.expiresAtUtc) <= Date.now()) {
      remove(id);
      throw new ApiError("This import session has expired.", 404);
    }
    if (revision !== entry.session.revision) {
      throw new ApiError("The import session has changed.", 409, {
        code: "import_session_conflict",
      });
    }
    return entry;
  }

  return {
    async upload(file) {
      signal?.throwIfAborted();
      const sourceFormat = delimitedFormat(file);
      if (!file.size || file.size > 10 * 1024 * 1024)
        throw new Error("The local demo supports non-empty files up to 10 MB.");
      const session = {
        id: crypto.randomUUID(),
        revision: 1,
        sourceFormat,
        expiresAtUtc: new Date(Date.now() + 24 * 60 * 60_000).toISOString(),
      };
      const expiry = setTimeout(
        () => remove(session.id),
        Date.parse(session.expiresAtUtc) - Date.now(),
      );
      const handle: unknown = expiry;
      if (
        typeof handle === "object" &&
        handle &&
        "unref" in handle &&
        typeof handle.unref === "function"
      ) {
        handle.unref();
      }
      sessions.set(session.id, { session, file, expiry });
      return { ...session };
    },
    async preview(id, revision, configuration, columnNames, selectedEncoding) {
      const entry = current(id, revision);
      const selected = configuration?.encoding ?? selectedEncoding ?? "Utf8";
      const encoding = {
        Utf8: "utf-8",
        Utf16Le: "utf-16le",
        Utf16Be: "utf-16be",
        Windows1250: "windows-1250",
        Windows1252: "windows-1252",
      }[selected];
      const text = new TextDecoder(encoding, { fatal: true }).decode(
        await entry.file.arrayBuffer(),
      );
      const parsed = parseCsv(text, configuration ?? undefined);
      current(id, revision);
      if (columnNames) {
        const names = columnNames.map((name) => name.trim());
        if (
          names.length !== parsed.columns.length ||
          names.some((name) => !name) ||
          new Set(names.map((name) => name.toLowerCase())).size !== names.length
        )
          throw new ApiError("Provide one unique name per column.", 400);
        parsed.rows = parsed.rows.map((row) =>
          Object.fromEntries(
            parsed.columns.map((key, i) => [names[i], row[key]]),
          ),
        );
        parsed.columns = names;
      }
      entry.parsed = parsed;
      entry.validated = false;
      const settings = configuration ?? {
        ...defaultConfiguration(entry.session.sourceFormat),
        encoding: selected,
        delimiter: parsed.delimiter,
        importAllColumnsAsText: true,
      };
      return {
        revision: ++entry.session.revision,
        configuration: settings,
        columns: parsed.columns.map((name) => ({
          name,
          suggestedType: "VARCHAR",
          importType: "VARCHAR",
        })),
        rows: parsed.rows
          .slice(0, 100)
          .map((row) => parsed.columns.map((name) => row[name])),
        hasTruncatedValues: parsed.rows.length > 100,
        isSchemaOnly: false,
      };
    },
    async validate(id, revision, types) {
      const entry = current(id, revision);
      if (
        !entry.parsed ||
        types.length !== entry.parsed.columns.length ||
        types.some((type) => type !== "VARCHAR")
      )
        throw new ApiError("The demo supports text columns only.", 400);
      entry.validated = true;
      return {
        revision: ++entry.session.revision,
        plan: {
          validatedRowCount: entry.parsed.rows.length,
          columns: entry.parsed.columns.map((name) => ({
            name,
            type: "VARCHAR",
          })),
        },
      };
    },
    async confirm(id, revision, datasetName) {
      const entry = current(id, revision);
      if (!entry.validated || !entry.parsed)
        throw new ApiError("Validate this import first.", 409);
      const { name, error } = normalizeDatasetName(datasetName);
      if (error || /\p{Cc}/u.test(name))
        throw new ApiError(error ?? "Invalid dataset name.", 400);
      const { columns, rows } = entry.parsed;
      const datasetId = crypto.randomUUID();
      const datasetVersionId = crypto.randomUUID();
      const createdAtUtc = new Date().toISOString();
      mutateDemoState((state) => {
        state.datasets.unshift({
          dataset: {
            id: datasetId,
            name,
            createdAtUtc,
            currentVersion: {
              id: datasetVersionId,
              versionNumber: 1,
              originalFileName: entry.file.name,
              rowCount: rows.length,
              columnCount: columns.length,
            },
          },
          sourceFormat: entry.session.sourceFormat,
          columns,
          rows,
          lastUpdatedAtUtc: createdAtUtc,
          sourceFileSizeBytes: entry.file.size,
        });
      });
      remove(id);
      return { datasetId, datasetVersionId, importJobId: crypto.randomUUID() };
    },
    async cancel(id) {
      remove(id);
    },
  };
}
