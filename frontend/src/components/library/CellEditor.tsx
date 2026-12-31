import { Button, Checkbox, TextInput } from "@mantine/core";
export function CellEditor({
  replacement,
  asNull,
  onText,
  onNull,
  onClose,
}: {
  replacement: string;
  asNull: boolean;
  onText: (v: string) => void;
  onNull: (v: boolean) => void;
  onClose: () => void;
}) {
  return (
    <>
      <TextInput
        label="Replacement text"
        description="Leave empty to store empty text."
        disabled={asNull}
        value={replacement}
        onChange={(e) => onText(e.currentTarget.value)}
      />
      <Checkbox
        label="Replace with NULL"
        checked={asNull}
        onChange={(e) => onNull(e.currentTarget.checked)}
      />
      <Button variant="subtle" onClick={onClose}>
        Close editor
      </Button>
    </>
  );
}
