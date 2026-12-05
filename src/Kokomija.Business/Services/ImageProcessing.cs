using SkiaSharp;

namespace Kokomija.Services
{
    /// <summary>
    /// Resizing and encoding for uploaded images: the JPEG every upload is stored as, and the WebP sizes pages choose from
    /// (PhotoSizes).
    /// Built on SkiaSharp (MIT). It replaced SixLabors.ImageSharp, whose patched 4.x releases need a
    /// Six Labors licence file for every Release build.
    /// </summary>
    public static class ImageProcessing
    {
        // A small file can claim huge dimensions, and decoding takes 4 bytes per pixel. 50 MP covers phone photos and
        // fits in a 32-bit application pool.
        private const long MaxPixels = 50_000_000;

        public static bool TooManyPixels(int width, int height) => (long)width * height > MaxPixels;

        /// <summary>Pixel size of an image as it is displayed (EXIF rotation applied).</summary>
        public static (int Width, int Height) GetSize(string path)
        {
            using var stream = File.OpenRead(path);
            using var codec = SKCodec.Create(stream)
                ?? throw new InvalidDataException($"Not a supported image: {Path.GetFileName(path)}");
            var (w, h) = (codec.Info.Width, codec.Info.Height);
            return SwapsAxes(codec.EncodedOrigin) ? (h, w) : (w, h);
        }

        /// <summary>
        /// Scales the image to fit inside <paramref name="maxWidth"/> × <paramref name="maxHeight"/>,
        /// keeping its aspect ratio, and writes it as JPEG. Smaller images are enlarged only when
        /// <paramref name="upscale"/> is true. EXIF rotation is applied to the pixels (the JPEG is written
        /// without EXIF, so phone photos would otherwise show sideways), and transparency is flattened
        /// onto white.
        /// </summary>
        public static void ResizeToJpeg(Stream input, string destinationPath, int maxWidth, int maxHeight,
            int quality, bool upscale)
        {
            using var source = DecodeUpright(input);

            var scale = Math.Min((double)maxWidth / source.Width, (double)maxHeight / source.Height);
            if (!upscale)
            {
                scale = Math.Min(scale, 1d);
            }
            var width = Math.Max(1, (int)Math.Round(source.Width * scale));
            var height = Math.Max(1, (int)Math.Round(source.Height * scale));

            using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul))
                ?? throw new InvalidOperationException("Could not allocate the image surface.");
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.White);
            using (var image = SKImage.FromBitmap(source))
            {
                canvas.DrawImage(image, new SKRect(0, 0, width, height), new SKSamplingOptions(SKCubicResampler.Mitchell));
            }
            canvas.Flush();

            using var snapshot = surface.Snapshot();
            using var data = snapshot.Encode(SKEncodedImageFormat.Jpeg, quality)
                ?? throw new InvalidOperationException("JPEG encoding failed.");
            using var output = File.Create(destinationPath);
            data.SaveTo(output);
        }

        public static void ResizeToJpeg(string sourcePath, string destinationPath, int maxWidth, int maxHeight,
            int quality, bool upscale)
        {
            using var input = File.OpenRead(sourcePath);
            ResizeToJpeg(input, destinationPath, maxWidth, maxHeight, quality, upscale);
        }

        /// <summary>
        /// Writes the picture as WebP at each width given (the height follows its shape), decoding it once. The sizes are made
        /// from the largest down, each from the one before and never more than halving in one step, so small ones stay sharp.
        /// A picture with transparency keeps it. Each file is written under a temporary name and then moved into place, so a
        /// visitor never receives half a file.
        /// </summary>
        public static void WriteWebpWidths(string sourcePath, IEnumerable<(int Width, string Path)> targets, int quality)
        {
            using var input = File.OpenRead(sourcePath);
            using var bitmap = DecodeUpright(input);
            var opaque = bitmap.AlphaType == SKAlphaType.Opaque;
            var (originalWidth, originalHeight) = (bitmap.Width, bitmap.Height);
            int HeightAt(int width) => Math.Max(1, (int)Math.Round(originalHeight * (double)width / originalWidth));

            var current = SKImage.FromBitmap(bitmap);
            try
            {
                foreach (var (width, path) in targets.OrderByDescending(t => t.Width))
                {
                    while (current.Width > width * 2)
                    {
                        var half = current.Width / 2;
                        Swap(ref current, Scale(current, half, HeightAt(half), opaque, new SKSamplingOptions(SKFilterMode.Linear)));
                    }
                    Swap(ref current, Scale(current, width, HeightAt(width), opaque, new SKSamplingOptions(SKCubicResampler.Mitchell)));

                    using var data = current.Encode(SKEncodedImageFormat.Webp, quality)
                        ?? throw new InvalidOperationException("WebP encoding failed.");
                    var partial = path + ".part";
                    using (var output = File.Create(partial))
                    {
                        data.SaveTo(output);
                    }
                    File.Move(partial, path, overwrite: true);
                }
            }
            finally
            {
                current.Dispose();
            }
        }

        private static void Swap(ref SKImage current, SKImage next)
        {
            current.Dispose();
            current = next;
        }

        private static SKImage Scale(SKImage source, int width, int height, bool opaque, SKSamplingOptions sampling)
        {
            using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul))
                ?? throw new InvalidOperationException("Could not allocate the image surface.");
            surface.Canvas.Clear(opaque ? SKColors.White : SKColors.Transparent);
            surface.Canvas.DrawImage(source, new SKRect(0, 0, width, height), sampling);
            surface.Canvas.Flush();
            return surface.Snapshot();
        }

        private static SKBitmap DecodeUpright(Stream input)
        {
            // SKCodec needs to seek; uploads (IFormFile streams) don't always allow it.
            using var buffer = new MemoryStream();
            input.CopyTo(buffer);
            buffer.Position = 0;

            using var codec = SKCodec.Create(buffer)
                ?? throw new InvalidDataException("Not a supported image format.");
            if (TooManyPixels(codec.Info.Width, codec.Info.Height))
                throw new InvalidDataException("The image has too many pixels.");

            var decoded = SKBitmap.Decode(codec)
                ?? throw new InvalidDataException("The image could not be decoded.");

            var origin = codec.EncodedOrigin;
            if (origin is SKEncodedOrigin.TopLeft or SKEncodedOrigin.Default)
            {
                return decoded;
            }

            using (decoded)
            {
                var (w, h) = SwapsAxes(origin) ? (decoded.Height, decoded.Width) : (decoded.Width, decoded.Height);
                var upright = new SKBitmap(new SKImageInfo(w, h, decoded.ColorType, decoded.AlphaType));
                using var canvas = new SKCanvas(upright);
                switch (origin)
                {
                    case SKEncodedOrigin.TopRight:      // mirrored horizontally
                        canvas.Translate(w, 0); canvas.Scale(-1, 1); break;
                    case SKEncodedOrigin.BottomRight:   // rotated 180°
                        canvas.Translate(w, h); canvas.RotateDegrees(180); break;
                    case SKEncodedOrigin.BottomLeft:    // mirrored vertically
                        canvas.Translate(0, h); canvas.Scale(1, -1); break;
                    case SKEncodedOrigin.LeftTop:       // transposed
                        canvas.RotateDegrees(90); canvas.Scale(1, -1); break;
                    case SKEncodedOrigin.RightTop:      // rotated 90° clockwise
                        canvas.Translate(w, 0); canvas.RotateDegrees(90); break;
                    case SKEncodedOrigin.RightBottom:   // transversed
                        canvas.Translate(w, h); canvas.RotateDegrees(270); canvas.Scale(1, -1); break;
                    case SKEncodedOrigin.LeftBottom:    // rotated 90° counter-clockwise
                        canvas.Translate(0, h); canvas.RotateDegrees(270); break;
                }
                // Rotations and mirrors land on whole pixels: copy them 1:1
                using var image = SKImage.FromBitmap(decoded);
                canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
                return upright;
            }
        }

        private static bool SwapsAxes(SKEncodedOrigin origin) =>
            origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
                   or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
    }
}
