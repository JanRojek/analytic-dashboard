import { Checkbox, NumberInput, Select, TextInput } from "@mantine/core";
import type { DelimitedConfiguration } from "../../../data/importSessions";
import { delimiters, encodings } from "../importOptions";
const quotes = [
  { value: '"', label: "Double quote" },
  { value: "'", label: "Single quote" },
  { value: "none", label: "None" },
];

export function ImportConfiguration({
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
