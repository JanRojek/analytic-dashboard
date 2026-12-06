import { useEffect, useState, type ReactNode } from "react";
import {
  ActionIcon,
  Button,
  MantineThemeProvider,
  NumberInput,
  PasswordInput,
  Select,
  Textarea,
  TextInput,
  Tooltip,
} from "@mantine/core";
import { ChevronDown, Eye, EyeOff, Plus, Search, Trash2 } from "lucide-react";

import { controlSizes, controlTheme } from "./controlTheme";
import { IconGallery } from "./IconGallery";

import "./playground.css";

const buttonTones = [
  ["primary", "Primary"],
  ["secondary", "Secondary"],
  ["outline", "Outline"],
  ["subtle", "Subtle"],
  ["destructive", "Destructive"],
] as const;

const iconSize = "var(--pg-icon-size)";
const sectionWidth =
  "calc(var(--pg-control-padding) + var(--pg-icon-size) + var(--pg-space-8))";

const fields = [
  [
    "TextInput",
    (label) => <TextInput aria-label={label} placeholder="Dataset name" />,
  ],
  [
    "Search input",
    (label) => (
      <TextInput
        aria-label={label}
        type="search"
        placeholder="Search datasets"
        leftSection={<Search size={iconSize} strokeWidth={1.75} />}
        leftSectionWidth={sectionWidth}
      />
    ),
  ],
  [
    "NumberInput",
    (label) => <NumberInput aria-label={label} placeholder="24" min={0} />,
  ],
  [
    "Select",
    (label) => (
      <Select
        aria-label={label}
        placeholder="Choose a format"
        data={["CSV", "Excel", "JSON"]}
        rightSection={<ChevronDown size={iconSize} strokeWidth={1.75} />}
        rightSectionPointerEvents="none"
        rightSectionWidth={sectionWidth}
      />
    ),
  ],
  [
    "Textarea",
    (label) => (
      <Textarea
        aria-label={label}
        placeholder="Describe this dataset"
        autosize
        minRows={2}
      />
    ),
  ],
  [
    "PasswordInput",
    (label) => (
      <PasswordInput
        aria-label={label}
        placeholder="Example password"
        autoComplete="off"
        visibilityToggleButtonProps={{
          "aria-label": "Toggle password visibility " + label,
        }}
        visibilityToggleIcon={({ reveal }) => {
          const Symbol = reveal ? EyeOff : Eye;
          return <Symbol size={iconSize} strokeWidth={1.75} />;
        }}
      />
    ),
  ],
] satisfies [string, (label: string) => ReactNode][];

function ExampleMatrix({
  label,
  children,
}: {
  label: string;
  children: ReactNode;
}) {
  return (
    <div className="pg-table-scroll">
      <table className="pg-table" aria-label={label}>
        <thead>
          <tr>
            <th scope="col">Example</th>
            {controlSizes.map((size) => (
              <th key={size} scope="col">
                {size}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>{children}</tbody>
      </table>
    </div>
  );
}

function Buttons() {
  const [lastAction, setLastAction] = useState("");
  const [loading, setLoading] = useState(false);

  useEffect(() => {
    if (!loading) return;

    const timer = window.setTimeout(() => {
      setLoading(false);
      setLastAction("Local action complete.");
    }, 900);

    return () => window.clearTimeout(timer);
  }, [loading]);

  return (
    <section className="pg-section" aria-labelledby="pg-buttons">
      <h2 id="pg-buttons">Buttons</h2>
      <ExampleMatrix label="Button variants and sizes">
        {buttonTones.map(([tone, label]) => (
          <tr key={tone}>
            <th scope="row">{label}</th>
            {controlSizes.map((size) => (
              <td key={size} data-control-size={size}>
                <Button
                  data-tone={tone}
                  leftSection={<Plus size={iconSize} strokeWidth={1.75} />}
                  onClick={() => setLastAction(label + " · " + size)}
                >
                  {label}
                </Button>
              </td>
            ))}
          </tr>
        ))}
        <tr>
          <th scope="row">Icon buttons</th>
          {controlSizes.map((size) => (
            <td key={size} data-control-size={size}>
              <div className="pg-inline">
                <Tooltip label="Add resource">
                  <ActionIcon
                    className="pg-button pg-icon-button"
                    data-tone="secondary"
                    aria-label={"Add resource · " + size}
                    onClick={() => setLastAction("Add resource · " + size)}
                  >
                    <Plus size={iconSize} strokeWidth={1.75} />
                  </ActionIcon>
                </Tooltip>
                <Tooltip label="Delete resource">
                  <ActionIcon
                    className="pg-button pg-icon-button"
                    data-tone="outline"
                    aria-label={"Delete resource · " + size}
                    onClick={() => setLastAction("Delete resource · " + size)}
                  >
                    <Trash2 size={iconSize} strokeWidth={1.75} />
                  </ActionIcon>
                </Tooltip>
              </div>
            </td>
          ))}
        </tr>
      </ExampleMatrix>

      <h3>Button states</h3>
      <div className="pg-inline">
        <Button data-tone="primary" onClick={() => setLastAction("Default")}>
          Default
        </Button>
        <Button
          data-tone="primary"
          data-preview="hover"
          onClick={() => setLastAction("Hover")}
        >
          Hover
        </Button>
        <Button
          data-tone="primary"
          data-preview="focus"
          onClick={() => setLastAction("Focus")}
        >
          Focus
        </Button>
        <Button data-tone="primary" disabled>
          Disabled
        </Button>
        <Button data-tone="primary" loading aria-label="Loading example">
          Loading
        </Button>
        <Button
          data-tone="secondary"
          loading={loading}
          onClick={() => setLoading(true)}
        >
          Try loading
        </Button>
      </div>
      <p className="pg-action-result muted" role="status">
        {lastAction}
      </p>
    </section>
  );
}

function Inputs() {
  const [invalidName, setInvalidName] = useState("");

  return (
    <section className="pg-section" aria-labelledby="pg-inputs">
      <h2 id="pg-inputs">Inputs</h2>
      <ExampleMatrix label="Input types and sizes">
        {fields.map(([name, render]) => (
          <tr key={name}>
            <th scope="row">{name}</th>
            {controlSizes.map((size) => (
              <td key={size} data-control-size={size}>
                {render(name + " · " + size)}
              </td>
            ))}
          </tr>
        ))}
      </ExampleMatrix>

      <h3>Input states</h3>
      <div className="pg-input-states">
        <TextInput label="Default" placeholder="Dataset name" />
        <TextInput
          label="Hover"
          placeholder="Dataset name"
          className="pg-preview-hover"
        />
        <TextInput
          label="Focus"
          placeholder="Dataset name"
          className="pg-preview-focus"
        />
        <TextInput
          label="Invalid"
          value={invalidName}
          placeholder="Dataset name"
          error={!invalidName.trim() && "Enter a dataset name."}
          onChange={(event) => setInvalidName(event.currentTarget.value)}
        />
        <TextInput label="Disabled" placeholder="Dataset name" disabled />
      </div>
    </section>
  );
}

export default function ComponentPlayground() {
  return (
    <MantineThemeProvider theme={controlTheme}>
      <div className="page-content component-playground">
        <h1>Component Playground</h1>
        <Buttons />
        <Inputs />
        <IconGallery />
      </div>
    </MantineThemeProvider>
  );
}
