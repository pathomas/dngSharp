using DngSharp.Dng.Sdk;
using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Errors;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Jxl;
using DngSharp.Dng.Sdk.Metadata.Xmp;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Preview;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;

return Cli.Run(args);

static class Cli
{
    public static int Run(string[] args)
    {
        // Brackets XMP lifecycle around the command (mirrors dng_validate.cpp's
        // dng_xmp_sdk::InitializeSDK / TerminateSDK pattern). The NullXmpSdk
        // is a no-op; hosts wire a real IXmpSdk by replacing this construction.
        using var xmp = new NullXmpSdk();
        xmp.Initialize();

        try
        {
            return RunCore(args);
        }
        catch (DngException ex)
        {
            Console.Error.WriteLine($"error: {ex.ErrorCode}: {ex.Message}");
            // Mirror native dng_validate's exit-code mapping: (code - 100000 + 100).
            int rawCode = (int)ex.ErrorCode;
            if (rawCode is >= 100_000 and < 100_200)
                return rawCode - 100_000 + 100;
            return 1;
        }
        catch (FileNotFoundException ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"unexpected error: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    private static int RunCore(string[] args)
    {
        if (args.Length == 0 || args.Any(a => a is "-h" or "--help"))
        {
            PrintHelp();
            return args.Length == 0 ? 1 : 0;
        }

        var opts = ParseOptions(args);
        if (opts.ProfilePath is { } profilePath)
            opts.ExternalProfile = DcpProfileReader.Read(DngFileStream.OpenRead(profilePath));
        if (opts.Inputs.Count == 0)
        {
            Console.Error.WriteLine("error: no input files");
            return 2;
        }

        foreach (var path in opts.Inputs)
        {
            if (!File.Exists(path))
            {
                Console.Error.WriteLine($"error: file not found: {path}");
                return 2;
            }

            using var stream = DngFileStream.OpenRead(path);
            var container = DngContainer.Parse(stream);

            if (opts.Verbose)
                PrintVerbose(stream, container, path);
            else
                PrintSummary(container, path);

            if (opts.DngOutput is { } outPath)
                RoundTripDng(stream, container, outPath, opts.ExternalProfile);

            if (opts.JpegOutput is not null || opts.WebPOutput is not null || opts.TifOutput is not null || opts.PngOutput is not null)
                RenderAndSave(stream, container, opts);

            if (opts.Stage1Output is not null || opts.Stage2Output is not null || opts.Stage3Output is not null)
                DumpStages(stream, container, opts);
        }
        return 0;
    }

    // -------- Modes ----------------------------------------------------------

    private static void PrintSummary(DngContainer container, string path)
    {
        Console.WriteLine($"== {Path.GetFileName(path)} ==");
        Console.WriteLine($"  byte order   : {(container.Header.BigEndian ? "big-endian (MM)" : "little-endian (II)")}");
        Console.WriteLine($"  format       : {(container.Header.BigTiff ? "BigTIFF (64-bit)" : "TIFF (32-bit)")}");
        Console.WriteLine($"  IFDs (total) : {container.AllIfds.Count} ({container.TopLevelIfds.Count} top-level)");
        Console.WriteLine($"  main         : #{container.MainIndex}");
        if (container.PreviewIndices.Count > 0)
            Console.WriteLine($"  previews     : {string.Join(", ", container.PreviewIndices.Select(i => $"#{i}"))}");
        if (container.MaskIndex >= 0)     Console.WriteLine($"  trans. mask  : #{container.MaskIndex}");
        if (container.DepthIndex >= 0)    Console.WriteLine($"  depth        : #{container.DepthIndex}");
        if (container.EnhancedIndex >= 0) Console.WriteLine($"  enhanced     : #{container.EnhancedIndex}");
        if (container.GainMapIndex >= 0)  Console.WriteLine($"  gain map     : #{container.GainMapIndex}");
        if (container.SemanticMaskIndices.Count > 0)
            Console.WriteLine($"  sem. masks   : {string.Join(", ", container.SemanticMaskIndices.Select(i => $"#{i}"))}");

        var main = container.AllIfds[container.MainIndex];
        var width  = main.Find(DngTagCode.ImageWidth )?.GetScalarUInt(container.Header.BigEndian);
        var height = main.Find(DngTagCode.ImageLength)?.GetScalarUInt(container.Header.BigEndian);
        var comp   = main.Find(DngTagCode.Compression);
        var photo  = main.Find(DngTagCode.PhotometricInterpretation);
        Console.WriteLine($"  main image   : {width}x{height}, "
                        + $"compression={(comp  is null ? "?" : (Compression )comp .GetScalarUInt(container.Header.BigEndian))}, "
                        + $"photometric={(photo is null ? "?" : (Photometric)photo.GetScalarUInt(container.Header.BigEndian))}");
        Console.WriteLine($"  entries (main IFD) : {main.Entries.Count}");
        Console.WriteLine();
    }

    private static void PrintVerbose(DngStream stream, DngContainer container, string path)
    {
        Console.WriteLine($"# {Path.GetFileName(path)}");
        Console.WriteLine($"#   byte order : {(container.Header.BigEndian ? "MM" : "II")}");
        Console.WriteLine($"#   bigtiff    : {container.Header.BigTiff}");
        Console.WriteLine();
        for (int i = 0; i < container.AllIfds.Count; i++)
        {
            var ifd = container.AllIfds[i];
            string role = ClassifyRole(container, i);
            Console.WriteLine($"## IFD #{i} @ 0x{ifd.Offset:X} {role} — {ifd.Entries.Count} entries");
            foreach (var e in ifd.Entries.OrderBy(x => (uint)x.Tag))
            {
                string value = TagValueFormatter.Format(e, stream, container.Header.BigEndian, maxElements: 8);
                string tagName = Enum.IsDefined(e.Tag) ? e.Tag.ToString() : $"Tag0x{(uint)e.Tag:X4}";
                Console.WriteLine($"  {tagName,-32} 0x{(uint)e.Tag:X4}  {e.Type,-9} count={e.Count,-6} = {value}");
            }
            Console.WriteLine();
        }
    }

    private static string ClassifyRole(DngContainer c, int i)
    {
        if (i == c.MainIndex) return "[main]";
        if (i == c.MaskIndex) return "[transparency mask]";
        if (i == c.DepthIndex) return "[depth]";
        if (i == c.EnhancedIndex) return "[enhanced]";
        if (i == c.GainMapIndex) return "[gain map]";
        if (c.PreviewIndices.Contains(i)) return "[preview]";
        if (c.SemanticMaskIndices.Contains(i)) return "[semantic mask]";
        return "";
    }

    /// <summary>
    /// Writes a copy of the DNG through <see cref="DngCopier"/>: every strip and tile
    /// is kept and offsets are relocated. With <c>-profile</c>, the copy carries that
    /// camera profile instead of the embedded one.
    /// </summary>
    private static void RoundTripDng(DngStream stream, DngContainer container, string outPath, DngCameraProfile? profile)
    {
        using var outFs = DngFileStream.Create(outPath);
        DngCopier.Copy(stream, container, outFs, profile);
        Console.WriteLine($"  → wrote DNG copy to {outPath}" + (profile is null ? "" : " with the -profile camera profile"));
    }

    // -------- Argument parsing -----------------------------------------------

    internal sealed class Options
    {
        public List<string> Inputs { get; } = [];
        public bool Verbose { get; set; }
        public string? DngOutput { get; set; }
        public string? ProfilePath { get; set; }
        public DngSharp.Dng.Sdk.Imaging.Profile.DngCameraProfile? ExternalProfile { get; set; }
        public string? JpegOutput { get; set; }
        public string? TifOutput { get; set; }
        public string? PngOutput { get; set; }
        public bool SixteenBit { get; set; }
        public string? WebPOutput { get; set; }
        public OutputColorSpace ColorSpace { get; set; } = OutputColorSpace.Srgb;
        public bool HdrMode { get; set; }
        public string? Stage1Output { get; set; }
        public string? Stage2Output { get; set; }
        public string? Stage3Output { get; set; }
        public int? Threads { get; set; }
        public bool Timing { get; set; }

        /// <summary>Render exposure in stops (-exposure; native dng_render::SetExposure).</summary>
        public double Exposure { get; set; }

        /// <summary>-xmp-exposure: add the file's Lightroom crs:Exposure2012 to the render exposure.</summary>
        public bool XmpExposure { get; set; }

        /// <summary>-xmp-look: apply the file's Lightroom look (crs:Look table and tone curve; not native).</summary>
        public bool XmpLook { get; set; }

        /// <summary>-linear-exposure: a negative exposure darkens linearly, without native's white-preserving tone (not native).</summary>
        public bool LinearNegativeExposure { get; set; }

        /// <summary>-recover-highlights: rebuild saturated channels instead of native's camera-white clip, with a soft shoulder (not native).</summary>
        public bool RecoverHighlights { get; set; }

        /// <summary>
        /// -xmp-develop: approximate the file's Lightroom edit (not native). Turns on the exposure, look, linear exposure
        /// and highlight recovery options above, and applies the Basic-panel sliders (<see cref="DevelopSliders"/>).
        /// </summary>
        public bool XmpDevelop { get; set; }

        /// <summary>Build the <see cref="DngHost"/> that carries these options into the SDK.</summary>
        public DngHost CreateHost() => new() { MaxThreads = Threads };
    }

    internal static Options ParseOptions(string[] args)
    {
        var opts = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            switch (a)
            {
                case "-v":
                    opts.Verbose = true;
                    break;
                case "-exposure":
                    if (i + 1 >= args.Length
                        || !double.TryParse(args[++i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ev)
                        || !double.IsFinite(ev))
                        throw new DngException(DngError.Unknown, "-exposure requires a number of stops");
                    opts.Exposure = ev;
                    break;
                case "-xmp-exposure":
                    opts.XmpExposure = true;
                    break;
                case "-xmp-look":
                    opts.XmpLook = true;
                    break;
                case "-linear-exposure":
                    opts.LinearNegativeExposure = true;
                    break;
                case "-recover-highlights":
                    opts.RecoverHighlights = true;
                    break;
                case "-xmp-develop":
                    opts.XmpDevelop = opts.XmpExposure = opts.XmpLook = opts.LinearNegativeExposure = opts.RecoverHighlights = true;
                    break;
                case "-profile":
                    if (i + 1 >= args.Length)
                        throw new DngException(DngError.Unknown, "-profile requires a .dcp path");
                    opts.ProfilePath = args[++i];
                    break;
                case "-dng":
                    if (i + 1 >= args.Length)
                        throw new DngException(DngError.Unknown, "-dng requires an output path");
                    opts.DngOutput = args[++i];
                    break;
                case "-jpeg":
                    if (i + 1 >= args.Length)
                        throw new DngException(DngError.Unknown, "-jpeg requires an output path");
                    opts.JpegOutput = args[++i];
                    break;
                case "-png":
                    if (i + 1 >= args.Length)
                        throw new DngException(DngError.Unknown, "-png requires an output path");
                    opts.PngOutput = args[++i];
                    break;
                case "-16":
                    opts.SixteenBit = true;
                    break;
                case "-tif":
                    if (i + 1 >= args.Length)
                        throw new DngException(DngError.Unknown, "-tif requires an output path");
                    opts.TifOutput = args[++i];
                    break;
                case "-webp":
                    if (i + 1 >= args.Length)
                        throw new DngException(DngError.Unknown, "-webp requires an output path");
                    opts.WebPOutput = args[++i];
                    break;
                case "-cs1":
                    opts.ColorSpace = OutputColorSpace.Srgb;
                    break;
                case "-cs2":
                    opts.ColorSpace = OutputColorSpace.AdobeRgb;
                    break;
                case "-cs3":
                    opts.ColorSpace = OutputColorSpace.ProPhotoRgb;
                    break;
                case "-csP3":
                    opts.ColorSpace = OutputColorSpace.DisplayP3;
                    break;
                case "-cs2020":
                    opts.ColorSpace = OutputColorSpace.Rec2020;
                    break;
                case "-hdr":
                    opts.HdrMode = true;
                    break;
                case "-1":
                    if (i + 1 >= args.Length)
                        throw new DngException(DngError.Unknown, "-1 requires an output path");
                    opts.Stage1Output = args[++i];
                    break;
                case "-2":
                    if (i + 1 >= args.Length)
                        throw new DngException(DngError.Unknown, "-2 requires an output path");
                    opts.Stage2Output = args[++i];
                    break;
                case "-3":
                    if (i + 1 >= args.Length)
                        throw new DngException(DngError.Unknown, "-3 requires an output path");
                    opts.Stage3Output = args[++i];
                    break;
                case "-timing":
                    opts.Timing = true;
                    break;
                case "-threads":
                    if (i + 1 >= args.Length || !int.TryParse(args[i + 1], out int threads) || threads < 1)
                        throw new DngException(DngError.Unknown, "-threads requires a positive integer");
                    opts.Threads = threads;
                    i++;
                    break;
                default:
                    if (a.StartsWith('-'))
                    {
                        throw new DngException(DngError.NotYetImplemented,
                            $"unknown or unsupported flag '{a}'");
                    }
                    opts.Inputs.Add(a);
                    break;
            }
        }
        return opts;
    }

    /// <summary>
    /// Decode and dump one or more pipeline stage images as TIFF files.
    /// -1 = raw Stage-1 (unlinearized), -2 = linearized Stage-2 (Float32),
    /// -3 = demosaiced Stage-3 (Float32). CFA (-3) requires Bayer demosaic.
    /// </summary>
    private static void DumpStages(DngStream stream, DngContainer container, Options opts)
    {
        var registry = new CodecRegistry();
        registry.Register(new DngSharp.Dng.Sdk.Codecs.UncompressedDecoder());
        registry.Register(new DngSharp.Dng.Sdk.Codecs.DeflateDecoder());
        registry.Register(new DngSharp.Dng.Sdk.Codecs.LosslessJpeg.LosslessJpegDecoder());
        if (JxlDecoder.IsAvailable) registry.Register(new JxlDecoder());

        var host = opts.CreateHost();

        Console.WriteLine("  Decoding Stage 1 ...");
        var r = StripReader.ReadStage1(stream, container, registry, host);

        // OpcodeList1 runs on the raw, unlinearized Stage-1 image, per
        // dng_negative::ReadStage1Image.
        var stage1Image = OpcodeList1Applier.Apply(r.Stage1, r.OpcodeList1, host);

        if (opts.Stage1Output is { } s1path)
        {
            StageImageWriter.Write(stage1Image, s1path);
            Console.WriteLine($"  → Stage 1 written to {s1path}");
        }

        if (opts.Stage2Output is not null || opts.Stage3Output is not null)
        {
            Console.WriteLine("  Linearizing Stage 2 ...");
            var stage2 = Stage2Builder.Build(stage1Image, r.Linearization, host);

            // OpcodeList2 runs on the linearized Stage-2 image, per
            // dng_negative::BuildStage2Image.
            stage2 = OpcodeList2Applier.Apply(stage2, r.OpcodeList2, host);

            if (opts.Stage2Output is { } s2path)
            {
                StageImageWriter.Write(stage2, s2path);
                Console.WriteLine($"  → Stage 2 written to {s2path}");
            }

            if (opts.Stage3Output is { } s3path)
            {
                if (!Stage3Builder.CanBuild(r.Photometric, r.Mosaic))
                    throw new DngException(DngError.NotYetImplemented,
                        $"-3 not yet supported for photometric={r.Photometric} without mosaic info. "
                        + "Supported: LinearRaw, RGB, Bayer CFA.");

                var stage3Image = Stage3Builder.Build(stage2, r.Photometric, r.Mosaic, host);
                if (stage3Image is not DngSharp.Dng.Sdk.Imaging.SimpleImage s3simple)
                    throw new DngException(DngError.Unknown, "Stage3 is not a SimpleImage");

                // OpcodeList3 (e.g. WarpRectilinear lens-CA correction) runs on
                // the demosaiced Stage-3 image, per dng_negative::BuildStage3Image.
                s3simple = OpcodeList3Applier.Apply(s3simple, r.OpcodeList3, host);

                // ActiveArea crop — matches what dng_validate -3 dumps.
                if (r.ActiveArea is { } activeArea)
                    s3simple = ImageCrop.Crop(s3simple, activeArea);

                StageImageWriter.Write(s3simple, s3path);
                Console.WriteLine($"  → Stage 3 written to {s3path}");
            }
        }
    }

    private static RenderSettings ApplySliders(PreparedNegative prepared, RenderSettings settings)
    {
        var sliders = DevelopSliders.FromXmp(prepared.Xmp.Span);
        if (!sliders.HasTone && !sliders.HasColor)
        {
            Console.WriteLine("  (no Lightroom Basic-panel sliders in the file)");
            return settings;
        }
        string tone = !sliders.HasTone ? "none" : DevelopSliders.ToneApplies(prepared, settings) ? "applied"
            : DevelopSliders.ColorApplies(prepared, settings) ? "skipped (HDR profile)" : "skipped (no camera profile)";
        string color = !sliders.HasColor ? "none" : DevelopSliders.ColorApplies(prepared, settings) ? "applied" : "skipped (no camera profile)";
        Console.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"  (tone sliders {tone}: contrast {sliders.Contrast}, highlights {sliders.Highlights}, shadows {sliders.Shadows}, whites {sliders.Whites}, blacks {sliders.Blacks})"));
        Console.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"  (color sliders {color}: vibrance {sliders.Vibrance}, saturation {sliders.Saturation})"));
        if (DevelopSliders.IsHdrEdit(prepared.Xmp.Span))
            Console.WriteLine("  (edited in Lightroom's HDR mode: its SDR export is darker in the highlights than this render)");
        return sliders.Apply(prepared, settings);
    }

    /// <summary>
    /// CLI render: prepares the negative once via <see cref="DngRenderer"/>,
    /// then writes each requested output. The render chain itself lives in the SDK.
    /// </summary>
    private static void RenderAndSave(DngStream stream, DngContainer container, Options opts)
    {
        // Validate HDR flag usage.
        if (opts.SixteenBit && (opts.JpegOutput is not null || opts.WebPOutput is not null || opts.PngOutput is not null))
            throw new DngException(DngError.Unknown, "-16 applies to -tif only.");
        if (opts.HdrMode && (opts.JpegOutput is not null || opts.TifOutput is not null))
            throw new DngException(DngError.Unknown,
                "-hdr is not supported with -jpeg/-tif: use -webp -hdr instead.");

        // Build codec registry — register JXL if available.
        var registry = new CodecRegistry();
        registry.Register(new DngSharp.Dng.Sdk.Codecs.UncompressedDecoder());
        registry.Register(new DngSharp.Dng.Sdk.Codecs.DeflateDecoder());
        registry.Register(new DngSharp.Dng.Sdk.Codecs.LosslessJpeg.LosslessJpegDecoder());
        if (JxlDecoder.IsAvailable) registry.Register(new JxlDecoder());

        var host = opts.CreateHost();
        var timer = new StepTimer(opts.Timing);

        Console.WriteLine("  Decoding and linearizing ...");
        var prepared = DngRenderer.Prepare(stream, container, registry, host, timer.Lap);
        double exposure = opts.Exposure + (opts.XmpExposure ? prepared.XmpExposure2012 ?? 0.0 : 0.0);
        CreativeLook? look = null;
        if (opts.XmpLook)
        {
            look = CreativeLook.FromXmp(prepared.Xmp.Span, DngSharp.Dng.Sdk.Imaging.Profile.XmpLook.DefaultSearchDirectories);
            if (look is null)
                Console.WriteLine("  (no Lightroom look in the file)");
            else
            {
                var probe = new RenderSettings(opts.ColorSpace, ToneMapToSdr: !opts.HdrMode, ProfileOverride: opts.ExternalProfile);
                string curve = look.ToneCurve is null ? "none" : CreativeLook.CurveApplies(prepared, probe) ? "applied" : "skipped (HDR profile)";
                Console.WriteLine($"  (look \"{look.Name}\": table {(look.Table is not null ? "applied" : look.MissingTableDigest is { } d ? $"{d} not found" : "none")}, curve {curve})");
                if (look.Amount != 1.0)
                    Console.WriteLine($"  (look amount {look.Amount:0.###} not applied: the full look is used)");
                if (look.Unsupported is { Count: > 0 } u)
                    Console.WriteLine($"  (look parameters not applied: {string.Join(", ", u)})");
            }
        }
        var settings = new RenderSettings(opts.ColorSpace, ToneMapToSdr: !opts.HdrMode, ProfileOverride: opts.ExternalProfile, Exposure: exposure, Look: look,
            LinearNegativeExposure: opts.LinearNegativeExposure, RecoverHighlights: opts.RecoverHighlights);
        if (opts.XmpDevelop)
            settings = ApplySliders(prepared, settings);
        if (exposure != 0.0)
            Console.WriteLine($"  (render exposure {exposure:+0.00;-0.00} EV)");
        if (prepared.MaskWarning is { } maskWarning)
            Console.WriteLine($"  ($maskWarning)");

        // One color transform and tone map for every requested output.
        var linearRgb = DngRenderer.RenderLinear(prepared, settings, host);
        bool linearOutput = DngRenderer.IsHdrOutput(prepared, settings);
        timer.Lap("color transform + tone map");

        var bounds = prepared.Stage3.Bounds;
        int storedW = (int)bounds.W, storedH = (int)bounds.H;

        // Native dng_validate turns the final image upright before writing it
        // (finalImage->Rotate (negative->Orientation ())), so every output here is turned too, and the TIFF
        // carries no Orientation tag. Orientations 5-8 swap the width and height.
        var orientation = DngSharp.Dng.Sdk.Primitives.DngOrientation.FromTiff(prepared.Orientation);
        byte[] Upright(byte[] pixels, int bytesPerPixel) =>
            OrientedImage.Rotate(pixels, storedW, storedH, bytesPerPixel, orientation).Pixels;
        bool swaps = orientation.IsValid && orientation.FlipD;
        int w = swaps ? storedH : storedW, h = swaps ? storedW : storedH;
        var uprightBounds = new DngSharp.Dng.Sdk.Primitives.DngRect(0, 0, h, w);

        if (opts.JpegOutput is { } jpegPath)
        {
            Console.WriteLine("  Encoding JPEG ...");
            var rgbBytes = Upright(DngRenderer.Quantize8(linearRgb, prepared.Mask, host, linearOutput), 3);
            timer.Lap("gamma + quantize");
            var jpegBytes = JpegEncoder.Encode(rgbBytes, w, h);
            timer.Lap("JPEG encode");
            File.WriteAllBytes(jpegPath, jpegBytes);
            Console.WriteLine($"  → wrote {jpegBytes.Length:N0} bytes to {jpegPath}");
        }

        if (opts.TifOutput is { } tifPath)
        {
            Console.WriteLine("  Writing TIFF ...");
            if (opts.SixteenBit)
            {
                // 16-bit sRGB, same transfer as 8-bit (dng_validate -16).
                var rgb16 = DngRenderer.Quantize16(linearRgb, prepared.Mask, host, linearOutput);
                timer.Lap("render 16-bit RGB");
                var bytes16 = new byte[rgb16.Length * 2];
                Buffer.BlockCopy(rgb16, 0, bytes16, 0, bytes16.Length);
                bytes16 = Upright(bytes16, 6);
                var img16 = new DngSharp.Dng.Sdk.Imaging.SimpleImage(uprightBounds, 3, DngSharp.Dng.Sdk.Pixels.PixelType.UInt16);
                img16.WriteTile(DngSharp.Dng.Sdk.Pixels.PixelBuffer.Interleaved(uprightBounds, 3, DngSharp.Dng.Sdk.Pixels.PixelType.UInt16, bytes16));
                StageImageWriter.Write(img16, tifPath);
            }
            else
            {
                // Same 8-bit sRGB-gamma pixels as -jpeg, stored losslessly as an
                // uncompressed chunky RGB TIFF (mirrors dng_validate -tif: upright, no Orientation tag).
                var rgbBytes = Upright(DngRenderer.Quantize8(linearRgb, prepared.Mask, host, linearOutput), 3);
                timer.Lap("gamma + quantize");
                var rgb8 = new DngSharp.Dng.Sdk.Imaging.SimpleImage(uprightBounds, 3, DngSharp.Dng.Sdk.Pixels.PixelType.UInt8);
                rgb8.WriteTile(DngSharp.Dng.Sdk.Pixels.PixelBuffer.Interleaved(uprightBounds, 3, DngSharp.Dng.Sdk.Pixels.PixelType.UInt8, rgbBytes));
                StageImageWriter.Write(rgb8, tifPath);
            }
            timer.Lap("TIFF write");
            Console.WriteLine($"  → wrote {new FileInfo(tifPath).Length:N0} bytes to {tifPath}");
        }

        if (opts.PngOutput is { } pngPath)
        {
            Console.WriteLine("  Encoding PNG ...");
            var rgbBytes = Upright(DngRenderer.Quantize8(linearRgb, prepared.Mask, host, linearOutput), 3);
            timer.Lap("gamma + quantize");
            var pngBytes = PngEncoder.Encode(rgbBytes, w, h);
            timer.Lap("PNG encode");
            File.WriteAllBytes(pngPath, pngBytes);
            Console.WriteLine($"  → wrote {pngBytes.Length:N0} bytes to {pngPath}");
        }

        if (opts.WebPOutput is { } webpPath)
        {
            byte[] webpBytes;
            if (opts.HdrMode)
            {
                Console.WriteLine("  Encoding HDR WebP ...");
                // SimpleImage keeps its planes apart; the encoder wants interleaved R, G, B float32 per pixel.
                var floatBytes = Upright(DngSharp.Dng.Sdk.Pixels.PixelKernels.ToInterleavedBytes(linearRgb.Buffer), 3 * sizeof(float));
                webpBytes = WebPEncoder.EncodeHdr(floatBytes, w, h);
            }
            else
            {
                Console.WriteLine("  Encoding WebP ...");
                var rgbBytes = Upright(DngRenderer.Quantize8(linearRgb, prepared.Mask, host, linearOutput), 3);
                webpBytes = WebPEncoder.EncodeSdr(rgbBytes, w, h);
            }
            timer.Lap("WebP encode");
            File.WriteAllBytes(webpPath, webpBytes);
            Console.WriteLine($"  → wrote {webpBytes.Length:N0} bytes to {webpPath}");
        }
        timer.Total();
    }

    /// <summary>
    /// Finds the smallest rect that retains at least one fully opaque pixel
    /// on each edge, excluding transparent sensor margins from the output.
    /// </summary>
    private static DngSharp.Dng.Sdk.Primitives.DngRect? FindOpaqueBoundingBox(DngSharp.Dng.Sdk.Imaging.SimpleImage mask)
    {
        int w = (int)mask.Bounds.W, h = (int)mask.Bounds.H;
        var tile = mask.GetTile(mask.Bounds);

        double maxValue = mask.PixelType switch
        {
            DngSharp.Dng.Sdk.Pixels.PixelType.UInt8 => 255.0,
            DngSharp.Dng.Sdk.Pixels.PixelType.UInt16 => 65535.0,
            DngSharp.Dng.Sdk.Pixels.PixelType.Float32 => 1.0,
            _ => 255.0,
        };
        double opaqueThreshold = maxValue - System.Math.Max(maxValue * 1e-6, 0.5);

        bool RowHasOpaquePixel(Func<int, double> valueAt, int row)
        {
            int rowBase = row * w;
            for (int c = 0; c < w; c++)
                if (valueAt(rowBase + c) >= opaqueThreshold) return true;
            return false;
        }

        bool ColHasOpaquePixel(Func<int, double> valueAt, int col)
        {
            for (int r = 0; r < h; r++)
                if (valueAt(r * w + col) >= opaqueThreshold) return true;
            return false;
        }

        Func<int, double>? valueAt = mask.PixelType switch
        {
            DngSharp.Dng.Sdk.Pixels.PixelType.UInt8 => i => tile.AsTypedSpan<byte>()[i],
            DngSharp.Dng.Sdk.Pixels.PixelType.UInt16 => i => tile.AsTypedSpan<ushort>()[i],
            DngSharp.Dng.Sdk.Pixels.PixelType.Float32 => i => tile.AsTypedSpan<float>()[i],
            _ => null,
        };
        if (valueAt is null) return null;

        int top = 0, bottom = h, left = 0, right = w;
        while (top < bottom && !RowHasOpaquePixel(valueAt, top)) top++;
        while (bottom > top && !RowHasOpaquePixel(valueAt, bottom - 1)) bottom--;
        while (left < right && !ColHasOpaquePixel(valueAt, left)) left++;
        while (right > left && !ColHasOpaquePixel(valueAt, right - 1)) right--;

        if (top >= bottom || left >= right) return null;
        return new DngSharp.Dng.Sdk.Primitives.DngRect(top, left, bottom, right);
    }

    /// <summary>
    /// Per-step wall-clock reporter behind <c>-timing</c>, in the spirit of
    /// dng_validate's "Raw image read time" / "Linearization time" lines.
    /// </summary>
    private sealed class StepTimer(bool enabled)
    {
        private readonly System.Diagnostics.Stopwatch _lap = System.Diagnostics.Stopwatch.StartNew();
        private readonly System.Diagnostics.Stopwatch _total = System.Diagnostics.Stopwatch.StartNew();

        public void Lap(string step)
        {
            if (!enabled) return;
            Console.WriteLine($"    [timing] {step,-32} {_lap.Elapsed.TotalMilliseconds,8:F1} ms");
            _lap.Restart();
        }

        public void Total()
        {
            if (!enabled) return;
            Console.WriteLine($"    [timing] {"total render",-32} {_total.Elapsed.TotalMilliseconds,8:F1} ms");
        }
    }

    private static void PrintHelp()
    {
        Console.WriteLine($"dng_validate (.NET port) — targets DNG spec {DngSdkInfo.SpecVersion}");
        Console.WriteLine();
        Console.WriteLine("Usage: DngSharp.Dng.Validate [options] <file.dng> [...]");
        Console.WriteLine();
        Console.WriteLine("Options:");
        Console.WriteLine("  -v                    Verbose tag dump — prints every IFD entry with its decoded value.");
        Console.WriteLine("  -dng <out.dng>        Round-trip the input file through the writer (smoke test).");
        Console.WriteLine("  -1 <out.tif>          Write Stage-1 image (raw, unlinearized) to TIFF.");
        Console.WriteLine("  -2 <out.tif>          Write Stage-2 image (linearized Float32) to TIFF.");
        Console.WriteLine("  -3 <out.tif>          Write Stage-3 image (demosaiced Float32) to TIFF.");
        Console.WriteLine("  -jpeg <out.jpg>       Render to JPEG (8-bit, tone-mapped for HDR sources).");
        Console.WriteLine("  -tif <out.tif>        Render to uncompressed 8-bit RGB TIFF (same pixels as -jpeg, lossless).");
        Console.WriteLine("  -webp <out.webp>      Render to WebP (SDR 8-bit by default; HDR F16 with -hdr).");
        Console.WriteLine("  -cs1                  Render to sRGB / Rec.709 (default).");
        Console.WriteLine("  -cs2                  Render to Adobe RGB (1998).");
        Console.WriteLine("  -cs3                  Render to ProPhoto / ROMM RGB.");
        Console.WriteLine("  -csP3                 Render to Display P3.");
        Console.WriteLine("  -cs2020               Render to Rec.2020 / BT.2020.");
        Console.WriteLine("  -exposure <stops>     Render exposure.");
        Console.WriteLine("  -xmp-exposure         Add the exposure of the Lightroom edit stored in the file.");
        Console.WriteLine("  -xmp-look             Apply the Lightroom look stored in the file (e.g. Adobe Color).");
        Console.WriteLine("  -linear-exposure      Darken linearly for a negative exposure.");
        Console.WriteLine("  -recover-highlights   Rebuild saturated channels instead of clipping to camera white.");
        Console.WriteLine("  -xmp-develop          Approximate the Lightroom edit stored in the file: the four options above plus");
        Console.WriteLine("                        contrast, highlights, shadows, whites, blacks, vibrance and saturation.");
        Console.WriteLine("  -hdr                  Keep HDR range in -webp output (VP8L F16). Incompatible with -jpeg.");
        Console.WriteLine("  -threads <n>          Limit parallel decode/pixel work to n threads (default: all cores).");
        Console.WriteLine("  -timing               Print per-step wall-clock timings for the render pipeline.");
        Console.WriteLine("  -h, --help            Show this help.");
        Console.WriteLine();
        Console.WriteLine("Default (no flag): one-line summary per file.");
        Console.WriteLine();
        Console.WriteLine("Supported photometrics for -jpeg / -webp:");
        Console.WriteLine("  LinearRaw (e.g. iPhone ProRAW), RGB, Bayer CFA (bilinear demosaic).");
        Console.WriteLine("  Full colour-profile wiring (AsShotNeutral, ForwardMatrix) is Milestone C.");
        Console.WriteLine();
        Console.WriteLine("Not yet implemented:");
        Console.WriteLine("  -tif <file.tif>       Render to TIFF (full colour pipeline; Milestone C).");
        Console.WriteLine("  -proxy <px>           Proxy DNG.");
        Console.WriteLine("  -lossyMosaicJXL / -losslessJXL   JXL re-encode.");
    }
}
