import { Button } from "@mantine/core";
import { Icon } from "../Icon";

export function ErrorState({
  error,
  title = "Something needs attention",
  description,
  retry,
}: {
  error: unknown;
  title?: string;
  description?: string;
  retry?: () => void;
}) {
  return (
    <div className="error-state" role="alert">
      <Icon name="warning" size={24} />
      <div>
        <strong>{title}</strong>
        <p>
          {description ??
            (error instanceof Error
              ? error.message
              : "Unable to load this workspace. Please try again.")}
        </p>
      </div>
      {retry && (
        <Button variant="default" onClick={retry}>
          Try again
        </Button>
      )}
    </div>
  );
}
