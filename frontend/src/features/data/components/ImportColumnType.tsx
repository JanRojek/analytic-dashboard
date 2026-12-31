import { Group, NumberInput, Select } from "@mantine/core";

import { columnTypes, decimalType } from "../../../data/importSessions";

import { friendlyType } from "../importOptions";
export function ImportColumnType({
  name,
  suggested,
  dateFormat,
  onDateFormatChange,
  value,
  disabled,
  onChange,
}: {
  name: string;
  suggested: string;
  dateFormat: string | null;
  onDateFormatChange: (format: string | null) => void;
  value: string;
  disabled: boolean;
  onChange: (value: string) => void;
}) {
  const parameters = decimalType.exec(value);
  const precision = parameters?.[1] ?? "";
  const scale = parameters?.[2] ?? "";
  const invalidPrecision = Number(precision) < 1 || Number(precision) > 38;
  const invalidScale = scale === "" || Number(scale) > Number(precision);
  return (
    <>
      <Select
        aria-label={`Type for ${name}`}
        data={columnTypes.map((type) => ({
          value: type,
          label: friendlyType(type) + " · " + type,
        }))}
        value={parameters ? "DECIMAL" : value}
        allowDeselect={false}
        disabled={disabled}
        onChange={(type) => {
          if (!type) return;
          onChange(
            type === "DECIMAL"
              ? decimalType.test(suggested)
                ? suggested
                : "DECIMAL(18,2)"
              : type,
          );
        }}
      />
      {(value === "DATE" || value.startsWith("TIMESTAMP")) && (
        <Select
          mt={8}
          label="Date format"
          aria-label={`Date format for ${name}`}
          data={[
            { value: "auto", label: "ISO or dd.MM.yyyy" },
            "yyyy-MM-dd",
            "dd.MM.yyyy",
            "dd/MM/yyyy",
            "MM/dd/yyyy",
          ]}
          value={dateFormat ?? "auto"}
          allowDeselect={false}
          disabled={disabled}
          onChange={(format) =>
            onDateFormatChange(format === "auto" ? null : format)
          }
        />
      )}
      {parameters && (
        <Group gap={8} wrap="nowrap" mt={8} grow>
          <NumberInput
            label="Precision"
            aria-label={`Precision for ${name}`}
            disabled={disabled}
            value={precision}
            min={1}
            max={38}
            allowDecimal={false}
            allowNegative={false}
            clampBehavior="none"
            error={invalidPrecision && "1–38"}
            onChange={(p) => onChange(`DECIMAL(${p},${scale})`)}
          />
          <NumberInput
            label="Scale"
            aria-label={`Scale for ${name}`}
            disabled={disabled}
            value={scale}
            min={0}
            max={Number(precision)}
            allowDecimal={false}
            allowNegative={false}
            clampBehavior="none"
            error={invalidScale && "0 to precision"}
            onChange={(s) => onChange(`DECIMAL(${precision},${s})`)}
          />
        </Group>
      )}
    </>
  );
}
