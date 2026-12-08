import { useId, useState } from "react";
import { Button, Checkbox, Input, NumberInput, Popover } from "@mantine/core";
import { CircleHelp, Copy, Filter, Info } from "lucide-react";

import { HelpPopover } from "../components/overlays/HelpPopover";
import { HelpTooltip } from "../components/overlays/HelpTooltip";

export function ContextHelpExamples() {
  const rowLimitId = useId();
  const [copied, setCopied] = useState(false);
  const [filterResult, setFilterResult] = useState("");
  const [infoOpen, setInfoOpen] = useState(false);
  const [filtersOpen, setFiltersOpen] = useState(false);
  const [readyOnly, setReadyOnly] = useState(true);
  const [numericOnly, setNumericOnly] = useState(false);

  return (
    <>
      <section className="pg-section" aria-labelledby="pg-tooltips">
        <h2 id="pg-tooltips">Tooltips</h2>
        <div className="pg-help-examples">
          <div className="pg-inline">
            <HelpTooltip
              label="Copy link"
              description="Copy dataset link"
              icon={Copy}
              onClick={() => setCopied(true)}
            />
            <span>Icon button</span>
          </div>
          <div className="pg-inline">
            <HelpTooltip
              label="About aggregation"
              description="Aggregation combines several values into one result. For example, Sum adds each sale to give you total revenue."
              icon={CircleHelp}
            />
            <span>Aggregation</span>
          </div>
          <div>
            <div className="pg-tooltip-field-label">
              <Input.Label htmlFor={rowLimitId}>Row limit</Input.Label>
              <HelpTooltip
                label="About row limit"
                description="This limits how many rows the preview shows. All rows remain in the dataset."
                icon={Info}
              />
            </div>
            <NumberInput id={rowLimitId} defaultValue={100} min={1} />
          </div>
        </div>
        {copied && (
          <p className="muted" role="status">
            Demo action: Copy dataset link
          </p>
        )}
      </section>

      <section className="pg-section" aria-labelledby="pg-popovers">
        <h2 id="pg-popovers">Popovers</h2>
        <div className="pg-inline">
          <HelpPopover opened={infoOpen} onChange={setInfoOpen}>
            <Popover.Target>
              <Button
                variant="outline"
                onClick={() => setInfoOpen(!infoOpen)}
                onKeyDown={(event) => {
                  if (event.key === "Escape" && infoOpen) setInfoOpen(false);
                }}
                leftSection={
                  <Info size={18} strokeWidth={1.75} aria-hidden="true" />
                }
              >
                About measures
              </Button>
            </Popover.Target>
            <Popover.Dropdown>
              <strong>Measures</strong>
              <p>
                A measure is a numeric column used to calculate results such as
                totals or averages.
              </p>
            </Popover.Dropdown>
          </HelpPopover>

          <HelpPopover opened={filtersOpen} onChange={setFiltersOpen} trapFocus>
            <Popover.Target>
              <Button
                variant="outline"
                onClick={() => setFiltersOpen(!filtersOpen)}
                leftSection={
                  <Filter size={18} strokeWidth={1.75} aria-hidden="true" />
                }
              >
                Dataset filters
              </Button>
            </Popover.Target>
            <Popover.Dropdown>
              <form
                className="pg-popover-filters"
                onSubmit={(event) => {
                  event.preventDefault();
                  const applied = [
                    readyOnly && "Ready datasets only",
                    numericOnly && "Has numeric columns",
                  ].filter(Boolean);
                  setFilterResult(
                    applied.length
                      ? `Filters applied: ${applied.join(", ")}`
                      : "Filters cleared",
                  );
                  setFiltersOpen(false);
                }}
              >
                <Checkbox
                  label="Ready datasets only"
                  checked={readyOnly}
                  onChange={(event) =>
                    setReadyOnly(event.currentTarget.checked)
                  }
                  data-autofocus
                />
                <Checkbox
                  label="Has numeric columns"
                  checked={numericOnly}
                  onChange={(event) =>
                    setNumericOnly(event.currentTarget.checked)
                  }
                />
                <Button type="submit" size="sm">
                  Apply filters
                </Button>
              </form>
            </Popover.Dropdown>
          </HelpPopover>
        </div>
        {filterResult && (
          <p className="muted" role="status">
            {filterResult}
          </p>
        )}
      </section>
    </>
  );
}
