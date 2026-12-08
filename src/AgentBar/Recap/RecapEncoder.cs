using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AgentBar.Core.Recap;

namespace AgentBar.Recap;

/// What a moving recap is written as.
public enum RecapFormat { Mp4, Gif }

/// A moving export that did not happen, with a message a person can read in the
/// window's status line ("Not saved: …").
public sealed class RecapEncoderException : Exception
{
    public RecapEncoderException(string message, Exception? inner = null) : base(message, inner) { }
}

/// Any deterministic drawing as an animation file: the card building (`WrapExport`),
/// a replay, Wrapped — every frame comes from the caller's renderer, so what is shared
/// is exactly what was on screen. The port of `WrapExport.writeMP4(to:…)` and
/// `writeGIF(to:…)`.
///
/// - **MP4**: H.264 through Media Foundation's sink writer (`mfplat.dll`,
///   `mfreadwrite.dll`), RGB32 in, 6 Mbit/s High profile out, like the Mac's
///   AVAssetWriter. Windows N editions ship without Media Foundation, and a machine
///   can lack the H.264 encoder: `Mp4Available` says so (probed once by encoding two
///   frames) and `Mp4UnavailableReason` says why, so a caller can offer the GIF.
/// - **GIF**: WIC's `GifBitmapEncoder` for each frame (an adaptive 256-colour palette
///   per frame), stitched into one file with the NETSCAPE2.0 loop extension and a
///   Graphic Control Extension per frame carrying its delay — WPF's encoder writes
///   neither. A frame that comes out the same as the one before is the one before
///   shown for longer, and delays are counted the way `WrapExportPlan.HeldDelay`
///   counts them, so the clip runs its true length.
///
/// **A slow or stopped encoder ends in an error, never a spin** (macOS b09f399,
/// 90fcb6f): CI's tests once hung six hours on a writer that never became ready. Each
/// frame may wait `WrapExportPlan.FrameTimeout` for the encoder to take it, and the
/// finish `WrapExportPlan.FinishLimit(frames)` — a software encoder may still have
/// most of the clip to encode when the last frame is handed over, so the wait grows
/// with it. Either way `RecapEncoderException` says what stopped.
///
/// Threading: `renderFrame` runs on the thread that called `EncodeAsync` (the UI
/// Dispatcher — `RenderTargetBitmap` needs it), between awaits, so the window stays
/// responsive; Media Foundation and WIC run on a worker thread of their own.
/// The file is written beside `path` under a private name and moved onto it only
/// when finished: a cancel or a failure never leaves a half-written file.
public static class RecapEncoder
{
    /// The MP4's average bit rate (AVVideoAverageBitRateKey on the Mac).
    public const int Mp4BitRate = 6_000_000;

    private static readonly Lazy<bool> Probe = new(ProbeMp4, LazyThreadSafetyMode.ExecutionAndPublication);

    /// Whether this Windows can write an H.264 MP4. Probed once, by encoding two small
    /// frames, on first use (may take a moment: call it off the UI thread, or use
    /// `ProbeMp4Async`).
    public static bool Mp4Available => Probe.Value;

    /// Why MP4 is not available (after `Mp4Available` said false), or null.
    public static string? Mp4UnavailableReason { get; private set; }

    /// `Mp4Available`, without blocking the caller.
    public static Task<bool> ProbeMp4Async() => Probe.IsValueCreated ? Task.FromResult(Probe.Value) : Task.Run(() => Probe.Value);

    /// Writes `frameCount` frames at `fps` to `path` as `format`. `renderFrame(n)` draws
    /// frame `n` (time n / fps) at exactly `width` × `height` pixels. `progress` gets
    /// 0…1. `dither` breaks a GIF's fades into a fixed grain (`WrapExportPlan.Dither`);
    /// the MP4 ignores it. Throws `RecapEncoderException` when the encoder fails or
    /// stops answering, `OperationCanceledException` on `ct`.
    public static async Task EncodeAsync(string path, RecapFormat format, int width, int height, int fps, int frameCount,
                                         Func<int, BitmapSource> renderFrame, IProgress<double>? progress,
                                         CancellationToken ct, bool dither = false)
    {
        ArgumentNullException.ThrowIfNull(renderFrame);
        if (width <= 0 || height <= 0 || fps <= 0 || frameCount <= 0)
            throw new RecapEncoderException("nothing to encode");
        if (format == RecapFormat.Mp4)
        {
            // H.264 counts in 2 × 2 blocks of colour.
            if (width % 2 != 0 || height % 2 != 0) throw new RecapEncoderException("a video needs even dimensions");
            if (!await ProbeMp4Async())
                throw new RecapEncoderException(Mp4UnavailableReason ?? "this Windows cannot write MP4");
        }

        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full) ?? ".";
        // Media Foundation picks the container from the extension: the private name keeps it.
        var tmp = Path.Combine(dir, $".agentbar-export-{Guid.NewGuid():N}{(format == RecapFormat.Mp4 ? ".mp4" : ".gif")}");

        var queue = new BlockingCollection<(int Index, byte[] Pixels)>(boundedCapacity: 3);
        var spare = new ConcurrentBag<byte[]>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var abandon = new CancellationTokenSource();

        var worker = new Thread(() =>
        {
            IFrameSink? sink = null;
            var finished = false;
            try
            {
                sink = format == RecapFormat.Mp4
                    ? new Mp4Sink(tmp, width, height, fps)
                    : new GifSink(tmp, width, height, fps, frameCount, dither);
                sink.Begin();
                started.TrySetResult();
                foreach (var (index, pixels) in queue.GetConsumingEnumerable(abandon.Token))
                {
                    if (sink.Write(index, pixels) is { } free) spare.Add(free);
                }
                sink.Finish();
                finished = true;
            }
            catch (Exception e)
            {
                var error = Readable(e);
                started.TrySetException(error);
                done.TrySetException(error);
            }
            finally
            {
                try { sink?.Dispose(); } catch (Exception) { /* a sink that will not close is abandoned */ }
                if (format == RecapFormat.Gif) Dispatcher.CurrentDispatcher.InvokeShutdown();
                // Done only once the file is let go of, so the move onto `path` finds it closed.
                if (finished) done.TrySetResult();
            }
        })
        {
            IsBackground = true, // a wedged encoder must never keep the app from quitting
            Name = "AgentBar recap encoder",
        };
        // WIC's encoders are DispatcherObjects (STA); Media Foundation wants MTA.
        worker.SetApartmentState(format == RecapFormat.Gif ? ApartmentState.STA : ApartmentState.MTA);

        var ok = false;
        try
        {
            worker.Start();
            var frameLimit = TimeSpan.FromSeconds(WrapExportPlan.FrameTimeout);
            if (await Task.WhenAny(started.Task, Task.Delay(frameLimit, ct)) != started.Task)
            {
                ct.ThrowIfCancellationRequested();
                throw new RecapEncoderException($"the encoder did not start in {(int)frameLimit.TotalSeconds} s");
            }
            await started.Task; // its error, if it failed to start

            for (var n = 0; n < frameCount; n++)
            {
                ct.ThrowIfCancellationRequested();
                if (done.Task.IsFaulted) await done.Task;
                var bmp = renderFrame(n);
                if (bmp.PixelWidth != width || bmp.PixelHeight != height)
                    throw new RecapEncoderException($"frame {n} is {bmp.PixelWidth} × {bmp.PixelHeight}, not {width} × {height}");
                var pixels = spare.TryTake(out var b) ? b : new byte[width * height * 4];
                CopyBgra(bmp, pixels, width, height);
                if (!queue.TryAdd((n, pixels)))
                {
                    // The encoder is behind: wait for it off this thread, but not forever.
                    var item = (n, pixels);
                    var taken = await Task.Run(() => queue.TryAdd(item, (int)frameLimit.TotalMilliseconds, ct), ct);
                    if (!taken)
                    {
                        if (done.Task.IsFaulted) await done.Task;
                        throw new RecapEncoderException($"the encoder did not answer in {(int)frameLimit.TotalSeconds} s");
                    }
                }
                progress?.Report((double)(n + 1) / frameCount);
            }
            queue.CompleteAdding();

            var finishLimit = TimeSpan.FromSeconds(WrapExportPlan.FinishLimit(frameCount));
            if (await Task.WhenAny(done.Task, Task.Delay(finishLimit, ct)) != done.Task)
            {
                ct.ThrowIfCancellationRequested();
                throw new RecapEncoderException($"the {(format == RecapFormat.Mp4 ? "video" : "GIF")} did not finish in {(int)finishLimit.TotalSeconds} s");
            }
            await done.Task;
            if (!File.Exists(tmp) || new FileInfo(tmp).Length == 0) throw new RecapEncoderException("nothing was written");
            File.Move(tmp, full, overwrite: true);
            ok = true;
            progress?.Report(1);
        }
        catch (IOException e) when (!ok)
        {
            throw new RecapEncoderException(e.Message, e);
        }
        finally
        {
            if (!ok)
            {
                abandon.Cancel();
                try { queue.CompleteAdding(); } catch (ObjectDisposedException) { }
                // Give a writer that is still answering a moment to let go of the file.
                await Task.Run(() => worker.Join(TimeSpan.FromSeconds(2)));
                try { if (File.Exists(tmp)) File.Delete(tmp); }
                catch (IOException) { /* still held by a wedged encoder; it is a dot-file beside the target */ }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    /// The frame's pixels as top-down BGRA, `width * 4` bytes a row. The renderers draw
    /// opaque paper, so premultiplied and straight alpha are the same bytes.
    private static void CopyBgra(BitmapSource bmp, byte[] into, int width, int height)
    {
        BitmapSource src = bmp.Format == PixelFormats.Bgra32 || bmp.Format == PixelFormats.Pbgra32 || bmp.Format == PixelFormats.Bgr32
            ? bmp
            : new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
        src.CopyPixels(into, width * 4, 0);
    }

    private static RecapEncoderException Readable(Exception e) => e switch
    {
        RecapEncoderException r => r,
        InvalidDataException d => new RecapEncoderException($"the GIF encoder wrote something unexpected: {d.Message}", d),
        DllNotFoundException or EntryPointNotFoundException =>
            new RecapEncoderException("Media Foundation is not installed on this Windows (an N edition needs the Media Feature Pack)", e),
        OperationCanceledException => new RecapEncoderException("cancelled", e),
        _ => new RecapEncoderException(e.Message, e),
    };

    // MARK: - The probe

    private static bool ProbeMp4()
    {
        if (!OperatingSystem.IsWindows())
        {
            Mp4UnavailableReason = "MP4 needs Windows Media Foundation";
            return false;
        }
        var ok = false;
        string? why = null;
        var t = new Thread(() =>
        {
            var tmp = Path.Combine(Path.GetTempPath(), $"agentbar-probe-{Guid.NewGuid():N}.mp4");
            try
            {
                using (var sink = new Mp4Sink(tmp, 128, 128, 30))
                {
                    sink.Begin();
                    var px = new byte[128 * 128 * 4];
                    sink.Write(0, px);
                    sink.Write(1, px);
                    sink.Finish();
                }
                ok = File.Exists(tmp) && new FileInfo(tmp).Length > 0;
                if (!ok) why = "the H.264 encoder wrote nothing";
            }
            catch (Exception e) { why = Readable(e).Message; }
            finally { try { File.Delete(tmp); } catch (Exception) { } }
        })
        { IsBackground = true, Name = "AgentBar MP4 probe" };
        t.SetApartmentState(ApartmentState.MTA);
        t.Start();
        if (!t.Join(TimeSpan.FromSeconds(WrapExportPlan.FrameTimeout)))
        {
            ok = false;
            why = $"the H.264 encoder did not answer in {(int)WrapExportPlan.FrameTimeout} s";
        }
        Mp4UnavailableReason = ok ? null : why ?? "this Windows cannot write MP4";
        return ok;
    }

    // MARK: - Sinks

    private interface IFrameSink : IDisposable
    {
        void Begin();
        /// Takes frame `index`; returns a buffer the producer may reuse, or null.
        byte[]? Write(int index, byte[] bgra);
        void Finish();
    }

    /// H.264 in an MP4 through Media Foundation's sink writer.
    private sealed class Mp4Sink : IFrameSink
    {
        private readonly string path;
        private readonly int width, height, fps;
        private IMFSinkWriter? writer;
        private int stream;
        private bool startedUp;

        public Mp4Sink(string path, int width, int height, int fps)
        {
            this.path = path;
            this.width = width;
            this.height = height;
            this.fps = fps;
        }

        private static long Pack(int hi, int lo) => ((long)hi << 32) | (uint)lo;

        /// Frame `n`'s start in 100-ns units, from the frame number, so the clip never
        /// drifts from rounding a duration (1/30 s is not a whole number of them).
        private long At(int n) => (long)n * 10_000_000L / fps;

        public void Begin()
        {
            Mf.Check(Mf.MFStartup(Mf.Version, 0), "Starting Media Foundation");
            startedUp = true;

            Mf.Check(Mf.MFCreateMediaType(out var output), "Creating the video type");
            try
            {
                Set(output, Mf.MT_MAJOR_TYPE, Mf.MediaTypeVideo);
                Set(output, Mf.MT_SUBTYPE, Mf.FormatH264);
                Mf.Check(output.SetUINT32(Mf.MT_AVG_BITRATE, Mp4BitRate), "Setting the bit rate");
                Mf.Check(output.SetUINT32(Mf.MT_INTERLACE_MODE, Mf.InterlaceProgressive), "Setting progressive");
                Mf.Check(output.SetUINT64(Mf.MT_FRAME_SIZE, Pack(width, height)), "Setting the frame size");
                Mf.Check(output.SetUINT64(Mf.MT_FRAME_RATE, Pack(fps, 1)), "Setting the frame rate");
                Mf.Check(output.SetUINT64(Mf.MT_PIXEL_ASPECT_RATIO, Pack(1, 1)), "Setting square pixels");
                Mf.Check(output.SetUINT32(Mf.MT_MPEG2_PROFILE, Mf.H264ProfileHigh), "Setting the H.264 profile");

                Mf.Check(Mf.MFCreateSinkWriterFromURL(path, IntPtr.Zero, IntPtr.Zero, out var w), "Creating the video file");
                writer = w;
                Mf.Check(writer.AddStream(output, out stream), "Adding the video stream");
            }
            finally { Marshal.ReleaseComObject(output); }

            Mf.Check(Mf.MFCreateMediaType(out var input), "Creating the frame type");
            try
            {
                Set(input, Mf.MT_MAJOR_TYPE, Mf.MediaTypeVideo);
                Set(input, Mf.MT_SUBTYPE, Mf.FormatRGB32);
                Mf.Check(input.SetUINT32(Mf.MT_INTERLACE_MODE, Mf.InterlaceProgressive), "Setting progressive");
                Mf.Check(input.SetUINT64(Mf.MT_FRAME_SIZE, Pack(width, height)), "Setting the frame size");
                Mf.Check(input.SetUINT64(Mf.MT_FRAME_RATE, Pack(fps, 1)), "Setting the frame rate");
                Mf.Check(input.SetUINT64(Mf.MT_PIXEL_ASPECT_RATIO, Pack(1, 1)), "Setting square pixels");
                // A positive stride says top-down rows; left unset, RGB is read bottom-up
                // and the clip comes out upside down.
                Mf.Check(input.SetUINT32(Mf.MT_DEFAULT_STRIDE, width * 4), "Setting the stride");
                // This is where a Windows without an H.264 encoder says so.
                Mf.Check(writer.SetInputMediaType(stream, input, IntPtr.Zero), "Finding an H.264 encoder");
            }
            finally { Marshal.ReleaseComObject(input); }

            Mf.Check(writer.BeginWriting(), "Starting the video");
        }

        private static void Set(IMFMediaType t, Guid key, Guid value) =>
            Mf.Check(t.SetGUID(key, value), "Describing the video");

        public byte[]? Write(int index, byte[] bgra)
        {
            if (writer is null) throw new RecapEncoderException("the video writer did not start");
            var length = width * height * 4;
            Mf.Check(Mf.MFCreateMemoryBuffer(length, out var buffer), "Allocating a frame");
            IMFSample? sample = null;
            try
            {
                Mf.Check(buffer.Lock(out var p, out _, out _), "Locking a frame");
                try { Marshal.Copy(bgra, 0, p, length); }
                finally { buffer.Unlock(); }
                Mf.Check(buffer.SetCurrentLength(length), "Filling a frame");
                Mf.Check(Mf.MFCreateSample(out sample), "Creating a frame");
                Mf.Check(sample.AddBuffer(buffer), "Filling a frame");
                Mf.Check(sample.SetSampleTime(At(index)), "Timing a frame");
                Mf.Check(sample.SetSampleDuration(At(index + 1) - At(index)), "Timing a frame");
                Mf.Check(writer.WriteSample(stream, sample), "The video writer refused a frame");
            }
            finally
            {
                if (sample is not null) Marshal.ReleaseComObject(sample);
                Marshal.ReleaseComObject(buffer);
            }
            return bgra;
        }

        public void Finish()
        {
            if (writer is null) throw new RecapEncoderException("the video writer did not start");
            Mf.Check(writer.DoFinalize(), "Finishing the video");
        }

        public void Dispose()
        {
            if (writer is not null) { Marshal.ReleaseComObject(writer); writer = null; }
            if (startedUp) { Mf.MFShutdown(); startedUp = false; }
        }
    }

    /// A looping GIF, one frame held back to learn how long it stays up, so a long
    /// clip never sits in memory whole.
    private sealed class GifSink : IFrameSink
    {
        private readonly string path;
        private readonly int width, height, fps, count;
        private readonly bool dither;
        private FileStream? file;
        private byte[]? held;
        private int heldFrom;
        private int added;

        public GifSink(string path, int width, int height, int fps, int count, bool dither)
        {
            this.path = path;
            this.width = width;
            this.height = height;
            this.fps = fps;
            this.count = count;
            this.dither = dither;
        }

        public void Begin()
        {
            if (width > ushort.MaxValue || height > ushort.MaxValue) throw new RecapEncoderException("too big for a GIF");
            file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            file.Write(WrapExportPlan.GifHead(width, height));
        }

        public byte[]? Write(int index, byte[] bgra)
        {
            if (dither) WrapExportPlan.Dither(bgra, width, height, width * 4, 4);
            // The same picture again: the one held stays up longer.
            if (held is not null && bgra.AsSpan().SequenceEqual(held)) return bgra;
            Flush(until: index);
            var free = held;
            held = bgra;
            heldFrom = index;
            return free;
        }

        private void Flush(int until)
        {
            if (held is null || file is null) return;
            file.Write(WrapExportPlan.GifFrameControl(WrapExportPlan.HeldDelay(heldFrom, until, fps)));
            file.Write(EncodeFrame(held));
            added++;
        }

        private byte[] EncodeFrame(byte[] bgra)
        {
            var src = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, bgra, width * 4);
            src.Freeze();
            var palette = new BitmapPalette(src, 256);
            var indexed = new FormatConvertedBitmap(src, PixelFormats.Indexed8, palette, 0);
            var enc = new GifBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(indexed));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return WrapExportPlan.GifImageBlock(ms.ToArray());
        }

        public void Finish()
        {
            Flush(until: count);
            if (added == 0 || file is null) throw new RecapEncoderException("the GIF could not be written");
            file.WriteByte(WrapExportPlan.GifTrailer);
            file.Flush(flushToDisk: true);
            file.Dispose();
            file = null;
        }

        public void Dispose()
        {
            file?.Dispose();
            file = null;
        }
    }
}

// MARK: - Media Foundation, declared by hand
//
// The vtables below must match mfobjects.h / mfreadwrite.h slot for slot: .NET's COM
// interop does not inherit interfaces, so each derived interface repeats every
// IMFAttributes method in order. Slots this file never calls are declared with
// placeholder signatures — only their position matters.

internal static class Mf
{
    public const int Version = 0x00020070; // MF_SDK_VERSION << 16 | MF_API_VERSION
    public const int InterlaceProgressive = 2;
    public const int H264ProfileHigh = 100; // eAVEncH264VProfile_High

    public static readonly Guid MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    public static readonly Guid MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    public static readonly Guid MT_AVG_BITRATE = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    public static readonly Guid MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    public static readonly Guid MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    public static readonly Guid MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    public static readonly Guid MT_PIXEL_ASPECT_RATIO = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    public static readonly Guid MT_DEFAULT_STRIDE = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    public static readonly Guid MT_MPEG2_PROFILE = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    public static readonly Guid MediaTypeVideo = new("73646976-0000-0010-8000-00aa00389b71");
    public static readonly Guid FormatH264 = new("34363248-0000-0010-8000-00aa00389b71");
    public static readonly Guid FormatRGB32 = new("00000016-0000-0010-8000-00aa00389b71");

    private const int TopoCodecNotFound = unchecked((int)0xC00D5212); // MF_E_TOPO_CODEC_NOT_FOUND
    private const int InvalidMediaType = unchecked((int)0xC00D36B4);  // MF_E_INVALIDMEDIATYPE

    public static void Check(int hr, string what)
    {
        if (hr >= 0) return;
        var why = hr switch
        {
            TopoCodecNotFound => "this Windows has no H.264 encoder (an N edition needs the Media Feature Pack)",
            InvalidMediaType => $"{what}: the H.264 encoder refused the format",
            _ => $"{what} failed (0x{hr:X8})",
        };
        throw new RecapEncoderException(why);
    }

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFStartup(int version, int flags);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFShutdown();

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateMediaType(out IMFMediaType type);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateMemoryBuffer(int maxLength, out IMFMediaBuffer buffer);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateSample(out IMFSample sample);

    [DllImport("mfreadwrite.dll", ExactSpelling = true)]
    public static extern int MFCreateSinkWriterFromURL([MarshalAs(UnmanagedType.LPWStr)] string url, IntPtr byteStream,
                                                       IntPtr attributes, out IMFSinkWriter writer);
}

[ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFMediaType
{
    // IMFAttributes, 30 slots.
    [PreserveSig] int GetItem(IntPtr a, IntPtr b);
    [PreserveSig] int GetItemType(IntPtr a, IntPtr b);
    [PreserveSig] int CompareItem(IntPtr a, IntPtr b, IntPtr c);
    [PreserveSig] int Compare(IntPtr a, int b, IntPtr c);
    [PreserveSig] int GetUINT32(IntPtr a, IntPtr b);
    [PreserveSig] int GetUINT64(IntPtr a, IntPtr b);
    [PreserveSig] int GetDouble(IntPtr a, IntPtr b);
    [PreserveSig] int GetGUID(IntPtr a, IntPtr b);
    [PreserveSig] int GetStringLength(IntPtr a, IntPtr b);
    [PreserveSig] int GetString(IntPtr a, IntPtr b, int c, IntPtr d);
    [PreserveSig] int GetAllocatedString(IntPtr a, IntPtr b, IntPtr c);
    [PreserveSig] int GetBlobSize(IntPtr a, IntPtr b);
    [PreserveSig] int GetBlob(IntPtr a, IntPtr b, int c, IntPtr d);
    [PreserveSig] int GetAllocatedBlob(IntPtr a, IntPtr b, IntPtr c);
    [PreserveSig] int GetUnknown(IntPtr a, IntPtr b, IntPtr c);
    [PreserveSig] int SetItem(IntPtr a, IntPtr b);
    [PreserveSig] int DeleteItem(IntPtr a);
    [PreserveSig] int DeleteAllItems();
    [PreserveSig] int SetUINT32([In, MarshalAs(UnmanagedType.LPStruct)] Guid key, int value);
    [PreserveSig] int SetUINT64([In, MarshalAs(UnmanagedType.LPStruct)] Guid key, long value);
    [PreserveSig] int SetDouble(IntPtr a, double b);
    [PreserveSig] int SetGUID([In, MarshalAs(UnmanagedType.LPStruct)] Guid key, [In, MarshalAs(UnmanagedType.LPStruct)] Guid value);
    [PreserveSig] int SetString(IntPtr a, IntPtr b);
    [PreserveSig] int SetBlob(IntPtr a, IntPtr b, int c);
    [PreserveSig] int SetUnknown(IntPtr a, IntPtr b);
    [PreserveSig] int LockStore();
    [PreserveSig] int UnlockStore();
    [PreserveSig] int GetCount(IntPtr a);
    [PreserveSig] int GetItemByIndex(int a, IntPtr b, IntPtr c);
    [PreserveSig] int CopyAllItems(IntPtr a);
    // IMFMediaType.
    [PreserveSig] int GetMajorType(IntPtr a);
    [PreserveSig] int IsCompressedFormat(IntPtr a);
    [PreserveSig] int IsEqual(IntPtr a, IntPtr b);
    [PreserveSig] int GetRepresentation(Guid a, IntPtr b);
    [PreserveSig] int FreeRepresentation(Guid a, IntPtr b);
}

[ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFSample
{
    // IMFAttributes, 30 slots.
    [PreserveSig] int GetItem(IntPtr a, IntPtr b);
    [PreserveSig] int GetItemType(IntPtr a, IntPtr b);
    [PreserveSig] int CompareItem(IntPtr a, IntPtr b, IntPtr c);
    [PreserveSig] int Compare(IntPtr a, int b, IntPtr c);
    [PreserveSig] int GetUINT32(IntPtr a, IntPtr b);
    [PreserveSig] int GetUINT64(IntPtr a, IntPtr b);
    [PreserveSig] int GetDouble(IntPtr a, IntPtr b);
    [PreserveSig] int GetGUID(IntPtr a, IntPtr b);
    [PreserveSig] int GetStringLength(IntPtr a, IntPtr b);
    [PreserveSig] int GetString(IntPtr a, IntPtr b, int c, IntPtr d);
    [PreserveSig] int GetAllocatedString(IntPtr a, IntPtr b, IntPtr c);
    [PreserveSig] int GetBlobSize(IntPtr a, IntPtr b);
    [PreserveSig] int GetBlob(IntPtr a, IntPtr b, int c, IntPtr d);
    [PreserveSig] int GetAllocatedBlob(IntPtr a, IntPtr b, IntPtr c);
    [PreserveSig] int GetUnknown(IntPtr a, IntPtr b, IntPtr c);
    [PreserveSig] int SetItem(IntPtr a, IntPtr b);
    [PreserveSig] int DeleteItem(IntPtr a);
    [PreserveSig] int DeleteAllItems();
    [PreserveSig] int SetUINT32(IntPtr a, int b);
    [PreserveSig] int SetUINT64(IntPtr a, long b);
    [PreserveSig] int SetDouble(IntPtr a, double b);
    [PreserveSig] int SetGUID(IntPtr a, IntPtr b);
    [PreserveSig] int SetString(IntPtr a, IntPtr b);
    [PreserveSig] int SetBlob(IntPtr a, IntPtr b, int c);
    [PreserveSig] int SetUnknown(IntPtr a, IntPtr b);
    [PreserveSig] int LockStore();
    [PreserveSig] int UnlockStore();
    [PreserveSig] int GetCount(IntPtr a);
    [PreserveSig] int GetItemByIndex(int a, IntPtr b, IntPtr c);
    [PreserveSig] int CopyAllItems(IntPtr a);
    // IMFSample.
    [PreserveSig] int GetSampleFlags(IntPtr a);
    [PreserveSig] int SetSampleFlags(int a);
    [PreserveSig] int GetSampleTime(IntPtr a);
    [PreserveSig] int SetSampleTime(long time);
    [PreserveSig] int GetSampleDuration(IntPtr a);
    [PreserveSig] int SetSampleDuration(long duration);
    [PreserveSig] int GetBufferCount(IntPtr a);
    [PreserveSig] int GetBufferByIndex(int a, IntPtr b);
    [PreserveSig] int ConvertToContiguousBuffer(IntPtr a);
    [PreserveSig] int AddBuffer(IMFMediaBuffer buffer);
    [PreserveSig] int RemoveBufferByIndex(int a);
    [PreserveSig] int RemoveAllBuffers();
    [PreserveSig] int GetTotalLength(IntPtr a);
    [PreserveSig] int CopyToBuffer(IntPtr a);
}

[ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFMediaBuffer
{
    [PreserveSig] int Lock(out IntPtr buffer, out int maxLength, out int currentLength);
    [PreserveSig] int Unlock();
    [PreserveSig] int GetCurrentLength(out int length);
    [PreserveSig] int SetCurrentLength(int length);
    [PreserveSig] int GetMaxLength(out int length);
}

[ComImport, Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFSinkWriter
{
    [PreserveSig] int AddStream(IMFMediaType targetType, out int streamIndex);
    [PreserveSig] int SetInputMediaType(int streamIndex, IMFMediaType inputType, IntPtr encodingParameters);
    [PreserveSig] int BeginWriting();
    [PreserveSig] int WriteSample(int streamIndex, IMFSample sample);
    [PreserveSig] int SendStreamTick(int streamIndex, long timestamp);
    [PreserveSig] int PlaceMarker(int streamIndex, IntPtr context);
    [PreserveSig] int NotifyEndOfSegment(int streamIndex);
    [PreserveSig] int Flush(int streamIndex);
    /// IMFSinkWriter::Finalize (renamed: `Finalize` is the destructor's name in C#).
    [PreserveSig] int DoFinalize();
    [PreserveSig] int GetServiceForStream(int streamIndex, Guid service, Guid riid, IntPtr ppv);
    [PreserveSig] int GetStatistics(int streamIndex, IntPtr stats);
}
