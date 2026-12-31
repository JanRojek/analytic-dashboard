import { CellEditor } from "../components/library/CellEditor";
import { useEffect, useState, type ReactNode } from "react";
import {
  ActionIcon,
  Button,
  NumberInput,
  PasswordInput,
  Select,
  Textarea,
  TextInput,
  Tooltip,
} from "@mantine/core";
import { Eye, EyeOff, Plus, Search, Trash2 } from "lucide-react";

import { AnalyticalTableExamples } from "./AnalyticalTableExamples";
import { ChoiceExamples } from "./ChoiceExamples";
import { ContextHelpExamples } from "./ContextHelpExamples";
import { DialogExamples } from "./DialogExamples";
import { DropdownExamples } from "./DropdownExamples";
import { FeedbackExamples } from "./FeedbackExamples";
import { IconGallery } from "./IconGallery";
import { LibraryExamples } from "./LibraryExamples";
import { OperationExamples } from "./OperationExamples";
import { ResourceStateExamples } from "./ResourceStateExamples";

import { WorkspaceViews, type WorkspaceView } from "../components/library/WorkspaceViews";
import { WorkspaceSidePanel } from "../components/library/WorkspaceSidePanel";
import { WorkspaceTable } from "../components/library/WorkspaceTable";
import { CellValue } from "../components/library/CellValue";

import "./playground.css";
import "./overlays.css";
import "./feedbackExamples.css";

const controlSizes = [
  ["S", "sm"],
  ["M", "md"],
  ["L", "lg"],
] as const;

type ControlSize = (typeof controlSizes)[number][1];

const buttonVariants = [
  ["filled", "Primary"],
  ["light", "Secondary"],
  ["outline", "Outline"],
  ["subtle", "Subtle"],
  ["destructive", "Destructive"],
] as const;

const iconDimensions = {
  width: "var(--aperture-control-icon)",
  height: "var(--aperture-control-icon)",
};

const fields = [
  [
    "TextInput",
    (label, size) => (
      <TextInput aria-label={label} size={size} placeholder="Dataset name" />
    ),
  ],
  [
    "Search input",
    (label, size) => (
      <TextInput
        aria-label={label}
        size={size}
        type="search"
        placeholder="Search datasets"
        leftSection={<Search style={iconDimensions} strokeWidth={1.75} />}
      />
    ),
  ],
  [
    "NumberInput",
    (label, size) => (
      <NumberInput aria-label={label} size={size} placeholder="24" min={0} />
    ),
  ],
  [
    "Select",
    (label, size) => (
      <Select
        aria-label={label}
        size={size}
        placeholder="Choose a format"
        data={["CSV", "Excel", "JSON"]}
      />
    ),
  ],
  [
    "Textarea",
    (label, size) => (
      <Textarea
        aria-label={label}
        size={size}
        placeholder="Describe this dataset"
        autosize
        minRows={2}
      />
    ),
  ],
  [
    "PasswordInput",
    (label, size) => (
      <PasswordInput
        aria-label={label}
        size={size}
        placeholder="Example password"
        autoComplete="off"
        visibilityToggleButtonProps={{
          "aria-label": "Toggle password visibility " + label,
        }}
        visibilityToggleIcon={({ reveal }) => {
          const Symbol = reveal ? EyeOff : Eye;
          return <Symbol style={iconDimensions} strokeWidth={1.75} />;
        }}
      />
    ),
  ],
] satisfies [string, (label: string, size: ControlSize) => ReactNode][];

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
            {controlSizes.map(([label, size]) => (
              <th key={size} scope="col">
                {label}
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
        {buttonVariants.map(([variant, name]) => (
          <tr key={variant}>
            <th scope="row">{name}</th>
            {controlSizes.map(([label, size]) => (
              <td key={size}>
                <Button
                  variant={variant}
                  size={size}
                  leftSection={
                    <Plus style={iconDimensions} strokeWidth={1.75} />
                  }
                  onClick={() => setLastAction(name + " · " + label)}
                >
                  {name}
                </Button>
              </td>
            ))}
          </tr>
        ))}
        <tr>
          <th scope="row">Icon buttons</th>
          {controlSizes.map(([label, size]) => (
            <td key={size}>
              <div className="pg-inline">
                <Tooltip label="Add resource">
                  <ActionIcon
                    size={size}
                    variant="light"
                    aria-label={"Add resource · " + label}
                    onClick={() => setLastAction("Add resource · " + label)}
                  >
                    <Plus style={iconDimensions} strokeWidth={1.75} />
                  </ActionIcon>
                </Tooltip>
                <Tooltip label="Delete resource">
                  <ActionIcon
                    size={size}
                    variant="outline"
                    aria-label={"Delete resource · " + label}
                    onClick={() => setLastAction("Delete resource · " + label)}
                  >
                    <Trash2 style={iconDimensions} strokeWidth={1.75} />
                  </ActionIcon>
                </Tooltip>
              </div>
            </td>
          ))}
        </tr>
      </ExampleMatrix>

      <h3>Button states</h3>
      <div className="pg-inline">
        <Button onClick={() => setLastAction("Default")}>Default</Button>
        <Button data-preview="hover" onClick={() => setLastAction("Hover")}>
          Hover
        </Button>
        <Button data-preview="focus" onClick={() => setLastAction("Focus")}>
          Focus
        </Button>
        <Button disabled>Disabled</Button>
        <Button loading aria-label="Loading example">
          Loading
        </Button>
        <Button
          variant="light"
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
            {controlSizes.map(([label, size]) => (
              <td key={size}>{render(name + " · " + label, size)}</td>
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
          data-preview="hover"
        />
        <TextInput
          label="Focus"
          placeholder="Dataset name"
          data-preview="focus"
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
  const [text, setText] = useState("");
  const [asNull, setAsNull] = useState(false);
  const [view, setView] = useState<WorkspaceView>("Data preview");
  return (
    <div className="page-content component-playground">
      <h1>Component Playground</h1>
      <Buttons />
      <Inputs />
      <DropdownExamples />
      <ChoiceExamples />
      <DialogExamples />
      <ContextHelpExamples />
      <IconGallery />
      <LibraryExamples />
      <section className="pg-section">
        <h2>Data workspace</h2>
        <WorkspaceViews value={view} onChange={setView} />
        {view === "Data preview" ? (
          <WorkspaceTable label="Workspace preview example">
            <thead>
              <tr>
                <th>Row</th>
                <th>Region</th>
              </tr>
            </thead>
            <tbody>
              <tr>
                <th>1</th>
                <td>
                  <CellValue value="Europe" />
                </td>
              </tr>
              <tr>
                <th>2</th>
                <td>
                  <CellValue value={null} />
                </td>
              </tr>
            </tbody>
          </WorkspaceTable>
        ) : view === "Corrections" ? (
          <WorkspaceSidePanel>
            <CellEditor
              replacement={text}
              asNull={asNull}
              onText={setText}
              onNull={setAsNull}
              onClose={() => setView("Data preview")}
            />
          </WorkspaceSidePanel>
        ) : (
          <TextInput label="Column name" defaultValue="Region" />
        )}
      </section>
      <AnalyticalTableExamples />
      <FeedbackExamples />
      <OperationExamples />
      <ResourceStateExamples />
    </div>
  );
}
