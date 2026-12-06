import {
  Button,
  createTheme,
  Input,
  NumberInput,
  PasswordInput,
  Select,
  Textarea,
  TextInput,
  Tooltip,
} from "@mantine/core";

export const controlSizes = ["S", "M", "L"] as const;

const inputStyles = {
  input: {
    height: "var(--pg-control-height)",
    fontSize: "var(--pg-control-font)",
  },
  label: { fontSize: "var(--pg-control-font)" },
};

const inputClassNames = {
  input: "pg-input",
  section: "pg-input-section",
};

export const controlTheme = createTheme({
  components: {
    Tooltip: Tooltip.extend({
      defaultProps: { events: { hover: true, focus: true, touch: false } },
    }),
    Input: Input.extend({
      vars: () => ({
        wrapper: {
          "--input-height": "var(--pg-control-height)",
          "--input-fz": "var(--pg-control-font)",
          "--input-padding": "var(--pg-control-padding)",
          "--input-radius": "var(--pg-radius)",
        },
      }),
    }),
    Button: Button.extend({
      defaultProps: { size: "md" },
      classNames: { root: "pg-button", loader: "pg-button-loader" },
      vars: () => ({ root: { "--button-height": "var(--pg-control-height)" } }),
      styles: {
        root: {
          height: "var(--pg-control-height)",
          paddingInline: "var(--pg-control-padding)",
          fontSize: "var(--pg-control-font)",
        },
        inner: { gap: "var(--pg-space-8)" },
        section: { margin: 0 },
      },
    }),
    TextInput: TextInput.extend({
      classNames: inputClassNames,
      styles: inputStyles,
    }),
    NumberInput: NumberInput.extend({
      classNames: inputClassNames,
      styles: inputStyles,
    }),
    Select: Select.extend({
      classNames: inputClassNames,
      styles: inputStyles,
    }),
    Textarea: Textarea.extend({
      classNames: inputClassNames,
      styles: {
        ...inputStyles,
        input: { height: "auto", fontSize: "var(--pg-control-font)" },
      },
    }),
    PasswordInput: PasswordInput.extend({
      classNames: inputClassNames,
      styles: {
        ...inputStyles,
        input: { ...inputStyles.input, minHeight: "var(--pg-control-height)" },
        innerInput: { fontSize: "var(--pg-control-font)" },
      },
    }),
  },
});
