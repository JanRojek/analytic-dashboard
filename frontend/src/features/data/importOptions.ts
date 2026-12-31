export const delimiters = [
  { value: ",", label: "Comma" },
  { value: "\t", label: "Tab" },
  { value: ";", label: "Semicolon" },
  { value: "|", label: "Pipe" },
  { value: " ", label: "Space" },
  { value: "none", label: "No delimiter (single column)" },
  { value: "custom", label: "Custom" },
];

export const encodings = [
  { value: "Utf8", label: "UTF-8" },
  { value: "Windows1250", label: "Windows-1250" },
  { value: "Windows1252", label: "Windows-1252" },
  { value: "Utf16Le", label: "UTF-16 LE" },
  { value: "Utf16Be", label: "UTF-16 BE" },
];

export function friendlyType(type: string) {
  if (type.startsWith("DECIMAL")) return "Exact decimal";
  if (type.includes("INT")) return "Whole number";
  if (type.startsWith("TIMESTAMP")) return "Date and time";
  return (
    (
      {
        VARCHAR: "Text",
        BOOLEAN: "Yes / No",
        DATE: "Date",
        TIME: "Time",
        FLOAT: "Number",
        DOUBLE: "Number",
      } as Record<string, string>
    )[type] ?? type
  );
}
