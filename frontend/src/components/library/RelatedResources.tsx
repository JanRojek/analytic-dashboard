import type { ReactNode } from "react";
import { ChevronRight } from "lucide-react";
import { Link } from "react-router-dom";

import { ResourceName } from "./ResourceName";

export function RelatedResources({
  items,
}: {
  items: {
    id: string;
    href: string;
    name: string;
    icon: ReactNode;
    description?: string;
  }[];
}) {
  return (
    <ul className="aperture-related-list" role="list">
      {items.map(({ id, href, name, icon, description }) => (
        <li key={id}>
          <Link to={href}>
            <span className="aperture-related-icon">{icon}</span>
            <span className="aperture-related-label">
              <ResourceName name={name} />
              {description && <span className="muted">{description}</span>}
            </span>
            <ChevronRight className="muted" size={16} aria-hidden="true" />
          </Link>
        </li>
      ))}
    </ul>
  );
}
