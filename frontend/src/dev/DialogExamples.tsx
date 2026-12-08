import { useState } from "react";
import { Button, Checkbox, Select, Textarea, TextInput } from "@mantine/core";
import { Info, Pencil, Settings2, Trash2, TriangleAlert } from "lucide-react";

import { WorkspaceDialog } from "../components/overlays/WorkspaceDialog";

const dialogs = {
  form: {
    trigger: "Form modal",
    title: "Rename dataset",
    icon: Pencil,
    tone: "standard",
    width: 640,
    action: "Save changes",
  },
  information: {
    trigger: "Information dialog",
    title: "About derived datasets",
    icon: Info,
    tone: "information",
    width: 440,
    action: "Got it",
  },
  warning: {
    trigger: "Warning dialog",
    title: "Review missing values",
    icon: TriangleAlert,
    tone: "warning",
    width: 440,
    action: "Continue",
  },
  deletion: {
    trigger: "Delete confirmation",
    title: "Delete dataset?",
    icon: Trash2,
    tone: "destructive",
    width: 440,
    action: "Delete dataset",
  },
  configuration: {
    trigger: "Configuration modal",
    title: "Configure dataset",
    icon: Settings2,
    tone: "standard",
    width: 960,
    action: "Apply settings",
  },
} as const;

type DialogKind = keyof typeof dialogs;

export function DialogExamples() {
  const [kind, setKind] = useState<DialogKind>("form");
  const [opened, setOpened] = useState(false);
  const [datasetName, setDatasetName] = useState("Retail sales");
  const [lastAction, setLastAction] = useState("");
  const dialog = dialogs[kind];

  return (
    <section className="pg-section" aria-labelledby="pg-dialogs">
      <h2 id="pg-dialogs">Modals and dialogs</h2>
      <div className="pg-inline">
        {(Object.keys(dialogs) as DialogKind[]).map((example) => (
          <Button
            key={example}
            variant="outline"
            onClick={() => {
              setKind(example);
              setOpened(true);
            }}
          >
            {dialogs[example].trigger}
          </Button>
        ))}
      </div>
      {lastAction && (
        <p className="muted" role="status">
          {lastAction}
        </p>
      )}

      <WorkspaceDialog
        opened={opened}
        onClose={() => setOpened(false)}
        size={dialog.width}
        title={dialog.title}
        icon={dialog.icon}
        tone={dialog.tone}
      >
        <form
          className="aperture-dialog-form"
          onSubmit={(event) => {
            event.preventDefault();
            setLastAction(`Demo action: ${dialog.action}`);
            setOpened(false);
          }}
        >
          <div className="aperture-dialog-scroll">
            {kind === "form" && (
              <TextInput
                label="Dataset name"
                value={datasetName}
                onChange={(event) => setDatasetName(event.currentTarget.value)}
                required
                data-autofocus
              />
            )}
            {kind === "information" && (
              <p>
                A derived dataset keeps the result of your preparation steps.
                The original source stays available for comparison.
              </p>
            )}
            {kind === "warning" && (
              <p>
                Some rows have missing values. If you continue, calculations
                that use these columns may exclude those rows.
              </p>
            )}
            {kind === "deletion" && (
              <p>
                Charts using <strong>Retail sales</strong> will need a new data
                source. This action cannot be undone.
              </p>
            )}
            {kind === "configuration" && (
              <>
                <fieldset className="pg-dialog-group">
                  <legend>Dataset details</legend>
                  <TextInput
                    label="Display name"
                    defaultValue="Retail sales"
                    required
                    data-autofocus
                  />
                  <Textarea
                    label="Description"
                    defaultValue="Sales totals and order counts by region."
                    minRows={2}
                    autosize
                  />
                  <TextInput
                    label="Owner note"
                    placeholder="Add a note for reviewers"
                  />
                </fieldset>
                <fieldset className="pg-dialog-group">
                  <legend>Display format</legend>
                  <Select
                    label="Number format"
                    data={["Decimal", "Currency", "Percent"]}
                    defaultValue="Decimal"
                  />
                  <Select
                    label="Date format"
                    data={["YYYY-MM-DD", "DD/MM/YYYY", "MM/DD/YYYY"]}
                    defaultValue="YYYY-MM-DD"
                  />
                  <Select
                    label="Default sort"
                    data={["Original order", "Newest first", "Oldest first"]}
                    defaultValue="Original order"
                  />
                </fieldset>
                <fieldset className="pg-dialog-group">
                  <legend>Preview options</legend>
                  <Checkbox label="Show row numbers" defaultChecked />
                  <Checkbox label="Highlight empty values" />
                  <Select
                    label="Rows per page"
                    data={["25", "50", "100"]}
                    defaultValue="25"
                  />
                  <Textarea
                    label="Review notes"
                    placeholder="What should reviewers look for?"
                    minRows={3}
                    autosize
                  />
                </fieldset>
              </>
            )}
          </div>
          <div className="aperture-dialog-footer">
            <Button
              type="button"
              variant="default"
              size="md"
              onClick={() => setOpened(false)}
              data-autofocus={
                kind !== "form" && kind !== "configuration" ? true : undefined
              }
            >
              Cancel
            </Button>
            <Button
              type="submit"
              size="md"
              variant={kind === "deletion" ? "destructive" : "filled"}
            >
              {dialog.action}
            </Button>
          </div>
        </form>
      </WorkspaceDialog>
    </section>
  );
}
