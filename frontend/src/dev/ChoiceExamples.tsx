import { useState } from "react";
import { Checkbox, Radio, Switch } from "@mantine/core";

export function ChoiceExamples() {
  const [revenue, setRevenue] = useState(true);
  const [region, setRegion] = useState(false);

  return (
    <section className="pg-section" aria-labelledby="pg-choices">
      <h2 id="pg-choices">Selection controls</h2>
      <div className="pg-choice-grid">
        <fieldset className="pg-choice-group">
          <legend>Checkboxes</legend>
          <Checkbox
            label="All columns"
            checked={revenue && region}
            indeterminate={revenue !== region}
            onChange={(event) => {
              const { checked } = event.currentTarget;
              setRevenue(checked);
              setRegion(checked);
            }}
          />
          <Checkbox
            label="Revenue"
            checked={revenue}
            onChange={(event) => setRevenue(event.currentTarget.checked)}
          />
          <Checkbox
            label="Region"
            checked={region}
            onChange={(event) => setRegion(event.currentTarget.checked)}
          />
          <Checkbox label="Archived column" disabled />
        </fieldset>

        <Radio.Group
          className="pg-choice-group"
          classNames={{ label: "pg-choice-heading" }}
          label="Radio buttons"
          defaultValue="csv"
        >
          <Radio value="csv" label="CSV" />
          <Radio value="json" label="JSON" />
          <Radio value="excel" label="Excel (unavailable)" disabled />
        </Radio.Group>

        <fieldset className="pg-choice-group">
          <legend>Switches</legend>
          <Switch label="Show column names" defaultChecked />
          <Switch label="Include empty values" />
          <Switch label="Schedule export" disabled />
        </fieldset>
      </div>
    </section>
  );
}
