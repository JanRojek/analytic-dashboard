import { Progress } from "@mantine/core";

import "./workspaceFeedback.css";

export function OperationProgress({
  label,
  percent,
}: {
  label: string;
  percent: number;
}) {
  return (
    <Progress
      aria-label={label}
      value={percent}
      color="forest.7"
      size={6}
      radius="xl"
      className="aperture-upload-track"
    />
  );
}
