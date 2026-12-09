const MAX_DATASET_NAME_LENGTH = 200;
const surroundingWhitespace = /^\p{White_Space}+|\p{White_Space}+$/gu;

export function normalizeDatasetName(value: string) {
  const name = value.replace(surroundingWhitespace, "");
  if (!name) return { name, error: "Enter a dataset name." };
  if ([...name].length > MAX_DATASET_NAME_LENGTH)
    return { name, error: "Use 200 characters or fewer." };
  if (name.includes("\0"))
    return { name, error: "The dataset name cannot contain a null character." };
  return { name, error: null };
}
