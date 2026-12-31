import { Button } from "@mantine/core";

import type { ApiError } from "../../../data/api";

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
