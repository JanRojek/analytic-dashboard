import { Loader } from "@mantine/core";

import "./workspaceFeedback.css";

export function OperationStatus({
  title,
  description,
}: {
  title: string;
  description: string;
}) {
  return (
    <div className="aperture-operation">
      <Loader type="oval" size={20} color="forest.7" aria-hidden="true" />
      <div>
        <h3>{title}</h3>
        <p className="muted">{description}</p>
      </div>
    </div>
  );
}
