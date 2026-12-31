import { useEffect, useState } from "react";
import { Button } from "@mantine/core";
import { Upload } from "lucide-react";

import { OperationProgress } from "../components/feedback/OperationProgress";
import { OperationStatus } from "../components/feedback/OperationStatus";
import { SaveIndicator } from "../components/feedback/SaveIndicator";

const uploadSize = 100;

const pendingOperations = [
  ["Analyzing file structure", "Detecting columns and the file delimiter."],
  ["Validating dataset", "Checking the file structure and column types."],
  ["Preparing dataset", "Applying the selected transformations."],
] as const;

export function OperationExamples() {
  const [simulatedAmount, setSimulatedAmount] = useState<number | null>(null);
  const uploaded = simulatedAmount ?? 68;
  const percent = Math.floor((uploaded / uploadSize) * 100);
  const uploading = simulatedAmount !== null && uploaded < uploadSize;

  useEffect(() => {
    if (!uploading) return;

    const timer = window.setInterval(() => {
      setSimulatedAmount((amount) => Math.min((amount ?? 0) + 10, uploadSize));
    }, 240);

    return () => window.clearInterval(timer);
  }, [uploading]);

  return (
    <>
      <section className="pg-section" aria-labelledby="pg-save-indicators">
        <h2 id="pg-save-indicators">Save indicators</h2>
        <ul className="pg-save-indicators">
          {(["saving", "saved", "unsaved", "failed"] as const).map((state) => (
            <li key={state}>
              <SaveIndicator state={state} />
            </li>
          ))}
        </ul>
      </section>

      <section className="pg-section" aria-labelledby="pg-operations">
        <h2 id="pg-operations">Loading and progress</h2>
        <div className="pg-upload-example">
          <div className="pg-upload-heading">
            <h3>
              <Upload size={20} strokeWidth={1.75} aria-hidden="true" />
              Uploading sales.csv
            </h3>
            <span>{percent}%</span>
          </div>
          <OperationProgress label="Uploading sales.csv" percent={percent} />
          <div className="pg-upload-summary">
            <p className="muted">
              {uploaded} MB of {uploadSize} MB uploaded
            </p>
            <Button
              size="sm"
              variant="outline"
              loading={uploading}
              aria-busy={uploading}
              onClick={() => setSimulatedAmount(0)}
            >
              Simulate upload
            </Button>
          </div>
        </div>

        <div className="pg-operation-grid">
          {pendingOperations.map(([title, description]) => (
            <OperationStatus
              key={title}
              title={title}
              description={description}
            />
          ))}
        </div>
      </section>
    </>
  );
}
