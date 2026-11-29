// -----------------------------------------------------------------------------
// File: Rendering/GifWriter.cs
// Purpose: Minimal animated GIF writer.
//
// Encodes render frames with one shared median-cut palette, GIF LZW image
// data, per-frame delays, and a loop-forever extension.
// -----------------------------------------------------------------------------

namespace LightingShowcase.Rendering;

/// <summary>Minimal animated GIF writer for render frames.</summary>
public static class GifWriter
{
    /// <summary>Encodes render frames into animated GIF bytes with the given frame delay.</summary>
    public static byte[] Encode(IReadOnlyList<RenderImage> frames, int delayCentiseconds)
    {
        if (frames == null || frames.Count == 0)
            throw new ArgumentException("At least one frame is required.", nameof(frames));
        int width = frames[0].Width;
        int height = frames[0].Height;
        if (width <= 0 || height <= 0 || width > 65535 || height > 65535)
            throw new ArgumentOutOfRangeException(nameof(frames), "GIF dimensions must be between 1 and 65535.");
        if (frames.Any(frame => frame.Width != width || frame.Height != height))
            throw new ArgumentException("All GIF frames must share the same dimensions.", nameof(frames));

        int pixelsPerFrame = checked(width * height);
        byte[] red = new byte[checked(pixelsPerFrame * frames.Count)];
        byte[] green = new byte[red.Length];
        byte[] blue = new byte[red.Length];
        for (int i = 0; i < frames.Count; i++)
        {
            uint[] packed = frames[i].PackedRgba32;
            for (int p = 0; p < pixelsPerFrame; p++)
            {
                red[i * pixelsPerFrame + p] = (byte)(packed[p] & 0xFF);
                green[i * pixelsPerFrame + p] = (byte)((packed[p] >> 8) & 0xFF);
                blue[i * pixelsPerFrame + p] = (byte)((packed[p] >> 16) & 0xFF);
            }
        }

        (byte[] palette, byte[] indices) = MedianCutQuantizer.Quantize(red, green, blue);

        using MemoryStream output = new();
        WriteHeader(output, width, height, palette);

        int delay = Math.Clamp(delayCentiseconds, 0, 65535);
        for (int i = 0; i < frames.Count; i++)
        {
            byte[] frameIndices = new byte[pixelsPerFrame];
            Array.Copy(indices, i * pixelsPerFrame, frameIndices, 0, pixelsPerFrame);
            WriteFrame(output, width, height, delay, frameIndices);
        }

        output.WriteByte(0x3B);
        return output.ToArray();
    }

    /// <summary>Writes render frames to an animated GIF file at the given path.</summary>
    public static void Write(string path, IReadOnlyList<RenderImage> frames, int delayCentiseconds)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("An output path is required.", nameof(path));

        string fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath) ?? Environment.CurrentDirectory);
        File.WriteAllBytes(fullPath, Encode(frames, delayCentiseconds));
    }

    /// <summary>Writes an animated GIF with a local palette per frame and bounded frame memory.</summary>
    public static void WriteTimeline(
        string path, int width, int height, int fps, IEnumerable<RenderImage> frames, CancellationToken cancellationToken)
    {
        if (width is < 1 or > 65535 || height is < 1 or > 65535)
            throw new ArgumentException("GIF dimensions must be between 1 and 65535.");
        if (fps is < 1 or > 50)
            throw new ArgumentOutOfRangeException(nameof(fps));
        ArgumentNullException.ThrowIfNull(frames);
        int count = checked(width * height);
        string temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (FileStream output = File.Create(temporaryPath))
            {
                WriteHeader(output, width, height);
                byte[] red = new byte[count], green = new byte[count], blue = new byte[count];
                int frameNumber = 0;
                int previousTime = 0;
                foreach (RenderImage frame in frames)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (frame.Width != width || frame.Height != height)
                        throw new ArgumentException("GIF frames must match the output dimensions.", nameof(frames));
                    for (int p = 0; p < count; p++)
                    {
                        uint pixel = frame.PackedRgba32[p];
                        red[p] = (byte)pixel;
                        green[p] = (byte)(pixel >> 8);
                        blue[p] = (byte)(pixel >> 16);
                    }
                    (byte[] palette, byte[] indices) = MedianCutQuantizer.Quantize(red, green, blue);
                    int time = (int)Math.Round(100.0 * ++frameNumber / fps);
                    WriteFrame(output, width, height, time - previousTime, indices, palette);
                    previousTime = time;
                }
                if (frameNumber == 0)
                    throw new ArgumentException("At least one frame is required.", nameof(frames));
                output.WriteByte(0x3B);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private static void WriteHeader(Stream output, int width, int height, byte[]? palette = null)
    {
        output.Write("GIF89a"u8);
        WriteU16(output, (ushort)width);
        WriteU16(output, (ushort)height);
        output.WriteByte(palette == null ? (byte)0x70 : (byte)0xF7);
        output.Write([0x00, 0x00]);
        if (palette != null)
            output.Write(palette);
        output.Write([0x21, 0xFF, 0x0B]);
        output.Write("NETSCAPE2.0"u8);
        output.Write([0x03, 0x01, 0x00, 0x00, 0x00]);
    }

    private static void WriteFrame(Stream output, int width, int height, int delay, byte[] indices, byte[]? palette = null)
    {
        output.Write([0x21, 0xF9, 0x04, 0x04]);
        WriteU16(output, (ushort)delay);
        output.Write([0x00, 0x00, 0x2C]);
        WriteU16(output, 0);
        WriteU16(output, 0);
        WriteU16(output, (ushort)width);
        WriteU16(output, (ushort)height);
        output.WriteByte(palette == null ? (byte)0x00 : (byte)0x87);
        if (palette != null)
            output.Write(palette);

        byte[] compressed = GifLzwCompressor.Compress(indices, minimumCodeSize: 8);
        output.WriteByte(8);
        for (int offset = 0; offset < compressed.Length; offset += 255)
        {
            int block = Math.Min(255, compressed.Length - offset);
            output.WriteByte((byte)block);
            output.Write(compressed, offset, block);
        }
        output.WriteByte(0x00);
    }

    private static void WriteU16(Stream output, ushort value)
    {
        output.WriteByte((byte)(value & 0xFF));
        output.WriteByte((byte)(value >> 8));
    }
}
