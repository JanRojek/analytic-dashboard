let pending: File | null = null;
export function queueImportFile(file: File) {
  pending = file;
}
export function takeImportFile() {
  const file = pending;
  pending = null;
  return file;
}
