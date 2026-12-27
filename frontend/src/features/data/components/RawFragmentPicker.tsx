import { useEffect, useRef, useState } from "react";
import { Button, Group, Textarea } from "@mantine/core";

import { useSession } from "../../../session/SessionContext";
import {
  sourceSelection,
  type DelimitedConfiguration,
  type ImportSession,
  type RawPreview,
} from "../../../data/importSessions";

interface Selection {
  offset: number;
  originalText: string;
}

export function RawFragmentPicker({
  session,
  configuration,
  disabled,
  selection,
  onChange,
}: {
  session: ImportSession;
  configuration: DelimitedConfiguration;
  disabled: boolean;
  selection: Selection;
  onChange: (selection: Selection) => void;
}) {
  const { adapter } = useSession();
  const input = useRef<HTMLTextAreaElement>(null);
  const [offset, setOffset] = useState(selection.offset);
  const [preview, setPreview] = useState<RawPreview | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    const read = adapter.importSessions.rawPreview;
    if (!read) return;

    read(session.id, configuration, offset, controller.signal)
      .then((result) => {
        if (controller.signal.aborted) return;
        if (result.revision !== session.revision) {
          setError("The session has changed. Choose the file again.");
          return;
        }
        setPreview(result);
      })
      .catch((failure: unknown) => {
        if (!controller.signal.aborted) {
          setError(
            failure instanceof Error
              ? failure.message
              : "Could not load the source text.",
          );
        }
      });
    return () => controller.abort();
  }, [adapter, session, configuration, offset]);

  function load(next: number) {
    setError(null);
    setPreview(null);
    setOffset(next);
  }

  function select() {
    const field = input.current;
    if (!field || !preview) return;
    if (field.selectionStart === field.selectionEnd) {
      setError("Select the original text to replace.");
      return;
    }
    const next = sourceSelection(
      preview,
      field.selectionStart,
      field.selectionEnd,
    );
    if (next.originalText.length > 16384) {
      setError("Select at most 16,384 UTF-16 units.");
      return;
    }
    setError(null);
    onChange(next);
  }

  return (
    <div className="import-fragment">
      <Textarea
        ref={input}
        label={`Original source · offset ${offset}`}
        readOnly
        rows={6}
        value={preview?.text ?? ""}
        placeholder={error ? undefined : "Loading source text…"}
      />
      <Group gap={8}>
        <Button
          size="sm"
          variant="outline"
          disabled={disabled || offset === 0}
          onClick={() => load(0)}
        >
          Start of file
        </Button>
        <Button
          size="sm"
          variant="outline"
          disabled={disabled || !preview?.isTruncated}
          onClick={() => preview && load(preview.offset + preview.text.length)}
        >
          Next section
        </Button>
        <Button size="sm" disabled={disabled || !preview} onClick={select}>
          Use selection
        </Button>
      </Group>
      {error && <p role="alert">{error}</p>}
      {selection.originalText && (
        <p>
          Original offset {selection.offset} ·{" "}
          <code>{JSON.stringify(selection.originalText)}</code>
        </p>
      )}
    </div>
  );
}
