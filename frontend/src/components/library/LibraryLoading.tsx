import { useEffect, useState } from "react";
import { Loader } from "@mantine/core";

export function LibraryLoading({
  previous,
  resource,
}: {
  previous: boolean;
  resource: string;
}) {
  const [visible, setVisible] = useState(false);

  useEffect(() => {
    const timeout = window.setTimeout(() => setVisible(true), 200);
    return () => window.clearTimeout(timeout);
  }, []);

  if (!visible) return null;

  return (
    <span className="aperture-library-loading" role="status">
      <Loader size={12} type="oval" color="forest.7" aria-hidden="true" />
      {previous
        ? "Showing previous results while updating…"
        : `Updating ${resource}…`}
    </span>
  );
}
