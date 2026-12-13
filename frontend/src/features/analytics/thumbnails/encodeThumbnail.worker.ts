// Only the already composed pixels cross the thread boundary. SVG with
// foreignObject still needs the window's image decoder.
self.onmessage = async ({
  data: { bitmap, quality },
}: MessageEvent<{ bitmap: ImageBitmap; quality: number }>) => {
  try {
    const canvas = new OffscreenCanvas(bitmap.width, bitmap.height);
    const context = canvas.getContext("bitmaprenderer");
    if (!context) throw new Error("Bitmap transfer is unavailable.");
    context.transferFromImageBitmap(bitmap);
    const image = await canvas.convertToBlob({ type: "image/webp", quality });
    self.postMessage(image);
  } catch {
    self.postMessage(null);
  } finally {
    bitmap.close();
  }
};
