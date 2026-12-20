import assert from "node:assert/strict";
import test from "node:test";

import {
  csvUploadSizeLimit,
  isCsvUploadTooLarge,
} from "../src/features/data/csvUploadLimit.ts";

test("the CSV form allows files through the API limit of 1 GiB", () => {
  const limit = 1024 ** 3;

  assert.equal(csvUploadSizeLimit, "1 GiB");
  assert.equal(isCsvUploadTooLarge(limit - 1), false);
  assert.equal(isCsvUploadTooLarge(limit), false);
  assert.equal(isCsvUploadTooLarge(limit + 1), true);
});
