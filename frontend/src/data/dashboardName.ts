const MAX_DASHBOARD_NAME_LENGTH = 100;
const surroundingWhitespace = /^\p{White_Space}+|\p{White_Space}+$/gu;

export function normalizeDashboardName(value: string) {
  const name = value.replace(surroundingWhitespace, "");
  if (!name) return { name, error: "Enter a dashboard name." };
  if ([...name].length > MAX_DASHBOARD_NAME_LENGTH)
    return { name, error: "Use 100 characters or fewer." };
  if (name.includes("\0"))
    return {
      name,
      error: "The dashboard name cannot contain a null character.",
    };
  return { name, error: null };
}

export function dashboardCopyName(name: string) {
  const suffix = " (copy)";
  return (
    [...name]
      .slice(0, MAX_DASHBOARD_NAME_LENGTH - suffix.length)
      .join("")
      .trimEnd() + suffix
  );
}
