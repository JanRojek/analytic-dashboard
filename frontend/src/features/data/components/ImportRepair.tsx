import { Button, Checkbox, Textarea } from "@mantine/core";

import { RawFragmentPicker } from "./RawFragmentPicker";

import type { ApiError } from "../../../data/api";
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

const reasons: Record<string, string> = {
  NumericPrecisionLoss: "Would lose precision or round the value",
  NumericOutOfRange: "Outside the supported range",
  TypeMismatch: "Not a valid finite number",
  InvalidDate: "Invalid date or unexpected date format",
  InvalidTime: "Invalid time. Use 00:00:00 through 23:59:59",
  InvalidTemporalValue: "Invalid date or time format",
  AmbiguousDate: "Choose dd/MM/yyyy or MM/dd/yyyy explicitly",
  MissingUtcOffset: "An explicit UTC offset or Z is required",
  UnexpectedUtcOffset: "Use TIMESTAMPTZ to preserve the instant",
  InvalidUtcOffset: "Invalid UTC offset",
  TimeComponentNotAllowed: "DATE would discard the time",
  DateComponentNotAllowed: "TIME would discard the date",
  TemporalOutOfRange: "Date or time is outside the supported range",
  TemporalPrecisionLoss: "The selected type would discard fractional seconds",
};

export function ImportDiagnostics({
  error,
  onInspect,
}: {
  error: ApiError;
  onInspect?: (location: string, value: string | null) => void;
}) {
  const values = error.valueDiagnostics;
  const structure = error.diagnostics;
  const issues = structure?.unresolvedIssues ?? structure?.issues ?? [];
  const count = structure?.unresolvedIssueCount ?? issues.length;
  return (
    <div className="import-diagnostics">
      {values && (
        <details open>
          <summary>
            {values.issueCount}{" "}
            {values.issues.some((issue) =>
              /^(DATE|TIME)/.test(issue.targetType),
            )
              ? "value"
              : "numeric"}{" "}
            issues. Change the type or choose VARCHAR to preserve the text.
          </summary>
          <ul>
            {values.issues.map((issue) => (
              <li key={issue.recordNumber + ":" + issue.column}>
                {issue.isPreparedRecord ? "Prepared record" : "Record"}{" "}
                {issue.recordNumber} · {issue.columnName} ({issue.column}) ·{" "}
                {issue.targetType}
                {" — "}
                {reasons[issue.kind] ?? issue.kind}
                <code>
                  {JSON.stringify(issue.sourceValue)}
                  {issue.isTruncated && "…"}
                </code>
                {onInspect && (
                  <Button
                    variant="subtle"
                    onClick={() =>
                      onInspect(
                        "Record " +
                          issue.recordNumber +
                          " · " +
                          issue.columnName,
                        issue.sourceValue,
                      )
                    }
                  >
                    Inspect value
                  </Button>
                )}
              </li>
            ))}
          </ul>
          {values.issueCount > values.issues.length && (
            <p>Showing the first {values.issues.length} issues.</p>
          )}
        </details>
      )}
      {issues.length > 0 && (
        <details open>
          <summary>{count} structural issues</summary>
          <ul>
            {issues.map((issue, index) => (
              <li key={index}>
                {issue.recordNumber != null && (
                  <>
                    {issue.isPreparedRecord ? "Prepared record" : "Record"}{" "}
                    {issue.recordNumber} ·{" "}
                  </>
                )}
                {issue.kind.replace(/([a-z])([A-Z])/g, "$1 $2")}
                {issue.rawRecord != null && (
                  <code>
                    {issue.rawRecord}
                    {issue.rawRecordTruncated && "…"}
                  </code>
                )}
              </li>
            ))}
          </ul>
          {(count > issues.length || structure?.issuesTruncated) && (
            <p>Showing the first {issues.length} issues.</p>
          )}
        </details>
      )}
      {!!structure?.repeatedHeaderRecordCount && (
        <p>Repeated headers: {structure.repeatedHeaderRecordCount}</p>
      )}
    </div>
  );
}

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
