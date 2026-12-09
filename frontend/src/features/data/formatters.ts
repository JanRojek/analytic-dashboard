export const number = new Intl.NumberFormat("en", {
  maximumFractionDigits: 2,
});

export const date = (value: string) =>
  new Date(value).toLocaleDateString("en", {
    month: "short",
    day: "numeric",
    year: "numeric",
  });

const dateAndTime = new Intl.DateTimeFormat("en", {
  month: "short",
  day: "numeric",
  year: "numeric",
  hour: "numeric",
  minute: "2-digit",
  timeZoneName: "short",
});

export const dateTime = (value: string) => dateAndTime.format(new Date(value));

export function fileSize(bytes: number | null | undefined) {
  if (bytes == null) return "—";

  const units = ["B", "KiB", "MiB", "GiB", "TiB"];
  let unit = 0;
  let value = bytes;
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024;
    unit++;
  }

  return `${number.format(value)} ${units[unit]}`;
}
