const csvUploadLimitGib = 1;

export const csvUploadSizeLimit = `${csvUploadLimitGib} GiB`;

export function isCsvUploadTooLarge(size: number): boolean {
  return size > csvUploadLimitGib * 1024 ** 3;
}
