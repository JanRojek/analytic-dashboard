import {
  ChartColumn,
  ChartLine,
  ChartPie,
  CircleCheck,
  CircleX,
  Compass,
  Database,
  FileJson,
  FilePlus,
  FileSpreadsheet,
  FileText,
  Hash,
  Info,
  LayoutDashboard,
  Pencil,
  Trash2,
  TriangleAlert,
  type LucideProps,
} from "lucide-react";
import { useId, type ComponentType } from "react";

import { controlSizes } from "./controlTheme";

type IconExample = readonly [label: string, Symbol: ComponentType<LucideProps>];

const groups: { title: string; icons: readonly IconExample[] }[] = [
  {
    title: "Navigation",
    icons: [
      ["Data", Database],
      ["Dashboards", LayoutDashboard],
      ["Explore", Compass],
    ],
  },
  {
    title: "Resource actions",
    icons: [
      ["Import", FilePlus],
      ["Edit", Pencil],
      ["Delete", Trash2],
    ],
  },
  {
    title: "Charts",
    icons: [
      ["Bar", ChartColumn],
      ["Line", ChartLine],
      ["Pie", ChartPie],
      ["KPI", Hash],
    ],
  },
  {
    title: "Messages",
    icons: [
      ["Information", Info],
      ["Success", CircleCheck],
      ["Warning", TriangleAlert],
      ["Error", CircleX],
    ],
  },
];

const sources: readonly IconExample[] = [
  ["CSV", FileText],
  ["Excel", FileSpreadsheet],
  ["JSON", FileJson],
  ["PostgreSQL", Database],
];

function SourceExamples() {
  const groupName = useId();

  return (
    <section className="pg-section" aria-labelledby="pg-data-sources">
      <h2 id="pg-data-sources">Data sources</h2>
      <fieldset className="pg-source-picker">
        <legend>Source tiles</legend>
        <div className="pg-source-tiles">
          {sources.map(([label, Symbol]) => (
            <label key={label} className="pg-source-tile">
              <input
                className="sr-only"
                type="radio"
                name={groupName}
                value={label}
              />
              <span className="pg-source-icon" data-control-size="L">
                <Symbol
                  size="var(--pg-icon-size)"
                  strokeWidth={1.75}
                  aria-hidden="true"
                />
              </span>
              <span>{label}</span>
            </label>
          ))}
        </div>
      </fieldset>

      <div>
        <h3>Compact list</h3>
        <ul className="pg-source-list">
          {sources.map(([label, Symbol]) => (
            <li key={label}>
              <Symbol
                className="pg-source-icon"
                size="var(--pg-icon-size)"
                strokeWidth={1.75}
                aria-hidden="true"
              />
              <span>{label}</span>
            </li>
          ))}
        </ul>
      </div>
    </section>
  );
}

function IconGrid({ icons }: { icons: readonly IconExample[] }) {
  return (
    <ul className="pg-icon-grid">
      {icons.map(([label, Symbol]) => (
        <li key={label}>
          <div className="pg-icon-row" aria-hidden="true">
            {controlSizes.map((size) => (
              <span key={size} data-control-size={size}>
                <Symbol size="var(--pg-icon-size)" strokeWidth={1.75} />
              </span>
            ))}
          </div>
          <span>{label}</span>
        </li>
      ))}
    </ul>
  );
}

export function IconGallery() {
  return (
    <>
      <section className="pg-section" aria-labelledby="pg-icons">
        <h2 id="pg-icons">Icons</h2>
        <p className="muted">16, 18 and 20 px · 1.75 stroke</p>
        <div className="pg-icon-groups">
          {groups.map(({ title, icons }) => (
            <div key={title}>
              <h3>{title}</h3>
              <IconGrid icons={icons} />
            </div>
          ))}
        </div>
      </section>
      <SourceExamples />
    </>
  );
}
