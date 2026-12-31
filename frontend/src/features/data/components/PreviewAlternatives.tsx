import { Button } from "@mantine/core";
import { delimiters, encodings } from "../importOptions";
import type { PreviewAlternative } from "../../../data/importSessions";
export function PreviewAlternatives({
  alternatives,
  busy,
  onSelect,
}: {
  alternatives: PreviewAlternative[];
  busy: boolean;
  onSelect: (option: PreviewAlternative) => void;
}) {
  return (
    <>
      {" "}
      {alternatives.map((option, index) => {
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
          : encodings.find((item) => item.value === option.encoding)?.label;
        return (
          <div key={index} className="import-alternative">
            <Button
              variant="outline"
              disabled={busy}
              onClick={() => {
                onSelect(option);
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
    </>
  );
}
