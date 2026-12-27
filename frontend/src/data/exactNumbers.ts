import type { QueryItem } from "./types";

function scaled(value: string, scale: number) {
  const [whole, fraction = ""] = value.split(".");
  return BigInt(whole + fraction.padEnd(scale, "0"));
}

const scaleOf = (value: string) => value.split(".")[1]?.length ?? 0;

export function compareNumbers(left: string, right: string) {
  if (!/^-?\d*\.?\d+$/.test(left) || !/^-?\d*\.?\d+$/.test(right)) {
    return Number(left) - Number(right);
  }
  const scale = Math.max(scaleOf(left), scaleOf(right));
  const difference = scaled(left, scale) - scaled(right, scale);
  return difference < 0n ? -1 : difference > 0n ? 1 : 0;
}

export function sumValues(items: QueryItem[]): QueryItem {
  const value = items.reduce((sum, item) => sum + item.value, 0);
  const values = items.map((item) => item.exactValue);
  if (!values.every((v): v is string => v != null)) {
    return {
      label: null,
      value,
      isApproximate: items.some((item) => item.isApproximate),
    };
  }

  const scale = Math.max(0, ...values.map(scaleOf));
  const total = values.reduce((sum, v) => sum + scaled(v, scale), 0n);
  const digits = (total < 0n ? -total : total)
    .toString()
    .padStart(scale + 1, "0");
  const exactValue =
    (total < 0n ? "-" : "") +
    (scale ? digits.slice(0, -scale) + "." + digits.slice(-scale) : digits);
  return { label: null, value: Number(exactValue), exactValue };
}

export function displayValue(
  item: QueryItem,
  format: (value: number) => string,
) {
  if (item.exactValue != null) return item.exactValue;
  if (!item.isApproximate) return format(item.value);
  const magnitude = Math.abs(item.value);
  return (
    "≈ " +
    (magnitude > 0 && magnitude < 0.01
      ? item.value.toExponential(4)
      : format(item.value))
  );
}
