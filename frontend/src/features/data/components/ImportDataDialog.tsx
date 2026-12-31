import { useRef, useState } from "react";
import { Alert, Modal } from "@mantine/core";
import { useNavigate } from "react-router-dom";
import { useSession } from "../../../session/SessionContext";
import { Icon } from "../../../components/Icon";
import { createSampleFile } from "../../../mocks/csv";
import { delimitedFormat } from "../../../data/importSessions";
import { csvUploadSizeLimit, isCsvUploadTooLarge } from "../csvUploadLimit";
import { queueImportFile } from "../importFile";
const DEMO_CSV_MAX_SIZE = 10 * 1024 * 1024;
export function ImportDataDialog({
  opened,
  onClose,
}: {
  opened: boolean;
  onClose: () => void;
}) {
  const { mode, adapter } = useSession();
  const navigate = useNavigate();
  const input = useRef<HTMLInputElement>(null);
  const [dragging, setDragging] = useState(false),
    [error, setError] = useState("");
  function chooseFile(candidate?: File) {
    if (!candidate) return;
    try {
      const format = /\.xlsx$/i.test(candidate.name)
        ? "XLSX"
        : delimitedFormat(candidate);
      if (format === "XLSX" && !adapter.importSessions.workbook)
        throw new Error("Sign in to import an Excel workbook.");
      if (format === "XLSX" && candidate.size > 128 * 1024 * 1024)
        throw new Error("Excel workbooks must be 128 MiB or smaller.");
      if (!candidate.size) throw new Error("Choose a non-empty file.");
      if (mode === "demo" && candidate.size > DEMO_CSV_MAX_SIZE)
        throw new Error("The local demo supports files up to 10 MB.");
      if (isCsvUploadTooLarge(candidate.size))
        throw new Error(`The file cannot exceed ${csvUploadSizeLimit}.`);

      queueImportFile(candidate);
      setError("");
      onClose();
      navigate("/data/import");
    } catch (e) {
      setError(e instanceof Error ? e.message : "Cannot open this file.");
    }
  }
  return (
    <Modal
      opened={opened}
      onClose={() => {
        setError("");
        onClose();
      }}
      title="Import data"
      centered
      size="md"
    >
      <div className="import-dialog">
        <input
          type="file"
          ref={input}
          hidden
          accept={mode === "demo" ? ".csv,.tsv" : ".csv,.tsv,.xlsx"}
          onChange={(e) => {
            chooseFile(e.target.files?.[0]);
            e.target.value = "";
          }}
        />{" "}
        <button
          type="button"
          className={`import-dropzone ${dragging ? "is-dragging" : ""}`}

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
          <strong>Drop your file here</strong>
          <span>
            or <u>browse files</u>
          </span>
          <small>
            {mode === "demo"
              ? "CSV or TSV · up to 10 MB / 20,000 rows"
              : `CSV or TSV · ${csvUploadSizeLimit} / XLSX · 128 MiB`}
          </small>
        </button>
        <button
          type="button"
          className="sample-data-button"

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
        {error && (
          <Alert color="red" role="alert">
            {error}
          </Alert>
        )}
      </div>
    </Modal>
  );
}
