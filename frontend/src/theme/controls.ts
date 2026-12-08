import { createElement } from "react";
import { createTheme } from "@mantine/core";
import type {
  ActionIcon,
  Button,
  Checkbox,
  Input,
  Menu,
  NumberInput,
  PasswordInput,
  Radio,
  Select,
  Switch,
  Textarea,
  TextInput,
  Tooltip,
} from "@mantine/core";

import { SelectChevron } from "./SelectChevron";

export const controlSizes = {
  sm: {
    height: "var(--aperture-control-height-sm)",
    font: "13px",
    icon: 16,
    padding: "var(--aperture-space-12)",
  },
  md: {
    height: "var(--aperture-control-height-md)",
    font: "14px",
    icon: 18,
    padding: "var(--aperture-space-16)",
  },
  lg: {
    height: "var(--aperture-control-height-lg)",
    font: "15px",
    icon: 20,
    padding: "18px",
  },
};

function controlSize(size: string | number | undefined) {
  switch (size) {
    case "sm":
    case "md":
    case "lg":
      return controlSizes[size];
    case undefined:
      return controlSizes.md;
    default:
      return undefined;
  }
}

const primary = {
  background: "var(--accent)",
  hover: "var(--mantine-color-forest-8)",
  text: "var(--surface)",
  border: "transparent",
};

const buttonColors: Record<string, typeof primary> = {
  filled: primary,
  light: {
    background: "#d1dece",
    hover: "#c5d4c1",
    text: "var(--mantine-color-forest-9)",
    border: "transparent",
  },
  outline: {
    background: "var(--surface)",
    hover: "var(--paper)",
    text: "var(--ink)",
    border: "var(--mantine-color-ink-4)",
  },
  subtle: {
    background: "transparent",
    hover: "var(--soft-green)",
    text: "var(--muted)",
    border: "transparent",
  },
  destructive: {
    background: "var(--mantine-color-red-9)",
    hover: "color-mix(in srgb, var(--mantine-color-red-9) 88%, black)",
    text: "var(--surface)",
    border: "transparent",
  },
};

function getButtonColors(variant = "filled", color?: string) {
  if (color === "red" && variant === "filled") return buttonColors.destructive;
  if (
    color &&
    color !== "forest" &&
    !(variant === "subtle" && color === "gray")
  )
    return undefined;
  return buttonColors[variant === "default" ? "outline" : variant];
}

const legacyButtonStyles = {
  root: { fontWeight: 550, height: 38 },
  inner: { gap: 7 },
};

const legacyLabel = { fontWeight: 550, marginBottom: 6, fontSize: 13 };
const legacyTextInput = {
  label: legacyLabel,
  input: { height: 40, fontSize: 13 },
};
const legacySelect = {
  label: legacyLabel,
  input: { height: 38, fontSize: 13 },
};
const legacyTextarea = { label: legacyLabel, input: { fontSize: 13 } };
const legacyPasswordInput = {
  label: legacyLabel,
  input: { minHeight: 40 },
  innerInput: { fontSize: 13 },
};

export const legacyControls = {
  Button: {
    defaultProps: { size: "sm" },
    styles: legacyButtonStyles,
  } satisfies Parameters<typeof Button.extend>[0],
  TextInput: { styles: legacyTextInput } satisfies Parameters<
    typeof TextInput.extend
  >[0],
  Select: { styles: legacySelect } satisfies Parameters<
    typeof Select.extend
  >[0],
  Textarea: { styles: legacyTextarea } satisfies Parameters<
    typeof Textarea.extend
  >[0],
  PasswordInput: { styles: legacyPasswordInput } satisfies Parameters<
    typeof PasswordInput.extend
  >[0],
};

const defaultProps = { size: "md" } as const;

const selectChevronProps = {
  rightSection: createElement(SelectChevron),
  rightSectionPointerEvents: "none",
  rightSectionWidth:
    "var(--aperture-control-section-width, calc(var(--input-height) - 2px))",
} as const;

const popupProps = {
  offset: 4,
  radius: "var(--aperture-control-radius)",
  shadow: "sm",
} as const;

const choiceClassNames = {
  body: "aperture-choice-body",
  label: "aperture-choice-label",
};

export const workspaceControlsTheme = createTheme({
  components: {
    Button: {
      defaultProps,
      classNames: { root: "aperture-button" },
      vars: (_, { size, variant, color }) => {
        const control = controlSize(size);
        const colors = getButtonColors(variant, color);
        return {
          root: {
            "--button-height": control?.height,
            "--button-fz": control?.font,
            "--button-bg": colors?.background,
            "--button-hover": colors?.hover,
            "--button-color": colors?.text,
            "--button-hover-color": colors?.text,
            "--button-bd": colors && `1px solid ${colors.border}`,
            "--aperture-control-icon": control && `${control.icon}px`,
          },
        };
      },
      styles: (_, { size }) => {
        const control = controlSize(size);
        if (!control) return legacyButtonStyles;

        return {
          root: { fontWeight: 550, paddingInline: control.padding },
          inner: { gap: "var(--aperture-space-8)" },
          section: { margin: 0 },
        };
      },
    } satisfies Parameters<typeof Button.extend>[0],
    ActionIcon: {
      defaultProps,
      classNames: { root: "aperture-button" },
      vars: (_, { size, variant, color }) => {
        const colors = getButtonColors(variant, color);
        const control = controlSize(size);
        return {
          root: {
            "--ai-size": control?.height,
            "--ai-bg": colors?.background,
            "--ai-hover": colors?.hover,
            "--ai-color": colors?.text,
            "--ai-hover-color": colors?.text,
            "--ai-bd": colors && `1px solid ${colors.border}`,
            "--aperture-control-icon": control && `${control.icon}px`,
          },
        };
      },
    } satisfies Parameters<typeof ActionIcon.extend>[0],
    Input: {
      classNames: (_, { size }) =>
        controlSize(size)
          ? { input: "aperture-input", section: "aperture-input-section" }
          : {},
      vars: (_, { size, leftSectionWidth }) => {
        const control = controlSize(size);
        const sectionWidth = control
          ? `calc(${control.padding} + ${control.icon}px + var(--aperture-space-8))`
          : undefined;
        return {
          wrapper: {
            "--input-height": control?.height,
            "--input-fz": control?.font,
            "--input-padding": control?.padding,
            "--input-left-section-width":
              leftSectionWidth === undefined ? sectionWidth : undefined,
            "--aperture-control-section-width": sectionWidth,
            "--aperture-control-icon": control && `${control.icon}px`,
          },
        };
      },
    } satisfies Parameters<typeof Input.extend>[0],
    TextInput: {
      defaultProps,
      styles: (_, { size }) => {
        const control = controlSize(size);
        return control
          ? { label: { ...legacyLabel, fontSize: control.font } }
          : legacyTextInput;
      },
    } satisfies Parameters<typeof TextInput.extend>[0],
    NumberInput: {
      defaultProps,
      styles: (_, { size }) => ({
        label: { ...legacyLabel, fontSize: controlSize(size)?.font },
      }),
    } satisfies Parameters<typeof NumberInput.extend>[0],
    Select: {
      defaultProps: {
        ...defaultProps,
        ...selectChevronProps,
        checkIconPosition: "right",
        comboboxProps: {
          ...popupProps,
          dropdownPadding: "var(--aperture-space-4)",
        },
        maxDropdownHeight: "calc(280px - 2 * (var(--aperture-space-4) + 1px))",
        nothingFoundMessage: "No matching options",
        scrollAreaProps: { type: "auto" },
      },
      classNames: {
        dropdown: "aperture-popup",
        option: "aperture-popup-item aperture-select-option",
        groupLabel: "aperture-select-group-label",
        empty: "aperture-select-empty",
      },
      styles: (_, { size }) => {
        const control = controlSize(size);
        return control
          ? { label: { ...legacyLabel, fontSize: control.font } }
          : legacySelect;
      },
    } satisfies Parameters<typeof Select.extend>[0],
    Textarea: {
      defaultProps,
      styles: (_, { size }) => {
        const control = controlSize(size);
        return control
          ? { label: { ...legacyLabel, fontSize: control.font } }
          : legacyTextarea;
      },
    } satisfies Parameters<typeof Textarea.extend>[0],
    PasswordInput: {
      defaultProps,
      styles: (_, { size }) => {
        const control = controlSize(size);
        return control
          ? {
              label: { ...legacyLabel, fontSize: control.font },
              innerInput: { fontSize: control.font },
            }
          : legacyPasswordInput;
      },
    } satisfies Parameters<typeof PasswordInput.extend>[0],
    Menu: {
      defaultProps: popupProps,
      classNames: {
        dropdown: "aperture-popup",
        item: "aperture-popup-item aperture-menu-item",
        itemSection: "aperture-menu-icon",
      },
    } satisfies Parameters<typeof Menu.extend>[0],
    Checkbox: {
      classNames: { ...choiceClassNames, input: "aperture-choice-indicator" },
      vars: () => ({
        root: {
          "--checkbox-size": "18px",
          "--checkbox-radius": "4px",
          "--checkbox-color": "var(--accent)",
        },
      }),
    } satisfies Parameters<typeof Checkbox.extend>[0],
    Radio: {
      classNames: { ...choiceClassNames, radio: "aperture-choice-indicator" },
      vars: () => ({
        root: { "--radio-size": "18px", "--radio-color": "var(--accent)" },
      }),
    } satisfies Parameters<typeof Radio.extend>[0],
    Switch: {
      defaultProps: { withThumbIndicator: false },
      classNames: {
        ...choiceClassNames,
        input: "aperture-switch-input",
        track: "aperture-choice-indicator aperture-switch-track",
      },
      vars: () => ({
        root: {
          "--switch-width": "36px",
          "--switch-height": "20px",
          "--switch-thumb-size": "14px",
          "--switch-track-label-padding": "2px",
          "--switch-color": "var(--accent)",
        },
      }),
    } satisfies Parameters<typeof Switch.extend>[0],
    Tooltip: {
      defaultProps: { events: { hover: true, focus: true, touch: false } },
    } satisfies Parameters<typeof Tooltip.extend>[0],
  },
});
