import { Button, Checkbox, Textarea } from "@mantine/core";

import { RawFragmentPicker } from "./RawFragmentPicker";

import type {
  ImportDiagnostics as Structure,
  ImportRepairs,
  ImportSession,
  DelimitedConfiguration,
} from "../../../data/importSessions";

const rules = [
  ["padMissingTrailingFields", "Fill missing trailing fields with NULL"],
  ["trimExtraEmptyTrailingFields", "Remove extra empty trailing fields"],
  ["skipBlankRecords", "Skip blank records"],
  ["skipRepeatedHeaders", "Skip repeated headers"],
] as const;

export function ImportRepair({
  disabled,
  value,
  onChange,
  diagnostics,
  session,
  configuration,
}: {
  session: ImportSession;
  configuration: DelimitedConfiguration;
  disabled: boolean;
  value: ImportRepairs;
  onChange: (value: ImportRepairs) => void;
  diagnostics?: Structure;
}) {
  const corrections = value.manualCorrections ?? [];
  const fragments = value.fragmentCorrections ?? [];
  const issues = diagnostics?.unresolvedIssues ?? diagnostics?.issues ?? [];

  function addFragment(offset: number) {
    onChange({
      ...value,
      fragmentCorrections: [
        ...fragments,
        { id: crypto.randomUUID(), offset, originalText: "", replacement: "" },
      ],
    });
  }

  return (
    <details className="import-repair" open>
      <summary>Import Repair</summary>
      <fieldset disabled={disabled} className="import-options">
        {rules.map(([key, label]) => (
          <Checkbox
            key={key}
            label={label}
            checked={value.repairOptions?.[key] ?? false}
            onChange={(event) =>
              onChange({
                ...value,
                repairOptions: {
                  ...value.repairOptions,
                  [key]: event.currentTarget.checked,
                },
              })
            }
          />
        ))}
        {issues.map((issue) => {
          const number = issue.recordNumber;
          if (
            !number ||
            issue.isHeader ||
            !["BlankRecord", "MissingFields", "ExtraFields"].includes(
              issue.kind,
            )
          )
            return null;
          const correction = corrections.find(
            (item) => item.recordNumber === number,
          );
          const others = corrections.filter(
            (item) => item.recordNumber !== number,
          );
          return (
            <div key={number}>
              <Checkbox
                label={`Skip record ${number}`}
                checked={correction?.skip ?? false}
                onChange={(event) =>
                  onChange({
                    ...value,
                    manualCorrections: event.currentTarget.checked
                      ? [
                          ...others,
                          {
                            recordNumber: number,
                            skip: true,
                            replacement: null,
                          },
                        ]
                      : others,
                  })
                }
              />
              <Textarea
                label={`Replacement for record ${number}`}
                disabled={disabled || correction?.skip}
                placeholder={issue.rawRecord}
                value={correction?.replacement ?? ""}
                onChange={(event) => {
                  const replacement = event.currentTarget.value;
                  onChange({
                    ...value,
                    manualCorrections: replacement
                      ? [
                          ...others,
                          { recordNumber: number, skip: false, replacement },
                        ]
                      : others,
                  });
                }}
              />
            </div>
          );
        })}
        {corrections
          .filter(
            (item) =>
              !issues.some((issue) => issue.recordNumber === item.recordNumber),
          )
          .map((item) => (
            <Button
              key={item.recordNumber}
              variant="subtle"
              disabled={disabled}
              onClick={() =>
                onChange({
                  ...value,
                  manualCorrections: corrections.filter(
                    (other) => other !== item,
                  ),
                })
              }
            >
              Remove correction for record {item.recordNumber}
            </Button>
          ))}
        <p>
          Select the exact text to replace in the original file after skipped
          lines.
        </p>
        {fragments.map((item, index) => {
          const update = (change: Partial<typeof item>) =>
            onChange({
              ...value,
              fragmentCorrections: fragments.map((other, i) =>
                i === index ? { ...item, ...change } : other,
              ),
            });
          return (
            <div key={item.id}>
              <RawFragmentPicker
                session={session}
                configuration={configuration}
                disabled={disabled}
                selection={item}
                onChange={update}
              />
              <Textarea
                label="Replacement"
                value={item.replacement}
                onChange={(event) =>
                  update({ replacement: event.currentTarget.value })
                }
              />
              <Button
                variant="subtle"
                disabled={disabled}
                onClick={() =>
                  onChange({
                    ...value,
                    fragmentCorrections: fragments.filter(
                      (_, i) => i !== index,
                    ),
                  })
                }
              >
                Remove fragment
              </Button>
            </div>
          );
        })}
        {issues
          .filter(
            (issue) =>
              issue.originalErrorOffset != null ||
              issue.originalRawRecordStartOffset != null,
          )
          .map((issue, index) => (
            <Button
              key={index}
              variant="subtle"
              disabled={disabled}
              onClick={() =>
                addFragment(
                  issue.originalErrorOffset ??
                    issue.originalRawRecordStartOffset ??
                    0,
                )
              }
            >
              Inspect original text · offset{" "}
              {issue.originalErrorOffset ?? issue.originalRawRecordStartOffset}
            </Button>
          ))}
        <Button
          variant="outline"
          disabled={disabled}
          onClick={() => addFragment(0)}
        >
          Add fragment correction
        </Button>
      </fieldset>
    </details>
  );
}
